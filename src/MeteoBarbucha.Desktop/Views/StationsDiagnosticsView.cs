using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using MeteoBarbucha.Desktop.ViewModels;
using MeteoBarbucha.Rendering;

namespace MeteoBarbucha.Desktop.Views
{
    /// <summary>
    /// Mode 6: Clean ČHMÚ OpenData stations + Model verification leaderboard (Bias / MAE / RMSE).
    /// Live operational log has its own dedicated workspace below Výstrahy (LiveLogView).
    /// </summary>
    public sealed class StationsDiagnosticsView : UserControl
    {
        private readonly StationsDiagnosticsViewModel _vm;
        private readonly TextBlock _txtTransport;
        private readonly TextBlock _txtError;
        private readonly ContentControl _verifHost;
        private readonly ContentControl _stationsHost;
        private readonly TextBox _txtStationSearch;

        public StationsDiagnosticsView(StationsDiagnosticsViewModel vm)
        {
            _vm = vm ?? throw new ArgumentNullException(nameof(vm));
            var root = new Grid { RowDefinitions = new RowDefinitions("Auto,*"), Margin = new Thickness(12), RowSpacing = 10 };

            // Top health card + station parameter selector + station search
            var healthGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), ColumnSpacing = 10 };
            var healthStack = new StackPanel { Spacing = 3 };
            _txtTransport = new TextBlock { Text = _vm.TransportSummary, FontSize = 13.5, FontWeight = FontWeight.SemiBold };
            _txtError = new TextBlock { Text = _vm.LastErrorSummary, FontSize = 12, Classes = { "muted" }, TextWrapping = TextWrapping.Wrap };
            healthStack.Children.Add(_txtTransport);
            healthStack.Children.Add(_txtError);

            _txtStationSearch = new TextBox
            {
                Watermark = "Hledat stanici / kraj...",
                Width = 190,
                VerticalAlignment = VerticalAlignment.Center
            };
            _txtStationSearch.TextChanged += (_, _) => Refresh();
            Grid.SetColumn(_txtStationSearch, 1);

            var paramItems = new[]
            {
                (MeteoBarbucha.Core.Models.CzechWeatherParameter.Temperature2mMax, "Teplota 2 m (°C)"),
                (MeteoBarbucha.Core.Models.CzechWeatherParameter.TotalPrecipitation, "Srážky 1 h (mm)"),
                (MeteoBarbucha.Core.Models.CzechWeatherParameter.WindSpeed10m, "Vítr 10 m (m/s)"),
                (MeteoBarbucha.Core.Models.CzechWeatherParameter.WindGusts10m, "Nárazy větru (m/s)"),
                (MeteoBarbucha.Core.Models.CzechWeatherParameter.Snowfall, "Sníh (cm)")
            };
            var cmbStatParam = new ComboBox
            {
                ItemsSource = Array.ConvertAll(paramItems, x => x.Item2),
                SelectedIndex = 0,
                MinWidth = 175,
                VerticalAlignment = VerticalAlignment.Center
            };
            cmbStatParam.SelectionChanged += (_, _) =>
            {
                if (cmbStatParam.SelectedIndex >= 0 && cmbStatParam.SelectedIndex < paramItems.Length)
                {
                    _vm.StationParameter = paramItems[cmbStatParam.SelectedIndex].Item1;
                    _ = _vm.FetchAsync();
                }
            };
            Grid.SetColumn(cmbStatParam, 2);

            healthGrid.Children.Add(healthStack);
            healthGrid.Children.Add(_txtStationSearch);
            healthGrid.Children.Add(cmbStatParam);
            root.Children.Add(new Border { Classes = { "CockpitCard" }, Padding = new Thickness(12), Child = healthGrid });

            // Main clean layout: Verification leaderboard (top) + Full ČHMÚ stations table (bottom)
            var mainGrid = new Grid { RowDefinitions = new RowDefinitions("Auto,*"), RowSpacing = 10 };
            _verifHost = new ContentControl();
            _stationsHost = new ContentControl();
            Grid.SetRow(_stationsHost, 1);
            mainGrid.Children.Add(_verifHost);
            mainGrid.Children.Add(_stationsHost);

            Grid.SetRow(mainGrid, 1);
            root.Children.Add(mainGrid);
            Content = root;

            _vm.DataUpdated += () => Dispatcher.UIThread.Post(Refresh);
            Refresh();
        }

        private void Refresh()
        {
            _txtTransport.Text = _vm.TransportSummary;
            _txtError.Text = _vm.LastErrorSummary;

            // Verification leaderboard
            var vg = new Grid { ColumnDefinitions = new ColumnDefinitions("*,90,90,90,80") };
            vg.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            AddCell(vg, 0, 0, "Žebříček verifikace modelů vs. ČHMÚ", true);
            AddCell(vg, 0, 1, "Bias", true);
            AddCell(vg, 0, 2, "MAE", true);
            AddCell(vg, 0, 3, "RMSE", true);
            AddCell(vg, 0, 4, "Stanic", true);

            if (_vm.VerificationLeaderboard.Count == 0)
            {
                vg.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
                AddCell(vg, 1, 0, "Načtěte nejprve Mapy ČR (Režim 1) pro výpočet žebříčku Bias / MAE / RMSE.", false);
            }
            else
            {
                for (int i = 0; i < _vm.VerificationLeaderboard.Count; i++)
                {
                    var s = _vm.VerificationLeaderboard[i];
                    vg.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
                    AddCell(vg, i + 1, 0, s.ModelDisplayName + (s.IsBestMae ? " ★" : ""), s.IsBestMae);
                    AddCell(vg, i + 1, 1, (s.Bias >= 0 ? "+" : "") + ColorRamps.FormatCz(s.Bias, "0.0"), false);
                    AddCell(vg, i + 1, 2, ColorRamps.FormatCz(s.Mae, "0.0"), s.IsBestMae);
                    AddCell(vg, i + 1, 3, ColorRamps.FormatCz(s.Rmse, "0.0"), false);
                    AddCell(vg, i + 1, 4, s.StationCount.ToString(), false);
                }
            }
            _verifHost.Content = new Border { Classes = { "CockpitCard" }, Padding = new Thickness(10), Child = vg };

            // Stations table (full list with optional search filter)
            string filter = (_txtStationSearch?.Text ?? "").Trim();
            var sg = new Grid { ColumnDefinitions = new ColumnDefinitions("*,75,85,95,115") };
            sg.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            AddCell(sg, 0, 0, "Stanice ČHMÚ", true);
            AddCell(sg, 0, 1, "Kraj", true);
            AddCell(sg, 0, 2, "Výška", true);
            AddCell(sg, 0, 3, "Hodnota", true);
            AddCell(sg, 0, 4, "Čas měření", true);

            int rowIdx = 1;
            for (int i = 0; i < _vm.Stations.Count; i++)
            {
                var st = _vm.Stations[i];
                if (!string.IsNullOrEmpty(filter) &&
                    (st.Name == null || st.Name.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0) &&
                    (st.Region == null || st.Region.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0))
                    continue;

                sg.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
                AddCell(sg, rowIdx, 0, st.Name, false);
                AddCell(sg, rowIdx, 1, st.Region, false);
                AddCell(sg, rowIdx, 2, st.Elevation, false);
                AddCell(sg, rowIdx, 3, st.CurrentValue, true);
                AddCell(sg, rowIdx, 4, st.ObservedAt, false);
                rowIdx++;
            }

            if (rowIdx == 1)
            {
                sg.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
                AddCell(sg, 1, 0, _vm.Stations.Count == 0 ? "Načítám aktuální data stanic ČHMÚ..." : "Žádná stanice neodpovídá filtru.", false);
            }

            _stationsHost.Content = new Border
            {
                Classes = { "CockpitCard" },
                Padding = new Thickness(10),
                Child = new ScrollViewer { Content = sg }
            };
        }

        private static void AddCell(Grid g, int r, int c, string txt, bool bold)
        {
            var tb = new TextBlock { Text = txt ?? "—", FontSize = 12, FontWeight = bold ? FontWeight.SemiBold : FontWeight.Normal, Margin = new Thickness(5, 3), Classes = { "tabular" } };
            Grid.SetRow(tb, r); Grid.SetColumn(tb, c); g.Children.Add(tb);
        }
    }
}

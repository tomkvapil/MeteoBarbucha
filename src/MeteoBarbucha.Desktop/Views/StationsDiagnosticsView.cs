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
    public sealed class StationsDiagnosticsView : UserControl
    {
        private readonly StationsDiagnosticsViewModel _vm;
        private readonly TextBlock _txtTransport;
        private readonly TextBlock _txtError;
        private readonly ContentControl _verifHost;
        private readonly ContentControl _stationsHost;
        private readonly ListBox _logList;

        public StationsDiagnosticsView(StationsDiagnosticsViewModel vm)
        {
            _vm = vm ?? throw new ArgumentNullException(nameof(vm));
            var root = new Grid { RowDefinitions = new RowDefinitions("Auto,*"), Margin = new Thickness(12), RowSpacing = 10 };

            // Top health card + station parameter selector
            var healthGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 12 };
            var healthStack = new StackPanel { Spacing = 4 };
            _txtTransport = new TextBlock { Text = _vm.TransportSummary, FontSize = 13.5, FontWeight = FontWeight.SemiBold };
            _txtError = new TextBlock { Text = _vm.LastErrorSummary, FontSize = 12, Classes = { "muted" }, TextWrapping = TextWrapping.Wrap };
            healthStack.Children.Add(_txtTransport);
            healthStack.Children.Add(_txtError);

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
                MinWidth = 170,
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
            Grid.SetColumn(cmbStatParam, 1);
            healthGrid.Children.Add(healthStack);
            healthGrid.Children.Add(cmbStatParam);
            root.Children.Add(new Border { Classes = { "CockpitCard" }, Padding = new Thickness(12), Child = healthGrid });

            // Split: left = verification leaderboard + stations, right = live filterable AppLogger
            var split = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*"), ColumnSpacing = 10 };

            var leftGrid = new Grid { RowDefinitions = new RowDefinitions("Auto,*"), RowSpacing = 10 };
            _verifHost = new ContentControl();
            _stationsHost = new ContentControl();
            Grid.SetRow(_stationsHost, 1);
            leftGrid.Children.Add(_verifHost);
            leftGrid.Children.Add(_stationsHost);
            split.Children.Add(leftGrid);

            var logGrid = new Grid { RowDefinitions = new RowDefinitions("Auto,*"), RowSpacing = 6 };
            var logHeader = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
            logHeader.Children.Add(new TextBlock { Text = "Živý provozní log (AppLogger)", FontSize = 12.5, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) });
            var txtFilter = new TextBox { Watermark = "Filtrovat log (WARN, ERROR, ČHMÚ, proxy)..." };
            txtFilter.TextChanged += (_, _) => { _vm.LogFilter = txtFilter.Text; _vm.RefreshLogs(); };
            Grid.SetColumn(txtFilter, 1);
            logHeader.Children.Add(txtFilter);

            _logList = new ListBox { ItemsSource = _vm.LogLines, FontSize = 11.5 };
            Grid.SetRow(_logList, 1);
            logGrid.Children.Add(logHeader);
            logGrid.Children.Add(_logList);

            var logCard = new Border { Classes = { "CockpitCard" }, Padding = new Thickness(10), Child = logGrid };
            Grid.SetColumn(logCard, 1);
            split.Children.Add(logCard);

            Grid.SetRow(split, 1);
            root.Children.Add(split);
            Content = root;

            _vm.DataUpdated += () => Dispatcher.UIThread.Post(Refresh);
            Refresh();
        }

        private void Refresh()
        {
            _txtTransport.Text = _vm.TransportSummary;
            _txtError.Text = _vm.LastErrorSummary;

            // Verification leaderboard
            var vg = new Grid { ColumnDefinitions = new ColumnDefinitions("*,75,75,75,65") };
            vg.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            AddCell(vg, 0, 0, "Žebříček verifikace modelů vs. ČHMÚ", true);
            AddCell(vg, 0, 1, "Bias", true);
            AddCell(vg, 0, 2, "MAE", true);
            AddCell(vg, 0, 3, "RMSE", true);
            AddCell(vg, 0, 4, "Stanic", true);

            if (_vm.VerificationLeaderboard.Count == 0)
            {
                vg.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
                AddCell(vg, 1, 0, "Načtěte nejprve Mapy ČR (Mode 1) pro výpočet Bias / MAE.", false);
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

            // Stations table
            var sg = new Grid { ColumnDefinitions = new ColumnDefinitions("*,55,70,75,95") };
            sg.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            AddCell(sg, 0, 0, "Stanice ČHMÚ", true);
            AddCell(sg, 0, 1, "Kraj", true);
            AddCell(sg, 0, 2, "Výška", true);
            AddCell(sg, 0, 3, "Hodnota", true);
            AddCell(sg, 0, 4, "Čas", true);

            for (int i = 0; i < Math.Min(60, _vm.Stations.Count); i++)
            {
                var st = _vm.Stations[i];
                sg.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
                AddCell(sg, i + 1, 0, st.Name, false);
                AddCell(sg, i + 1, 1, st.Region, false);
                AddCell(sg, i + 1, 2, st.Elevation, false);
                AddCell(sg, i + 1, 3, st.CurrentValue, true);
                AddCell(sg, i + 1, 4, st.ObservedAt, false);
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
            var tb = new TextBlock { Text = txt ?? "—", FontSize = 11.5, FontWeight = bold ? FontWeight.SemiBold : FontWeight.Normal, Margin = new Thickness(4, 3), Classes = { "tabular" } };
            Grid.SetRow(tb, r); Grid.SetColumn(tb, c); g.Children.Add(tb);
        }
    }
}

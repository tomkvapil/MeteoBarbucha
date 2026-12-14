using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using MeteoBarbucha.Desktop.Controls;
using MeteoBarbucha.Desktop.ViewModels;
using MeteoBarbucha.Rendering;

namespace MeteoBarbucha.Desktop.Views
{
    public sealed class AlertsHydroView : UserControl
    {
        private readonly AlertsHydroViewModel _vm;
        private readonly SkiaViewportControl _mapViewport;
        private readonly TextBlock _txtSummary;
        private readonly StackPanel _alertsList;
        private readonly ContentControl _hydroHost;

        public AlertsHydroView(AlertsHydroViewModel vm)
        {
            _vm = vm ?? throw new ArgumentNullException(nameof(vm));
            var root = new Grid { RowDefinitions = new RowDefinitions("Auto,*"), Margin = new Thickness(10), RowSpacing = 10 };

            _txtSummary = new TextBlock { Text = _vm.SummaryText, FontSize = 13, FontWeight = FontWeight.SemiBold };
            root.Children.Add(new Border { Classes = { "CockpitCard" }, Padding = new Thickness(12, 8), Child = _txtSummary });

            var split = new Grid { ColumnDefinitions = new ColumnDefinitions("1.25*,1*"), ColumnSpacing = 10 };

            _mapViewport = new SkiaViewportControl { MinHeight = 420, IsZoomPanEnabled = true };
            _mapViewport.RenderCallback = (canvas, rect, state) =>
            {
                var tiles = _vm.TileCache.GetSnapshot(CuzkMapStyle.GrayDesaturated, 8);
                canvas.Save();
                canvas.Translate((float)state.PanX, (float)state.PanY);
                canvas.Scale((float)state.ZoomLevel, (float)state.ZoomLevel);
                RadarSatelliteSkiaRenderer.RenderSivsAlertsMap(canvas, rect, _vm.CurrentFeed, _vm.AllHydroStations, tiles, CuzkMapStyle.GrayDesaturated);
                canvas.Restore();
            };
            split.Children.Add(new Border { Classes = { "CockpitCard" }, Padding = new Thickness(4), Child = _mapViewport });

            var rightGrid = new Grid { RowDefinitions = new RowDefinitions("1*,1*"), RowSpacing = 10 };
            _alertsList = new StackPanel { Spacing = 6 };
            rightGrid.Children.Add(new Border
            {
                Classes = { "CockpitCard" },
                Padding = new Thickness(10),
                Child = new ScrollViewer { Content = _alertsList }
            });

            _hydroHost = new ContentControl();
            Grid.SetRow(_hydroHost, 1);
            rightGrid.Children.Add(_hydroHost);

            Grid.SetColumn(rightGrid, 1);
            split.Children.Add(rightGrid);

            Grid.SetRow(split, 1);
            root.Children.Add(split);
            Content = root;

            _vm.DataUpdated += () => Dispatcher.UIThread.Post(Refresh);
            Refresh();
        }

        private void Refresh()
        {
            _txtSummary.Text = _vm.SummaryText;
            _mapViewport.InvalidateVisual();

            _alertsList.Children.Clear();
            _alertsList.Children.Add(new TextBlock { Text = "AKTIVNÍ VÝSTRAHY ČHMÚ (SIVS CAP XML)", FontSize = 11.5, FontWeight = FontWeight.SemiBold, Classes = { "muted" } });
            if (_vm.ActiveAlerts.Count == 0)
            {
                _alertsList.Children.Add(new TextBlock { Text = "Aktuálně bez platných výstrah (nebo stiskněte Načíst F5).", Classes = { "muted" }, Margin = new Thickness(0, 4) });
            }
            else
            {
                foreach (var a in _vm.ActiveAlerts)
                {
                    var card = new StackPanel { Spacing = 2 };
                    card.Children.Add(new TextBlock { Text = $"{a.Event} — {a.SeverityDisplayCs}", FontSize = 12.5, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap });
                    card.Children.Add(new TextBlock { Text = $"Platnost: {a.ValidityDisplayCs} • ORP: {a.AffectedOrpCodes.Count}", FontSize = 11, Classes = { "muted", "tabular" } });
                    if (!string.IsNullOrWhiteSpace(a.Description))
                        card.Children.Add(new TextBlock { Text = a.Description, FontSize = 11.5, TextWrapping = TextWrapping.Wrap });
                    _alertsList.Children.Add(new Border { Classes = { "CockpitCard" }, Padding = new Thickness(8), Child = card });
                }
            }

            var hg = new Grid { ColumnDefinitions = new ColumnDefinitions("*,95,62,65,52") };
            hg.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            AddCell(hg, 0, 0, "Vodní profil", true);
            AddCell(hg, 0, 1, "Tok", true);
            AddCell(hg, 0, 2, "Stav", true);
            AddCell(hg, 0, 3, "Průtok", true);
            AddCell(hg, 0, 4, "SPA", true);

            for (int i = 0; i < Math.Min(30, _vm.ElevatedHydroStations.Count); i++)
            {
                var h = _vm.ElevatedHydroStations[i];
                hg.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
                AddCell(hg, i + 1, 0, h.StationName, h.SpaLevel >= 1);
                AddCell(hg, i + 1, 1, h.RiverName, false);
                AddCell(hg, i + 1, 2, h.WaterLevelCm.HasValue ? ColorRamps.FormatCz(h.WaterLevelCm.Value, "0") + " cm" : "—", false);
                AddCell(hg, i + 1, 3, h.DischargeM3s.HasValue ? ColorRamps.FormatCz(h.DischargeM3s.Value, "0.0") + " m³/s" : "—", false);
                AddCell(hg, i + 1, 4, h.SpaLevel >= 1 ? h.SpaLevel + ". SPA" : "—", h.SpaLevel >= 1);
            }

            _hydroHost.Content = new Border
            {
                Classes = { "CockpitCard" },
                Padding = new Thickness(10),
                Child = new ScrollViewer { Content = hg }
            };
        }

        private static void AddCell(Grid g, int r, int c, string txt, bool bold)
        {
            var tb = new TextBlock { Text = txt ?? "—", FontSize = 11.5, FontWeight = bold ? FontWeight.SemiBold : FontWeight.Normal, Margin = new Thickness(4, 3), Classes = { "tabular" } };
            Grid.SetRow(tb, r); Grid.SetColumn(tb, c); g.Children.Add(tb);
        }
    }
}

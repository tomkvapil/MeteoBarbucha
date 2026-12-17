using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using MeteoBarbucha.Core.Geo;
using MeteoBarbucha.Core.Models;
using MeteoBarbucha.Desktop.Controls;
using MeteoBarbucha.Desktop.ViewModels;
using MeteoBarbucha.Rendering;

namespace MeteoBarbucha.Desktop.Views
{
    public sealed class ShiftOverviewDrawerView : UserControl
    {
        public ShiftOverviewDrawerView(ShiftOverviewViewModel vm)
        {
            var stack = new StackPanel { Spacing = 12, Margin = new Thickness(10) };

            stack.Children.Add(new TextBlock { Text = "ZDROJ DAT (ANSÁMBL / MODEL)", FontSize = 11, FontWeight = FontWeight.SemiBold, Classes = { "muted" } });
            var cmbSource = new ComboBox
            {
                ItemsSource = vm.SourceLabels,
                SelectedIndex = vm.SelectedSourceIndex,
                HorizontalAlignment = HorizontalAlignment.Stretch
            };
            cmbSource.SelectionChanged += (_, _) =>
            {
                if (cmbSource.SelectedIndex >= 0) vm.SelectedSourceIndex = cmbSource.SelectedIndex;
            };
            vm.DataUpdated += () => Dispatcher.UIThread.Post(() =>
            {
                if (cmbSource.SelectedIndex != vm.SelectedSourceIndex && vm.SelectedSourceIndex < vm.SourceLabels.Count)
                    cmbSource.SelectedIndex = vm.SelectedSourceIndex;
            });
            stack.Children.Add(cmbSource);

            stack.Children.Add(new PeriodSelectorControl(vm.Period));

            Content = new ScrollViewer
            {
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = stack
            };
        }
    }

    public sealed class ShiftOverviewView : UserControl
    {
        private readonly ShiftOverviewViewModel _vm;
        private readonly ContentControl _bodyHost;
        private readonly Button _btnTable;
        private readonly Button _btnMaps;

        public ShiftOverviewView(ShiftOverviewViewModel vm)
        {
            _vm = vm ?? throw new ArgumentNullException(nameof(vm));
            var root = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };

            var subBar = new Border { Padding = new Thickness(12, 7), BorderThickness = new Thickness(0, 0, 0, 1) };
            subBar[!Border.BackgroundProperty] = this.GetResourceObservable("PanelBgBrush").ToBinding();
            subBar[!Border.BorderBrushProperty] = this.GetResourceObservable("BorderSubtleBrush").ToBinding();

            var barGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
            var seg = new Border { Classes = { "SegGroup" } };
            var segStack = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
            _btnTable = new Button { Content = "📊 Tabulka 14 krajů (6 param.)", Classes = { "SegBtn", "active" } };
            _btnTable.Click += (_, _) => _vm.SetViewMode(true);
            _btnMaps = new Button { Content = "⊞ Multi-view (6 map ČR)", Classes = { "SegBtn" } };
            _btnMaps.Click += (_, _) => _vm.SetViewMode(false);
            segStack.Children.Add(_btnTable);
            segStack.Children.Add(_btnMaps);
            seg.Child = segStack;
            barGrid.Children.Add(seg);

            var chkOrp = new CheckBox
            {
                Content = "Kraje + ORP",
                IsChecked = _vm.ShowOrpBorders,
                FontSize = 11.5,
                VerticalAlignment = VerticalAlignment.Center
            };
            ToolTip.SetTip(chkOrp, "Nezaškrtnuto = jen 14 krajů; zaškrtnuto = zobrazit navíc 206 obvodů ORP.");
            chkOrp.IsCheckedChanged += (_, _) => _vm.ShowOrpBorders = chkOrp.IsChecked == true;
            Grid.SetColumn(chkOrp, 2);
            barGrid.Children.Add(chkOrp);

            subBar.Child = barGrid;

            _bodyHost = new ContentControl { Margin = new Thickness(10) };
            Grid.SetRow(_bodyHost, 1);
            root.Children.Add(subBar);
            root.Children.Add(_bodyHost);
            Content = root;

            _vm.DataUpdated += () => Dispatcher.UIThread.Post(Refresh);
            Refresh();
        }

        private void Refresh()
        {
            if (_vm.IsTableMode) { _btnTable.Classes.Add("active"); _btnMaps.Classes.Remove("active"); }
            else { _btnMaps.Classes.Add("active"); _btnTable.Classes.Remove("active"); }

            if (_vm.IsTableMode) { _bodyHost.Content = BuildTable(); return; }
            _bodyHost.Content = BuildSixMaps();
        }

        private Control BuildTable()
        {
            if (_vm.Rows.Count == 0)
                return new TextBlock { Text = "Stiskněte Načíst (F5) pro načtení 6 parametrů směny jedním dávkovým dotazem.", Classes = { "muted" }, Margin = new Thickness(8) };

            var g = new Grid { ColumnDefinitions = new ColumnDefinitions("190,85,85,85,85,120,*") };
            g.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            string[] hdrs = { "Kraj ČR", "Tmin", "Tmax", "Srážky", "Sníh", "Vítr / Nárazy", "Převládající počasí" };
            for (int c = 0; c < hdrs.Length; c++) AddCell(g, 0, c, hdrs[c], true);

            for (int r = 0; r < _vm.Rows.Count; r++)
            {
                g.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
                var item = _vm.Rows[r];
                AddCell(g, r + 1, 0, item.RegionName, false);
                AddCell(g, r + 1, 1, item.Tmin, false);
                AddCell(g, r + 1, 2, item.Tmax, false);
                AddCell(g, r + 1, 3, item.Precip, false);
                AddCell(g, r + 1, 4, item.Snow, false);
                AddCell(g, r + 1, 5, item.Wind, false);
                AddCell(g, r + 1, 6, item.Weather, false);
            }

            return new ScrollViewer
            {
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                Content = new Border { Classes = { "CockpitCard" }, Child = g }
            };
        }

        private Control BuildSixMaps()
        {
            var b = _vm.CurrentBundle;
            if (b == null)
                return new TextBlock { Text = "Stiskněte Načíst (F5) pro zobrazení všech 6 map ČR najednou.", Classes = { "muted" }, Margin = new Thickness(8) };

            var grid = new UniformGrid { Columns = 3 };
            string key = _vm.ActiveSourceKey;
            var viewports = new List<SkiaViewportControl>();
            bool syncing = false;

            foreach (var (title, res) in new[]
            {
                ("Teplota MIN (°C)", b.Tmin),
                ("Teplota MAX (°C)", b.Tmax),
                ("Srážky (mm)", b.Precip),
                ("Nový sníh (cm)", b.Snow),
                ("Vítr a nárazy", b.WindGusts ?? b.Wind),
                ("Převládající počasí", b.Weather)
            })
            {
                var regionVals = new Dictionary<string, double?>();
                if (res != null)
                {
                    foreach (var reg in CzechData.Regions)
                        regionVals[reg.Code] = CzechMapsViewModel.GetRegionEffectiveValue(res, reg.Code, key);
                }

                var req = new CzechMapRenderRequest
                {
                    ModelKey = key,
                    ModelDisplayName = title,
                    Forecast = res,
                    ValuesByRegion = regionVals,
                    ShowHeaderAndLegend = true,
                    ShowChmiStations = false,
                    ShowOrpBorders = _vm.ShowOrpBorders
                };
                var vp = new SkiaViewportControl { MinHeight = 220 };
                vp.ViewTransformChanged += (_, t) =>
                {
                    if (syncing) return;
                    syncing = true;
                    try
                    {
                        foreach (var sibling in viewports)
                            if (!ReferenceEquals(sibling, vp))
                                sibling.ApplySyncedTransform(t.Zoom, t.NormPanX, t.NormPanY);
                    }
                    finally { syncing = false; }
                };
                vp.RenderCallback = (canvas, rect, state) =>
                {
                    req.ZoomLevel = state.ZoomLevel;
                    req.PanPxX = state.PanX + (rect.Width * (state.ZoomLevel - 1.0)) * 0.5;
                    req.PanPxY = state.PanY + (rect.Height * (state.ZoomLevel - 1.0)) * 0.5;
                    CzechMapSkiaRenderer.Render(canvas, rect, req);
                };
                viewports.Add(vp);
                grid.Children.Add(new Border { Classes = { "CockpitCard" }, Padding = new Thickness(4), Margin = new Thickness(4), Child = vp });
            }
            return new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = grid };
        }

        private static void AddCell(Grid g, int r, int c, string text, bool bold)
        {
            var tb = new TextBlock { Text = text, FontSize = 12, FontWeight = bold ? FontWeight.SemiBold : FontWeight.Normal, Margin = new Thickness(6, 5), Classes = { "tabular" } };
            Grid.SetRow(tb, r); Grid.SetColumn(tb, c); g.Children.Add(tb);
        }
    }
}

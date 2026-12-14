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
using MeteoBarbucha.Core.Physics;
using MeteoBarbucha.Desktop.Controls;
using MeteoBarbucha.Desktop.ViewModels;
using MeteoBarbucha.Rendering;

namespace MeteoBarbucha.Desktop.Views
{
    public sealed class CzechFilterDrawerView : UserControl
    {
        public CzechFilterDrawerView(CzechMapsViewModel vm)
        {
            var stack = new StackPanel { Spacing = 12, Margin = new Thickness(10) };

            // 1. Parameter (16 pure Czech grid params only!)
            stack.Children.Add(new TextBlock { Text = "PARAMETR ČR (16 VELIČIN)", FontSize = 11, FontWeight = FontWeight.SemiBold, Classes = { "muted" } });
            var cmbParam = new ComboBox
            {
                ItemsSource = vm.Parameters,
                SelectedIndex = 0,
                HorizontalAlignment = HorizontalAlignment.Stretch
            };
            cmbParam.SelectionChanged += (_, _) =>
            {
                if (cmbParam.SelectedItem is WeatherParameterInfo pi)
                    vm.SelectedParameter = pi.Parameter;
            };
            stack.Children.Add(cmbParam);

            // 2. Full 3-mode temporal control
            stack.Children.Add(new PeriodSelectorControl(vm.Period));

            // 3. Models & Presets
            stack.Children.Add(new TextBlock { Text = "MODELY ČR (S BĚHY)", FontSize = 11, FontWeight = FontWeight.SemiBold, Classes = { "muted" } });
            var presetRow = new WrapPanel();
            foreach (var (lbl, key) in new[] { ("Hi-Res", "hires"), ("Okolní", "neighbor"), ("Globální", "global"), ("Alt", "alt") })
            {
                string k = key;
                var pb = new Button { Content = lbl, Margin = new Thickness(0, 0, 4, 4), Padding = new Thickness(7, 3), FontSize = 11, Classes = { "SegBtn" } };
                pb.Click += (_, _) => vm.SelectModelPreset(k);
                presetRow.Children.Add(pb);
            }
            stack.Children.Add(presetRow);

            var modelsPanel = new StackPanel { Spacing = 3 };
            foreach (var m in vm.Models)
            {
                var item = m;
                var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
                var cb = new CheckBox { Content = item.DisplayName, IsChecked = item.IsSelected, FontSize = 12 };
                cb.IsCheckedChanged += (_, _) => item.IsSelected = cb.IsChecked == true;
                var badge = new TextBlock { Text = item.RunBadge, FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Classes = { "muted", "tabular" } };
                item.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(SelectableModelItem.IsSelected))
                        Dispatcher.UIThread.Post(() => cb.IsChecked = item.IsSelected);
                    else if (e.PropertyName == nameof(SelectableModelItem.RunBadge))
                        Dispatcher.UIThread.Post(() => badge.Text = string.IsNullOrEmpty(item.RunBadge) ? item.CategoryTag : item.RunBadge);
                };
                Grid.SetColumn(badge, 1);
                row.Children.Add(cb);
                row.Children.Add(badge);
                modelsPanel.Children.Add(row);
            }
            stack.Children.Add(modelsPanel);

            // 4. ČHMÚ Stations & Verification summary card
            var chkChmi = new CheckBox { Content = "Zobrazit živé stanice ČHMÚ", IsChecked = vm.ShowChmiStations, FontSize = 12 };
            chkChmi.IsCheckedChanged += (_, _) => vm.ShowChmiStations = chkChmi.IsChecked == true;
            stack.Children.Add(chkChmi);

            var verifTxt = new TextBlock { Text = vm.VerificationSummaryText, TextWrapping = TextWrapping.Wrap, FontSize = 11.5, Classes = { "tabular" } };
            vm.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(CzechMapsViewModel.VerificationSummaryText))
                    Dispatcher.UIThread.Post(() => verifTxt.Text = vm.VerificationSummaryText);
            };
            stack.Children.Add(new Border { Classes = { "CockpitCard" }, Padding = new Thickness(10), Child = verifTxt });

            Content = new ScrollViewer
            {
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = stack
            };
        }
    }

    public sealed class CzechMapsView : UserControl
    {
        private readonly CzechMapsViewModel _vm;
        private readonly ContentControl _bodyHost;
        private readonly Border _periodPill;
        private readonly TextBlock _periodPillText;
        private readonly TextBlock _zoomLabel;
        private readonly Dictionary<CzechSubViewMode, Button> _subButtons = new();
        private readonly Dictionary<CuzkMapStyle, Button> _styleButtons = new();
        private readonly List<(SkiaViewportControl Viewport, CzechMapRenderRequest Request)> _activeMapCards = new();

        public CzechMapsView(CzechMapsViewModel vm)
        {
            _vm = vm ?? throw new ArgumentNullException(nameof(vm));

            var root = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };

            // Clean, scrollbar-free segmented sub-bar directly above maps
            var subBar = new Border
            {
                Padding = new Thickness(12, 7),
                BorderThickness = new Thickness(0, 0, 0, 1)
            };
            subBar[!Border.BackgroundProperty] = this.GetResourceObservable("PanelBgBrush").ToBinding();
            subBar[!Border.BorderBrushProperty] = this.GetResourceObservable("BorderSubtleBrush").ToBinding();

            var barGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };

            var segGroup = new Border { Classes = { "SegGroup" } };
            var segStack = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
            foreach (var (mode, lbl) in new[]
            {
                (CzechSubViewMode.MultiView,  "⊞ Multi-view"),
                (CzechSubViewMode.Detail,     "🔍 Detail"),
                (CzechSubViewMode.Area,       "🎯 Oblast"),
                (CzechSubViewMode.KrajeTable, "📊 Kraje (14)"),
                (CzechSubViewMode.OrpTable,   "🏘️ ORP (206)")
            })
            {
                var m = mode;
                var b = new Button { Content = lbl, Classes = { "SegBtn" } };
                b.Click += (_, _) => _vm.SetSubView(m);
                _subButtons[m] = b;
                segStack.Children.Add(b);
            }
            segGroup.Child = segStack;
            barGrid.Children.Add(segGroup);

            // Right side: clear shift/period badge + ČÚZK basemap toggle + zoom controls
            var rightStack = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
            _periodPillText = new TextBlock { Text = "📅 " + _vm.Period.PeriodSummaryBadge, FontSize = 11.5, FontWeight = FontWeight.Medium, Classes = { "tabular" } };
            _periodPill = new Border { Classes = { "ShiftBadge" }, Child = _periodPillText };
            rightStack.Children.Add(_periodPill);

            var cuzkGroup = new Border { Classes = { "SegGroup" } };
            var cuzkStack = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
            foreach (var (st, lbl) in new[] { (CuzkMapStyle.GrayDesaturated, "ČÚZK Šedá"), (CuzkMapStyle.ColorTopographic, "ČÚZK ZTM"), (CuzkMapStyle.Ortofoto, "Ortofoto") })
            {
                var s = st;
                var b = new Button { Content = lbl, Padding = new Thickness(7, 3), FontSize = 11, Classes = { "SegBtn" } };
                b.Click += (_, _) => _vm.SetBasemapStyle(s);
                _styleButtons[s] = b;
                cuzkStack.Children.Add(b);
            }
            cuzkGroup.Child = cuzkStack;
            rightStack.Children.Add(cuzkGroup);

            var zoomGroup = new Border { Classes = { "SegGroup" } };
            var zoomStack = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            var btnZMinus = new Button { Content = "−", Padding = new Thickness(7, 2), Classes = { "SegBtn" } };
            btnZMinus.Click += (_, _) => _vm.AdjustZoom(-0.35);
            _zoomLabel = new TextBlock { Text = "1,00×", FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0), Classes = { "tabular" } };
            var btnZPlus = new Button { Content = "+", Padding = new Thickness(7, 2), Classes = { "SegBtn" } };
            btnZPlus.Click += (_, _) => _vm.AdjustZoom(0.35);
            zoomStack.Children.Add(btnZMinus);
            zoomStack.Children.Add(_zoomLabel);
            zoomStack.Children.Add(btnZPlus);
            zoomGroup.Child = zoomStack;
            rightStack.Children.Add(zoomGroup);

            Grid.SetColumn(rightStack, 2);
            barGrid.Children.Add(rightStack);
            subBar.Child = barGrid;

            _bodyHost = new ContentControl { Margin = new Thickness(10) };
            Grid.SetRow(_bodyHost, 1);
            root.Children.Add(subBar);
            root.Children.Add(_bodyHost);
            Content = root;

            _vm.DataUpdated += () => Dispatcher.UIThread.Post(RefreshVisuals);
            _vm.VisualStepUpdated += () => Dispatcher.UIThread.Post(RefreshActiveCardsInPlace);
            _vm.Period.PeriodChanged += () => Dispatcher.UIThread.Post(UpdateBadges);
            _vm.PropertyChanged += (_, _) => Dispatcher.UIThread.Post(UpdateBadges);

            RefreshVisuals();
        }

        private void RefreshActiveCardsInPlace()
        {
            if (_activeMapCards.Count == 0)
            {
                RefreshVisuals();
                return;
            }
            var forecast = _vm.CurrentForecast;
            var tiles = _vm.TileCache.GetSnapshot(_vm.BasemapStyle, 8);
            foreach (var (vp, req) in _activeMapCards)
            {
                req.Forecast = forecast;
                req.BasemapTiles = tiles;
                req.BasemapStyle = _vm.BasemapStyle;
                req.ShowChmiStations = _vm.ShowChmiStations;
                if (forecast != null)
                {
                    req.ValuesByRegion ??= new Dictionary<string, double?>();
                    foreach (var reg in CzechData.Regions)
                        req.ValuesByRegion[reg.Code] = CzechMapsViewModel.GetRegionEffectiveValue(forecast, reg.Code, req.ModelKey);
                }
                vp.InvalidateVisual();
            }
        }

        private void UpdateBadges()
        {
            _periodPillText.Text = "📅 " + _vm.Period.PeriodSummaryBadge;
            _zoomLabel.Text = ColorRamps.FormatCz(_vm.ZoomLevel, "0.00") + "×";
            foreach (var kv in _subButtons)
            {
                if (kv.Key == _vm.SubView) { if (!kv.Value.Classes.Contains("active")) kv.Value.Classes.Add("active"); }
                else kv.Value.Classes.Remove("active");
            }
            foreach (var kv in _styleButtons)
            {
                if (kv.Key == _vm.BasemapStyle) { if (!kv.Value.Classes.Contains("active")) kv.Value.Classes.Add("active"); }
                else kv.Value.Classes.Remove("active");
            }
        }

        private void RefreshVisuals()
        {
            UpdateBadges();
            _activeMapCards.Clear();
            if (_vm.IsKrajeTableView) { _bodyHost.Content = BuildTable(isOrp: false); return; }
            if (_vm.IsOrpTableView) { _bodyHost.Content = BuildTable(isOrp: true); return; }

            var tiles = _vm.TileCache.GetSnapshot(_vm.BasemapStyle, 8);
            var forecast = _vm.CurrentForecast;

            if (_vm.IsDetailView || _vm.IsAreaView)
            {
                var detailRoot = new Grid { RowDefinitions = new RowDefinitions("Auto,*"), RowSpacing = 6 };
                var modelEntries = new List<(string Key, string Label)>();
                if (forecast != null && forecast.Models.Count > 0)
                {
                    foreach (var m in forecast.Models)
                        modelEntries.Add((m.Id, m.DisplayName));
                    if (forecast.Models.Count >= 2)
                        modelEntries.Add((EnsembleStats.KeyMedian, "Ansámbl — Medián"));
                }
                else
                {
                    modelEntries.Add((EnsembleStats.KeyMedian, "Mapa ČR (ČÚZK)"));
                }

                string selKey = _vm.SelectedDetailModelKey;
                int selIdx = modelEntries.FindIndex(x => x.Key == selKey);
                if (selIdx < 0) selIdx = 0;

                var selectorRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
                selectorRow.Children.Add(new TextBlock { Text = "Zobrazený model:", FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Classes = { "muted" } });
                var cmbModel = new ComboBox
                {
                    ItemsSource = modelEntries.ConvertAll(x => x.Label),
                    SelectedIndex = selIdx,
                    MinWidth = 220
                };
                cmbModel.SelectionChanged += (_, _) =>
                {
                    if (cmbModel.SelectedIndex >= 0 && cmbModel.SelectedIndex < modelEntries.Count)
                        _vm.SelectedDetailModelKey = modelEntries[cmbModel.SelectedIndex].Key;
                };
                selectorRow.Children.Add(cmbModel);
                detailRoot.Children.Add(selectorRow);

                var card = CreateMapViewportCard(modelEntries[selIdx].Key, modelEntries[selIdx].Label, forecast, tiles, minHeight: 480);
                Grid.SetRow(card, 1);
                detailRoot.Children.Add(card);
                _bodyHost.Content = detailRoot;
                return;
            }

            // Multi-view 2-column grid of GPU SkiaViewportControls
            var grid = new UniformGrid { Columns = 2 };
            if (forecast == null || forecast.Models.Count == 0)
            {
                grid.Children.Add(CreateMapViewportCard("aladin", "ALADIN CZ 2 km — stiskněte Načíst (F5)", null, tiles, minHeight: 280));
                grid.Children.Add(CreateMapViewportCard("ecmwf", "ECMWF IFS — stiskněte Načíst (F5)", null, tiles, minHeight: 280));
            }
            else
            {
                foreach (var m in forecast.Models)
                {
                    grid.Children.Add(CreateMapViewportCard(m.Id, m.DisplayName, forecast, tiles, minHeight: 290));
                }
                if (forecast.Models.Count >= 2)
                {
                    grid.Children.Add(CreateMapViewportCard(EnsembleStats.KeyMedian, "Ansámbl — Medián", forecast, tiles, minHeight: 290));
                }
            }
            _bodyHost.Content = new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = grid };
        }

        private Control CreateMapViewportCard(
            string modelKey,
            string displayName,
            ForecastResult forecast,
            IReadOnlyDictionary<(int Z, int X, int Y), SkiaSharp.SKBitmap> tiles,
            double minHeight)
        {
            string run = EnsembleStats.FormatShortModelRun(forecast, modelKey, false) ?? "";
            var regionVals = new Dictionary<string, double?>();
            if (forecast != null)
            {
                foreach (var reg in CzechData.Regions)
                    regionVals[reg.Code] = CzechMapsViewModel.GetRegionEffectiveValue(forecast, reg.Code, modelKey);
            }

            var req = new CzechMapRenderRequest
            {
                ModelKey = modelKey,
                ModelDisplayName = displayName,
                RunBadge = run,
                Forecast = forecast,
                ValuesByRegion = regionVals,
                BasemapStyle = _vm.BasemapStyle,
                BasemapTiles = tiles,
                ZoomLevel = _vm.ZoomLevel,
                ShowChmiStations = _vm.ShowChmiStations,
                ShowHeaderAndLegend = true
            };

            var vp = new SkiaViewportControl
            {
                MinHeight = minHeight,
                ZoomLevel = _vm.ZoomLevel
            };
            vp.ScreenToWorldConverter = (screenPt, size, state) =>
            {
                var skRect = new SkiaSharp.SKRect(0, 0, (float)size.Width, (float)size.Height);
                double panCenterX = state.PanX + (size.Width * (state.ZoomLevel - 1.0)) * 0.5;
                double panCenterY = state.PanY + (size.Height * (state.ZoomLevel - 1.0)) * 0.5;
                return CzechMapSkiaRenderer.ScreenToLatLon(
                    skRect, state.ZoomLevel, panCenterX, panCenterY, req.ShowHeaderAndLegend,
                    (float)screenPt.X, (float)screenPt.Y);
            };
            vp.RenderCallback = (canvas, rect, state) =>
            {
                req.ZoomLevel = state.ZoomLevel;
                req.PanPxX = state.PanX + (rect.Width * (state.ZoomLevel - 1.0)) * 0.5;
                req.PanPxY = state.PanY + (rect.Height * (state.ZoomLevel - 1.0)) * 0.5;
                CzechMapSkiaRenderer.Render(canvas, rect, req);
            };
            vp.ViewportHoverChanged += (_, args) =>
            {
                _vm.ReportCursorHover(args.WorldCoordinate.HasValue ? SkiaViewportControl.FormatCoordinateCzech(args.WorldCoordinate) : "");
            };
            vp.ViewportClicked += (_, args) =>
            {
                if (args.WorldCoordinate.HasValue)
                    _vm.NotifyPointClicked(args.WorldCoordinate.Value.Lat, args.WorldCoordinate.Value.Lon, modelKey);
            };
            _activeMapCards.Add((vp, req));

            return new Border
            {
                Classes = { "CockpitCard" },
                Padding = new Thickness(4),
                Margin = new Thickness(5),
                Child = vp
            };
        }

        private Control BuildTable(bool isOrp)
        {
            var stack = new StackPanel { Spacing = 6 };
            if (isOrp)
            {
                var search = new TextBox { Watermark = "Filtrovat obec s rozšířenou působností (206 ORP)...", Text = _vm.OrpSearchFilter, MaxWidth = 340, HorizontalAlignment = HorizontalAlignment.Left };
                search.TextChanged += (_, _) => { _vm.OrpSearchFilter = search.Text; };
                stack.Children.Add(search);
            }

            var rows = isOrp ? _vm.OrpRows : _vm.KrajeRows;
            if (rows.Count == 0)
            {
                stack.Children.Add(new TextBlock { Text = "Tabulka je prázdná — stiskněte Načíst (F5) pro stažení modelů.", Classes = { "muted" }, Margin = new Thickness(6) });
                return stack;
            }

            var grid = new Grid();
            int modelCols = _vm.TableColumns.Count;
            grid.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(195)));
            for (int c = 0; c < modelCols; c++) grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
            grid.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(82)));
            grid.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(82)));

            // Header row
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            AddCell(grid, 0, 0, isOrp ? "Obec ORP" : "Kraj ČR", bold: true);
            for (int c = 0; c < modelCols; c++) AddCell(grid, 0, c + 1, _vm.TableColumns[c], bold: true);
            AddCell(grid, 0, modelCols + 1, "Medián", bold: true);
            AddCell(grid, 0, modelCols + 2, "Rozptyl", bold: true);

            for (int r = 0; r < rows.Count; r++)
            {
                grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
                var row = rows[r];
                AddCell(grid, r + 1, 0, row.RegionName, bold: row.IsVerificationRow);
                for (int c = 0; c < Math.Min(modelCols, row.ModelCells.Count); c++)
                    AddCell(grid, r + 1, c + 1, row.ModelCells[c], bold: row.IsVerificationRow);
                AddCell(grid, r + 1, modelCols + 1, row.MedianText ?? "—", bold: true);
                AddCell(grid, r + 1, modelCols + 2, row.SpreadText ?? "—", bold: false);
            }

            stack.Children.Add(new Border { Classes = { "CockpitCard" }, Child = grid });
            return new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, Content = stack };
        }

        private static void AddCell(Grid grid, int r, int c, string text, bool bold)
        {
            var tb = new TextBlock
            {
                Text = text,
                FontSize = 12,
                FontWeight = bold ? FontWeight.SemiBold : FontWeight.Normal,
                Margin = new Thickness(6, 5),
                Classes = { "tabular" }
            };
            Grid.SetRow(tb, r);
            Grid.SetColumn(tb, c);
            grid.Children.Add(tb);
        }
    }
}

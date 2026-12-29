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
            int initialParamIndex = 0;
            for (int i = 0; i < vm.Parameters.Count; i++)
            {
                if (vm.Parameters[i].Parameter == vm.SelectedParameter)
                {
                    initialParamIndex = i;
                    break;
                }
            }
            var cmbParam = new ComboBox
            {
                ItemsSource = vm.Parameters,
                SelectedIndex = initialParamIndex,
                HorizontalAlignment = HorizontalAlignment.Stretch
            };
            cmbParam.SelectionChanged += (_, _) =>
            {
                if (cmbParam.SelectedItem is WeatherParameterInfo pi && pi.Parameter != vm.SelectedParameter)
                {
                    vm.SelectedParameter = pi.Parameter;
                    vm.RequestAutoRefreshForParameterChange();
                }
            };
            vm.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(CzechMapsViewModel.SelectedParameter))
                {
                    Dispatcher.UIThread.Post(() =>
                    {
                        for (int i = 0; i < vm.Parameters.Count; i++)
                        {
                            if (vm.Parameters[i].Parameter == vm.SelectedParameter && cmbParam.SelectedIndex != i)
                            {
                                cmbParam.SelectedIndex = i;
                                break;
                            }
                        }
                    });
                }
            };
            stack.Children.Add(cmbParam);

            // 2. Full 3-mode temporal control
            stack.Children.Add(new PeriodSelectorControl(vm.Period));

            // 3. Models & Presets + "Zrušit výběr" button right beside header
            var modelsHdr = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            modelsHdr.Children.Add(new TextBlock
            {
                Text = "MODELY ČR (S BĚHY)",
                FontSize = 11,
                FontWeight = FontWeight.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
                Classes = { "muted" }
            });
            var btnClearModels = new Button
            {
                Content = "Zrušit výběr",
                Padding = new Thickness(7, 2),
                FontSize = 10.5,
                Classes = { "SegBtn" }
            };
            btnClearModels.Click += (_, _) => vm.ClearModelSelection();
            Grid.SetColumn(btnClearModels, 1);
            modelsHdr.Children.Add(btnClearModels);
            stack.Children.Add(modelsHdr);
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
        private readonly List<(SkiaViewportControl Viewport, CzechMapRenderRequest Request)> _activeMapCards = new();
        private readonly List<string> _activeModelKeys = new();
        private Control _mountedMultiViewHost;
        private bool _isSyncingViewports;
        private double _syncedZoom = 1.0;
        private double _syncedNormPanX;
        private double _syncedNormPanY;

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

            // Right side: Kraje + ORP toggle + clear shift/period badge + synchronized zoom controls
            var rightStack = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };

            var chkOrp = new CheckBox
            {
                Content = "Kraje + ORP",
                IsChecked = _vm.ShowOrpBorders,
                FontSize = 11.5,
                VerticalAlignment = VerticalAlignment.Center
            };
            ToolTip.SetTip(chkOrp, "Nezaškrtnuto = přehledná mapa jen se 14 kraji; zaškrtnuto = zobrazit navíc 206 obvodů ORP.");
            chkOrp.IsCheckedChanged += (_, _) => _vm.ShowOrpBorders = chkOrp.IsChecked == true;
            rightStack.Children.Add(chkOrp);

            var chkDistricts = new CheckBox
            {
                Content = "Okresní města",
                IsChecked = _vm.ShowDistrictTowns,
                FontSize = 11.5,
                VerticalAlignment = VerticalAlignment.Center
            };
            ToolTip.SetTip(chkDistricts, "Zobrazit / skrýt 59 okresních měst ČR přímo na mapě.");
            chkDistricts.IsCheckedChanged += (_, _) => _vm.ShowDistrictTowns = chkDistricts.IsChecked == true;
            rightStack.Children.Add(chkDistricts);

            var chkHighways = new CheckBox
            {
                Content = "Dálnice",
                IsChecked = _vm.ShowHighways,
                FontSize = 11.5,
                VerticalAlignment = VerticalAlignment.Center
            };
            ToolTip.SetTip(chkHighways, "Zobrazit / skrýt síť hlavních dálnic ČR (D0–D56).");
            chkHighways.IsCheckedChanged += (_, _) => _vm.ShowHighways = chkHighways.IsChecked == true;
            rightStack.Children.Add(chkHighways);

            _periodPillText = new TextBlock { Text = "📅 " + _vm.Period.PeriodSummaryBadge, FontSize = 11.5, FontWeight = FontWeight.Medium, Classes = { "tabular" } };
            _periodPill = new Border { Classes = { "ShiftBadge" }, Child = _periodPillText };
            rightStack.Children.Add(_periodPill);

            var zoomGroup = new Border { Classes = { "SegGroup" } };
            var zoomStack = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            var btnZMinus = new Button { Content = "−", Padding = new Thickness(7, 2), Classes = { "SegBtn" } };
            btnZMinus.Click += (_, _) => ApplyToolbarZoomDelta(-0.35);
            _zoomLabel = new TextBlock { Text = "1,00×", FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0), Classes = { "tabular" } };
            var btnZPlus = new Button { Content = "+", Padding = new Thickness(7, 2), Classes = { "SegBtn" } };
            btnZPlus.Click += (_, _) => ApplyToolbarZoomDelta(0.35);
            var btnZReset = new Button { Content = "1:1", Padding = new Thickness(6, 2), FontSize = 10.5, Classes = { "SegBtn" } };
            btnZReset.Click += (_, _) => SyncAllViewports(null, 1.0, 0.0, 0.0);
            zoomStack.Children.Add(btnZMinus);
            zoomStack.Children.Add(_zoomLabel);
            zoomStack.Children.Add(btnZPlus);
            zoomStack.Children.Add(btnZReset);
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

        private void ApplyToolbarZoomDelta(double delta)
        {
            double newZoom = Math.Clamp(Math.Round(_syncedZoom + delta, 2), 1.0, 6.0);
            if (_activeMapCards.Count > 0)
            {
                var first = _activeMapCards[0].Viewport;
                var center = new Point(first.Bounds.Width * 0.5, first.Bounds.Height * 0.5);
                first.SetZoomAroundPoint(newZoom, center);
            }
            else
            {
                SyncAllViewports(null, newZoom, _syncedNormPanX, _syncedNormPanY);
            }
        }

        internal static bool ShouldApplyInitialSyncedTransform(
            double syncedZoom,
            double viewportZoom,
            double viewportWidth,
            double viewportHeight,
            double currentPanX,
            double currentPanY,
            double normPanX,
            double normPanY)
        {
            return syncedZoom > 1.001 &&
                   Math.Abs(viewportZoom - syncedZoom) < 1e-3 &&
                   viewportWidth > 1 &&
                   viewportHeight > 1 &&
                   Math.Abs(currentPanX) < 0.01 &&
                   Math.Abs(currentPanY) < 0.01 &&
                   (Math.Abs(normPanX) > 1e-4 || Math.Abs(normPanY) > 1e-4);
        }

        private void SyncAllViewports(SkiaViewportControl source, double zoom, double normPanX, double normPanY)
        {
            if (_isSyncingViewports) return;
            _isSyncingViewports = true;
            try
            {
                _syncedZoom = zoom;
                _syncedNormPanX = normPanX;
                _syncedNormPanY = normPanY;
                _vm.ZoomLevel = zoom;
                _zoomLabel.Text = ColorRamps.FormatCz(zoom, "0.00") + "×";

                foreach (var (vp, _) in _activeMapCards)
                {
                    if (!ReferenceEquals(vp, source))
                        vp.ApplySyncedTransform(zoom, normPanX, normPanY);
                }
            }
            finally
            {
                _isSyncingViewports = false;
            }
        }

        private void RefreshActiveCardsInPlace()
        {
            if (_activeMapCards.Count == 0)
            {
                RefreshVisuals();
                return;
            }
            var forecast = _vm.CurrentForecast;
            foreach (var (vp, req) in _activeMapCards)
            {
                req.Forecast = forecast;
                req.RunBadge = EnsembleStats.FormatShortModelRun(forecast, req.ModelKey, false) ?? "";
                req.ShowChmiStations = _vm.ShowChmiStations;
                req.ShowOrpBorders = _vm.ShowOrpBorders;
                req.ShowDistrictTowns = _vm.ShowDistrictTowns;
                req.ShowHighways = _vm.ShowHighways;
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
        }

        private void RefreshVisuals()
        {
            UpdateBadges();
            if (_vm.IsKrajeTableView)
            {
                _activeMapCards.Clear();
                _activeModelKeys.Clear();
                _mountedMultiViewHost = null;
                _bodyHost.Content = BuildTable(isOrp: false);
                return;
            }
            if (_vm.IsOrpTableView)
            {
                _activeMapCards.Clear();
                _activeModelKeys.Clear();
                _mountedMultiViewHost = null;
                _bodyHost.Content = BuildTable(isOrp: true);
                return;
            }

            var forecast = _vm.CurrentForecast;

            // Multi-view 2-column grid of GPU SkiaViewportControls with synchronized zoom & pan
            var selectedModels = _vm.GetSelectedModels();
            if (selectedModels.Count == 0)
            {
                _activeMapCards.Clear();
                _activeModelKeys.Clear();
                _mountedMultiViewHost = null;
                _bodyHost.Content = new Border
                {
                    Classes = { "CockpitCard" },
                    Padding = new Thickness(20),
                    Child = new TextBlock
                    {
                        Text = "Není vybrán žádný meteorologický model. Zaškrtněte jeden nebo více modelů v levém panelu a náhled se načte automaticky.",
                        Classes = { "muted" },
                        TextWrapping = TextWrapping.Wrap,
                        FontSize = 13
                    }
                };
                return;
            }

            // Build target list of (ModelKey, DisplayName, ForecastRef)
            var desiredCards = new List<(string Key, string DisplayName, ForecastResult Data)>();
            if (forecast == null || forecast.Models.Count == 0)
            {
                foreach (var sm in selectedModels)
                    desiredCards.Add((sm.Id, sm.DisplayName + " — načítání / F5", null));
            }
            else
            {
                var selectedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var sm in selectedModels) selectedIds.Add(sm.Id);

                var visibleModels = new List<WeatherModelInfo>();
                foreach (var m in forecast.Models)
                {
                    if (selectedIds.Contains(m.Id))
                        visibleModels.Add(m);
                }

                if (visibleModels.Count == 0)
                {
                    foreach (var sm in selectedModels)
                        desiredCards.Add((sm.Id, sm.DisplayName + " — načítání...", null));
                }
                else
                {
                    foreach (var m in visibleModels)
                        desiredCards.Add((m.Id, m.DisplayName, forecast));
                    if (visibleModels.Count >= 2)
                    {
                        desiredCards.Add((EnsembleStats.KeyMin, "Ansámbl — Minimum", forecast));
                        desiredCards.Add((EnsembleStats.KeyMedian, "Ansámbl — Medián", forecast));
                        desiredCards.Add((EnsembleStats.KeyMaxValue, "Ansámbl — Maximum", forecast));
                    }
                }
            }

            // FAST PATH: if the exact same set of model cards is already mounted, update them
            // IN-PLACE with ZERO Avalonia visual tree teardown (instant paint, keeps scroll/zoom)!
            bool canReuseInPlace = _mountedMultiViewHost != null &&
                                   ReferenceEquals(_bodyHost.Content, _mountedMultiViewHost) &&
                                   _activeMapCards.Count == desiredCards.Count &&
                                   _activeModelKeys.Count == desiredCards.Count;
            if (canReuseInPlace)
            {
                for (int i = 0; i < desiredCards.Count; i++)
                {
                    if (!string.Equals(_activeModelKeys[i], desiredCards[i].Key, StringComparison.OrdinalIgnoreCase))
                    {
                        canReuseInPlace = false;
                        break;
                    }
                }
            }

            if (canReuseInPlace)
            {
                for (int i = 0; i < desiredCards.Count; i++)
                {
                    var (vp, req) = _activeMapCards[i];
                    var target = desiredCards[i];
                    req.ModelDisplayName = target.DisplayName;
                    req.Forecast = target.Data;
                    req.RunBadge = EnsembleStats.FormatShortModelRun(target.Data, target.Key, false) ?? "";
                    req.ShowChmiStations = _vm.ShowChmiStations;
                    req.ShowOrpBorders = _vm.ShowOrpBorders;
                    req.ShowDistrictTowns = _vm.ShowDistrictTowns;
                    req.ShowHighways = _vm.ShowHighways;
                    req.ValuesByRegion ??= new Dictionary<string, double?>();
                    req.ValuesByRegion.Clear();
                    if (target.Data != null)
                    {
                        foreach (var reg in CzechData.Regions)
                            req.ValuesByRegion[reg.Code] = CzechMapsViewModel.GetRegionEffectiveValue(target.Data, reg.Code, target.Key);
                    }
                    vp.InvalidateVisual();
                }
                return;
            }

            _activeMapCards.Clear();
            _activeModelKeys.Clear();
            var grid = new UniformGrid { Columns = 2 };
            foreach (var card in desiredCards)
            {
                _activeModelKeys.Add(card.Key);
                grid.Children.Add(CreateMapViewportCard(card.Key, card.DisplayName, card.Data, minHeight: card.Data == null ? 280 : 290));
            }
            _mountedMultiViewHost = new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = grid };
            _bodyHost.Content = _mountedMultiViewHost;
        }

        private Control CreateMapViewportCard(
            string modelKey,
            string displayName,
            ForecastResult forecast,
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
                ZoomLevel = _syncedZoom,
                ShowChmiStations = _vm.ShowChmiStations,
                ShowOrpBorders = _vm.ShowOrpBorders,
                ShowDistrictTowns = _vm.ShowDistrictTowns,
                ShowHighways = _vm.ShowHighways,
                ShowHeaderAndLegend = true
            };

            var vp = new SkiaViewportControl
            {
                MinHeight = minHeight,
                ZoomLevel = _syncedZoom,
                InvalidateOnHover = true
            };
            vp.LayoutUpdated += (_, _) =>
            {
                if (ShouldApplyInitialSyncedTransform(
                    _syncedZoom, vp.ZoomLevel, vp.Bounds.Width, vp.Bounds.Height,
                    vp.PanX, vp.PanY, _syncedNormPanX, _syncedNormPanY))
                    vp.ApplySyncedTransform(_syncedZoom, _syncedNormPanX, _syncedNormPanY);
            };
            vp.ViewTransformChanged += (_, t) => SyncAllViewports(vp, t.Zoom, t.NormPanX, t.NormPanY);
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
                if (state.HoverScreenPoint.HasValue && state.HoverWorldCoordinate.HasValue)
                {
                    req.HoverScreenPoint = new SkiaSharp.SKPoint((float)state.HoverScreenPoint.Value.X, (float)state.HoverScreenPoint.Value.Y);
                    req.HoverTooltipText = CzechMapSkiaRenderer.FormatHoverTooltip(req.Forecast, req.ModelKey, state.HoverWorldCoordinate.Value.Lon, state.HoverWorldCoordinate.Value.Lat);
                }
                else
                {
                    req.HoverScreenPoint = null;
                    req.HoverTooltipText = null;
                }
                CzechMapSkiaRenderer.Render(canvas, rect, req);
            };
            vp.ViewportHoverChanged += (_, args) =>
            {
                if (args.WorldCoordinate.HasValue)
                {
                    string readout = CzechMapSkiaRenderer.FormatHoverTooltip(req.Forecast, req.ModelKey, args.WorldCoordinate.Value.Lon, args.WorldCoordinate.Value.Lat)
                        ?? SkiaViewportControl.FormatCoordinateCzech(args.WorldCoordinate);
                    _vm.ReportCursorHover(readout);
                }
                else
                {
                    _vm.ReportCursorHover("");
                }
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

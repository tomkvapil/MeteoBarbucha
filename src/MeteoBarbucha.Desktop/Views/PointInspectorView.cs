using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using MeteoBarbucha.Core.Geo;
using MeteoBarbucha.Core.Infrastructure;
using MeteoBarbucha.Core.Models;
using MeteoBarbucha.Core.Services;
using MeteoBarbucha.Desktop.Controls;
using MeteoBarbucha.Desktop.Infrastructure;
using MeteoBarbucha.Desktop.ViewModels;
using MeteoBarbucha.Rendering;

namespace MeteoBarbucha.Desktop.Views
{
    public sealed class PointInspectorView : UserControl
    {
        private readonly PointInspectorViewModel _vm;
        private readonly SkiaViewportControl _canvas;
        private readonly Panel _controlsRow;
        private readonly ContentControl _indicesHost;
        private readonly ContentControl _modalTimelineHost;
        private readonly TextBlock _titleText;
        private readonly TextBlock _statusText;
        private TextBlock _thermoZoomLabel;
        private PointInspectorTab _lastRenderedTab = PointInspectorTab.Meteogram;
        private readonly Dictionary<PointInspectorTab, Button> _tabButtons = new();

        public PointInspectorView(PointInspectorViewModel vm, bool showDetachAndClose)
        {
            _vm = vm ?? throw new ArgumentNullException(nameof(vm));

            var root = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*,Auto,Auto") };

            // Header bar with location title, 3 tabs, optional Detach + Close
            var hdr = new Border { Padding = new Thickness(12, 8), BorderThickness = new Thickness(0, 0, 0, 1) };
            hdr[!Border.BackgroundProperty] = this.GetResourceObservable("PanelBgBrush").ToBinding();
            hdr[!Border.BorderBrushProperty] = this.GetResourceObservable("BorderSubtleBrush").ToBinding();

            var hdrGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };

            var tabSeg = new Border { Classes = { "SegGroup" } };
            var tabStack = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
            foreach (var (tab, lbl) in new[]
            {
                (PointInspectorTab.Meteogram,    "📈 Meteogram"),
                (PointInspectorTab.ZeroIsotherm, "❄ Nulová izoterma"),
                (PointInspectorTab.Thermodiagram,"🎈 Termodiagram")
            })
            {
                var t = tab;
                var b = new Button { Content = lbl, Classes = { "SegBtn" } };
                b.Click += (_, _) => _vm.SetTab(t);
                _tabButtons[t] = b;
                tabStack.Children.Add(b);
            }
            tabSeg.Child = tabStack;
            hdrGrid.Children.Add(tabSeg);

            _titleText = new TextBlock
            {
                Text = _vm.LocationTitle,
                FontSize = 13,
                FontWeight = FontWeight.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(14, 0),
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            Grid.SetColumn(_titleText, 1);
            hdrGrid.Children.Add(_titleText);

            var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
            var btnPng = new Button { Content = "📷 PNG", Padding = new Thickness(9, 4), FontSize = 11.5, Classes = { "SegBtn" } };
            ToolTip.SetTip(btnPng, "Uložit aktuální diagram jako PNG");
            btnPng.Click += async (_, _) =>
            {
                try
                {
                    string saved = await PngExportHelper.ExportControlToPngAsync(
                        this,
                        TopLevel.GetTopLevel(this) as Window,
                        "Inspektor_" + _vm.ActiveTab,
                        _vm.OutputDir);
                    if (!string.IsNullOrEmpty(saved))
                        _vm.StatusText = $"PNG uloženo: {Path.GetFileName(saved)}";
                }
                catch (Exception ex)
                {
                    AppLogger.Error($"[Export] Chyba při exportu PNG inspektoru: {ex.Message}");
                    _vm.StatusText = "Chyba exportu PNG: " + ex.Message;
                }
            };
            actions.Children.Add(btnPng);

            var btnReload = new Button { Content = "↻ Načíst", Padding = new Thickness(9, 4), FontSize = 11.5, Classes = { "SegBtn" } };
            btnReload.Click += (_, _) => _ = _vm.LoadActiveTabAsync();
            actions.Children.Add(btnReload);

            if (showDetachAndClose)
            {
                var btnDetach = new Button { Content = "↗ Odpojit okno", Padding = new Thickness(9, 4), FontSize = 11.5, Classes = { "SegBtn" } };
                btnDetach.Click += (_, _) => _vm.RequestDetach();
                actions.Children.Add(btnDetach);

                var btnClose = new Button { Content = "✕", Padding = new Thickness(9, 4), FontSize = 12, Classes = { "SegBtn" } };
                btnClose.Click += (_, _) => _vm.RequestClose();
                actions.Children.Add(btnClose);
            }
            Grid.SetColumn(actions, 2);
            hdrGrid.Children.Add(actions);
            hdr.Child = hdrGrid;

            // Contextual sub-controls row inside a clean bordered container so the chart can never overlap it
            _controlsRow = new WrapPanel { Orientation = Orientation.Horizontal };
            var controlsCard = new Border
            {
                Classes = { "CockpitCard" },
                Margin = new Thickness(12, 6, 12, 4),
                Padding = new Thickness(10, 6),
                ClipToBounds = true,
                Child = _controlsRow
            };
            Grid.SetRow(controlsCard, 1);

            // Main high-DPI Skia diagram viewport + optional right-side indices panel (Thermodiagram)
            _canvas = new SkiaViewportControl
            {
                IsZoomPanEnabled = false,
                MaxZoom = 5.0,
                InvalidateOnHover = true,
                MinHeight = showDetachAndClose ? 240 : 420
            };
            _canvas.ViewTransformChanged += (_, t) =>
            {
                if (_thermoZoomLabel != null)
                    _thermoZoomLabel.Text = ColorRamps.FormatCz(t.Zoom, "0.00") + "×";
            };
            _canvas.RenderCallback = (skCanvas, rect, state) =>
            {
                SkiaSharp.SKPoint? hoverPt = state.HoverScreenPoint.HasValue
                    ? new SkiaSharp.SKPoint((float)state.HoverScreenPoint.Value.X, (float)state.HoverScreenPoint.Value.Y)
                    : (SkiaSharp.SKPoint?)null;

                if (_vm.ActiveTab == PointInspectorTab.Meteogram)
                {
                    var req = _vm.CurrentMeteogram;
                    if (req != null)
                        req.HoverScreenPoint = hoverPt;
                    MeteogramSkiaRenderer.Render(skCanvas, rect, req);
                }
                else if (_vm.ActiveTab == PointInspectorTab.ZeroIsotherm)
                {
                    var req = _vm.BuildZeroIsothermRequest();
                    req.HoverScreenPoint = hoverPt;
                    ZeroIsothermSkiaRenderer.Render(skCanvas, rect, req);
                }
                else
                {
                    var req = _vm.BuildThermodiagramRequest();
                    req.ZoomLevel = state.ZoomLevel;
                    req.PanPxX = state.PanX + (rect.Width * (state.ZoomLevel - 1.0)) * 0.5;
                    req.PanPxY = state.PanY + (rect.Height * (state.ZoomLevel - 1.0)) * 0.5;
                    req.HoverScreenPoint = hoverPt;
                    ThermodiagramSkiaRenderer.Render(skCanvas, rect, req);
                }
            };

            var bodyBorder = new Border
            {
                Classes = { "CockpitCard" },
                Padding = new Thickness(4),
                ClipToBounds = true,
                Child = _canvas
            };

            _indicesHost = new ContentControl
            {
                VerticalAlignment = VerticalAlignment.Stretch
            };
            Grid.SetColumn(_indicesHost, 1);

            var mainSplit = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("*,Auto"),
                ColumnSpacing = 10,
                Margin = new Thickness(12, 2, 12, 6),
                ClipToBounds = true
            };
            mainSplit.Children.Add(bodyBorder);
            mainSplit.Children.Add(_indicesHost);
            Grid.SetRow(mainSplit, 2);

            // Optional compact bottom 1h timeline bar (used only in modal/detached Point Inspector;
            // standalone Sondy mode uses the main window's unified bottom TimelineFooterBar)
            _modalTimelineHost = new ContentControl { Margin = new Thickness(12, 0, 12, 4) };
            Grid.SetRow(_modalTimelineHost, 3);

            // Footer: slim 1-line status strip so the diagram keeps full vertical height
            _statusText = new TextBlock { Text = _vm.StatusText, FontSize = 11.5, Margin = new Thickness(12, 0, 12, 8), Classes = { "muted", "tabular" } };
            Grid.SetRow(_statusText, 4);

            root.Children.Add(hdr);
            root.Children.Add(controlsCard);
            root.Children.Add(mainSplit);
            root.Children.Add(_modalTimelineHost);
            root.Children.Add(_statusText);
            Content = root;

            _vm.DataUpdated += () => Dispatcher.UIThread.Post(RefreshVisuals);
            _vm.PropertyChanged += (_, _) => Dispatcher.UIThread.Post(RefreshHeaderOnly);
            RefreshVisuals();
        }

        private void RefreshHeaderOnly()
        {
            _titleText.Text = _vm.LocationTitle;
            _statusText.Text = _vm.StatusText;
            foreach (var kv in _tabButtons)
            {
                if (kv.Key == _vm.ActiveTab) { if (!kv.Value.Classes.Contains("active")) kv.Value.Classes.Add("active"); }
                else kv.Value.Classes.Remove("active");
            }
        }

        private void RefreshVisuals()
        {
            RefreshHeaderOnly();
            bool isThermo = _vm.ActiveTab == PointInspectorTab.Thermodiagram;
            _canvas.IsZoomPanEnabled = isThermo;
            if (_lastRenderedTab != _vm.ActiveTab)
            {
                _lastRenderedTab = _vm.ActiveTab;
                _canvas.ResetView();
            }
            RebuildContextualControls();
            _indicesHost.Content = isThermo ? BuildIndicesTable() : null;
            _modalTimelineHost.Content = (!_vm.IsStandaloneMode && isThermo && _vm.AvailableIsoTimes.Count > 1)
                ? BuildModalBottomTimelineBar()
                : null;
            _canvas.InvalidateVisual();
        }

        private void RebuildContextualControls()
        {
            _controlsRow.Children.Clear();

            if (_vm.ActiveTab == PointInspectorTab.Meteogram)
            {
                if (_vm.IsStandaloneMode)
                {
                    _controlsRow.Children.Add(new TextBlock { Text = "Parametr:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0), FontSize = 12 });
                    var cmb = new ComboBox { ItemsSource = CzechData.Parameters, SelectedItem = CzechData.GetParameterInfo(_vm.MeteogramParameter), MinWidth = 190, Margin = new Thickness(0, 0, 12, 0) };
                    cmb.SelectionChanged += (_, _) =>
                    {
                        if (cmb.SelectedItem is WeatherParameterInfo pi)
                        {
                            _vm.MeteogramParameter = pi.Parameter;
                            _ = _vm.LoadActiveTabAsync();
                        }
                    };
                    _controlsRow.Children.Add(cmb);
                }
                _controlsRow.Children.Add(new TextBlock
                {
                    Text = "Ansámblové pásmo (min–max), jednotlivé modely a živá pozorování nejbližší stanice ČHMÚ.",
                    FontSize = 11.5,
                    VerticalAlignment = VerticalAlignment.Center,
                    Classes = { "muted" }
                });
                return;
            }

            if (_vm.ActiveTab == PointInspectorTab.ZeroIsotherm)
            {
                var zeroModels = new[] { ModelIds.AladinCe, ModelIds.IconD2, ModelIds.IconEu, ModelIds.EcmwfIfs, ModelIds.GfsGlobal, ModelIds.ArpegeEurope };
                var cmbM = new ComboBox { ItemsSource = zeroModels, SelectedItem = _vm.ZeroModelId, MinWidth = 170, Margin = new Thickness(0, 0, 10, 4) };
                cmbM.SelectionChanged += (_, _) =>
                {
                    if (cmbM.SelectedItem is string id && id != _vm.ZeroModelId)
                    {
                        _vm.ZeroModelId = id;
                        _ = _vm.LoadActiveTabAsync();
                    }
                };
                _controlsRow.Children.Add(cmbM);

                var c0 = new CheckBox { Content = "T = 0 °C", IsChecked = _vm.ShowZeroTemp, Margin = new Thickness(0, 0, 10, 4), FontSize = 12 };
                c0.IsCheckedChanged += (_, _) => { _vm.ShowZeroTemp = c0.IsChecked == true; _canvas.InvalidateVisual(); };
                var cw = new CheckBox { Content = "Tw = 0 °C (vlhká)", IsChecked = _vm.ShowWetBulbZero, Margin = new Thickness(0, 0, 10, 4), FontSize = 12 };
                cw.IsCheckedChanged += (_, _) => { _vm.ShowWetBulbZero = cw.IsChecked == true; _canvas.InvalidateVisual(); };
                var cc = new CheckBox { Content = "CCL (konvekční)", IsChecked = _vm.ShowCcl, Margin = new Thickness(0, 0, 10, 4), FontSize = 12 };
                cc.IsCheckedChanged += (_, _) => { _vm.ShowCcl = cc.IsChecked == true; _canvas.InvalidateVisual(); };
                _controlsRow.Children.Add(c0);
                _controlsRow.Children.Add(cw);
                _controlsRow.Children.Add(cc);
                return;
            }

            // Thermodiagram: Skew-T vs Emagram selector + multi-model color toggles + live ČHMÚ radiosonde toggle + station + time step
            var diagModeGroup = new Border { Classes = { "SegGroup" }, Margin = new Thickness(0, 0, 10, 4) };
            var diagModeStack = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
            var btnSkewT = new Button { Content = "Skew-T", Padding = new Thickness(8, 2), FontSize = 11, Classes = { "SegBtn" } };
            var btnEmagram = new Button { Content = "Emagram", Padding = new Thickness(8, 2), FontSize = 11, Classes = { "SegBtn" } };
            if (!_vm.UseEmagram) btnSkewT.Classes.Add("active"); else btnEmagram.Classes.Add("active");
            btnSkewT.Click += (_, _) => _vm.SetThermodiagramMode(false);
            btnEmagram.Click += (_, _) => _vm.SetThermodiagramMode(true);
            diagModeStack.Children.Add(btnSkewT);
            diagModeStack.Children.Add(btnEmagram);
            diagModeGroup.Child = diagModeStack;
            _controlsRow.Children.Add(diagModeGroup);

            foreach (var tm in _vm.ThermoModels)
            {
                var item = tm;
                var cb = new CheckBox
                {
                    Content = item.DisplayName,
                    IsChecked = item.IsEnabled,
                    Margin = new Thickness(0, 0, 8, 4),
                    FontSize = 11.5,
                    Foreground = new SolidColorBrush(Color.FromArgb(item.LineColor.A, item.LineColor.R, item.LineColor.G, item.LineColor.B))
                };
                cb.IsCheckedChanged += (_, _) =>
                {
                    item.IsEnabled = cb.IsChecked == true;
                    _ = _vm.LoadActiveTabAsync();
                };
                _controlsRow.Children.Add(cb);
            }

            var chkSonde = new CheckBox { Content = "🎈 Radiosonda ČHMÚ", IsChecked = _vm.ShowLiveRadiosonde, Margin = new Thickness(6, 0, 8, 4), FontSize = 11.5, FontWeight = FontWeight.SemiBold };
            chkSonde.IsCheckedChanged += (_, _) =>
            {
                _vm.ShowLiveRadiosonde = chkSonde.IsChecked == true;
                _ = _vm.LoadActiveTabAsync();
            };
            _controlsRow.Children.Add(chkSonde);

            var cmbStation = new ComboBox
            {
                ItemsSource = new[] { "Praha-Libuš (11520)", "Prostějov (11747)" },
                SelectedIndex = _vm.RadiosondeStationCode == ChmiRadiosondeService.ProstejovCode ? 1 : 0,
                MinWidth = 155,
                Margin = new Thickness(0, 0, 10, 4)
            };
            cmbStation.SelectionChanged += (_, _) =>
            {
                string code = cmbStation.SelectedIndex == 1 ? ChmiRadiosondeService.ProstejovCode : ChmiRadiosondeService.PrahaLibusCode;
                if (code != _vm.RadiosondeStationCode)
                {
                    _vm.RadiosondeStationCode = code;
                    _ = _vm.LoadActiveTabAsync();
                }
            };
            _controlsRow.Children.Add(cmbStation);

            // Interactive zoom controls for Thermodiagram (kolečko myši + tažení + tlačítka − / + / 1:1)
            var zoomGroup = new Border { Classes = { "SegGroup" }, Margin = new Thickness(0, 0, 6, 4) };
            var zoomStack = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            var btnZMinus = new Button { Content = "−", Padding = new Thickness(7, 2), FontSize = 11.5, Classes = { "SegBtn" } };
            btnZMinus.Click += (_, _) =>
            {
                double next = Math.Clamp(Math.Round(_canvas.ZoomLevel - 0.35, 2), 1.0, 5.0);
                _canvas.SetZoomAroundPoint(next, new Point(_canvas.Bounds.Width * 0.5, _canvas.Bounds.Height * 0.5));
            };
            _thermoZoomLabel = new TextBlock
            {
                Text = ColorRamps.FormatCz(_canvas.ZoomLevel, "0.00") + "×",
                FontSize = 11,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(4, 0),
                Classes = { "tabular" }
            };
            var btnZPlus = new Button { Content = "+", Padding = new Thickness(7, 2), FontSize = 11.5, Classes = { "SegBtn" } };
            btnZPlus.Click += (_, _) =>
            {
                double next = Math.Clamp(Math.Round(_canvas.ZoomLevel + 0.35, 2), 1.0, 5.0);
                _canvas.SetZoomAroundPoint(next, new Point(_canvas.Bounds.Width * 0.5, _canvas.Bounds.Height * 0.5));
            };
            var btnZReset = new Button { Content = "1:1", Padding = new Thickness(6, 2), FontSize = 10.5, Classes = { "SegBtn" } };
            btnZReset.Click += (_, _) => _canvas.ResetView();
            ToolTip.SetTip(zoomGroup, "Přiblížení termodiagramu (kolečko myši + tažení myší, 1:1 reset)");
            zoomStack.Children.Add(btnZMinus);
            zoomStack.Children.Add(_thermoZoomLabel);
            zoomStack.Children.Add(btnZPlus);
            zoomStack.Children.Add(btnZReset);
            zoomGroup.Child = zoomStack;
            _controlsRow.Children.Add(zoomGroup);
        }

        private Control BuildModalBottomTimelineBar()
        {
            var labels = new List<string>(_vm.AvailableIsoTimes.Count);
            for (int i = 0; i < _vm.AvailableIsoTimes.Count; i++)
                labels.Add(_vm.FormatThermoStepLabel(i));

            int current = Math.Clamp(_vm.SelectedThermoTimeIndex, 0, labels.Count - 1);
            var barGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*,Auto"), ColumnSpacing = 8 };

            var btnPrev = new Button { Content = "◀ −1h", Padding = new Thickness(8, 3), FontSize = 11.5, Classes = { "SegBtn" } };
            btnPrev.Click += (_, _) => _vm.SetTimelineStep(Math.Max(0, _vm.SelectedThermoTimeIndex - 1));

            var btnNext = new Button { Content = "+1h ▶", Padding = new Thickness(8, 3), FontSize = 11.5, Classes = { "SegBtn" } };
            btnNext.Click += (_, _) => _vm.SetTimelineStep(Math.Min(labels.Count - 1, _vm.SelectedThermoTimeIndex + 1));

            var slider = new Slider
            {
                Minimum = 0,
                Maximum = labels.Count - 1,
                Value = current,
                TickFrequency = 1,
                IsSnapToTickEnabled = true,
                VerticalAlignment = VerticalAlignment.Center
            };
            slider.PropertyChanged += (_, e) =>
            {
                if (e.Property == Slider.ValueProperty)
                {
                    int idx = (int)Math.Round(slider.Value);
                    if (idx != _vm.SelectedThermoTimeIndex)
                        _vm.SetTimelineStep(idx);
                }
            };

            var cmbTime = new ComboBox
            {
                ItemsSource = labels,
                SelectedIndex = current,
                MinWidth = 148,
                Height = 28,
                FontSize = 11.5,
                VerticalAlignment = VerticalAlignment.Center
            };
            cmbTime.SelectionChanged += (_, _) =>
            {
                if (cmbTime.SelectedIndex >= 0 && cmbTime.SelectedIndex != _vm.SelectedThermoTimeIndex)
                    _vm.SetTimelineStep(cmbTime.SelectedIndex);
            };

            Grid.SetColumn(btnPrev, 0);
            Grid.SetColumn(btnNext, 1);
            Grid.SetColumn(slider, 2);
            Grid.SetColumn(cmbTime, 3);
            barGrid.Children.Add(btnPrev);
            barGrid.Children.Add(btnNext);
            barGrid.Children.Add(slider);
            barGrid.Children.Add(cmbTime);

            return new Border { Classes = { "CockpitCard" }, Padding = new Thickness(10, 6), Child = barGrid };
        }

        private Control BuildIndicesTable()
        {
            if (_vm.IndexRows.Count == 0) return null;

            var list = new StackPanel { Spacing = 8 };
            list.Children.Add(new TextBlock
            {
                Text = "INDEXY A HLADINY (MODELY / SONDA)",
                FontSize = 11,
                FontWeight = FontWeight.SemiBold,
                Classes = { "muted" }
            });

            foreach (var row in _vm.IndexRows)
            {
                IBrush colBrush = row.IsRadiosonde
                    ? null
                    : new SolidColorBrush(Color.FromArgb(row.AccentColor.A, row.AccentColor.R, row.AccentColor.G, row.AccentColor.B));

                var card = new StackPanel { Spacing = 4 };
                var title = new TextBlock
                {
                    Text = row.SourceName,
                    FontSize = 12,
                    FontWeight = FontWeight.SemiBold,
                    TextWrapping = TextWrapping.Wrap
                };
                if (colBrush != null) title.Foreground = colBrush;
                card.Children.Add(title);

                var kv = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,*") };
                kv.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
                kv.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
                kv.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
                kv.RowDefinitions.Add(new RowDefinition(GridLength.Auto));

                AddKv(kv, 0, 0, "T850:", row.T850);
                AddKv(kv, 0, 2, "T500:", row.T500);
                AddKv(kv, 1, 0, "0 °C:", row.ZeroLevel);
                AddKv(kv, 1, 2, "Tw 0 °C:", row.TwZero);
                AddKv(kv, 2, 0, "LCL:", row.Lcl);
                AddKv(kv, 2, 2, "CCL:", row.Ccl);
                AddKv(kv, 3, 0, "CAPE:", row.Cape);

                card.Children.Add(kv);
                list.Children.Add(new Border
                {
                    Classes = { "CockpitCard" },
                    Padding = new Thickness(8, 6),
                    Child = card
                });
            }

            return new Border
            {
                Classes = { "CockpitCard" },
                Width = 330,
                Padding = new Thickness(10, 8),
                Child = new ScrollViewer
                {
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                    Content = list
                }
            };
        }

        private static void AddKv(Grid g, int r, int c, string label, string value)
        {
            var lbl = new TextBlock { Text = label, FontSize = 11, Classes = { "muted" }, Margin = new Thickness(0, 1, 4, 1) };
            var val = new TextBlock { Text = value ?? "—", FontSize = 11.2, FontWeight = FontWeight.Medium, Classes = { "tabular" }, Margin = new Thickness(0, 1, 8, 1) };
            Grid.SetRow(lbl, r); Grid.SetColumn(lbl, c);
            Grid.SetRow(val, r); Grid.SetColumn(val, c + 1);
            g.Children.Add(lbl);
            g.Children.Add(val);
        }
    }
}

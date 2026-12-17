using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using MeteoBarbucha.Desktop.Controls;
using MeteoBarbucha.Desktop.ViewModels;
using MeteoBarbucha.Desktop.Views.Dialogs;
using MeteoBarbucha.Rendering;
using SkiaSharp;

namespace MeteoBarbucha.Desktop.Views
{
    /// <summary>
    /// Mode 3 (Výškovky): 100% width pan-European upper-air workstation (850 / 700 / 500 hPa).
    /// Supports synchronized zoom/pan across all displayed maps, live interactive value cursor
    /// (without Point Inspector), Clear Selection button, and click-to-zoom detail dialog.
    /// </summary>
    public sealed class EuropeUpperAirView : UserControl
    {
        private readonly EuropeUpperAirViewModel _vm;
        private readonly ContentControl _bodyHost;
        private readonly TextBlock _zoomLabel;
        private readonly List<SkiaViewportControl> _activeViewports = new();
        private bool _isSyncing;
        private double _syncedZoom = 1.0;
        private double _syncedNormPanX;
        private double _syncedNormPanY;

        public EuropeUpperAirView(EuropeUpperAirViewModel vm)
        {
            _vm = vm ?? throw new ArgumentNullException(nameof(vm));
            var root = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };

            var bar = new Border { Padding = new Thickness(12, 7), BorderThickness = new Thickness(0, 0, 0, 1) };
            bar[!Border.BackgroundProperty] = this.GetResourceObservable("PanelBgBrush").ToBinding();
            bar[!Border.BorderBrushProperty] = this.GetResourceObservable("BorderSubtleBrush").ToBinding();

            var barGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            var row = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
            row.Children.Add(new TextBlock
            {
                Text = "Výškovky (850 / 700 / 500 hPa):",
                FontSize = 12,
                FontWeight = FontWeight.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 10, 0)
            });

            foreach (var m in _vm.Models)
            {
                var item = m;
                var cb = new CheckBox
                {
                    Content = item.DisplayName,
                    IsChecked = item.IsSelected,
                    Margin = new Thickness(0, 0, 12, 0),
                    FontSize = 12,
                    Foreground = new SolidColorBrush(Color.FromArgb(item.Accent.A, item.Accent.R, item.Accent.G, item.Accent.B))
                };
                cb.IsCheckedChanged += (_, _) => item.IsSelected = cb.IsChecked == true;
                item.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(EuropeModelToggle.IsSelected))
                        Dispatcher.UIThread.Post(() => cb.IsChecked = item.IsSelected);
                };
                row.Children.Add(cb);
            }

            var btnClear = new Button
            {
                Content = "Zrušit výběr",
                Padding = new Thickness(8, 3),
                FontSize = 11,
                Margin = new Thickness(4, 0, 0, 0),
                Classes = { "SegBtn" }
            };
            btnClear.Click += (_, _) => _vm.ClearModelSelection();
            row.Children.Add(btnClear);
            barGrid.Children.Add(row);

            // Right side: synchronized zoom controls + hint
            var rightStack = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
            var zoomGroup = new Border { Classes = { "SegGroup" } };
            var zStack = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            var btnZMinus = new Button { Content = "−", Padding = new Thickness(7, 2), Classes = { "SegBtn" } };
            btnZMinus.Click += (_, _) => ApplyToolbarZoomDelta(-0.35);
            _zoomLabel = new TextBlock { Text = "1,00×", FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0), Classes = { "tabular" } };
            var btnZPlus = new Button { Content = "+", Padding = new Thickness(7, 2), Classes = { "SegBtn" } };
            btnZPlus.Click += (_, _) => ApplyToolbarZoomDelta(0.35);
            var btnZReset = new Button { Content = "1:1", Padding = new Thickness(6, 2), FontSize = 10.5, Classes = { "SegBtn" } };
            btnZReset.Click += (_, _) => SyncAllViewports(null, 1.0, 0.0, 0.0);
            zStack.Children.Add(btnZMinus);
            zStack.Children.Add(_zoomLabel);
            zStack.Children.Add(btnZPlus);
            zStack.Children.Add(btnZReset);
            zoomGroup.Child = zStack;
            rightStack.Children.Add(zoomGroup);

            Grid.SetColumn(rightStack, 1);
            barGrid.Children.Add(rightStack);
            bar.Child = barGrid;

            _bodyHost = new ContentControl { Margin = new Thickness(10) };
            Grid.SetRow(_bodyHost, 1);
            root.Children.Add(bar);
            root.Children.Add(_bodyHost);
            Content = root;

            _vm.DataUpdated += () => Dispatcher.UIThread.Post(Refresh);
            _vm.StepUpdated += () => Dispatcher.UIThread.Post(() =>
            {
                foreach (var vp in _activeViewports) vp.InvalidateVisual();
            });
            Refresh();
        }

        private void ApplyToolbarZoomDelta(double delta)
        {
            double newZoom = Math.Clamp(Math.Round(_syncedZoom + delta, 2), 1.0, 6.0);
            if (_activeViewports.Count > 0)
            {
                var first = _activeViewports[0];
                var center = new Point(first.Bounds.Width * 0.5, first.Bounds.Height * 0.5);
                first.SetZoomAroundPoint(newZoom, center);
            }
            else
            {
                SyncAllViewports(null, newZoom, _syncedNormPanX, _syncedNormPanY);
            }
        }

        private void SyncAllViewports(SkiaViewportControl source, double zoom, double normPanX, double normPanY)
        {
            if (_isSyncing) return;
            _isSyncing = true;
            try
            {
                _syncedZoom = zoom;
                _syncedNormPanX = normPanX;
                _syncedNormPanY = normPanY;
                _zoomLabel.Text = ColorRamps.FormatCz(zoom, "0.00") + "×";

                foreach (var vp in _activeViewports)
                {
                    if (!ReferenceEquals(vp, source))
                        vp.ApplySyncedTransform(zoom, normPanX, normPanY);
                }
            }
            finally
            {
                _isSyncing = false;
            }
        }

        private void Refresh()
        {
            _activeViewports.Clear();
            if (_vm.LoadedModels.Count == 0)
            {
                _bodyHost.Content = new Border
                {
                    Classes = { "CockpitCard" },
                    Padding = new Thickness(18),
                    Child = new TextBlock
                    {
                        Text = "Výškovky (850 / 700 / 500 hPa, Web Mercator 35°N–62°N, 20°W–40°E) — vyberte 1 až 5 modelů výše a stiskněte Načíst (F5).",
                        Classes = { "muted" },
                        TextWrapping = TextWrapping.Wrap
                    }
                };
                return;
            }

            int cols = _vm.LoadedModels.Count;
            bool compact = cols >= 2;
            double cardHeight = cols == 1 ? 360 : (cols == 2 ? 290 : 230);

            var matrix = new UniformGrid { Columns = cols };
            UpperAirLevel[] levels = { UpperAirLevel.Hpa850, UpperAirLevel.Hpa700, UpperAirLevel.Hpa500 };

            foreach (var lvl in levels)
            {
                foreach (var data in _vm.LoadedModels)
                {
                    var d = data;
                    var l = lvl;
                    var vp = new SkiaViewportControl
                    {
                        MinHeight = cardHeight,
                        IsZoomPanEnabled = true,
                        RequireCtrlForWheelZoom = true,
                        InvalidateOnHover = true,
                        ZoomLevel = _syncedZoom
                    };

                    vp.ViewTransformChanged += (_, t) => SyncAllViewports(vp, t.Zoom, t.NormPanX, t.NormPanY);

                    vp.ScreenToWorldConverter = (screenPt, size, state) =>
                        EuropeUpperAirSkiaRenderer.ScreenToLatLon(
                            new SKRect(0, 0, (float)size.Width, (float)size.Height),
                            state.ZoomLevel, state.PanX, state.PanY, compact,
                            (float)screenPt.X, (float)screenPt.Y);

                    vp.ViewportHoverChanged += (_, args) =>
                    {
                        if (args.WorldCoordinate.HasValue)
                        {
                            string tip = EuropeUpperAirSkiaRenderer.FormatHoverTooltip(
                                d, l, _vm.TimeIndex,
                                args.WorldCoordinate.Value.Lon, args.WorldCoordinate.Value.Lat);
                            _vm.ReportCursorHover(!string.IsNullOrEmpty(tip) ? $"{d.ModelDisplayName} • {tip}" : "");
                        }
                        else
                        {
                            _vm.ReportCursorHover("");
                        }
                    };

                    vp.RenderCallback = (canvas, rect, state) =>
                    {
                        string tip = null;
                        SKPoint? hoverPt = null;
                        if (state.HoverScreenPoint.HasValue && state.HoverWorldCoordinate.HasValue)
                        {
                            hoverPt = new SKPoint((float)state.HoverScreenPoint.Value.X, (float)state.HoverScreenPoint.Value.Y);
                            tip = EuropeUpperAirSkiaRenderer.FormatHoverTooltip(
                                d, l, _vm.TimeIndex,
                                state.HoverWorldCoordinate.Value.Lon, state.HoverWorldCoordinate.Value.Lat);
                        }

                        EuropeUpperAirSkiaRenderer.Render(canvas, rect, new EuropeUpperAirRenderRequest
                        {
                            Data = d,
                            Level = l,
                            TimeIndex = _vm.TimeIndex,
                            CompactMode = compact,
                            ZoomLevel = state.ZoomLevel,
                            PanX = state.PanX,
                            PanY = state.PanY,
                            HoverScreenPoint = hoverPt,
                            HoverTooltipText = tip
                        });
                    };

                    vp.ViewportClicked += (_, _) => OpenEnlargedUpperAirModal(d, l);

                    _activeViewports.Add(vp);
                    matrix.Children.Add(new Border
                    {
                        Classes = { "CockpitCard" },
                        Padding = new Thickness(4),
                        Margin = new Thickness(4),
                        Child = vp
                    });
                }
            }

            _bodyHost.Content = new ScrollViewer
            {
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = matrix
            };
        }

        private void OpenEnlargedUpperAirModal(Core.Services.EuropeUpperAirData data, UpperAirLevel level)
        {
            if (data == null) return;
            string stepLbl = _vm.GetStepLabel(_vm.TimeIndex);
            string title = $"{data.ModelDisplayName} — {(int)level} hPa ({stepLbl})";

            var dlg = new MapZoomDialog(
                title: title,
                renderCallback: (canvas, rect, state) =>
                {
                    string tip = null;
                    SKPoint? hoverPt = null;
                    if (state.HoverScreenPoint.HasValue && state.HoverWorldCoordinate.HasValue)
                    {
                        hoverPt = new SKPoint((float)state.HoverScreenPoint.Value.X, (float)state.HoverScreenPoint.Value.Y);
                        tip = EuropeUpperAirSkiaRenderer.FormatHoverTooltip(
                            data, level, _vm.TimeIndex,
                            state.HoverWorldCoordinate.Value.Lon, state.HoverWorldCoordinate.Value.Lat);
                    }
                    EuropeUpperAirSkiaRenderer.Render(canvas, rect, new EuropeUpperAirRenderRequest
                    {
                        Data = data,
                        Level = level,
                        TimeIndex = _vm.TimeIndex,
                        CompactMode = false,
                        ZoomLevel = state.ZoomLevel,
                        PanX = state.PanX,
                        PanY = state.PanY,
                        HoverScreenPoint = hoverPt,
                        HoverTooltipText = tip
                    });
                },
                screenToWorld: (screenPt, size, state) =>
                    EuropeUpperAirSkiaRenderer.ScreenToLatLon(
                        new SKRect(0, 0, (float)size.Width, (float)size.Height),
                        state.ZoomLevel, state.PanX, state.PanY, compactMode: false,
                        (float)screenPt.X, (float)screenPt.Y),
                hoverFormatter: world => world.HasValue
                    ? EuropeUpperAirSkiaRenderer.FormatHoverTooltip(data, level, _vm.TimeIndex, world.Value.Lon, world.Value.Lat)
                    : null,
                invalidateOnHover: true,
                exportPrefix: $"Vyskovky_{data.ModelId}_{(int)level}hPa",
                preferredExportDir: _vm.OutputDir);

            var owner = TopLevel.GetTopLevel(this) as Window;
            if (owner != null)
                dlg.Show(owner);
            else
                dlg.Show();
        }
    }
}

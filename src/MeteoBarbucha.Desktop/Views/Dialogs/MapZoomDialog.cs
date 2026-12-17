using System;
using System.IO;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using MeteoBarbucha.Core.Infrastructure;
using MeteoBarbucha.Core.Models;
using MeteoBarbucha.Desktop.Controls;
using MeteoBarbucha.Desktop.Infrastructure;
using MeteoBarbucha.Rendering;
using SkiaSharp;

namespace MeteoBarbucha.Desktop.Views.Dialogs
{
    /// <summary>
    /// Spacious zoomable mini-window for enlarging individual Synoptic charts or Upper-Air maps
    /// on click, with wheel zoom (1×–8×), drag pan, double-click reset, live hover readout, and PNG export.
    /// </summary>
    public sealed class MapZoomDialog : Window
    {
        private readonly SkiaViewportControl _viewport;
        private readonly TextBlock _zoomLabel;
        private readonly TextBlock _statusText;
        private readonly string _exportPrefix;
        private readonly string _preferredExportDir;

        public MapZoomDialog(
            string title,
            SKBitmap bitmap = null,
            Action<SKCanvas, SKRect, SkiaViewportState> renderCallback = null,
            Func<Point, Size, SkiaViewportState, GeoPoint?> screenToWorld = null,
            Func<GeoPoint?, string> hoverFormatter = null,
            bool invalidateOnHover = false,
            string exportPrefix = "Mapa",
            string preferredExportDir = null)
        {
            Title = string.IsNullOrWhiteSpace(title) ? "Detail mapy" : title;
            Width = 1060;
            Height = 740;
            MinWidth = 680;
            MinHeight = 480;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            _exportPrefix = exportPrefix;
            _preferredExportDir = preferredExportDir;

            var root = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto") };

            var hdr = new Border { Padding = new Thickness(12, 8), BorderThickness = new Thickness(0, 0, 0, 1) };
            hdr[!Border.BackgroundProperty] = this.GetResourceObservable("PanelBgBrush").ToBinding();
            hdr[!Border.BorderBrushProperty] = this.GetResourceObservable("BorderSubtleBrush").ToBinding();

            var hdrGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            hdrGrid.Children.Add(new TextBlock
            {
                Text = Title,
                FontSize = 13.5,
                FontWeight = FontWeight.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            });

            var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };

            var zoomGroup = new Border { Classes = { "SegGroup" } };
            var zStack = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            var btnMinus = new Button { Content = "−", Padding = new Thickness(8, 3), Classes = { "SegBtn" } };
            _zoomLabel = new TextBlock { Text = "1,00×", FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(5, 0), Classes = { "tabular" } };
            var btnPlus = new Button { Content = "+", Padding = new Thickness(8, 3), Classes = { "SegBtn" } };
            var btnReset = new Button { Content = "1:1", Padding = new Thickness(7, 3), FontSize = 11, Classes = { "SegBtn" } };
            zStack.Children.Add(btnMinus);
            zStack.Children.Add(_zoomLabel);
            zStack.Children.Add(btnPlus);
            zStack.Children.Add(btnReset);
            zoomGroup.Child = zStack;
            actions.Children.Add(zoomGroup);

            var btnPng = new Button { Content = "📷 PNG", Padding = new Thickness(9, 4), FontSize = 11.5, Classes = { "SegBtn" } };
            actions.Children.Add(btnPng);

            var btnClose = new Button { Content = "✕ Zavřít", Padding = new Thickness(10, 4), FontSize = 11.5, Classes = { "SecondaryBtn" } };
            btnClose.Click += (_, _) => Close();
            actions.Children.Add(btnClose);

            Grid.SetColumn(actions, 1);
            hdrGrid.Children.Add(actions);
            hdr.Child = hdrGrid;

            _viewport = new SkiaViewportControl
            {
                IsZoomPanEnabled = true,
                RequireCtrlForWheelZoom = false,
                MaxZoom = 8.0,
                InvalidateOnHover = invalidateOnHover
            };

            if (renderCallback != null)
                _viewport.RenderCallback = renderCallback;
            else if (bitmap != null)
                _viewport.SetBitmap(bitmap, takeOwnership: false);

            if (screenToWorld != null)
                _viewport.ScreenToWorldConverter = screenToWorld;

            _viewport.ZoomChanged += (_, z) => _zoomLabel.Text = ColorRamps.FormatCz(z, "0.00") + "×";
            btnMinus.Click += (_, _) => _viewport.ZoomOut(1.3);
            btnPlus.Click += (_, _) => _viewport.ZoomIn(1.3);
            btnReset.Click += (_, _) => _viewport.ResetView();

            var bodyCard = new Border
            {
                Classes = { "CockpitCard" },
                Margin = new Thickness(10),
                Padding = new Thickness(4),
                ClipToBounds = true,
                Child = _viewport
            };
            Grid.SetRow(bodyCard, 1);

            _statusText = new TextBlock
            {
                Text = "Kolečko myši: přiblížení (1×–8×) • Tažení myší: posun • Dvojklik: reset • Esc: zavřít",
                FontSize = 11.5,
                Margin = new Thickness(12, 0, 12, 8),
                Classes = { "muted", "tabular" }
            };
            Grid.SetRow(_statusText, 2);

            _viewport.ViewportHoverChanged += (_, args) =>
            {
                if (hoverFormatter != null && args.WorldCoordinate.HasValue)
                {
                    string txt = hoverFormatter(args.WorldCoordinate);
                    _statusText.Text = !string.IsNullOrEmpty(txt)
                        ? txt
                        : "Kolečko myši: přiblížení (1×–8×) • Tažení myší: posun • Dvojklik: reset";
                }
                else if (hoverFormatter != null)
                {
                    _statusText.Text = "Kolečko myši: přiblížení (1×–8×) • Tažení myší: posun • Dvojklik: reset • Esc: zavřít";
                }
            };

            btnPng.Click += async (_, _) =>
            {
                try
                {
                    string saved = await PngExportHelper.ExportControlToPngAsync(_viewport, this, _exportPrefix, _preferredExportDir);
                    if (!string.IsNullOrEmpty(saved))
                        _statusText.Text = "PNG uloženo: " + Path.GetFileName(saved);
                }
                catch (Exception ex)
                {
                    AppLogger.Error("[Export] Chyba exportu PNG z detailu: " + ex.Message);
                    _statusText.Text = "Chyba exportu PNG: " + ex.Message;
                }
            };

            root.Children.Add(hdr);
            root.Children.Add(bodyCard);
            root.Children.Add(_statusText);
            Content = root;
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.Key == Key.Escape)
            {
                Close();
                e.Handled = true;
            }
        }

        protected override void OnClosed(EventArgs e)
        {
            base.OnClosed(e);
            _viewport.Dispose();
        }
    }
}

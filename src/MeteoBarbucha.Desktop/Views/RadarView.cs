using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using MeteoBarbucha.Core.Services;
using MeteoBarbucha.Desktop.Controls;
using MeteoBarbucha.Desktop.ViewModels;
using MeteoBarbucha.Rendering;

namespace MeteoBarbucha.Desktop.Views
{
    public sealed class RadarView : UserControl
    {
        private readonly RadarViewModel _vm;
        private readonly SkiaViewportControl _viewport;
        private readonly Button _btnEu;
        private readonly Button _btnCz;
        private readonly ComboBox _cmbProduct;
        private readonly TextBlock _lblFrame;

        public RadarView(RadarViewModel vm)
        {
            _vm = vm ?? throw new ArgumentNullException(nameof(vm));
            var root = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };

            var bar = new Border { Padding = new Thickness(12, 7), BorderThickness = new Thickness(0, 0, 0, 1) };
            bar[!Border.BackgroundProperty] = this.GetResourceObservable("PanelBgBrush").ToBinding();
            bar[!Border.BorderBrushProperty] = this.GetResourceObservable("BorderSubtleBrush").ToBinding();

            var barGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*,Auto") };

            var seg = new Border { Classes = { "SegGroup" } };
            var segStack = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
            _btnEu = new Button { Content = "📡 Střední Evropa (RainViewer)", Classes = { "SegBtn", "active" } };
            _btnEu.Click += (_, _) => { _vm.SetSourceMode(RadarSourceMode.CentralEuropeRainViewer); _ = _vm.FetchAsync(); };
            _btnCz = new Button { Content = "🇨🇿 Detail ČR (ČHMÚ CZRAD + Nowcasting)", Classes = { "SegBtn" } };
            _btnCz.Click += (_, _) => { _vm.SetSourceMode(RadarSourceMode.CzechChmiCzrad); _ = _vm.FetchAsync(); };
            segStack.Children.Add(_btnEu);
            segStack.Children.Add(_btnCz);
            seg.Child = segStack;
            barGrid.Children.Add(seg);

            var products = new[]
            {
                ChmiRadarProduct.MaxZ,
                ChmiRadarProduct.PseudoCappi2km,
                ChmiRadarProduct.Merge1h,
                ChmiRadarProduct.EchoTop,
                ChmiRadarProduct.ForecastMaxZ,
                ChmiRadarProduct.ForecastPseudoCappi2km
            };
            _cmbProduct = new ComboBox
            {
                ItemsSource = products,
                SelectedItem = _vm.ChmiProduct,
                Margin = new Thickness(10, 0, 0, 0),
                MinWidth = 190
            };
            _cmbProduct.SelectionChanged += (_, _) =>
            {
                if (_cmbProduct.SelectedItem is ChmiRadarProduct p && p != _vm.ChmiProduct)
                {
                    _vm.ChmiProduct = p;
                    if (_vm.SourceMode == RadarSourceMode.CzechChmiCzrad) _ = _vm.FetchAsync();
                }
            };
            Grid.SetColumn(_cmbProduct, 1);
            barGrid.Children.Add(_cmbProduct);

            _lblFrame = new TextBlock { Text = _vm.CurrentFrameLabel, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Classes = { "tabular", "muted" } };
            Grid.SetColumn(_lblFrame, 3);
            barGrid.Children.Add(_lblFrame);
            bar.Child = barGrid;

            _viewport = new SkiaViewportControl { MinHeight = 440, IsZoomPanEnabled = true };
            _viewport.RenderCallback = (canvas, rect, state) =>
            {
                canvas.Save();
                canvas.Translate((float)state.PanX, (float)state.PanY);
                canvas.Scale((float)state.ZoomLevel, (float)state.ZoomLevel);
                if (_vm.SourceMode == RadarSourceMode.CentralEuropeRainViewer)
                {
                    RadarSatelliteSkiaRenderer.RenderCentralEuropeRadar(
                        canvas, rect,
                        _vm.GetRainViewerTilesSnapshot(),
                        _vm.CurrentFrameLabel,
                        _vm.GetCentralEuropeBasemapSnapshot());
                }
                else
                {
                    var cuzkTiles = _vm.CuzkTileCache.GetSnapshot(_vm.CuzkStyle, 8);
                    RadarSatelliteSkiaRenderer.RenderChmiCzechRadar(
                        canvas, rect,
                        _vm.CurrentChmiBitmap,
                        cuzkTiles,
                        _vm.CuzkStyle,
                        _vm.CurrentFrameLabel);
                }
                canvas.Restore();
            };

            var card = new Border { Classes = { "CockpitCard" }, Margin = new Thickness(10), Padding = new Thickness(4), Child = _viewport };
            Grid.SetRow(card, 1);
            root.Children.Add(bar);
            root.Children.Add(card);
            Content = root;

            _vm.DataUpdated += () => Dispatcher.UIThread.Post(Refresh);
            Refresh();
        }

        private void Refresh()
        {
            bool isEu = _vm.SourceMode == RadarSourceMode.CentralEuropeRainViewer;
            if (isEu) { _btnEu.Classes.Add("active"); _btnCz.Classes.Remove("active"); }
            else { _btnCz.Classes.Add("active"); _btnEu.Classes.Remove("active"); }

            _cmbProduct.IsVisible = !isEu;
            _lblFrame.Text = _vm.CurrentFrameLabel;
            _viewport.InvalidateVisual();
        }
    }
}

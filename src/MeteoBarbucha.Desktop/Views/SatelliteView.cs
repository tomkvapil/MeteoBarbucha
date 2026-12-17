using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;
using MeteoBarbucha.Core.Services;
using MeteoBarbucha.Desktop.Controls;
using MeteoBarbucha.Desktop.ViewModels;
using MeteoBarbucha.Rendering;

namespace MeteoBarbucha.Desktop.Views
{
    public sealed class SatelliteView : UserControl
    {
        private readonly SatelliteViewModel _vm;
        private readonly SkiaViewportControl _viewport;
        private readonly Button _btnEumet;
        private readonly Button _btnChmi;
        private readonly ComboBox _cmbEumet;
        private readonly ComboBox _cmbChmi;
        private readonly ComboBox _cmbDomain;
        private readonly TextBlock _lblTitle;

        public SatelliteView(SatelliteViewModel vm)
        {
            _vm = vm ?? throw new ArgumentNullException(nameof(vm));
            var root = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };

            var bar = new Border { Padding = new Thickness(12, 7), BorderThickness = new Thickness(0, 0, 0, 1) };
            bar[!Border.BackgroundProperty] = this.GetResourceObservable("PanelBgBrush").ToBinding();
            bar[!Border.BorderBrushProperty] = this.GetResourceObservable("BorderSubtleBrush").ToBinding();

            var barGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*,Auto") };

            var seg = new Border { Classes = { "SegGroup" } };
            var segStack = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
            _btnEumet = new Button { Content = "🛰️ EUMETSAT Evropa (MTG / MSG)", Classes = { "SegBtn", "active" } };
            _btnEumet.Click += (_, _) => { _vm.SetSourceMode(SatelliteSourceMode.EumetsatEurope); _ = _vm.FetchAsync(); };
            _btnChmi = new Button { Content = "🇨🇿 ČHMÚ 7 GEO kanálů", Classes = { "SegBtn" } };
            _btnChmi.Click += (_, _) => { _vm.SetSourceMode(SatelliteSourceMode.ChmiGeoChannels); _ = _vm.FetchAsync(); };
            segStack.Children.Add(_btnEumet);
            segStack.Children.Add(_btnChmi);
            seg.Child = segStack;
            barGrid.Children.Add(seg);

            var selectors = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(10, 0, 0, 0) };
            _cmbEumet = new ComboBox
            {
                ItemsSource = Enum.GetValues<EumetSatLayer>(),
                SelectedItem = _vm.EumetLayer,
                MinWidth = 185
            };
            _cmbEumet.SelectionChanged += (_, _) =>
            {
                if (_cmbEumet.SelectedItem is EumetSatLayer l && l != _vm.EumetLayer)
                {
                    _vm.EumetLayer = l;
                    if (_vm.SourceMode == SatelliteSourceMode.EumetsatEurope) _ = _vm.FetchAsync();
                }
            };

            _cmbChmi = new ComboBox
            {
                ItemsSource = Enum.GetValues<ChmiSatChannel>(),
                SelectedItem = _vm.ChmiChannel,
                MinWidth = 185,
                IsVisible = false
            };
            _cmbChmi.SelectionChanged += (_, _) =>
            {
                if (_cmbChmi.SelectedItem is ChmiSatChannel c && c != _vm.ChmiChannel)
                {
                    _vm.ChmiChannel = c;
                    if (_vm.SourceMode == SatelliteSourceMode.ChmiGeoChannels) _ = _vm.FetchAsync();
                }
            };
            _cmbDomain = new ComboBox
            {
                ItemsSource = new[] { "ČR (detail)", "Střední Evropa (CE)", "Evropa (širší)" },
                SelectedIndex = _vm.ChmiDomain == "eu" ? 2 : _vm.ChmiDomain == "ce" ? 1 : 0,
                MinWidth = 155,
                IsVisible = false
            };
            _cmbDomain.SelectionChanged += (_, _) =>
            {
                string d = _cmbDomain.SelectedIndex == 2 ? "eu" : _cmbDomain.SelectedIndex == 1 ? "ce" : "cz";
                if (d != _vm.ChmiDomain)
                {
                    _vm.ChmiDomain = d;
                    if (_vm.SourceMode == SatelliteSourceMode.ChmiGeoChannels) _ = _vm.FetchAsync();
                }
            };
            selectors.Children.Add(_cmbEumet);
            selectors.Children.Add(_cmbChmi);
            selectors.Children.Add(_cmbDomain);
            Grid.SetColumn(selectors, 1);
            barGrid.Children.Add(selectors);

            _lblTitle = new TextBlock { Text = _vm.CurrentTitle, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Classes = { "tabular", "muted" } };
            Grid.SetColumn(_lblTitle, 3);
            barGrid.Children.Add(_lblTitle);
            bar.Child = barGrid;

            _viewport = new SkiaViewportControl { MinHeight = 440, IsZoomPanEnabled = true };
            _viewport.RenderCallback = (canvas, rect, state) =>
            {
                canvas.Save();
                canvas.Translate((float)state.PanX, (float)state.PanY);
                canvas.Scale((float)state.ZoomLevel, (float)state.ZoomLevel);
                _vm.RenderActiveBitmap(bitmap =>
                {
                    if (_vm.SourceMode == SatelliteSourceMode.EumetsatEurope)
                        RadarSatelliteSkiaRenderer.RenderEuropeSatellite(canvas, rect, bitmap, true, _vm.CurrentTitle);
                    else
                        RadarSatelliteSkiaRenderer.RenderChmiSatellite(canvas, rect, bitmap, _vm.ChmiDomain, _vm.CurrentTitle);
                });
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
            bool isEumet = _vm.SourceMode == SatelliteSourceMode.EumetsatEurope;
            if (isEumet) { _btnEumet.Classes.Add("active"); _btnChmi.Classes.Remove("active"); }
            else { _btnChmi.Classes.Add("active"); _btnEumet.Classes.Remove("active"); }

            _cmbEumet.IsVisible = isEumet;
            _cmbChmi.IsVisible = !isEumet;
            _cmbDomain.IsVisible = !isEumet;
            _lblTitle.Text = _vm.CurrentTitle;
            _viewport.InvalidateVisual();
        }
    }
}

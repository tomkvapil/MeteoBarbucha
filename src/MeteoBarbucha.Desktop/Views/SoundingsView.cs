using System;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using MeteoBarbucha.Desktop.ViewModels;

namespace MeteoBarbucha.Desktop.Views
{
    /// <summary>
    /// Mode 5 (Sondáže & Profily): Standalone full-width sounding workstation with
    /// quick station presets (Praha-Libuš, Prostějov, Brno, Ostrava, hory) + custom coordinates.
    /// </summary>
    public sealed class SoundingsView : UserControl
    {
        public SoundingsView(PointInspectorViewModel vm)
        {
            var root = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };

            var topBar = new Border { Padding = new Thickness(12, 8), BorderThickness = new Thickness(0, 0, 0, 1) };
            topBar[!Border.BackgroundProperty] = this.GetResourceObservable("PanelBgBrush").ToBinding();
            topBar[!Border.BorderBrushProperty] = this.GetResourceObservable("BorderSubtleBrush").ToBinding();

            var bar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center };
            bar.Children.Add(new TextBlock { Text = "Stanice / bod ČR:", FontSize = 12, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center });

            var cmbLoc = new ComboBox
            {
                ItemsSource = PointInspectorViewModel.LocationPresets,
                SelectedIndex = 0,
                MinWidth = 200
            };
            var txtLat = new TextBox { Text = vm.Latitude.ToString("0.00", CultureInfo.GetCultureInfo("cs-CZ")), Width = 78 };
            var txtLon = new TextBox { Text = vm.Longitude.ToString("0.00", CultureInfo.GetCultureInfo("cs-CZ")), Width = 78 };

            cmbLoc.SelectionChanged += (_, _) =>
            {
                if (cmbLoc.SelectedItem is SoundingLocationPreset p)
                {
                    vm.SelectLocationPreset(p);
                    txtLat.Text = p.Lat.ToString("0.00", CultureInfo.GetCultureInfo("cs-CZ"));
                    txtLon.Text = p.Lon.ToString("0.00", CultureInfo.GetCultureInfo("cs-CZ"));
                    _ = vm.LoadActiveTabAsync();
                }
            };

            var btnApply = new Button { Content = "Načíst souřadnice", Padding = new Thickness(10, 5), Classes = { "SegBtn" } };
            btnApply.Click += (_, _) =>
            {
                string sLat = (txtLat.Text ?? "").Replace(',', '.');
                string sLon = (txtLon.Text ?? "").Replace(',', '.');
                if (double.TryParse(sLat, NumberStyles.Float, CultureInfo.InvariantCulture, out double lat) &&
                    double.TryParse(sLon, NumberStyles.Float, CultureInfo.InvariantCulture, out double lon))
                {
                    vm.SetLocation(lat, lon, null);
                    _ = vm.LoadActiveTabAsync();
                }
            };

            bar.Children.Add(cmbLoc);
            bar.Children.Add(new TextBlock { Text = "Šířka:", VerticalAlignment = VerticalAlignment.Center, FontSize = 11.5, Classes = { "muted" } });
            bar.Children.Add(txtLat);
            bar.Children.Add(new TextBlock { Text = "Délka:", VerticalAlignment = VerticalAlignment.Center, FontSize = 11.5, Classes = { "muted" } });
            bar.Children.Add(txtLon);
            bar.Children.Add(btnApply);
            topBar.Child = bar;

            var inspector = new PointInspectorView(vm, showDetachAndClose: false);
            Grid.SetRow(inspector, 1);

            root.Children.Add(topBar);
            root.Children.Add(inspector);
            Content = root;
        }
    }
}

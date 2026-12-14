using Avalonia.Controls;
using MeteoBarbucha.Desktop.ViewModels;

namespace MeteoBarbucha.Desktop.Views
{
    /// <summary>
    /// Detachable 2nd-monitor window hosting the full spacious PointInspectorView
    /// (Meteogram | Nulová izoterma | Multi-model Skew-T + live ČHMÚ radiosonde).
    /// </summary>
    public sealed class PointInspectorWindow : Window
    {
        public PointInspectorWindow(PointInspectorViewModel vm)
        {
            Title = "MeteoBarbucha 2.0 — Bodový inspektor: " + (vm?.LocationTitle ?? "ČR");
            Width = 1040;
            Height = 690;
            MinWidth = 860;
            MinHeight = 540;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Content = new PointInspectorView(vm, showDetachAndClose: false);
        }
    }
}

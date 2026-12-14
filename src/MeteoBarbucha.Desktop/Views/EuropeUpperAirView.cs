using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using MeteoBarbucha.Desktop.Controls;
using MeteoBarbucha.Desktop.ViewModels;
using MeteoBarbucha.Rendering;

namespace MeteoBarbucha.Desktop.Views
{
    /// <summary>
    /// Mode 3 (Výšková Evropa): 100% width pan-European upper-air workstation.
    /// Shows 850 hPa (Z+T+wind), 700 hPa (RH+Z+wind), and 500 hPa (Z+T+wind) stacked per model,
    /// with side-by-side multi-model columns when 2+ European models are toggled.
    /// </summary>
    public sealed class EuropeUpperAirView : UserControl
    {
        private readonly EuropeUpperAirViewModel _vm;
        private readonly ContentControl _bodyHost;
        private readonly System.Collections.Generic.List<SkiaViewportControl> _activeViewports = new();

        public EuropeUpperAirView(EuropeUpperAirViewModel vm)
        {
            _vm = vm ?? throw new ArgumentNullException(nameof(vm));
            var root = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };

            var bar = new Border { Padding = new Thickness(12, 7), BorderThickness = new Thickness(0, 0, 0, 1) };
            bar[!Border.BackgroundProperty] = this.GetResourceObservable("PanelBgBrush").ToBinding();
            bar[!Border.BorderBrushProperty] = this.GetResourceObservable("BorderSubtleBrush").ToBinding();

            var row = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
            row.Children.Add(new TextBlock { Text = "Modely Evropy (850 / 700 / 500 hPa):", FontSize = 12, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) });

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
                row.Children.Add(cb);
            }
            bar.Child = row;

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
                        Text = "Výšková analýza Evropy (Web Mercator 35°N–62°N, 20°W–40°E) — vyberte 1 až 5 modelů výše a stiskněte Načíst (F5).",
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
                        IsZoomPanEnabled = true
                    };
                    vp.RenderCallback = (canvas, rect, state) =>
                    {
                        canvas.Save();
                        canvas.Translate((float)state.PanX, (float)state.PanY);
                        canvas.Scale((float)state.ZoomLevel, (float)state.ZoomLevel);
                        EuropeUpperAirSkiaRenderer.Render(canvas, rect, new EuropeUpperAirRenderRequest
                        {
                            Data = d,
                            Level = l,
                            TimeIndex = _vm.TimeIndex,
                            CompactMode = compact
                        });
                        canvas.Restore();
                    };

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
    }
}

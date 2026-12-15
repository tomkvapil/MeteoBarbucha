using System;
using System.Collections.Generic;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using MeteoBarbucha.Core.Geo;
using MeteoBarbucha.Core.Models;
using MeteoBarbucha.Core.Services;
using MeteoBarbucha.Desktop.Controls;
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
        private readonly TextBlock _titleText;
        private readonly TextBlock _statusText;
        private readonly Dictionary<PointInspectorTab, Button> _tabButtons = new();

        public PointInspectorView(PointInspectorViewModel vm, bool showDetachAndClose)
        {
            _vm = vm ?? throw new ArgumentNullException(nameof(vm));

            var root = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*,Auto") };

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

            // Contextual sub-controls row (changes per tab: Zero model/layers, Thermo model toggles + radiosonde + time step)
            _controlsRow = new WrapPanel { Margin = new Thickness(12, 6, 12, 4) };
            Grid.SetRow(_controlsRow, 1);

            // Main high-DPI Skia diagram viewport
            _canvas = new SkiaViewportControl
            {
                IsZoomPanEnabled = false,
                MinHeight = 330
            };
            _canvas.RenderCallback = (skCanvas, rect, _) =>
            {
                if (_vm.ActiveTab == PointInspectorTab.Meteogram)
                    MeteogramSkiaRenderer.Render(skCanvas, rect, _vm.CurrentMeteogram);
                else if (_vm.ActiveTab == PointInspectorTab.ZeroIsotherm)
                    ZeroIsothermSkiaRenderer.Render(skCanvas, rect, _vm.BuildZeroIsothermRequest());
                else
                    ThermodiagramSkiaRenderer.Render(skCanvas, rect, _vm.BuildThermodiagramRequest());
            };

            var bodyBorder = new Border
            {
                Classes = { "CockpitCard" },
                Margin = new Thickness(12, 4, 12, 6),
                Padding = new Thickness(4),
                Child = _canvas
            };
            Grid.SetRow(bodyBorder, 2);

            // Footer: comparative indices table (visible on Thermodiagram) + status strip
            var footerStack = new StackPanel { Spacing = 4, Margin = new Thickness(12, 0, 12, 8) };
            _indicesHost = new ContentControl();
            _statusText = new TextBlock { Text = _vm.StatusText, FontSize = 11.5, Classes = { "muted", "tabular" } };
            footerStack.Children.Add(_indicesHost);
            footerStack.Children.Add(_statusText);
            Grid.SetRow(footerStack, 3);

            root.Children.Add(hdr);
            root.Children.Add(_controlsRow);
            root.Children.Add(bodyBorder);
            root.Children.Add(footerStack);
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
            RebuildContextualControls();
            _indicesHost.Content = _vm.ActiveTab == PointInspectorTab.Thermodiagram ? BuildIndicesTable() : null;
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

            if (_vm.AvailableIsoTimes.Count > 0)
            {
                var btnPrev = new Button { Content = "◀ −3h", Padding = new Thickness(6, 2), Margin = new Thickness(0, 0, 4, 4), FontSize = 11, Classes = { "SegBtn" } };
                btnPrev.Click += (_, _) => _vm.SelectedThermoTimeIndex = Math.Max(0, _vm.SelectedThermoTimeIndex - 3);

                var cmbTime = new ComboBox
                {
                    ItemsSource = _vm.AvailableIsoTimes,
                    SelectedIndex = Math.Clamp(_vm.SelectedThermoTimeIndex, 0, _vm.AvailableIsoTimes.Count - 1),
                    MinWidth = 148,
                    Margin = new Thickness(0, 0, 4, 4)
                };
                cmbTime.SelectionChanged += (_, _) =>
                {
                    if (cmbTime.SelectedIndex >= 0 && cmbTime.SelectedIndex != _vm.SelectedThermoTimeIndex)
                        _vm.SelectedThermoTimeIndex = cmbTime.SelectedIndex;
                };

                var btnNext = new Button { Content = "+3h ▶", Padding = new Thickness(6, 2), Margin = new Thickness(0, 0, 4, 4), FontSize = 11, Classes = { "SegBtn" } };
                btnNext.Click += (_, _) => _vm.SelectedThermoTimeIndex = Math.Min(_vm.AvailableIsoTimes.Count - 1, _vm.SelectedThermoTimeIndex + 3);

                _controlsRow.Children.Add(btnPrev);
                _controlsRow.Children.Add(cmbTime);
                _controlsRow.Children.Add(btnNext);
            }
        }

        private Control BuildIndicesTable()
        {
            if (_vm.IndexRows.Count == 0) return null;

            var g = new Grid { ColumnDefinitions = new ColumnDefinitions("175,70,70,82,115,82,115,82") };
            g.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            string[] hdrs = { "Zdroj / Model", "T850", "T500", "0 °C", "LCL", "CCL", "Tw 0 °C", "CAPE" };
            for (int c = 0; c < hdrs.Length; c++)
                AddCell(g, 0, c, hdrs[c], true, null);

            for (int r = 0; r < _vm.IndexRows.Count; r++)
            {
                g.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
                var row = _vm.IndexRows[r];
                IBrush colBrush = row.IsRadiosonde ? null : new SolidColorBrush(Color.FromArgb(row.AccentColor.A, row.AccentColor.R, row.AccentColor.G, row.AccentColor.B));
                AddCell(g, r + 1, 0, row.SourceName, true, colBrush);
                AddCell(g, r + 1, 1, row.T850, false, null);
                AddCell(g, r + 1, 2, row.T500, false, null);
                AddCell(g, r + 1, 3, row.ZeroLevel, false, null);
                AddCell(g, r + 1, 4, row.Lcl, false, null);
                AddCell(g, r + 1, 5, row.Ccl, false, null);
                AddCell(g, r + 1, 6, row.TwZero, false, null);
                AddCell(g, r + 1, 7, row.Cape, false, null);
            }

            return new Border { Classes = { "CockpitCard" }, Padding = new Thickness(6, 4), Child = g };
        }

        private static void AddCell(Grid g, int r, int c, string text, bool bold, IBrush fg)
        {
            var tb = new TextBlock
            {
                Text = text ?? "—",
                FontSize = 11.5,
                FontWeight = bold ? FontWeight.SemiBold : FontWeight.Normal,
                Margin = new Thickness(5, 3),
                Classes = { "tabular" }
            };
            if (fg != null) tb.Foreground = fg;
            Grid.SetRow(tb, r); Grid.SetColumn(tb, c); g.Children.Add(tb);
        }
    }
}

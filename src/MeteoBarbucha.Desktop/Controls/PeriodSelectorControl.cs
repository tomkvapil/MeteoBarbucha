using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using MeteoBarbucha.Desktop.ViewModels;

namespace MeteoBarbucha.Desktop.Controls
{
    /// <summary>
    /// Full 3-mode temporal selector UI (Předpovědi 10 ČHMÚ groups | Dny 1–7 | Vlastní Od–Do + 6 rolling windows).
    /// Keeps all primary controls (ComboBox, mode panels, inputs) alive in the visual tree instead of tearing
    /// them down mid-event, preventing Avalonia Popup/ComboBox re-entrancy crashes when rapidly switching presets.
    /// </summary>
    public sealed class PeriodSelectorControl : UserControl
    {
        private readonly PeriodSelectorViewModel _vm;
        private readonly Button _btnPresets;
        private readonly Button _btnDays;
        private readonly Button _btnCustom;

        private readonly StackPanel _presetsPanel;
        private readonly ComboBox _cmbGroup;
        private readonly StackPanel _presetButtonsPanel;

        private readonly WrapPanel _daysPanel;
        private readonly List<(int Days, Button Button)> _dayButtons = new();

        private readonly StackPanel _customPanel;
        private readonly TextBox _txtStart;
        private readonly TextBox _txtEnd;

        private readonly ComboBox _cmbRolling;
        private bool _suppressUiEvents;

        public PeriodSelectorControl(PeriodSelectorViewModel vm)
        {
            _vm = vm ?? throw new ArgumentNullException(nameof(vm));

            var root = new StackPanel { Spacing = 8 };
            root.Children.Add(new TextBlock
            {
                Text = "ČASOVÉ OBDOBÍ",
                FontSize = 11,
                FontWeight = FontWeight.SemiBold,
                Classes = { "muted" }
            });

            // 3-mode segmented switcher
            var segBorder = new Border { Classes = { "SegGroup" } };
            var segGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*,*") };
            _btnPresets = MakeModeButton("Předpovědi", PeriodSelectionMode.Presets, 0);
            _btnDays = MakeModeButton("Dny (1–7)", PeriodSelectionMode.Days, 1);
            _btnCustom = MakeModeButton("Vlastní", PeriodSelectionMode.CustomHours, 2);
            segGrid.Children.Add(_btnPresets);
            segGrid.Children.Add(_btnDays);
            segGrid.Children.Add(_btnCustom);
            segBorder.Child = segGrid;
            root.Children.Add(segBorder);

            // 1. Presets panel (persistent ComboBox — NEVER destroyed during SelectionChanged!)
            _vm.RefreshGroupsFromClock();
            _presetsPanel = new StackPanel { Spacing = 6 };
            _cmbGroup = new ComboBox
            {
                ItemsSource = _vm.PresetGroupNames,
                SelectedIndex = Math.Clamp(_vm.SelectedGroupIndex, 0, Math.Max(0, _vm.PresetGroupNames.Count - 1)),
                HorizontalAlignment = HorizontalAlignment.Stretch
            };
            _cmbGroup.SelectionChanged += (_, _) =>
            {
                if (_suppressUiEvents) return;
                int idx = _cmbGroup.SelectedIndex;
                if (idx >= 0 && idx < _vm.PresetGroupNames.Count && idx != _vm.SelectedGroupIndex)
                {
                    _vm.SelectedGroupIndex = idx;
                }
            };
            _presetButtonsPanel = new StackPanel { Spacing = 4 };
            _presetsPanel.Children.Add(_cmbGroup);
            _presetsPanel.Children.Add(_presetButtonsPanel);
            root.Children.Add(_presetsPanel);

            // 2. Days panel (persistent buttons)
            _daysPanel = new WrapPanel { Orientation = Orientation.Horizontal };
            foreach (int d in _vm.AvailableDays)
            {
                int daysVal = d;
                string u = d == 1 ? "den" : d <= 4 ? "dny" : "dní";
                var btn = new Button
                {
                    Content = $"{d} {u} ({d * 24} h)",
                    Margin = new Thickness(0, 0, 4, 4),
                    Padding = new Thickness(8, 5),
                    FontSize = 11.5,
                    Classes = { "SegBtn" }
                };
                btn.Click += (_, _) => _vm.SelectDays(daysVal);
                _dayButtons.Add((daysVal, btn));
                _daysPanel.Children.Add(btn);
            }
            root.Children.Add(_daysPanel);

            // 3. Custom hours panel (persistent TextBoxes + quick buttons)
            _customPanel = new StackPanel { Spacing = 6 };
            _customPanel.Children.Add(new TextBlock { Text = "Od (YYYY-MM-DD HH:00):", FontSize = 11, Classes = { "muted" } });
            _txtStart = new TextBox { Text = _vm.CustomStartLocal.ToString("yyyy-MM-dd HH:00"), FontSize = 12 };
            _txtStart.LostFocus += (_, _) =>
            {
                if (_suppressUiEvents) return;
                if (DateTime.TryParse(_txtStart.Text, out DateTime dt)) _vm.CustomStartLocal = dt;
            };
            _customPanel.Children.Add(_txtStart);

            _customPanel.Children.Add(new TextBlock { Text = "Do (polootevřený konec):", FontSize = 11, Classes = { "muted" } });
            _txtEnd = new TextBox { Text = _vm.CustomEndLocal.ToString("yyyy-MM-dd HH:00"), FontSize = 12 };
            _txtEnd.LostFocus += (_, _) =>
            {
                if (_suppressUiEvents) return;
                if (DateTime.TryParse(_txtEnd.Text, out DateTime dt)) _vm.CustomEndLocal = dt;
            };
            _customPanel.Children.Add(_txtEnd);

            var quickRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
            foreach (int h in new[] { 6, 12, 24, 48 })
            {
                int hrs = h;
                var qb = new Button { Content = $"+{h} h", Padding = new Thickness(7, 3), FontSize = 11, Classes = { "SegBtn" } };
                qb.Click += (_, _) => _vm.ApplyQuickCustomDuration(hrs);
                quickRow.Children.Add(qb);
            }
            _customPanel.Children.Add(quickRow);
            root.Children.Add(_customPanel);

            // 4. Rolling window dropdown (all 6 options)
            root.Children.Add(new TextBlock
            {
                Text = "KLOUZAVÉ OKNO / AGREGACE",
                FontSize = 11,
                FontWeight = FontWeight.SemiBold,
                Margin = new Thickness(0, 4, 0, 0),
                Classes = { "muted" }
            });

            _cmbRolling = new ComboBox
            {
                ItemsSource = _vm.RollingWindowOptions,
                SelectedIndex = _vm.SelectedRollingWindowIndex,
                HorizontalAlignment = HorizontalAlignment.Stretch
            };
            _cmbRolling.SelectionChanged += (_, _) =>
            {
                if (_suppressUiEvents) return;
                if (_cmbRolling.SelectedIndex >= 0 && _cmbRolling.SelectedIndex != _vm.SelectedRollingWindowIndex)
                    _vm.SelectedRollingWindowIndex = _cmbRolling.SelectedIndex;
            };
            root.Children.Add(_cmbRolling);

            Content = root;

            _vm.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(PeriodSelectorViewModel.Mode) ||
                    e.PropertyName == nameof(PeriodSelectorViewModel.SelectedGroupIndex) ||
                    e.PropertyName == nameof(PeriodSelectorViewModel.SelectedPresetIndex) ||
                    e.PropertyName == nameof(PeriodSelectorViewModel.SelectedDays) ||
                    e.PropertyName == nameof(PeriodSelectorViewModel.CustomStartLocal) ||
                    e.PropertyName == nameof(PeriodSelectorViewModel.CustomEndLocal) ||
                    e.PropertyName == nameof(PeriodSelectorViewModel.SelectedRollingWindowIndex))
                {
                    bool rebuildPresetButtons = e.PropertyName == nameof(PeriodSelectorViewModel.SelectedGroupIndex) ||
                                                e.PropertyName == nameof(PeriodSelectorViewModel.Mode);
                    Dispatcher.UIThread.Post(() => SyncVisualState(rebuildPresetButtons));
                }
            };

            SyncVisualState(rebuildPresetButtons: true);
        }

        private Button MakeModeButton(string label, PeriodSelectionMode mode, int col)
        {
            var btn = new Button
            {
                Content = label,
                Classes = { "SegBtn" },
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(4, 4)
            };
            Grid.SetColumn(btn, col);
            btn.Click += (_, _) => _vm.SetMode(mode);
            return btn;
        }

        private void SyncVisualState(bool rebuildPresetButtons)
        {
            _suppressUiEvents = true;
            try
            {
                SetActive(_btnPresets, _vm.IsPresetsMode);
                SetActive(_btnDays, _vm.IsDaysMode);
                SetActive(_btnCustom, _vm.IsCustomMode);

                _presetsPanel.IsVisible = _vm.IsPresetsMode;
                _daysPanel.IsVisible = _vm.IsDaysMode;
                _customPanel.IsVisible = _vm.IsCustomMode;

                int clampedGroup = Math.Clamp(_vm.SelectedGroupIndex, 0, Math.Max(0, _vm.PresetGroupNames.Count - 1));
                if (_cmbGroup.SelectedIndex != clampedGroup)
                    _cmbGroup.SelectedIndex = clampedGroup;

                if (rebuildPresetButtons || _presetButtonsPanel.Children.Count != _vm.ActiveGroupPresetLabels.Count)
                {
                    _presetButtonsPanel.Children.Clear();
                    for (int i = 0; i < _vm.ActiveGroupPresetLabels.Count; i++)
                    {
                        int idx = i;
                        var btn = new Button
                        {
                            Content = _vm.ActiveGroupPresetLabels[i],
                            HorizontalAlignment = HorizontalAlignment.Stretch,
                            HorizontalContentAlignment = HorizontalAlignment.Left,
                            FontSize = 11.5,
                            Padding = new Thickness(8, 5),
                            Classes = { "SegBtn" }
                        };
                        SetActive(btn, idx == _vm.SelectedPresetIndex);
                        btn.Click += (_, _) =>
                        {
                            if (_vm.SelectedPresetIndex != idx)
                                _vm.SelectedPresetIndex = idx;
                            else
                                _vm.SetMode(PeriodSelectionMode.Presets);
                        };
                        _presetButtonsPanel.Children.Add(btn);
                    }
                }
                else
                {
                    for (int i = 0; i < _presetButtonsPanel.Children.Count; i++)
                    {
                        if (_presetButtonsPanel.Children[i] is Button b)
                        {
                            if (i < _vm.ActiveGroupPresetLabels.Count && !Equals(b.Content, _vm.ActiveGroupPresetLabels[i]))
                                b.Content = _vm.ActiveGroupPresetLabels[i];
                            SetActive(b, i == _vm.SelectedPresetIndex);
                        }
                    }
                }

                foreach (var (d, btn) in _dayButtons)
                    SetActive(btn, _vm.SelectedDays == d);

                string startTxt = _vm.CustomStartLocal.ToString("yyyy-MM-dd HH:00");
                if (!_txtStart.IsFocused && _txtStart.Text != startTxt)
                    _txtStart.Text = startTxt;
                string endTxt = _vm.CustomEndLocal.ToString("yyyy-MM-dd HH:00");
                if (!_txtEnd.IsFocused && _txtEnd.Text != endTxt)
                    _txtEnd.Text = endTxt;

                if (_cmbRolling.SelectedIndex != _vm.SelectedRollingWindowIndex &&
                    _vm.SelectedRollingWindowIndex >= 0 &&
                    _vm.SelectedRollingWindowIndex < _vm.RollingWindowOptions.Count)
                {
                    _cmbRolling.SelectedIndex = _vm.SelectedRollingWindowIndex;
                }
            }
            finally
            {
                _suppressUiEvents = false;
            }
        }

        private static void SetActive(Button b, bool active)
        {
            if (active) { if (!b.Classes.Contains("active")) b.Classes.Add("active"); }
            else b.Classes.Remove("active");
        }
    }
}

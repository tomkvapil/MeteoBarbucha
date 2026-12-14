using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using MeteoBarbucha.Desktop.ViewModels;

namespace MeteoBarbucha.Desktop.Controls
{
    /// <summary>
    /// Full 3-mode temporal selector UI (Předpovědi 10 ČHMÚ groups | Dny 1–7 | Vlastní Od–Do + 6 rolling windows).
    /// </summary>
    public sealed class PeriodSelectorControl : UserControl
    {
        private readonly PeriodSelectorViewModel _vm;
        private readonly StackPanel _bodyPanel;
        private readonly Button _btnPresets;
        private readonly Button _btnDays;
        private readonly Button _btnCustom;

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

            _bodyPanel = new StackPanel { Spacing = 6 };
            root.Children.Add(_bodyPanel);

            // Rolling window dropdown (all 6 options)
            root.Children.Add(new TextBlock
            {
                Text = "KLOUZAVÉ OKNO / AGREGACE",
                FontSize = 11,
                FontWeight = FontWeight.SemiBold,
                Margin = new Thickness(0, 4, 0, 0),
                Classes = { "muted" }
            });

            var cmbRolling = new ComboBox
            {
                ItemsSource = _vm.RollingWindowOptions,
                SelectedIndex = _vm.SelectedRollingWindowIndex,
                HorizontalAlignment = HorizontalAlignment.Stretch
            };
            cmbRolling.SelectionChanged += (_, _) =>
            {
                if (cmbRolling.SelectedIndex >= 0)
                    _vm.SelectedRollingWindowIndex = cmbRolling.SelectedIndex;
            };
            root.Children.Add(cmbRolling);

            Content = root;
            _vm.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(PeriodSelectorViewModel.Mode) ||
                    e.PropertyName == nameof(PeriodSelectorViewModel.SelectedGroupIndex) ||
                    e.PropertyName == nameof(PeriodSelectorViewModel.SelectedPresetIndex) ||
                    e.PropertyName == nameof(PeriodSelectorViewModel.SelectedDays))
                {
                    RebuildBody();
                }
            };
            RebuildBody();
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

        private void RebuildBody()
        {
            SetActive(_btnPresets, _vm.IsPresetsMode);
            SetActive(_btnDays, _vm.IsDaysMode);
            SetActive(_btnCustom, _vm.IsCustomMode);
            _bodyPanel.Children.Clear();

            if (_vm.IsPresetsMode)
            {
                _vm.RefreshGroupsFromClock();
                var cmbGroup = new ComboBox
                {
                    ItemsSource = _vm.PresetGroupNames,
                    SelectedIndex = _vm.SelectedGroupIndex,
                    HorizontalAlignment = HorizontalAlignment.Stretch
                };
                cmbGroup.SelectionChanged += (_, _) =>
                {
                    if (cmbGroup.SelectedIndex >= 0 && cmbGroup.SelectedIndex != _vm.SelectedGroupIndex)
                        _vm.SelectedGroupIndex = cmbGroup.SelectedIndex;
                };
                _bodyPanel.Children.Add(cmbGroup);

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
                    if (idx == _vm.SelectedPresetIndex) btn.Classes.Add("active");
                    btn.Click += (_, _) => _vm.SelectedPresetIndex = idx;
                    _bodyPanel.Children.Add(btn);
                }
            }
            else if (_vm.IsDaysMode)
            {
                var wrap = new WrapPanel { Orientation = Orientation.Horizontal };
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
                    if (_vm.SelectedDays == d) btn.Classes.Add("active");
                    btn.Click += (_, _) => _vm.SelectDays(daysVal);
                    wrap.Children.Add(btn);
                }
                _bodyPanel.Children.Add(wrap);
            }
            else
            {
                _bodyPanel.Children.Add(new TextBlock { Text = "Od (YYYY-MM-DD HH:00):", FontSize = 11, Classes = { "muted" } });
                var txtStart = new TextBox { Text = _vm.CustomStartLocal.ToString("yyyy-MM-dd HH:00"), FontSize = 12 };
                txtStart.LostFocus += (_, _) =>
                {
                    if (DateTime.TryParse(txtStart.Text, out DateTime dt)) _vm.CustomStartLocal = dt;
                };
                _bodyPanel.Children.Add(txtStart);

                _bodyPanel.Children.Add(new TextBlock { Text = "Do (polootevřený konec):", FontSize = 11, Classes = { "muted" } });
                var txtEnd = new TextBox { Text = _vm.CustomEndLocal.ToString("yyyy-MM-dd HH:00"), FontSize = 12 };
                txtEnd.LostFocus += (_, _) =>
                {
                    if (DateTime.TryParse(txtEnd.Text, out DateTime dt)) _vm.CustomEndLocal = dt;
                };
                _bodyPanel.Children.Add(txtEnd);

                var quickRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
                foreach (int h in new[] { 6, 12, 24, 48 })
                {
                    int hrs = h;
                    var qb = new Button { Content = $"+{h} h", Padding = new Thickness(7, 3), FontSize = 11, Classes = { "SegBtn" } };
                    qb.Click += (_, _) =>
                    {
                        _vm.ApplyQuickCustomDuration(hrs);
                        txtEnd.Text = _vm.CustomEndLocal.ToString("yyyy-MM-dd HH:00");
                    };
                    quickRow.Children.Add(qb);
                }
                _bodyPanel.Children.Add(quickRow);
            }
        }

        private static void SetActive(Button b, bool active)
        {
            if (active) { if (!b.Classes.Contains("active")) b.Classes.Add("active"); }
            else b.Classes.Remove("active");
        }
    }
}

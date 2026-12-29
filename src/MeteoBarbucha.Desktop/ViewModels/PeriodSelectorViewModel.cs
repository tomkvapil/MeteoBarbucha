using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MeteoBarbucha.Core.Physics;
using MeteoBarbucha.Core.Infrastructure;

namespace MeteoBarbucha.Desktop.ViewModels
{
    public enum PeriodSelectionMode
    {
        Presets = 0,
        Days = 1,
        CustomHours = 2
    }

    public sealed class RollingWindowOption
    {
        public int Hours { get; }
        public string Label { get; }
        public RollingWindowOption(int hours, string label) { Hours = hours; Label = label; }
        public override string ToString() => Label;
    }

    /// <summary>
    /// Full 3-mode temporal selector shared by Mode 1 (Mapy ČR) and Mode 2 (Přehled směny):
    /// 1) Předpovědi (all 10 live ČHMÚ shift groups from ForecastPeriodPresets),
    /// 2) Dny (1, 2, 3, 5, 7 dní),
    /// 3) Vlastní (exact Od–Do hours with half-open [start, end) semantics + quick +6/+12/+24/+48h),
    /// plus all 6 rolling window aggregation options.
    /// </summary>
    public partial class PeriodSelectorViewModel : ObservableObject
    {
        private readonly Func<DateTime> _clock;
        private List<ForecastPresetGroup> _groups = new();

        public event Action PeriodChanged;
        public event Action RollingWindowChanged;
        public event Action SettingsChanged;
        private bool _isApplyingSettings;

        public ObservableCollection<string> PresetGroupNames { get; } = new();
        public ObservableCollection<string> ActiveGroupPresetLabels { get; } = new();

        public IReadOnlyList<int> AvailableDays { get; } = new[] { 1, 2, 3, 5, 7 };

        public IReadOnlyList<RollingWindowOption> RollingWindowOptions { get; } = new[]
        {
            new RollingWindowOption(0,  "Celé zvolené období (souhrn)"),
            new RollingWindowOption(1,  "Max. 1h úhrn / hodinový extrém"),
            new RollingWindowOption(3,  "Max. 3h klouzavý úhrn / průměr"),
            new RollingWindowOption(6,  "Max. 6h klouzavý úhrn / průměr"),
            new RollingWindowOption(12, "Max. 12h klouzavý úhrn / průměr"),
            new RollingWindowOption(24, "Max. 24h klouzavý úhrn / průměr")
        };

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(IsPresetsMode))]
        [NotifyPropertyChangedFor(nameof(IsDaysMode))]
        [NotifyPropertyChangedFor(nameof(IsCustomMode))]
        [NotifyPropertyChangedFor(nameof(PeriodSummaryBadge))]
        [NotifyPropertyChangedFor(nameof(IsShiftedNextDay))]
        private PeriodSelectionMode _mode = PeriodSelectionMode.Presets;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(PeriodSummaryBadge))]
        [NotifyPropertyChangedFor(nameof(IsShiftedNextDay))]
        private int _selectedGroupIndex;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(PeriodSummaryBadge))]
        [NotifyPropertyChangedFor(nameof(IsShiftedNextDay))]
        private int _selectedPresetIndex;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(PeriodSummaryBadge))]
        [NotifyPropertyChangedFor(nameof(IsShiftedNextDay))]
        private int _selectedDays = 3;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(PeriodSummaryBadge))]
        private DateTime _customStartLocal;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(PeriodSummaryBadge))]
        private DateTime _customEndLocal;

        [ObservableProperty]
        private int _selectedRollingWindowIndex;

        public bool IsPresetsMode => Mode == PeriodSelectionMode.Presets;
        public bool IsDaysMode => Mode == PeriodSelectionMode.Days;
        public bool IsCustomMode => Mode == PeriodSelectionMode.CustomHours;

        public int RollingWindowHours =>
            SelectedRollingWindowIndex >= 0 && SelectedRollingWindowIndex < RollingWindowOptions.Count
                ? RollingWindowOptions[SelectedRollingWindowIndex].Hours
                : 0;

        public bool IsShiftedNextDay
        {
            get
            {
                if (Mode != PeriodSelectionMode.Presets) return false;
                string lbl = GetSelectedPresetLabel();
                return !string.IsNullOrEmpty(lbl) && lbl.Contains("[+1d]", StringComparison.Ordinal);
            }
        }

        public string PeriodSummaryBadge
        {
            get
            {
                if (Mode == PeriodSelectionMode.Presets)
                {
                    RefreshGroupsFromClock();
                    if (SelectedGroupIndex >= 0 && SelectedGroupIndex < _groups.Count)
                    {
                        var grp = _groups[SelectedGroupIndex];
                        string item = GetSelectedPresetLabel();
                        return grp.Name + ": " + item;
                    }
                }
                else if (Mode == PeriodSelectionMode.Days)
                {
                    string unit = SelectedDays == 1 ? "den" : SelectedDays <= 4 ? "dny" : "dní";
                    return string.Format(CultureInfo.GetCultureInfo("cs-CZ"), "Období: {0} {1} ({2} h)", SelectedDays, unit, SelectedDays * 24);
                }

                var (s, e) = ResolveRangeLocal();
                return "Vlastní: " + ForecastPeriodPresets.FormatRangePreview(s, e);
            }
        }

        public PeriodSelectorViewModel(Func<DateTime> clock = null)
        {
            _clock = clock ?? (() => DateTime.Now);
            DateTime now = _clock();
            _customStartLocal = new DateTime(now.Year, now.Month, now.Day, now.Hour, 0, 0);
            _customEndLocal = _customStartLocal.AddHours(24);
            RefreshGroupsFromClock(populateCollections: true);
        }

        public void ApplySettings(AppSettingsV2 settings)
        {
            if (settings == null) return;

            _isApplyingSettings = true;
            try
            {
                RefreshGroupsFromClock(populateCollections: true);

                int groupIndex = _groups.FindIndex(g =>
                    string.Equals(g.Name, settings.PresetGroupName, StringComparison.OrdinalIgnoreCase));
                SelectedGroupIndex = groupIndex >= 0 ? groupIndex : 0;
                RefreshGroupsFromClock(populateCollections: true);
                SelectedPresetIndex = Math.Clamp(settings.PresetItemIndex, 0,
                    Math.Max(0, _groups[SelectedGroupIndex].Items.Count - 1));

                int[] allowedDays = { 1, 2, 3, 5, 7 };
                SelectedDays = allowedDays.Contains(settings.ForecastDays)
                    ? settings.ForecastDays
                    : allowedDays.OrderBy(d => Math.Abs(d - settings.ForecastDays)).First();

                DateTime now = _clock();
                DateTime currentHour = new DateTime(now.Year, now.Month, now.Day, now.Hour, 0, 0);
                DateTime? savedStart = settings.CustomPeriodStartLocal;
                DateTime? savedEnd = settings.CustomPeriodEndLocal;

                if (savedStart.HasValue &&
                    savedStart.Value >= currentHour.AddHours(-24) &&
                    savedStart.Value <= currentHour.AddDays(10))
                {
                    CustomStartLocal = new DateTime(savedStart.Value.Year, savedStart.Value.Month, savedStart.Value.Day, savedStart.Value.Hour, 0, 0);
                    CustomEndLocal = (savedEnd.HasValue && savedEnd.Value > CustomStartLocal && savedEnd.Value <= CustomStartLocal.AddDays(10))
                        ? new DateTime(savedEnd.Value.Year, savedEnd.Value.Month, savedEnd.Value.Day, savedEnd.Value.Hour, 0, 0)
                        : CustomStartLocal.AddDays(Math.Clamp(settings.ForecastDays, 1, 7));
                }
                else
                {
                    double savedDurationH = (savedStart.HasValue && savedEnd.HasValue && savedEnd.Value > savedStart.Value)
                        ? Math.Clamp((savedEnd.Value - savedStart.Value).TotalHours, 6.0, 168.0)
                        : Math.Clamp(settings.ForecastDays, 1, 7) * 24.0;
                    CustomStartLocal = currentHour;
                    CustomEndLocal = currentHour.AddHours(Math.Round(savedDurationH));
                }

                int nearestRolling = 0;
                for (int i = 0; i < RollingWindowOptions.Count; i++)
                {
                    if (RollingWindowOptions[i].Hours == settings.RollingWindowHours)
                    {
                        nearestRolling = i;
                        break;
                    }
                }
                SelectedRollingWindowIndex = nearestRolling;

                Mode = settings.PeriodModeKey?.Equals("Days", StringComparison.OrdinalIgnoreCase) == true
                    ? PeriodSelectionMode.Days
                    : settings.PeriodModeKey?.Equals("Custom", StringComparison.OrdinalIgnoreCase) == true ||
                      settings.PeriodModeKey?.Equals("CustomHours", StringComparison.OrdinalIgnoreCase) == true
                        ? PeriodSelectionMode.CustomHours
                        : PeriodSelectionMode.Presets;
            }
            finally
            {
                _isApplyingSettings = false;
            }
        }

        public void SaveToSettings(AppSettingsV2 settings)
        {
            if (settings == null) return;

            settings.PeriodModeKey = Mode.ToString();
            settings.ForecastDays = Math.Clamp(SelectedDays, 1, 7);
            settings.PresetGroupName = _groups.Count > 0
                ? _groups[Math.Clamp(SelectedGroupIndex, 0, _groups.Count - 1)].Name
                : settings.PresetGroupName;
            settings.PresetItemIndex = SelectedPresetIndex;
            settings.RollingWindowHours = RollingWindowHours;
            settings.CustomPeriodStartLocal = CustomStartLocal;
            settings.CustomPeriodEndLocal = CustomEndLocal;
        }

        private void NotifySettingsChanged()
        {
            if (!_isApplyingSettings)
                SettingsChanged?.Invoke();
        }

        private void NotifyPeriodChanged()
        {
            if (!_isApplyingSettings)
                PeriodChanged?.Invoke();
        }

        public void RefreshGroupsFromClock(bool populateCollections = false)
        {
            DateTime now = _clock();
            _groups = ForecastPeriodPresets.GetGroups(now);

            // NEVER call PresetGroupNames.Clear() while an Avalonia ComboBox is bound to it
            // if the group names are already populated (clearing mid-SelectionChanged crashes Avalonia Popup).
            if (PresetGroupNames.Count != _groups.Count)
            {
                PresetGroupNames.Clear();
                foreach (var g in _groups) PresetGroupNames.Add(g.Name);
            }
            else
            {
                for (int i = 0; i < _groups.Count; i++)
                {
                    if (PresetGroupNames[i] != _groups[i].Name)
                        PresetGroupNames[i] = _groups[i].Name;
                }
            }

            int gi = Math.Clamp(SelectedGroupIndex, 0, Math.Max(0, _groups.Count - 1));
            var activeGrp = _groups[gi];
            if (populateCollections || ActiveGroupPresetLabels.Count != activeGrp.Items.Count)
            {
                ActiveGroupPresetLabels.Clear();
                foreach (var it in activeGrp.Items) ActiveGroupPresetLabels.Add(it.Label);
            }
            else
            {
                for (int i = 0; i < activeGrp.Items.Count; i++)
                {
                    if (ActiveGroupPresetLabels[i] != activeGrp.Items[i].Label)
                        ActiveGroupPresetLabels[i] = activeGrp.Items[i].Label;
                }
            }
        }

        public (DateTime StartLocal, DateTime ExclusiveEndLocal) ResolveRangeLocal()
        {
            DateTime now = _clock();
            if (Mode == PeriodSelectionMode.Presets)
            {
                RefreshGroupsFromClock();
                if (_groups.Count > 0)
                {
                    var grp = _groups[Math.Clamp(SelectedGroupIndex, 0, _groups.Count - 1)];
                    if (grp.Items.Count > 0)
                    {
                        var item = grp.Items[Math.Clamp(SelectedPresetIndex, 0, grp.Items.Count - 1)];
                        var r = item.RangeFactory(now);
                        return (r.Item1, r.Item2);
                    }
                }
            }
            else if (Mode == PeriodSelectionMode.Days)
            {
                DateTime start = new DateTime(now.Year, now.Month, now.Day, now.Hour, 0, 0);
                return (start, start.AddDays(Math.Clamp(SelectedDays, 1, 7)));
            }

            DateTime cs = new DateTime(CustomStartLocal.Year, CustomStartLocal.Month, CustomStartLocal.Day, CustomStartLocal.Hour, 0, 0);
            DateTime ce = new DateTime(CustomEndLocal.Year, CustomEndLocal.Month, CustomEndLocal.Day, CustomEndLocal.Hour, 0, 0);
            if (ce <= cs) ce = cs.AddHours(6);
            return (cs, ce);
        }

        public int ResolveForecastDays()
        {
            if (Mode == PeriodSelectionMode.Days) return Math.Clamp(SelectedDays, 1, 7);
            var (s, e) = ResolveRangeLocal();
            int days = (int)Math.Ceiling((e - _clock().Date).TotalDays) + 1;
            return Math.Clamp(days, 1, 7);
        }

        private string GetSelectedPresetLabel()
        {
            if (_groups == null || _groups.Count == 0) return "";
            var grp = _groups[Math.Clamp(SelectedGroupIndex, 0, _groups.Count - 1)];
            if (grp.Items.Count == 0) return "";
            return grp.Items[Math.Clamp(SelectedPresetIndex, 0, grp.Items.Count - 1)].Label;
        }

        [RelayCommand]
        public void SetMode(PeriodSelectionMode newMode)
        {
            Mode = newMode;
            NotifyPeriodChanged();
        }

        [RelayCommand]
        public void SelectDays(int days)
        {
            SelectedDays = Math.Clamp(days, 1, 7);
            Mode = PeriodSelectionMode.Days;
            NotifyPeriodChanged();
        }

        [RelayCommand]
        public void ApplyQuickCustomDuration(int hours)
        {
            int h = Math.Max(1, hours);
            CustomEndLocal = CustomStartLocal.AddHours(h);
            Mode = PeriodSelectionMode.CustomHours;
            NotifyPeriodChanged();
        }

        partial void OnModeChanged(PeriodSelectionMode value)
        {
            NotifySettingsChanged();
        }

        partial void OnSelectedDaysChanged(int value)
        {
            NotifySettingsChanged();
        }

        partial void OnCustomStartLocalChanged(DateTime value)
        {
            NotifyPeriodChanged();
            NotifySettingsChanged();
        }

        partial void OnCustomEndLocalChanged(DateTime value)
        {
            NotifyPeriodChanged();
            NotifySettingsChanged();
        }

        partial void OnSelectedGroupIndexChanged(int value)
        {
            int clamped = _groups.Count > 0 ? Math.Clamp(value, 0, _groups.Count - 1) : 0;
            if (clamped != value)
            {
                SelectedGroupIndex = clamped;
                return;
            }
            _selectedPresetIndex = 0;
            OnPropertyChanged(nameof(SelectedPresetIndex));
            RefreshGroupsFromClock(populateCollections: true);
            OnPropertyChanged(nameof(PeriodSummaryBadge));
            OnPropertyChanged(nameof(IsShiftedNextDay));
            NotifyPeriodChanged();
            NotifySettingsChanged();
        }

        partial void OnSelectedPresetIndexChanged(int value)
        {
            OnPropertyChanged(nameof(PeriodSummaryBadge));
            OnPropertyChanged(nameof(IsShiftedNextDay));
            NotifyPeriodChanged();
            NotifySettingsChanged();
        }

        partial void OnSelectedRollingWindowIndexChanged(int value)
        {
            RollingWindowChanged?.Invoke();
            NotifySettingsChanged();
        }
    }
}

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using MeteoBarbucha.Core.Infrastructure;
using MeteoBarbucha.Core.Services;
using MeteoBarbucha.Desktop.Infrastructure;
using MeteoBarbucha.Rendering;

namespace MeteoBarbucha.Desktop.ViewModels
{
    public partial class AlertsHydroViewModel : ObservableObject
    {
        public const string BasinAll = "Všechna povodí";
        public const string BasinSpaOnly = "Pouze zvýšené SPA (1.–3.)";

        private readonly CuzkTileCacheManager _tileCache;
        private readonly AppSettingsV2 _settings;
        private bool _isInitializing = true;

        public ObservableCollection<ChmiAlertItem> ActiveAlerts { get; } = new();
        public ObservableCollection<HydroStationObservation> ElevatedHydroStations { get; } = new();
        public ObservableCollection<HydroStationObservation> FilteredHydroStations { get; } = new();
        public ObservableCollection<string> BasinFilterOptions { get; } = new();

        public event Action DataUpdated;
        public event Action<string> StatusReported;

        [ObservableProperty] private string _summaryText = "Výstrahy ČHMÚ (SIVS) a Hydrologie (SPA 1–3) — stiskněte Načíst (F5)";
        [ObservableProperty] private int _spaAlertCount;
        [ObservableProperty] private string _selectedBasin = BasinAll;
        [ObservableProperty] private string _hydroSearchText = "";

        public ChmiAlertsFeed CurrentFeed { get; private set; }
        public List<HydroStationObservation> AllHydroStations { get; } = new();
        public CuzkTileCacheManager TileCache => _tileCache;

        public AlertsHydroViewModel(CuzkTileCacheManager tileCache, AppSettingsV2 settings = null)
        {
            _tileCache = tileCache ?? new CuzkTileCacheManager();
            _settings = settings;
            BasinFilterOptions.Add(BasinAll);
            BasinFilterOptions.Add(BasinSpaOnly);
            if (!string.IsNullOrWhiteSpace(_settings?.PreferredHydroBasin))
            {
                string pref = _settings.PreferredHydroBasin.Trim();
                if (!BasinFilterOptions.Contains(pref))
                    BasinFilterOptions.Add(pref);
                SelectedBasin = pref;
            }
            _isInitializing = false;
        }

        public void NotifyVisualRefresh() => DataUpdated?.Invoke();

        partial void OnSelectedBasinChanged(string value)
        {
            if (!_isInitializing && _settings != null && !string.IsNullOrWhiteSpace(value))
            {
                _settings.PreferredHydroBasin = value;
                SettingsManager.Save(_settings);
            }
            ApplyHydroFilter();
            DataUpdated?.Invoke();
        }

        partial void OnHydroSearchTextChanged(string value)
        {
            ApplyHydroFilter();
            DataUpdated?.Invoke();
        }

        public async Task FetchAsync(CancellationToken ct = default)
        {
            StatusReported?.Invoke("Stahuji výstrahy SIVS CAP XML a vodní stavy ČHMÚ...");
            var alertsTask = ChmiAlertsHydroService.FetchActiveAlertsAsync(ct);
            var hydroTask = ChmiAlertsHydroService.FetchHydroStationsAsync(ct);

            await Task.WhenAll(alertsTask, hydroTask);

            CurrentFeed = alertsTask.Result;
            ActiveAlerts.Clear();
            if (CurrentFeed?.ActiveAlerts != null)
            {
                foreach (var a in CurrentFeed.ActiveAlerts.OrderByDescending(x => x.AwarenessLevel).ThenByDescending(x => x.Severity))
                    ActiveAlerts.Add(a);
            }

            AllHydroStations.Clear();
            ElevatedHydroStations.Clear();
            if (hydroTask.Result != null)
            {
                AllHydroStations.AddRange(hydroTask.Result);
                foreach (var h in AllHydroStations.Where(s => s.SpaLevel >= 1).OrderByDescending(s => s.SpaLevel).ThenBy(s => s.RiverName).ThenBy(s => s.StationName))
                    ElevatedHydroStations.Add(h);
            }

            RebuildBasinOptions();
            ApplyHydroFilter();

            SpaAlertCount = ElevatedHydroStations.Count;
            SummaryText = $"{CurrentFeed?.SummaryCs ?? "Výstrahy nedostupné"} • Hydro: {AllHydroStations.Count} stanic (SPA ≥ 1: {SpaAlertCount})";
            StatusReported?.Invoke(SummaryText);
            DataUpdated?.Invoke();
        }

        private void RebuildBasinOptions()
        {
            string prev = SelectedBasin;
            var orderedBasins = AllHydroStations
                .Select(s => string.IsNullOrWhiteSpace(s.BasinName) ? "Ostatní toky" : s.BasinName)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(b => b, StringComparer.Create(ColorRamps.CzCulture, true))
                .ToList();

            BasinFilterOptions.Clear();
            BasinFilterOptions.Add(BasinAll);
            BasinFilterOptions.Add(BasinSpaOnly);
            foreach (var b in orderedBasins)
                BasinFilterOptions.Add(b);

            if (!BasinFilterOptions.Contains(prev))
                SelectedBasin = BasinAll;
        }

        public void ApplyHydroFilter()
        {
            FilteredHydroStations.Clear();
            string basin = string.IsNullOrWhiteSpace(SelectedBasin) ? BasinAll : SelectedBasin;
            string q = (HydroSearchText ?? "").Trim();

            IEnumerable<HydroStationObservation> query = AllHydroStations;

            if (string.Equals(basin, BasinSpaOnly, StringComparison.OrdinalIgnoreCase))
            {
                query = query.Where(s => s.SpaLevel >= 1);
            }
            else if (!string.Equals(basin, BasinAll, StringComparison.OrdinalIgnoreCase))
            {
                query = query.Where(s => string.Equals(
                    string.IsNullOrWhiteSpace(s.BasinName) ? "Ostatní toky" : s.BasinName,
                    basin,
                    StringComparison.OrdinalIgnoreCase));
            }

            if (!string.IsNullOrEmpty(q))
            {
                query = query.Where(s =>
                    (s.StationName != null && s.StationName.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0) ||
                    (s.RiverName != null && s.RiverName.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0) ||
                    (s.BasinName != null && s.BasinName.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0));
            }

            foreach (var h in query
                .OrderByDescending(s => s.SpaLevel)
                .ThenBy(s => s.RiverName, StringComparer.Create(ColorRamps.CzCulture, true))
                .ThenBy(s => s.StationName, StringComparer.Create(ColorRamps.CzCulture, true)))
            {
                FilteredHydroStations.Add(h);
            }
        }
    }
}

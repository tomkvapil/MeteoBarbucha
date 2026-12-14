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
        private readonly CuzkTileCacheManager _tileCache;

        public ObservableCollection<ChmiAlertItem> ActiveAlerts { get; } = new();
        public ObservableCollection<HydroStationObservation> ElevatedHydroStations { get; } = new();

        public event Action DataUpdated;
        public event Action<string> StatusReported;

        [ObservableProperty] private string _summaryText = "Výstrahy ČHMÚ (SIVS) a Hydrologie (SPA 1–3) — stiskněte Načíst (F5)";
        [ObservableProperty] private int _spaAlertCount;

        public ChmiAlertsFeed CurrentFeed { get; private set; }
        public List<HydroStationObservation> AllHydroStations { get; } = new();
        public CuzkTileCacheManager TileCache => _tileCache;

        public AlertsHydroViewModel(CuzkTileCacheManager tileCache)
        {
            _tileCache = tileCache ?? new CuzkTileCacheManager();
        }

        public async Task FetchAsync(CancellationToken ct = default)
        {
            StatusReported?.Invoke("Stahuji výstrahy SIVS CAP XML a vodní stavy ČHMÚ...");
            var tilesTask = _tileCache.EnsureCzechiaTilesAsync(CuzkMapStyle.GrayDesaturated, 8, ct);
            var alertsTask = ChmiAlertsHydroService.FetchActiveAlertsAsync(ct);
            var hydroTask = ChmiAlertsHydroService.FetchHydroStationsAsync(ct);

            await Task.WhenAll(tilesTask, alertsTask, hydroTask).ConfigureAwait(false);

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
                foreach (var h in AllHydroStations.Where(s => s.SpaLevel >= 1).OrderByDescending(s => s.SpaLevel).ThenBy(s => s.RiverName))
                    ElevatedHydroStations.Add(h);
                if (ElevatedHydroStations.Count == 0)
                {
                    foreach (var h in AllHydroStations.Take(25))
                        ElevatedHydroStations.Add(h);
                }
            }

            SpaAlertCount = AllHydroStations.Count(s => s.SpaLevel >= 1);
            SummaryText = $"{CurrentFeed?.SummaryCs ?? "Výstrahy nedostupné"} • Hydro: {AllHydroStations.Count} stanic (SPA ≥ 1: {SpaAlertCount})";
            StatusReported?.Invoke(SummaryText);
            DataUpdated?.Invoke();
        }
    }
}

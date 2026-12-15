using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using MeteoBarbucha.Core.Infrastructure;
using MeteoBarbucha.Core.Models;
using MeteoBarbucha.Core.Physics;
using MeteoBarbucha.Core.Services;
using MeteoBarbucha.Rendering;

namespace MeteoBarbucha.Desktop.ViewModels
{
    public sealed class StationRowItem
    {
        public string Name { get; set; }
        public string Region { get; set; }
        public string Elevation { get; set; }
        public string CurrentValue { get; set; }
        public string ObservedAt { get; set; }
    }

    public partial class StationsDiagnosticsViewModel : ObservableObject
    {
        private readonly Func<ChmiVerificationSummary> _verificationProvider;

        /// <summary>
        /// Marshals ObservableCollection mutations (LogLines, Stations) safely onto the Avalonia UI thread.
        /// </summary>
        public Action<Action> UiThreadInvoker { get; set; } = a => a();

        public ObservableCollection<StationRowItem> Stations { get; } = new();
        public ObservableCollection<ModelVerificationStats> VerificationLeaderboard { get; } = new();
        public ObservableCollection<string> LogLines { get; } = new();

        public event Action DataUpdated;
        public event Action<string> StatusReported;
        public event Action<string, bool> ChmiStatusUpdated;

        [ObservableProperty] private string _transportSummary = "ČHMÚ transport: čeká na ověření";
        [ObservableProperty] private string _lastErrorSummary = "Žádné síťové chyby";
        [ObservableProperty] private string _logFilter = "";
        [ObservableProperty] private CzechWeatherParameter _stationParameter = CzechWeatherParameter.Temperature2mMax;

        public StationsDiagnosticsViewModel(Func<ChmiVerificationSummary> verificationProvider = null)
        {
            _verificationProvider = verificationProvider;
            AppLogger.LogEntryWritten += _ => UiThreadInvoker?.Invoke(RefreshLogs);
            RefreshLogs();
        }

        public async Task FetchAsync(CancellationToken ct = default)
        {
            StatusReported?.Invoke("Ověřuji připojení a stahuji aktuální stanice ČHMÚ OpenData...");
            try
            {
                var list = await ChmiOpenDataService.FetchObservationsAsync(
                    StationParameter,
                    msg => AppLogger.Info("[Diagnostika ČHMÚ] " + msg),
                    ct,
                    forceRefresh: true);

                var rows = list
                    .OrderBy(s => s.RegionCode)
                    .ThenBy(s => s.Name)
                    .Select(st => new StationRowItem
                    {
                        Name = st.Name,
                        Region = st.RegionCode ?? "—",
                        Elevation = ColorRamps.FormatCz(st.Elevation, "0") + " m",
                        CurrentValue = st.CurrentValue.HasValue ? ColorRamps.FormatCz(st.CurrentValue.Value, "0.0") : "—",
                        ObservedAt = st.ObservedAtLocal > DateTime.MinValue ? st.ObservedAtLocal.ToString("dd.MM. HH:mm", ColorRamps.CzCulture) : "—"
                    })
                    .ToList();

                bool ok = rows.Count > 0;
                string transport = ok
                    ? $"ČHMÚ OpenData ONLINE • {rows.Count} stanic • transport: {ChmiOpenDataService.LastTransportUsed ?? "přímé"}"
                    : "ČHMÚ OpenData nedostupné";
                string errText = string.IsNullOrWhiteSpace(ChmiOpenDataService.LastErrorSummary)
                    ? "Bez chyb (HTTP 200 OK)"
                    : ChmiOpenDataService.LastErrorSummary;

                UiThreadInvoker?.Invoke(() =>
                {
                    Stations.Clear();
                    foreach (var r in rows) Stations.Add(r);
                    TransportSummary = transport;
                    LastErrorSummary = errText;
                    RefreshVerification();
                    RefreshLogs();
                    DataUpdated?.Invoke();
                });

                ChmiStatusUpdated?.Invoke(ok ? $"ČHMÚ Live ({rows.Count} st.)" : "ČHMÚ nedostupné", ok);
                StatusReported?.Invoke(transport);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                string detail = HttpNetworkHelper.FormatDetailedError(ex);
                AppLogger.Error("[Diagnostika ČHMÚ] " + detail);
                UiThreadInvoker?.Invoke(() =>
                {
                    LastErrorSummary = detail;
                    TransportSummary = "ČHMÚ OpenData: chyba spojení";
                    RefreshVerification();
                    RefreshLogs();
                    DataUpdated?.Invoke();
                });
                ChmiStatusUpdated?.Invoke("ČHMÚ nedostupné (viz Log)", false);
            }
        }

        public void RefreshVerification()
        {
            VerificationLeaderboard.Clear();
            var summary = _verificationProvider?.Invoke();
            if (summary?.ByModel != null)
            {
                foreach (var st in summary.ByModel.Values.OrderBy(x => x.Mae))
                    VerificationLeaderboard.Add(st);
            }
        }

        public void RefreshLogs()
        {
            var entries = AppLogger.GetRecentEntries();
            string flt = (LogFilter ?? "").Trim();
            LogLines.Clear();
            for (int i = entries.Count - 1; i >= 0; i--)
            {
                if (!string.IsNullOrEmpty(flt) && !entries[i].Contains(flt, StringComparison.OrdinalIgnoreCase))
                    continue;
                LogLines.Add(entries[i]);
            }
            DataUpdated?.Invoke();
        }
    }
}

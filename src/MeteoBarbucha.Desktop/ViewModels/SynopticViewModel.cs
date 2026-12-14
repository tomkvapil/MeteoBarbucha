using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MeteoBarbucha.Core.Infrastructure;
using MeteoBarbucha.Core.Services;
using SkiaSharp;

namespace MeteoBarbucha.Desktop.ViewModels
{
    public sealed class SynopticCardData
    {
        public string ServiceId { get; set; }
        public string ServiceName { get; set; }
        public string Tag { get; set; }
        public SKBitmap Bitmap { get; set; }
    }

    public partial class SynopticServiceToggle : ObservableObject
    {
        public SynopticServiceInfo Info { get; }
        public string Id => Info.Id;
        public string ShortName => Info.ShortName;
        [ObservableProperty] private bool _isSelected;

        public SynopticServiceToggle(SynopticServiceInfo info, bool selected)
        {
            Info = info;
            _isSelected = selected;
        }
    }

    public partial class SynopticViewModel : ObservableObject, IDisposable
    {
        private readonly Dictionary<string, SKBitmap> _imageCache = new(StringComparer.OrdinalIgnoreCase);

        public ObservableCollection<SynopticServiceToggle> Services { get; } = new();
        public ObservableCollection<SynopticTextBulletin> Bulletins { get; } = new();
        public List<SynopticCardData> ActiveCards { get; } = new();

        public event Action DataUpdated;
        public event Action<string> StatusReported;
        public event Action<int, string, string> TimelineUpdated;

        [ObservableProperty] private bool _isAnalysisMode = true;
        [ObservableProperty] private bool _isBulletinPanelOpen = true;
        [ObservableProperty] private int _selectedBulletinIndex;
        [ObservableProperty] private string _bulletinTitle = "Synoptická situace ČHMÚ";
        [ObservableProperty] private string _bulletinMeta = "";
        [ObservableProperty] private string _bulletinBody = "Vyberte bulletin a stiskněte Načíst (F5) pro zobrazení oficiální textové synoptické situace.";
        [ObservableProperty] private int _timelineIndex;

        public SynopticCatalog Catalog { get; private set; }
        public List<DateTime> DistinctValidTimesUtc { get; } = new();

        public SynopticViewModel()
        {
            foreach (var s in SynopticChartsService.SupportedServices)
            {
                bool on = s.Id == "chmi" || s.Id == "dwd_eu" || s.Id == "ukmo";
                Services.Add(new SynopticServiceToggle(s, on));
            }
            foreach (var b in SynopticChartsService.BulletinDescriptors)
                Bulletins.Add(b);
        }

        [RelayCommand]
        public void SetMode(bool analysisMode)
        {
            IsAnalysisMode = analysisMode;
            TimelineIndex = 0;
            _ = RebuildActiveCardsAsync();
        }

        [RelayCommand]
        public void ToggleBulletinPanel()
        {
            IsBulletinPanelOpen = !IsBulletinPanelOpen;
            DataUpdated?.Invoke();
        }

        public async Task FetchAsync(CancellationToken ct = default)
        {
            StatusReported?.Invoke("Stahuji synoptické mapy (ČHMÚ, DWD, Met Office, KNMI, Met Éireann)...");
            Catalog = await SynopticChartsService.FetchCatalogAsync(false, msg => AppLogger.Info("[Synoptika] " + msg), ct).ConfigureAwait(false);

            await LoadSelectedBulletinAsync(ct).ConfigureAwait(false);
            await RebuildActiveCardsAsync(ct).ConfigureAwait(false);

            int total = (Catalog?.Analyses.Count ?? 0) + (Catalog?.Forecasts.Count ?? 0);
            StatusReported?.Invoke($"Synoptika načtena: {total} map z 5 evropských služeb");
        }

        public async Task LoadSelectedBulletinAsync(CancellationToken ct = default)
        {
            if (SelectedBulletinIndex < 0 || SelectedBulletinIndex >= Bulletins.Count) return;
            var desc = Bulletins[SelectedBulletinIndex];
            try
            {
                var b = await SynopticChartsService.FetchTextBulletinAsync(desc.Id, false, ct).ConfigureAwait(false);
                if (b != null)
                {
                    BulletinTitle = b.Title ?? desc.SelectorLabel;
                    BulletinMeta = string.Join(" • ", new[] { b.AuthorOrSource, b.IssuedLabel }.Where(x => !string.IsNullOrWhiteSpace(x)));
                    BulletinBody = string.IsNullOrWhiteSpace(b.Error) ? (b.BodyText ?? "(prázdný text)") : ("Chyba načtení: " + b.Error);
                }
            }
            catch (Exception ex)
            {
                BulletinBody = "Chyba načtení bulletinu: " + HttpNetworkHelper.FormatDetailedError(ex);
            }
            DataUpdated?.Invoke();
        }

        public async Task RebuildActiveCardsAsync(CancellationToken ct = default)
        {
            ActiveCards.Clear();
            DistinctValidTimesUtc.Clear();

            if (Catalog == null)
            {
                DataUpdated?.Invoke();
                return;
            }

            var pool = IsAnalysisMode ? Catalog.Analyses : Catalog.Forecasts;
            var enabledIds = new HashSet<string>(Services.Where(s => s.IsSelected).Select(s => s.Id), StringComparer.OrdinalIgnoreCase);

            var filtered = pool.Where(c => enabledIds.Contains(c.ServiceId)).ToList();
            var times = filtered.Select(c => c.ValidUtc).Distinct().OrderBy(t => t).ToList();
            DistinctValidTimesUtc.AddRange(times);

            DateTime? targetTime = null;
            if (DistinctValidTimesUtc.Count > 0)
            {
                int idx = Math.Clamp(TimelineIndex, 0, DistinctValidTimesUtc.Count - 1);
                targetTime = DistinctValidTimesUtc[idx];
            }

            foreach (var svc in Services.Where(s => s.IsSelected))
            {
                var svcItems = filtered.Where(c => string.Equals(c.ServiceId, svc.Id, StringComparison.OrdinalIgnoreCase)).ToList();
                if (svcItems.Count == 0) continue;

                SynopticChartItem pick = targetTime.HasValue
                    ? svcItems.OrderBy(c => Math.Abs((c.ValidUtc - targetTime.Value).TotalMinutes)).First()
                    : svcItems[0];

                SKBitmap bmp = await LoadBitmapCachedAsync(pick.ImageUrl, ct).ConfigureAwait(false);
                ActiveCards.Add(new SynopticCardData
                {
                    ServiceId = svc.Id,
                    ServiceName = pick.ServiceName ?? svc.Info.DisplayName,
                    Tag = pick.FormatShortTag(),
                    Bitmap = bmp
                });
            }

            int steps = Math.Max(1, DistinctValidTimesUtc.Count);
            string label = targetTime.HasValue ? targetTime.Value.ToLocalTime().ToString("dd.MM. HH:mm") : "—";
            TimelineUpdated?.Invoke(steps, IsAnalysisMode ? "Synoptická analýza" : "Synoptická předpověď", label);
            DataUpdated?.Invoke();
        }

        public void SetTimelineStep(int idx)
        {
            TimelineIndex = Math.Max(0, idx);
            _ = RebuildActiveCardsAsync();
        }

        private async Task<SKBitmap> LoadBitmapCachedAsync(string url, CancellationToken ct)
        {
            if (string.IsNullOrEmpty(url)) return null;
            lock (_imageCache)
            {
                if (_imageCache.TryGetValue(url, out var cached) && cached != null && cached.Handle != IntPtr.Zero)
                    return cached;
            }
            try
            {
                byte[] bytes = await SynopticChartsService.DownloadChartImageBytesAsync(url, ct).ConfigureAwait(false);
                if (bytes == null || bytes.Length < 100) return null;
                var bmp = SKBitmap.Decode(bytes);
                if (bmp != null)
                {
                    lock (_imageCache) _imageCache[url] = bmp;
                }
                return bmp;
            }
            catch (Exception ex)
            {
                AppLogger.Warn("[Synoptika obrázek] " + ex.Message);
                return null;
            }
        }

        public void Dispose()
        {
            lock (_imageCache)
            {
                foreach (var bmp in _imageCache.Values)
                {
                    try { bmp?.Dispose(); } catch { }
                }
                _imageCache.Clear();
            }
        }
    }
}

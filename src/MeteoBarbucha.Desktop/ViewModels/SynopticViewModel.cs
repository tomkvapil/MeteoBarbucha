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
                bool on = s.Id == SynopticChartsService.ChmiId
                    || s.Id == SynopticChartsService.DwdEuropeId
                    || s.Id == SynopticChartsService.UkmoId;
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

        [RelayCommand]
        public void ClearServiceSelection()
        {
            foreach (var s in Services)
                s.IsSelected = false;
            ActiveCards.Clear();
            StatusReported?.Invoke("Výběr synoptických služeb zrušen — zaškrtněte alespoň jednu službu.");
            DataUpdated?.Invoke();
        }

        public async Task FetchAsync(CancellationToken ct = default)
        {
            StatusReported?.Invoke("Stahuji synoptické mapy (ČHMÚ, DWD, Met Office, KNMI, Met Éireann)...");
            Catalog = await SynopticChartsService.FetchCatalogAsync(false, msg => AppLogger.Info("[Synoptika] " + msg), ct);

            await LoadSelectedBulletinAsync(ct);
            await RebuildActiveCardsAsync(ct);

            int total = (Catalog?.Analyses.Count ?? 0) + (Catalog?.Forecasts.Count ?? 0);
            StatusReported?.Invoke($"Synoptika načtena: {total} map z 5 evropských služeb");
        }

        public async Task LoadSelectedBulletinAsync(CancellationToken ct = default)
        {
            if (SelectedBulletinIndex < 0 || SelectedBulletinIndex >= Bulletins.Count) return;
            var desc = Bulletins[SelectedBulletinIndex];
            try
            {
                var b = await SynopticChartsService.FetchTextBulletinAsync(desc.Id, false, ct);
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

                SKBitmap bmp = await LoadBitmapCachedAsync(pick.ImageUrl, ct);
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
                var raw = SKBitmap.Decode(bytes);
                if (raw != null)
                {
                    var bmp = PrepareDisplayBitmap(raw, maxDimension: 1800);
                    lock (_imageCache) _imageCache[url] = bmp;
                    return bmp;
                }
                return null;
            }
            catch (Exception ex)
            {
                AppLogger.Warn("[Synoptika obrázek] " + ex.Message);
                return null;
            }
        }

        /// <summary>
        /// Downscales huge synoptic PNGs (e.g. DWD 3308x2339 = 31 MB uncompressed) once at decode time
        /// to a crisp max-1800px display bitmap so scrolling 6 simultaneous maps stays smooth at 60+ FPS.
        /// </summary>
        public static SKBitmap PrepareDisplayBitmap(SKBitmap raw, int maxDimension = 1800)
        {
            if (raw == null || raw.Width <= 0 || raw.Height <= 0)
                return raw;

            int longest = Math.Max(raw.Width, raw.Height);
            if (longest <= maxDimension)
                return raw;

            double scale = (double)maxDimension / longest;
            int targetW = Math.Max(1, (int)Math.Round(raw.Width * scale));
            int targetH = Math.Max(1, (int)Math.Round(raw.Height * scale));

            var info = new SKImageInfo(targetW, targetH, SKColorType.Bgra8888, SKAlphaType.Premul);
            var resized = new SKBitmap(info);
            using (var canvas = new SKCanvas(resized))
            using (var srcImg = SKImage.FromBitmap(raw))
            {
                canvas.Clear(SKColors.White);
                if (srcImg != null)
                {
                    var sampling = new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear);
                    canvas.DrawImage(srcImg, new SKRect(0, 0, targetW, targetH), sampling);
                }
            }
            raw.Dispose();
            return resized;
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

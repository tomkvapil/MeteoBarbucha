using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MeteoBarbucha.Core.Infrastructure;
using MeteoBarbucha.Core.Services;
using MeteoBarbucha.Desktop.Infrastructure;
using MeteoBarbucha.Rendering;
using SkiaSharp;

namespace MeteoBarbucha.Desktop.ViewModels
{
    public enum RadarSourceMode
    {
        CentralEuropeRainViewer = 0,
        CzechChmiCzrad = 1
    }

    public partial class RadarViewModel : ObservableObject, IDisposable
    {
        private readonly CuzkTileCacheManager _cuzkTileCache;
        private readonly object _bmpLock = new();
        private readonly Dictionary<(int Z, int X, int Y), SKBitmap> _ceBasemapTiles = new();
        private readonly Dictionary<(int Z, int X, int Y), SKBitmap> _rvTiles = new();
        private SKBitmap _chmiFrameBitmap;
        private CancellationTokenSource _stepCts;

        public event Action DataUpdated;
        public event Action<string> StatusReported;
        public event Action<int, string, string> TimelineUpdated;

        [ObservableProperty] private RadarSourceMode _sourceMode = RadarSourceMode.CentralEuropeRainViewer;
        [ObservableProperty] private ChmiRadarProduct _chmiProduct = ChmiRadarProduct.MaxZ;
        [ObservableProperty] private CuzkMapStyle _cuzkStyle = CuzkMapStyle.GrayDesaturated;
        [ObservableProperty] private int _frameIndex;
        [ObservableProperty] private string _currentFrameLabel = "Radar připraven — stiskněte Načíst (F5)";

        public RainViewerCatalog RvCatalog { get; private set; }
        public List<RainViewerFrame> RvFrames { get; } = new();
        public List<ChmiRadarFrame> ChmiFrames { get; } = new();
        public CuzkTileCacheManager CuzkTileCache => _cuzkTileCache;

        public RadarViewModel(CuzkTileCacheManager cuzkTileCache = null)
        {
            _cuzkTileCache = cuzkTileCache ?? new CuzkTileCacheManager();
        }

        public IReadOnlyDictionary<(int Z, int X, int Y), SKBitmap> GetCentralEuropeBasemapSnapshot()
        {
            lock (_bmpLock) return new Dictionary<(int Z, int X, int Y), SKBitmap>(_ceBasemapTiles);
        }

        public IReadOnlyDictionary<(int Z, int X, int Y), SKBitmap> GetRainViewerTilesSnapshot()
        {
            lock (_bmpLock) return new Dictionary<(int Z, int X, int Y), SKBitmap>(_rvTiles);
        }

        public SKBitmap CurrentChmiBitmap
        {
            get { lock (_bmpLock) return _chmiFrameBitmap; }
        }

        [RelayCommand]
        public void SetSourceMode(RadarSourceMode mode)
        {
            SourceMode = mode;
            FrameIndex = 0;
            DataUpdated?.Invoke();
        }

        public async Task EnsureCentralEuropeBasemapAsync(CancellationToken ct = default)
        {
            bool alreadyLoaded;
            lock (_bmpLock) alreadyLoaded = _ceBasemapTiles.Count >= 12;
            if (alreadyLoaded) return;

            var coords = new List<(int Z, int X, int Y)>();
            for (int x = 32; x <= 36; x++)
                for (int y = 20; y <= 22; y++)
                    coords.Add((6, x, y));

            await Task.WhenAll(coords.Select(async c =>
            {
                try
                {
                    byte[] bytes = await RadarService.FetchCentralEuropeBasemapTileAsync(c.Z, c.X, c.Y, ct).ConfigureAwait(false);
                    if (bytes != null && bytes.Length > 400)
                    {
                        var bmp = SKBitmap.Decode(bytes);
                        if (bmp != null)
                        {
                            lock (_bmpLock)
                            {
                                if (_ceBasemapTiles.TryGetValue(c, out var old)) { try { old?.Dispose(); } catch { } }
                                _ceBasemapTiles[c] = bmp;
                            }
                        }
                    }
                }
                catch { }
            })).ConfigureAwait(false);
        }

        public async Task FetchAsync(CancellationToken ct = default)
        {
            if (SourceMode == RadarSourceMode.CentralEuropeRainViewer)
            {
                StatusReported?.Invoke("Stahuji mapový podklad a radar Střední Evropy (RainViewer)...");
                var basemapTask = EnsureCentralEuropeBasemapAsync(ct);
                var catalogTask = RadarService.FetchCentralEuropeCatalogAsync(ct);
                await Task.WhenAll(basemapTask, catalogTask).ConfigureAwait(false);

                RvCatalog = catalogTask.Result;
                RvFrames.Clear();
                if (RvCatalog != null) RvFrames.AddRange(RvCatalog.AllFrames);

                if (RvFrames.Count > 0)
                {
                    FrameIndex = RvFrames.Count - 1;
                    await LoadRainViewerFrameAsync(FrameIndex, ct).ConfigureAwait(false);
                    TimelineUpdated?.Invoke(RvFrames.Count, "Radar Střední Evropa (RainViewer)", RvFrames[FrameIndex].DisplayTimeCs);
                    StatusReported?.Invoke($"Radar Střední Evropa: {RvFrames.Count} snímků");
                }
                else
                {
                    CurrentFrameLabel = "Radar RainViewer je dočasně nedostupný.";
                    StatusReported?.Invoke(CurrentFrameLabel);
                }
            }
            else
            {
                StatusReported?.Invoke("Stahuji podklad ČÚZK a detailní radar ČR (ČHMÚ CZRAD)...");
                var cuzkTask = _cuzkTileCache.EnsureCzechiaTilesAsync(CuzkStyle, 8, ct);
                var framesTask = RadarService.FetchChmiRadarFramesAsync(ChmiProduct, 12, ct);
                await Task.WhenAll(cuzkTask, framesTask).ConfigureAwait(false);

                var list = framesTask.Result;
                ChmiFrames.Clear();
                if (list != null) ChmiFrames.AddRange(list);

                if (ChmiFrames.Count > 0)
                {
                    FrameIndex = ChmiFrames.Count - 1;
                    await LoadChmiFrameAsync(FrameIndex, ct).ConfigureAwait(false);
                    TimelineUpdated?.Invoke(ChmiFrames.Count, "ČHMÚ CZRAD — " + RadarService.GetChmiProductDisplayNameCs(ChmiProduct), ChmiFrames[FrameIndex].DisplayLabelCs);
                    StatusReported?.Invoke($"ČHMÚ CZRAD: {ChmiFrames.Count} snímků ({RadarService.GetChmiProductDisplayNameCs(ChmiProduct)})");
                }
                else
                {
                    CurrentFrameLabel = "ČHMÚ CZRAD nevrátil snímky: " + (RadarService.LastErrorSummary ?? "");
                    StatusReported?.Invoke(CurrentFrameLabel);
                }
            }

            DataUpdated?.Invoke();
        }

        public void SetTimelineStep(int index)
        {
            FrameIndex = Math.Max(0, index);
            var prev = Interlocked.Exchange(ref _stepCts, new CancellationTokenSource());
            if (prev != null) { try { prev.Cancel(); prev.Dispose(); } catch { } }
            var ct = _stepCts.Token;

            _ = Task.Run(async () =>
            {
                try
                {
                    if (SourceMode == RadarSourceMode.CentralEuropeRainViewer)
                        await LoadRainViewerFrameAsync(FrameIndex, ct).ConfigureAwait(false);
                    else
                        await LoadChmiFrameAsync(FrameIndex, ct).ConfigureAwait(false);
                    if (!ct.IsCancellationRequested)
                        DataUpdated?.Invoke();
                }
                catch (OperationCanceledException) { }
            }, ct);
        }

        private async Task LoadRainViewerFrameAsync(int idx, CancellationToken ct)
        {
            if (RvFrames.Count == 0) return;
            var frame = RvFrames[Math.Clamp(idx, 0, RvFrames.Count - 1)];
            CurrentFrameLabel = frame.DisplayTimeCs;

            var coords = new List<(int Z, int X, int Y)>();
            for (int x = 32; x <= 36; x++)
                for (int y = 20; y <= 22; y++)
                    coords.Add((6, x, y));

            var results = new Dictionary<(int Z, int X, int Y), SKBitmap>();
            await Task.WhenAll(coords.Select(async c =>
            {
                try
                {
                    byte[] bytes = await RadarService.FetchRainViewerTileAsync(frame, c.Z, c.X, c.Y, ct).ConfigureAwait(false);
                    if (bytes != null && bytes.Length > 80)
                    {
                        var bmp = SKBitmap.Decode(bytes);
                        if (bmp != null) lock (results) results[c] = bmp;
                    }
                }
                catch { }
            })).ConfigureAwait(false);

            if (ct.IsCancellationRequested)
            {
                foreach (var b in results.Values) { try { b?.Dispose(); } catch { } }
                return;
            }

            List<SKBitmap> old;
            lock (_bmpLock)
            {
                old = _rvTiles.Values.ToList();
                _rvTiles.Clear();
                foreach (var kv in results) _rvTiles[kv.Key] = kv.Value;
            }
            foreach (var b in old) { try { b?.Dispose(); } catch { } }
        }

        private async Task LoadChmiFrameAsync(int idx, CancellationToken ct)
        {
            if (ChmiFrames.Count == 0) return;
            var frame = ChmiFrames[Math.Clamp(idx, 0, ChmiFrames.Count - 1)];
            CurrentFrameLabel = RadarService.GetChmiProductDisplayNameCs(ChmiProduct) + " • " + frame.DisplayLabelCs;

            try
            {
                byte[] bytes = await RadarService.FetchChmiRadarImageAsync(frame, ct).ConfigureAwait(false);
                if (ct.IsCancellationRequested) return;
                if (bytes != null && bytes.Length > 100)
                {
                    var bmp = SKBitmap.Decode(bytes);
                    SKBitmap prev;
                    lock (_bmpLock) { prev = _chmiFrameBitmap; _chmiFrameBitmap = bmp; }
                    try { prev?.Dispose(); } catch { }
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                AppLogger.Warn("[Radar ČHMÚ] " + ex.Message);
            }
        }

        public void Dispose()
        {
            var cts = Interlocked.Exchange(ref _stepCts, null);
            if (cts != null) { try { cts.Cancel(); cts.Dispose(); } catch { } }
            lock (_bmpLock)
            {
                foreach (var b in _ceBasemapTiles.Values) { try { b?.Dispose(); } catch { } }
                _ceBasemapTiles.Clear();
                foreach (var b in _rvTiles.Values) { try { b?.Dispose(); } catch { } }
                _rvTiles.Clear();
                try { _chmiFrameBitmap?.Dispose(); } catch { }
                _chmiFrameBitmap = null;
            }
        }
    }
}

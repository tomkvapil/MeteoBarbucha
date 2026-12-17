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
        private int _requestGeneration;
        private bool _disposed;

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

        public void RenderFrame(Action<
            IReadOnlyDictionary<(int Z, int X, int Y), SKBitmap>,
            IReadOnlyDictionary<(int Z, int X, int Y), SKBitmap>,
            SKBitmap,
            string,
            RadarSourceMode,
            CuzkMapStyle> render)
        {
            if (render == null) return;

            // All SKBitmap owners are protected for the full synchronous draw. Swap/clear
            // operations use the same lock, so the renderer cannot race a Dispose().
            lock (_bmpLock)
            {
                if (!_disposed)
                    render(_rvTiles, _ceBasemapTiles, _chmiFrameBitmap, CurrentFrameLabel, SourceMode, CuzkStyle);
            }
        }

        private int BeginRequest()
        {
            lock (_bmpLock)
            {
                if (_disposed) return -1;
                return ++_requestGeneration;
            }
        }

        private bool IsCurrentRequest(int generation)
        {
            lock (_bmpLock)
                return !_disposed && generation >= 0 && generation == _requestGeneration;
        }

        public void NotifyVisualRefresh() => DataUpdated?.Invoke();

        [RelayCommand]
        public void SetSourceMode(RadarSourceMode mode)
        {
            BeginRequest();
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
                                if (_disposed)
                                {
                                    bmp.Dispose();
                                    return;
                                }

                                if (_ceBasemapTiles.TryGetValue(c, out var old))
                                    old?.Dispose();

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
            int generation = BeginRequest();
            if (generation < 0) return;

            RadarSourceMode sourceMode = SourceMode;
            ChmiRadarProduct chmiProduct = ChmiProduct;

            try
            {
                if (sourceMode == RadarSourceMode.CentralEuropeRainViewer)
                {
                    StatusReported?.Invoke("Stahuji radar Střední Evropy (RainViewer)...");
                    var catalog = await RadarService.FetchCentralEuropeCatalogAsync(ct);
                    if (!IsCurrentRequest(generation) || ct.IsCancellationRequested) return;

                    var frames = catalog?.AllFrames?.ToList() ?? new List<RainViewerFrame>();
                    lock (_bmpLock)
                    {
                        if (_disposed || _requestGeneration != generation) return;
                        RvCatalog = catalog;
                        RvFrames.Clear();
                        RvFrames.AddRange(frames);
                    }

                    if (frames.Count > 0)
                    {
                        FrameIndex = frames.Count - 1;
                        var selectedFrame = frames[FrameIndex];
                        await LoadRainViewerFrameAsync(selectedFrame, ct, generation);
                        if (!IsCurrentRequest(generation)) return;

                        TimelineUpdated?.Invoke(frames.Count, "Radar Střední Evropa (RainViewer)", selectedFrame.DisplayTimeCs);
                        StatusReported?.Invoke($"Radar Střední Evropa: {frames.Count} snímků");
                    }
                    else
                    {
                        CurrentFrameLabel = "Radar RainViewer je dočasně nedostupný.";
                        StatusReported?.Invoke(CurrentFrameLabel);
                    }
                }
                else
                {
                    StatusReported?.Invoke("Stahuji detailní radar ČR (ČHMÚ CZRAD)...");
                    var list = await RadarService.FetchChmiRadarFramesAsync(chmiProduct, 12, ct);
                    if (!IsCurrentRequest(generation) || ct.IsCancellationRequested) return;

                    var frames = list?.ToList() ?? new List<ChmiRadarFrame>();
                    lock (_bmpLock)
                    {
                        if (_disposed || _requestGeneration != generation) return;
                        ChmiFrames.Clear();
                        ChmiFrames.AddRange(frames);
                    }

                    if (frames.Count > 0)
                    {
                        FrameIndex = frames.Count - 1;
                        var selectedFrame = frames[FrameIndex];
                        await LoadChmiFrameAsync(selectedFrame, ct, generation);
                        if (!IsCurrentRequest(generation)) return;

                        TimelineUpdated?.Invoke(frames.Count, "ČHMÚ CZRAD — " + RadarService.GetChmiProductDisplayNameCs(chmiProduct), selectedFrame.DisplayLabelCs);
                        StatusReported?.Invoke($"ČHMÚ CZRAD: {frames.Count} snímků ({RadarService.GetChmiProductDisplayNameCs(chmiProduct)})");
                    }
                    else
                    {
                        CurrentFrameLabel = "ČHMÚ CZRAD nevrátil snímky: " + (RadarService.LastErrorSummary ?? "");
                        StatusReported?.Invoke(CurrentFrameLabel);
                    }
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                if (IsCurrentRequest(generation))
                {
                    CurrentFrameLabel = "Načtení radaru selhalo: " + ex.Message;
                    StatusReported?.Invoke(CurrentFrameLabel);
                }
            }
            finally
            {
                if (IsCurrentRequest(generation))
                    DataUpdated?.Invoke();
            }
        }

        public void SetTimelineStep(int index)
        {
            int generation = BeginRequest();
            if (generation < 0) return;

            FrameIndex = Math.Max(0, index);
            int selectedIndex = FrameIndex;
            RadarSourceMode sourceMode = SourceMode;
            RainViewerFrame rainViewerFrame = null;
            ChmiRadarFrame chmiFrame = null;
            lock (_bmpLock)
            {
                if (_disposed || _requestGeneration != generation) return;
                if (sourceMode == RadarSourceMode.CentralEuropeRainViewer && RvFrames.Count > 0)
                    rainViewerFrame = RvFrames[Math.Clamp(selectedIndex, 0, RvFrames.Count - 1)];
                else if (sourceMode == RadarSourceMode.CzechChmiCzrad && ChmiFrames.Count > 0)
                    chmiFrame = ChmiFrames[Math.Clamp(selectedIndex, 0, ChmiFrames.Count - 1)];
            }

            var nextCts = new CancellationTokenSource();
            CancellationToken timelineToken = nextCts.Token;
            var previous = Interlocked.Exchange(ref _stepCts, nextCts);
            if (previous != null) { try { previous.Cancel(); previous.Dispose(); } catch { } }

            _ = Task.Run(async () =>
            {
                try
                {
                    if (rainViewerFrame != null)
                        await LoadRainViewerFrameAsync(rainViewerFrame, timelineToken, generation).ConfigureAwait(false);
                    else if (chmiFrame != null)
                        await LoadChmiFrameAsync(chmiFrame, timelineToken, generation).ConfigureAwait(false);

                    if (!timelineToken.IsCancellationRequested && IsCurrentRequest(generation))
                        DataUpdated?.Invoke();
                }
                catch (OperationCanceledException) { }
                finally
                {
                    Interlocked.CompareExchange(ref _stepCts, null, nextCts);
                    nextCts.Dispose();
                }
            }, timelineToken);
        }

        private async Task LoadRainViewerFrameAsync(RainViewerFrame frame, CancellationToken ct, int generation)
        {
            if (frame == null || !IsCurrentRequest(generation)) return;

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
                catch (OperationCanceledException) { }
                catch { }
            })).ConfigureAwait(false);

            List<SKBitmap> old = null;
            bool accepted = false;
            lock (_bmpLock)
            {
                if (!_disposed && _requestGeneration == generation && !ct.IsCancellationRequested)
                {
                    old = _rvTiles.Values.ToList();
                    _rvTiles.Clear();
                    foreach (var kv in results) _rvTiles[kv.Key] = kv.Value;
                    accepted = true;
                }
            }

            if (!accepted)
            {
                foreach (var bitmap in results.Values) bitmap?.Dispose();
                return;
            }

            foreach (var bitmap in old)
                bitmap?.Dispose();
        }

        private async Task LoadChmiFrameAsync(ChmiRadarFrame frame, CancellationToken ct, int generation)
        {
            if (frame == null || !IsCurrentRequest(generation)) return;

            CurrentFrameLabel = RadarService.GetChmiProductDisplayNameCs(ChmiProduct) + " • " + frame.DisplayLabelCs;
            try
            {
                byte[] bytes = await RadarService.FetchChmiRadarImageAsync(frame, ct).ConfigureAwait(false);
                if (ct.IsCancellationRequested || !IsCurrentRequest(generation) || bytes == null || bytes.Length <= 100)
                    return;

                var bitmap = SKBitmap.Decode(bytes);
                if (bitmap == null) return;

                SKBitmap previous;
                lock (_bmpLock)
                {
                    if (_disposed || _requestGeneration != generation || ct.IsCancellationRequested)
                    {
                        bitmap.Dispose();
                        return;
                    }

                    previous = _chmiFrameBitmap;
                    _chmiFrameBitmap = bitmap;
                }

                // RenderFrame holds _bmpLock for the entire draw, so no renderer can still
                // reference 'previous' after this swap has acquired the gate.
                previous?.Dispose();
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                if (IsCurrentRequest(generation))
                    AppLogger.Warn("[Radar ČHMÚ] " + ex.Message);
            }
        }

        public void Dispose()
        {
            var cts = Interlocked.Exchange(ref _stepCts, null);
            if (cts != null) { try { cts.Cancel(); cts.Dispose(); } catch { } }

            lock (_bmpLock)
            {
                if (_disposed) return;
                _disposed = true;
                _requestGeneration++;

                foreach (var bitmap in _ceBasemapTiles.Values) bitmap?.Dispose();
                _ceBasemapTiles.Clear();
                foreach (var bitmap in _rvTiles.Values) bitmap?.Dispose();
                _rvTiles.Clear();
                _chmiFrameBitmap?.Dispose();
                _chmiFrameBitmap = null;
            }
        }
    }
}

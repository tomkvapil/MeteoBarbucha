using System;
using System.Collections.Generic;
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
    public enum RadarSourceMode
    {
        CentralEuropeRainViewer = 0,
        CzechChmiCzrad = 1
    }

    public partial class RadarViewModel : ObservableObject, IDisposable
    {
        private readonly object _bmpLock = new();
        private readonly Dictionary<(int Z, int X, int Y), SKBitmap> _rvTiles = new();
        private SKBitmap _chmiFrameBitmap;

        public event Action DataUpdated;
        public event Action<string> StatusReported;
        public event Action<int, string, string> TimelineUpdated;

        [ObservableProperty] private RadarSourceMode _sourceMode = RadarSourceMode.CentralEuropeRainViewer;
        [ObservableProperty] private ChmiRadarProduct _chmiProduct = ChmiRadarProduct.MaxZ;
        [ObservableProperty] private int _frameIndex;
        [ObservableProperty] private string _currentFrameLabel = "Radar připraven — stiskněte Načíst (F5)";

        public RainViewerCatalog RvCatalog { get; private set; }
        public List<RainViewerFrame> RvFrames { get; } = new();
        public List<ChmiRadarFrame> ChmiFrames { get; } = new();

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

        public async Task FetchAsync(CancellationToken ct = default)
        {
            if (SourceMode == RadarSourceMode.CentralEuropeRainViewer)
            {
                StatusReported?.Invoke("Stahuji radarový katalog Střední Evropy (RainViewer)...");
                RvCatalog = await RadarService.FetchCentralEuropeCatalogAsync(ct).ConfigureAwait(false);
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
                StatusReported?.Invoke("Stahuji detailní radar ČR (ČHMÚ CZRAD)...");
                var list = await RadarService.FetchChmiRadarFramesAsync(ChmiProduct, 12, ct).ConfigureAwait(false);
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
            if (SourceMode == RadarSourceMode.CentralEuropeRainViewer)
                _ = LoadRainViewerFrameAsync(FrameIndex, CancellationToken.None).ContinueWith(_ => DataUpdated?.Invoke());
            else
                _ = LoadChmiFrameAsync(FrameIndex, CancellationToken.None).ContinueWith(_ => DataUpdated?.Invoke());
        }

        private async Task LoadRainViewerFrameAsync(int idx, CancellationToken ct)
        {
            if (RvFrames.Count == 0) return;
            var frame = RvFrames[Math.Clamp(idx, 0, RvFrames.Count - 1)];
            CurrentFrameLabel = frame.DisplayTimeCs;

            // Central Europe tiles at zoom 6 (x: 32..36, y: 20..22)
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
                if (bytes != null && bytes.Length > 100)
                {
                    var bmp = SKBitmap.Decode(bytes);
                    SKBitmap prev;
                    lock (_bmpLock) { prev = _chmiFrameBitmap; _chmiFrameBitmap = bmp; }
                    try { prev?.Dispose(); } catch { }
                }
            }
            catch (Exception ex)
            {
                AppLogger.Warn("[Radar ČHMÚ] " + ex.Message);
            }
        }

        public void Dispose()
        {
            lock (_bmpLock)
            {
                foreach (var b in _rvTiles.Values) { try { b?.Dispose(); } catch { } }
                _rvTiles.Clear();
                try { _chmiFrameBitmap?.Dispose(); } catch { }
                _chmiFrameBitmap = null;
            }
        }
    }
}

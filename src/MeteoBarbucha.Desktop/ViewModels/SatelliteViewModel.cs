using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MeteoBarbucha.Core.Infrastructure;
using MeteoBarbucha.Core.Services;
using SkiaSharp;

namespace MeteoBarbucha.Desktop.ViewModels
{
    public enum SatelliteSourceMode
    {
        EumetsatEurope = 0,
        ChmiGeoChannels = 1
    }

    public partial class SatelliteViewModel : ObservableObject, IDisposable
    {
        private readonly object _bmpLock = new();
        private readonly Dictionary<string, byte[]> _eumetFrameBytesCache = new(StringComparer.Ordinal);
        private SKBitmap _activeBitmap;
        private int _requestGeneration;
        private CancellationTokenSource _prefetchCts;
        private bool _disposed;

        public event Action DataUpdated;
        public event Action<string> StatusReported;
        public event Action<int, string, string> TimelineUpdated;

        [ObservableProperty] private SatelliteSourceMode _sourceMode = SatelliteSourceMode.EumetsatEurope;
        [ObservableProperty] private EumetSatLayer _eumetLayer = EumetSatLayer.MtgGeoColour;
        [ObservableProperty] private ChmiSatChannel _chmiChannel = ChmiSatChannel.Microphysics24h;
        [ObservableProperty] private string _chmiDomain = "cz";
        [ObservableProperty] private int _frameIndex;
        [ObservableProperty] private string _currentTitle = "Družice připravena — stiskněte Načíst (F5)";

        public List<EumetSatelliteFrame> EumetFrames { get; } = new();
        public List<ChmiSatelliteFrame> ChmiFrames { get; } = new();

        public void RenderActiveBitmap(Action<SKBitmap> render)
        {
            if (render == null) return;

            // Keep the bitmap alive for the entire synchronous draw. SetBitmap and Dispose
            // use the same gate, so a render callback can never observe a disposed bitmap.
            lock (_bmpLock)
            {
                if (!_disposed)
                    render(_activeBitmap);
            }
        }

        private int BeginRequest(bool cancelPrefetch = true)
        {
            if (cancelPrefetch)
                CancelPrefetch();
            lock (_bmpLock)
            {
                if (_disposed) return -1;
                return ++_requestGeneration;
            }
        }

        private void CancelPrefetch()
        {
            var prev = Interlocked.Exchange(ref _prefetchCts, null);
            if (prev != null)
            {
                try { prev.Cancel(); } catch { }
                prev.Dispose();
            }
        }

        private bool IsCurrentRequest(int generation)
        {
            lock (_bmpLock)
                return !_disposed && generation >= 0 && generation == _requestGeneration;
        }

        public void NotifyVisualRefresh() => DataUpdated?.Invoke();

        [RelayCommand]
        public void SetSourceMode(SatelliteSourceMode mode)
        {
            BeginRequest(cancelPrefetch: true);
            SourceMode = mode;
            DataUpdated?.Invoke();
        }

        public async Task FetchAsync(CancellationToken ct = default)
        {
            int generation = BeginRequest(cancelPrefetch: true);
            if (generation < 0) return;

            SatelliteSourceMode sourceMode = SourceMode;
            EumetSatLayer eumetLayer = EumetLayer;
            ChmiSatChannel chmiChannel = ChmiChannel;
            string chmiDomain = ChmiDomain;

            try
            {
                if (sourceMode == SatelliteSourceMode.EumetsatEurope)
                {
                    string layerName = SatelliteService.GetEumetLayerDisplayNameCs(eumetLayer);
                    StatusReported?.Invoke("Stahuji družicovou řadu EUMETSAT Evropa (" + layerName + ", 12 snímků)...");

                    var frames = SatelliteService.BuildEumetTimeSeriesCatalog(eumetLayer, frameCount: 12, width: 1080, height: 760);
                    EumetSatelliteFrame latestFrame;
                    int frameCount;
                    lock (_bmpLock)
                    {
                        if (_disposed || _requestGeneration != generation) return;
                        EumetFrames.Clear();
                        EumetFrames.AddRange(frames);
                        frameCount = EumetFrames.Count;
                        FrameIndex = frameCount - 1;
                        latestFrame = EumetFrames[FrameIndex];
                    }

                    bool loadedLatest = await LoadEumetFrameAsync(latestFrame, ct, generation, eumetLayer);
                    if (!IsCurrentRequest(generation) || ct.IsCancellationRequested) return;

                    if (loadedLatest)
                    {
                        TimelineUpdated?.Invoke(frameCount, $"EUMETSAT Evropa • {layerName} ({frameCount} snímků po 15 min)", latestFrame.DisplayLabelCs);
                        StatusReported?.Invoke($"EUMETSAT Evropa: {frameCount} snímků ({layerName}) — přehrávání připraveno");
                        StartEumetBackgroundPrefetch(new List<EumetSatelliteFrame>(frames));
                    }
                    else
                    {
                        // Fallback to single latest image (with DWD GeoServer backup)
                        var img = await SatelliteService.FetchEumetViewEuropeAsync(eumetLayer, 1080, 760, ct);
                        if (!IsCurrentRequest(generation) || ct.IsCancellationRequested) return;
                        if (img?.ImageBytes != null && img.ImageBytes.Length > 200)
                        {
                            var bitmap = SKBitmap.Decode(img.ImageBytes);
                            if (bitmap != null && SetBitmap(bitmap, generation))
                            {
                                CurrentTitle = $"EUMETSAT Evropa • {layerName} ({img.SourceLabel})";
                                TimelineUpdated?.Invoke(1, CurrentTitle, img.FetchedAtUtc.ToLocalTime().ToString("dd.MM. HH:mm"));
                                StatusReported?.Invoke(CurrentTitle);
                            }
                        }
                        else
                        {
                            CurrentTitle = "EUMETSAT nedostupný: " + (SatelliteService.LastErrorSummary ?? "");
                            StatusReported?.Invoke(CurrentTitle);
                        }
                    }
                }
                else
                {
                    string channelName = SatelliteService.GetChmiChannelDisplayNameCs(chmiChannel);
                    StatusReported?.Invoke($"Stahuji družicovou řadu ČHMÚ ({channelName}, doména {chmiDomain})...");
                    var catalog = await SatelliteService.FetchChmiSatelliteCatalogAsync(chmiChannel, chmiDomain, 12, ct);
                    if (!IsCurrentRequest(generation) || ct.IsCancellationRequested) return;

                    ChmiSatelliteFrame selectedFrame = null;
                    int frameCount;
                    lock (_bmpLock)
                    {
                        if (_disposed || _requestGeneration != generation) return;
                        ChmiFrames.Clear();
                        if (catalog?.Frames != null) ChmiFrames.AddRange(catalog.Frames);
                        frameCount = ChmiFrames.Count;
                        if (frameCount > 0)
                        {
                            FrameIndex = frameCount - 1;
                            selectedFrame = ChmiFrames[FrameIndex];
                        }
                    }

                    if (selectedFrame != null)
                    {
                        await LoadChmiFrameAsync(selectedFrame, ct, generation, chmiChannel, chmiDomain);
                        if (!IsCurrentRequest(generation)) return;

                        TimelineUpdated?.Invoke(frameCount, $"ČHMÚ Družice • {channelName}", selectedFrame.DisplayLabelCs);
                        StatusReported?.Invoke($"ČHMÚ Družice: {frameCount} snímků ({channelName})");
                    }
                    else
                    {
                        CurrentTitle = "ČHMÚ Družice nevrátila snímky: " + (SatelliteService.LastErrorSummary ?? "");
                        StatusReported?.Invoke(CurrentTitle);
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
                    CurrentTitle = "Načtení družice selhalo: " + ex.Message;
                    StatusReported?.Invoke(CurrentTitle);
                }
            }
            finally
            {
                if (IsCurrentRequest(generation))
                    DataUpdated?.Invoke();
            }
        }

        private void StartEumetBackgroundPrefetch(List<EumetSatelliteFrame> frames)
        {
            CancelPrefetch();
            var cts = new CancellationTokenSource();
            _prefetchCts = cts;
            _ = Task.Run(async () =>
            {
                using var sem = new SemaphoreSlim(4, 4);
                var tasks = new List<Task>(frames.Count);
                foreach (var frame in frames)
                {
                    var f = frame;
                    tasks.Add(Task.Run(async () =>
                    {
                        await sem.WaitAsync(cts.Token).ConfigureAwait(false);
                        try
                        {
                            lock (_bmpLock)
                            {
                                if (_disposed || _eumetFrameBytesCache.ContainsKey(f.Url))
                                    return;
                            }
                            byte[] bytes = await SatelliteService.FetchEumetFrameBytesAsync(f, cts.Token).ConfigureAwait(false);
                            if (bytes != null && bytes.Length > 200)
                            {
                                lock (_bmpLock)
                                {
                                    if (!_disposed)
                                        _eumetFrameBytesCache[f.Url] = bytes;
                                }
                            }
                        }
                        catch (OperationCanceledException) { }
                        catch { }
                        finally { sem.Release(); }
                    }, cts.Token));
                }
                try { await Task.WhenAll(tasks).ConfigureAwait(false); } catch { }
            }, cts.Token);
        }

        public void SetTimelineStep(int index)
        {
            if (SourceMode == SatelliteSourceMode.EumetsatEurope)
            {
                int generation = BeginRequest(cancelPrefetch: false);
                if (generation < 0) return;

                EumetSatelliteFrame selectedFrame;
                EumetSatLayer layer = EumetLayer;
                lock (_bmpLock)
                {
                    if (_disposed || _requestGeneration != generation || EumetFrames.Count == 0) return;
                    FrameIndex = Math.Clamp(index, 0, EumetFrames.Count - 1);
                    selectedFrame = EumetFrames[FrameIndex];
                }

                CurrentTitle = $"EUMETSAT Evropa • {SatelliteService.GetEumetLayerDisplayNameCs(layer)} • {selectedFrame.DisplayLabelCs}";
                _ = LoadEumetTimelineFrameAsync(selectedFrame, generation, layer);
                return;
            }

            {
                int generation = BeginRequest(cancelPrefetch: true);
                if (generation < 0) return;

                ChmiSatelliteFrame selectedFrame;
                ChmiSatChannel channel = ChmiChannel;
                string domain = ChmiDomain;
                lock (_bmpLock)
                {
                    if (_disposed || _requestGeneration != generation || ChmiFrames.Count == 0) return;
                    FrameIndex = Math.Clamp(index, 0, ChmiFrames.Count - 1);
                    selectedFrame = ChmiFrames[FrameIndex];
                }

                _ = LoadTimelineFrameAsync(selectedFrame, generation, channel, domain);
            }
        }

        private async Task LoadEumetTimelineFrameAsync(EumetSatelliteFrame frame, int generation, EumetSatLayer layer)
        {
            try
            {
                await LoadEumetFrameAsync(frame, CancellationToken.None, generation, layer);
            }
            finally
            {
                if (IsCurrentRequest(generation))
                    DataUpdated?.Invoke();
            }
        }

        private async Task<bool> LoadEumetFrameAsync(
            EumetSatelliteFrame frame,
            CancellationToken ct,
            int generation,
            EumetSatLayer layer)
        {
            if (frame == null || !IsCurrentRequest(generation)) return false;

            CurrentTitle = $"EUMETSAT Evropa • {SatelliteService.GetEumetLayerDisplayNameCs(layer)} • {frame.DisplayLabelCs}";
            try
            {
                byte[] bytes = null;
                lock (_bmpLock)
                {
                    if (!_disposed && _eumetFrameBytesCache.TryGetValue(frame.Url, out var cached))
                        bytes = cached;
                }

                if (bytes == null)
                {
                    bytes = await SatelliteService.FetchEumetFrameBytesAsync(frame, ct).ConfigureAwait(false);
                    if (bytes != null && bytes.Length > 200)
                    {
                        lock (_bmpLock)
                        {
                            if (!_disposed)
                            {
                                if (_eumetFrameBytesCache.Count > 60)
                                    _eumetFrameBytesCache.Clear();
                                _eumetFrameBytesCache[frame.Url] = bytes;
                            }
                        }
                    }
                }

                if (bytes == null || bytes.Length <= 200 || !IsCurrentRequest(generation) || ct.IsCancellationRequested)
                    return false;

                var bitmap = SKBitmap.Decode(bytes);
                return bitmap != null && SetBitmap(bitmap, generation);
            }
            catch (OperationCanceledException)
            {
                return false;
            }
            catch (Exception ex)
            {
                if (IsCurrentRequest(generation))
                    AppLogger.Warn("[Družice EUMETSAT] " + ex.Message);
                return false;
            }
        }

        private async Task LoadTimelineFrameAsync(ChmiSatelliteFrame frame, int generation, ChmiSatChannel channel, string domain)
        {
            try
            {
                await LoadChmiFrameAsync(frame, CancellationToken.None, generation, channel, domain);
            }
            finally
            {
                if (IsCurrentRequest(generation))
                    DataUpdated?.Invoke();
            }
        }

        private async Task LoadChmiFrameAsync(
            ChmiSatelliteFrame frame,
            CancellationToken ct,
            int generation,
            ChmiSatChannel channel,
            string domain)
        {
            if (frame == null || !IsCurrentRequest(generation)) return;

            CurrentTitle = $"ČHMÚ {SatelliteService.GetChmiChannelDisplayNameCs(channel)} ({domain.ToUpperInvariant()}) • {frame.DisplayLabelCs}";
            try
            {
                byte[] bytes = await SatelliteService.FetchChmiSatelliteImageAsync(frame, ct);
                if (bytes == null || bytes.Length <= 100 || !IsCurrentRequest(generation) || ct.IsCancellationRequested)
                    return;

                var bitmap = SKBitmap.Decode(bytes);
                if (bitmap != null)
                    SetBitmap(bitmap, generation);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                if (IsCurrentRequest(generation))
                    AppLogger.Warn("[Družice ČHMÚ] " + ex.Message);
            }
        }

        private bool SetBitmap(SKBitmap bmp, int generation)
        {
            SKBitmap previous;
            lock (_bmpLock)
            {
                if (_disposed || generation != _requestGeneration)
                {
                    bmp?.Dispose();
                    return false;
                }

                previous = _activeBitmap;
                _activeBitmap = bmp;
            }

            previous?.Dispose();
            return true;
        }

        private void SetBitmapOnDispose()
        {
            CancelPrefetch();
            SKBitmap previous;
            lock (_bmpLock)
            {
                _disposed = true;
                _requestGeneration++;
                previous = _activeBitmap;
                _activeBitmap = null;
                _eumetFrameBytesCache.Clear();
            }

            previous?.Dispose();
        }

        public void Dispose()
        {
            SetBitmapOnDispose();
        }
    }
}

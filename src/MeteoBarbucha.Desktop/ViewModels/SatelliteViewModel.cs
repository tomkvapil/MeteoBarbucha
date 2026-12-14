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
        private SKBitmap _activeBitmap;

        public event Action DataUpdated;
        public event Action<string> StatusReported;
        public event Action<int, string, string> TimelineUpdated;

        [ObservableProperty] private SatelliteSourceMode _sourceMode = SatelliteSourceMode.EumetsatEurope;
        [ObservableProperty] private EumetSatLayer _eumetLayer = EumetSatLayer.MtgGeoColour;
        [ObservableProperty] private ChmiSatChannel _chmiChannel = ChmiSatChannel.Microphysics24h;
        [ObservableProperty] private string _chmiDomain = "cz";
        [ObservableProperty] private int _frameIndex;
        [ObservableProperty] private string _currentTitle = "Družice připravena — stiskněte Načíst (F5)";

        public List<ChmiSatelliteFrame> ChmiFrames { get; } = new();

        public SKBitmap ActiveBitmap
        {
            get { lock (_bmpLock) return _activeBitmap; }
        }

        [RelayCommand]
        public void SetSourceMode(SatelliteSourceMode mode)
        {
            SourceMode = mode;
            DataUpdated?.Invoke();
        }

        public async Task FetchAsync(CancellationToken ct = default)
        {
            if (SourceMode == SatelliteSourceMode.EumetsatEurope)
            {
                string layerName = SatelliteService.GetEumetLayerDisplayNameCs(EumetLayer);
                StatusReported?.Invoke("Stahuji celoevropský družicový snímek EUMETSAT (" + layerName + ")...");
                var img = await SatelliteService.FetchEumetViewEuropeAsync(EumetLayer, 1080, 760, ct).ConfigureAwait(false);
                if (img != null && img.ImageBytes != null && img.ImageBytes.Length > 200)
                {
                    SetBitmap(SKBitmap.Decode(img.ImageBytes));
                    CurrentTitle = $"EUMETSAT Evropa • {layerName} ({img.SourceLabel})";
                    TimelineUpdated?.Invoke(1, CurrentTitle, img.FetchedAtUtc.ToLocalTime().ToString("dd.MM. HH:mm"));
                    StatusReported?.Invoke(CurrentTitle);
                }
                else
                {
                    CurrentTitle = "EUMETSAT nedostupný: " + (SatelliteService.LastErrorSummary ?? "");
                    StatusReported?.Invoke(CurrentTitle);
                }
            }
            else
            {
                string chName = SatelliteService.GetChmiChannelDisplayNameCs(ChmiChannel);
                StatusReported?.Invoke($"Stahuji družicovou řadu ČHMÚ ({chName}, doména {ChmiDomain})...");
                var catalog = await SatelliteService.FetchChmiSatelliteCatalogAsync(ChmiChannel, ChmiDomain, 12, ct).ConfigureAwait(false);
                ChmiFrames.Clear();
                if (catalog?.Frames != null) ChmiFrames.AddRange(catalog.Frames);

                if (ChmiFrames.Count > 0)
                {
                    FrameIndex = ChmiFrames.Count - 1;
                    await LoadChmiFrameAsync(FrameIndex, ct).ConfigureAwait(false);
                    TimelineUpdated?.Invoke(ChmiFrames.Count, $"ČHMÚ Družice • {chName}", ChmiFrames[FrameIndex].DisplayLabelCs);
                    StatusReported?.Invoke($"ČHMÚ Družice: {ChmiFrames.Count} snímků ({chName})");
                }
                else
                {
                    CurrentTitle = "ČHMÚ Družice nevrátila snímky: " + (SatelliteService.LastErrorSummary ?? "");
                    StatusReported?.Invoke(CurrentTitle);
                }
            }

            DataUpdated?.Invoke();
        }

        public void SetTimelineStep(int index)
        {
            if (SourceMode != SatelliteSourceMode.ChmiGeoChannels) return;
            FrameIndex = Math.Max(0, index);
            _ = LoadChmiFrameAsync(FrameIndex, CancellationToken.None).ContinueWith(_ => DataUpdated?.Invoke());
        }

        private async Task LoadChmiFrameAsync(int idx, CancellationToken ct)
        {
            if (ChmiFrames.Count == 0) return;
            var f = ChmiFrames[Math.Clamp(idx, 0, ChmiFrames.Count - 1)];
            CurrentTitle = $"ČHMÚ {SatelliteService.GetChmiChannelDisplayNameCs(ChmiChannel)} ({ChmiDomain.ToUpperInvariant()}) • {f.DisplayLabelCs}";
            try
            {
                byte[] bytes = await SatelliteService.FetchChmiSatelliteImageAsync(f, ct).ConfigureAwait(false);
                if (bytes != null && bytes.Length > 100)
                    SetBitmap(SKBitmap.Decode(bytes));
            }
            catch (Exception ex)
            {
                AppLogger.Warn("[Družice ČHMÚ] " + ex.Message);
            }
        }

        private void SetBitmap(SKBitmap bmp)
        {
            SKBitmap prev;
            lock (_bmpLock) { prev = _activeBitmap; _activeBitmap = bmp; }
            try { prev?.Dispose(); } catch { }
        }

        public void Dispose()
        {
            SetBitmap(null);
        }
    }
}

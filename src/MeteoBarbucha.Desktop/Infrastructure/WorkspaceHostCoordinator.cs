using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using MeteoBarbucha.Core.Services;
using MeteoBarbucha.Desktop.Infrastructure;
using MeteoBarbucha.Desktop.ViewModels;
using MeteoBarbucha.Desktop.Views;
using MeteoBarbucha.Desktop.Views.Dialogs;

namespace MeteoBarbucha.Desktop.Infrastructure
{
    /// <summary>
    /// Wires all 9 operational MeteoBarbucha 2.0 workspaces, contextual filter drawers,
    /// unified timeline synchronization, spacious/detachable Point Inspector, and HTTPS+SHA256 UpdateService
    /// cleanly into MainWindowViewModel + MainWindow.
    /// </summary>
    public sealed class WorkspaceHostCoordinator : IDisposable
    {
        private readonly MainWindowViewModel _mainVm;
        private readonly CuzkTileCacheManager _tileCache = new();
        private readonly PeriodSelectorViewModel _sharedPeriod = new();
        private readonly HashSet<WorkspaceMode> _autoLoadedModes = new();

        public CzechMapsViewModel CzechMaps { get; }
        public ShiftOverviewViewModel ShiftOverview { get; }
        public EuropeUpperAirViewModel EuropeUpperAir { get; }
        public SynopticViewModel Synoptic { get; }
        public PointInspectorViewModel Soundings { get; }
        public PointInspectorViewModel ModalInspector { get; }
        public StationsDiagnosticsViewModel StationsDiagnostics { get; }
        public RadarViewModel Radar { get; }
        public SatelliteViewModel Satellite { get; }
        public AlertsHydroViewModel AlertsHydro { get; }

        public WorkspaceHostCoordinator(MainWindowViewModel mainVm, MainWindow window = null)
        {
            _mainVm = mainVm ?? throw new ArgumentNullException(nameof(mainVm));
            var settings = mainVm.Settings;
            _sharedPeriod.ApplySettings(settings);

            CzechMaps = new CzechMapsViewModel(settings, _tileCache, _sharedPeriod);
            ShiftOverview = new ShiftOverviewViewModel(settings, _tileCache, _sharedPeriod, () => CzechMaps.GetSelectedModels());
            EuropeUpperAir = new EuropeUpperAirViewModel(settings);
            Synoptic = new SynopticViewModel();
            Soundings = new PointInspectorViewModel(settings, () => CzechMaps.CurrentForecast, () => _sharedPeriod, () => _mainVm.IsDarkTheme, standaloneMode: true);
            ModalInspector = new PointInspectorViewModel(settings, () => CzechMaps.CurrentForecast, () => _sharedPeriod, () => _mainVm.IsDarkTheme, standaloneMode: false);
            StationsDiagnostics = new StationsDiagnosticsViewModel(() => CzechMaps.LastVerification);
            Radar = new RadarViewModel(_tileCache);
            Satellite = new SatelliteViewModel();
            AlertsHydro = new AlertsHydroViewModel(_tileCache, settings);

            // Wire UI-thread dispatchers for live Timeline playback timer & Stations/AppLogger collections
            _mainVm.UiThreadInvoker = a => Dispatcher.UIThread.Post(a);
            StationsDiagnostics.UiThreadInvoker = a => Dispatcher.UIThread.Post(a);

            // Auto-refresh Mode 1 (Mapy ČR) & Mode 2 (Přehled směny) whenever parameter, models, or period change
            CzechMaps.AutoRefreshRequested += () => Dispatcher.UIThread.Post(() =>
            {
                if (_mainVm.ActiveMode == WorkspaceMode.CzechMaps)
                    _ = _mainVm.RefreshAsync();
            });
            ShiftOverview.AutoRefreshRequested += () => Dispatcher.UIThread.Post(() =>
            {
                if (_mainVm.ActiveMode == WorkspaceMode.ShiftOverview)
                    _ = _mainVm.RefreshAsync();
            });

            // Register all 9 workspace views & contextual drawers (Modes 1 & 2 only)
            _mainVm.RegisterWorkspaceContent(WorkspaceMode.CzechMaps, new CzechMapsView(CzechMaps));
            _mainVm.RegisterFilterDrawerContent(WorkspaceMode.CzechMaps, new CzechFilterDrawerView(CzechMaps));

            _mainVm.RegisterWorkspaceContent(WorkspaceMode.ShiftOverview, new ShiftOverviewView(ShiftOverview));
            _mainVm.RegisterFilterDrawerContent(WorkspaceMode.ShiftOverview, new ShiftOverviewDrawerView(ShiftOverview));

            _mainVm.RegisterWorkspaceContent(WorkspaceMode.EuropeUpperAir, new EuropeUpperAirView(EuropeUpperAir));
            _mainVm.RegisterWorkspaceContent(WorkspaceMode.Synoptic, new SynopticView(Synoptic));
            _mainVm.RegisterWorkspaceContent(WorkspaceMode.Soundings, new SoundingsView(Soundings));
            _mainVm.RegisterWorkspaceContent(WorkspaceMode.StationsDiagnostics, new StationsDiagnosticsView(StationsDiagnostics));
            _mainVm.RegisterWorkspaceContent(WorkspaceMode.Radar, new RadarView(Radar));
            _mainVm.RegisterWorkspaceContent(WorkspaceMode.Satellite, new SatelliteView(Satellite));
            _mainVm.RegisterWorkspaceContent(WorkspaceMode.AlertsHydro, new AlertsHydroView(AlertsHydro));
            _mainVm.RegisterWorkspaceContent(WorkspaceMode.LiveLog, new LiveLogView(StationsDiagnostics));

            // Auto-load live operational workspaces on first visit so users never have to hunt for F5;
            // restore Soundings timeline cleanly whenever entering Soundings mode.
            _mainVm.ModeChanged += mode =>
            {
                if (mode == WorkspaceMode.StationsDiagnostics)
                {
                    StationsDiagnostics.RefreshVerification();
                    Dispatcher.UIThread.Post(() => _ = _mainVm.RefreshAsync());
                }
                else if (mode == WorkspaceMode.LiveLog)
                {
                    StationsDiagnostics.RefreshLogs();
                }
                else if (mode == WorkspaceMode.Soundings)
                {
                    Soundings.PublishCurrentTimeline();
                    if (_autoLoadedModes.Add(mode))
                        Dispatcher.UIThread.Post(() => _ = _mainVm.RefreshAsync());
                }
                else if (mode != WorkspaceMode.CzechMaps && _autoLoadedModes.Add(mode))
                {
                    Dispatcher.UIThread.Post(() => _ = _mainVm.RefreshAsync());
                }
            };

            // Repaint all map/radar/satellite/alerts surfaces immediately when user changes border colors in Settings
            _mainVm.BorderColorsChanged += () => Dispatcher.UIThread.Post(() =>
            {
                CzechMaps.DataUpdatedInvokeSafe();
                ShiftOverview.NotifyVisualRefresh();
                Radar.NotifyVisualRefresh();
                Satellite.NotifyVisualRefresh();
                AlertsHydro.NotifyVisualRefresh();
            });

            // Map-click -> Spacious Floating Point Inspector (with Detach to 2nd monitor)
            var modalView = new PointInspectorView(ModalInspector, showDetachAndClose: true);
            CzechMaps.PointClicked += (lat, lon, title, modelKey) =>
            {
                Dispatcher.UIThread.Post(() =>
                {
                    ModalInspector.SetLocation(lat, lon, title, modelKey);
                    _mainVm.OpenPointInspector("Bodový inspektor — " + title, modalView);
                    _ = ModalInspector.LoadActiveTabAsync();
                });
            };
            ModalInspector.CloseRequested += () => Dispatcher.UIThread.Post(() => _mainVm.CloseInspectorCommand.Execute(null));
            ModalInspector.DetachRequested += () =>
            {
                Dispatcher.UIThread.Post(() =>
                {
                    _mainVm.CloseInspectorCommand.Execute(null);
                    var detached = new PointInspectorWindow(ModalInspector);
                    detached.Show();
                });
            };

            // Status & Timeline propagation
            WireStatusAndTimeline();

            // Pluggable async workspace refresh
            _mainVm.WorkspaceRefreshHandler = HandleRefreshAsync;
            _mainVm.TimelineStepChanged += HandleTimelineStepChanged;

            // Connect UpdateDialog to real UpdateService (HTTPS + SHA-256)
            if (window != null)
            {
                window.UpdateCallbacks = BuildUpdateCallbacks();
            }

            // Re-activate current mode to replace startup placeholder immediately
            _mainVm.SelectMode(_mainVm.ActiveMode);
        }

        private void WireStatusAndTimeline()
        {
            void PostStatus(string s) => Dispatcher.UIThread.Post(() => _mainVm.RefreshStatusText = s);
            void PostChmi(string s, bool online) => Dispatcher.UIThread.Post(() => { _mainVm.ChmiStatusText = s; _mainVm.IsChmiOnline = online; });
            void PostTimeline(int steps, string span, string label) => Dispatcher.UIThread.Post(() =>
                _mainVm.ConfigureTimeline(Math.Max(1, steps), span, label));

            CzechMaps.StatusReported += PostStatus;
            CzechMaps.ChmiStatusUpdated += PostChmi;
            CzechMaps.TimelineUpdated += PostTimeline;
            CzechMaps.CursorHoverReported += txt => Dispatcher.UIThread.Post(() => _mainVm.CursorReadoutText = txt);

            _mainVm.ThemeChanged += _ =>
            {
                Soundings.RebuildIndicesTable();
                ModalInspector.RebuildIndicesTable();
            };

            ShiftOverview.StatusReported += PostStatus;
            ShiftOverview.CursorHoverReported += txt => Dispatcher.UIThread.Post(() => _mainVm.CursorReadoutText = txt);
            EuropeUpperAir.StatusReported += PostStatus;
            EuropeUpperAir.CursorHoverReported += txt => Dispatcher.UIThread.Post(() => _mainVm.CursorReadoutText = txt);
            EuropeUpperAir.TimelineUpdated += PostTimeline;

            Synoptic.StatusReported += PostStatus;
            Synoptic.TimelineUpdated += PostTimeline;

            Soundings.TimelineUpdated += (steps, span, label, items, initialIdx) => Dispatcher.UIThread.Post(() =>
            {
                if (_mainVm.ActiveMode == WorkspaceMode.Soundings)
                    _mainVm.ConfigureTimeline(Math.Max(1, steps), span, label, items, initialIdx);
            });

            StationsDiagnostics.StatusReported += PostStatus;
            StationsDiagnostics.ChmiStatusUpdated += PostChmi;

            Radar.StatusReported += PostStatus;
            Radar.TimelineUpdated += PostTimeline;

            Satellite.StatusReported += PostStatus;
            Satellite.TimelineUpdated += (steps, span, label) => Dispatcher.UIThread.Post(() =>
                _mainVm.ConfigureTimeline(Math.Max(1, steps), span, label, null, Math.Max(0, steps - 1)));

            AlertsHydro.StatusReported += PostStatus;
        }

        private Task HandleRefreshAsync(WorkspaceMode mode, CancellationToken ct)
        {
            return mode switch
            {
                WorkspaceMode.CzechMaps => CzechMaps.FetchAsync(ct),
                WorkspaceMode.ShiftOverview => ShiftOverview.FetchAsync(ct),
                WorkspaceMode.EuropeUpperAir => EuropeUpperAir.FetchAsync(ct),
                WorkspaceMode.Synoptic => Synoptic.FetchAsync(ct),
                WorkspaceMode.Soundings => Soundings.LoadActiveTabAsync(ct),
                WorkspaceMode.StationsDiagnostics => StationsDiagnostics.FetchAsync(ct),
                WorkspaceMode.Radar => Radar.FetchAsync(ct),
                WorkspaceMode.Satellite => Satellite.FetchAsync(ct),
                WorkspaceMode.AlertsHydro => AlertsHydro.FetchAsync(ct),
                WorkspaceMode.LiveLog => Task.Run(() => StationsDiagnostics.RefreshLogs(), ct),
                _ => Task.CompletedTask
            };
        }

        private void HandleTimelineStepChanged(WorkspaceMode mode, int index)
        {
            switch (mode)
            {
                case WorkspaceMode.CzechMaps:
                    CzechMaps.SetTimelineStep(index);
                    _mainVm.TimelineCurrentStepLabel = index <= 0
                        ? "Souhrn"
                        : (CzechMaps.CurrentForecast?.TimeSteps != null && index - 1 < CzechMaps.CurrentForecast.TimeSteps.Count
                            ? CzechMaps.CurrentForecast.TimeSteps[index - 1].Replace("T", " ")
                            : $"Krok {index}");
                    break;
                case WorkspaceMode.EuropeUpperAir:
                    EuropeUpperAir.SetTimelineStep(index);
                    _mainVm.TimelineCurrentStepLabel = EuropeUpperAir.GetStepLabel(index);
                    break;
                case WorkspaceMode.Synoptic:
                    Synoptic.SetTimelineStep(index);
                    break;
                case WorkspaceMode.Soundings:
                    Soundings.SetTimelineStep(index);
                    _mainVm.TimelineCurrentStepLabel = Soundings.FormatThermoStepLabel(index);
                    break;
                case WorkspaceMode.Radar:
                    Radar.SetTimelineStep(index);
                    _mainVm.TimelineCurrentStepLabel = Radar.CurrentFrameLabel;
                    break;
                case WorkspaceMode.Satellite:
                    Satellite.SetTimelineStep(index);
                    _mainVm.TimelineCurrentStepLabel = Satellite.CurrentTitle;
                    break;
            }
        }

        public static UpdateDialogCallbacks BuildUpdateCallbacks()
        {
            return new UpdateDialogCallbacks
            {
                CheckForUpdateAsync = async (manifestUrl, ct) =>
                {
                    var info = await UpdateService.CheckForUpdateAsync(manifestUrl, ct).ConfigureAwait(false);
                    if (info == null) return null;
                    string url = !string.IsNullOrWhiteSpace(info.DownloadUrl) ? info.DownloadUrl : info.PortableZipUrl;
                    return new UpdateCheckResultDto
                    {
                        Version = info.Version,
                        IsNewer = info.IsNewer,
                        Notes = info.Notes,
                        DownloadUrl = url,
                        HtmlUrl = info.HtmlUrl,
                        ExpectedSha256 = info.ExpectedSha256,
                        Sha256Url = info.Sha256Url,
                        ManifestHost = info.ManifestHost,
                        SuggestedFileName = !string.IsNullOrWhiteSpace(url) ? Path.GetFileName(new Uri(url).LocalPath) : "MeteoBarbucha.exe"
                    };
                },
                DownloadAndVerifyAsync = async (dto, destPath, ct) =>
                {
                    var info = new UpdateInfo
                    {
                        Version = dto.Version,
                        DownloadUrl = dto.DownloadUrl,
                        HtmlUrl = dto.HtmlUrl,
                        ExpectedSha256 = dto.ExpectedSha256,
                        Sha256Url = dto.Sha256Url,
                        ManifestHost = dto.ManifestHost
                    };
                    var res = await UpdateService.DownloadAndVerifyUpdateAsync(info, destPath, ct).ConfigureAwait(false);
                    return new UpdateDownloadResultDto
                    {
                        SavedPath = res.SavedPath,
                        Sha256Hex = res.Sha256Hex,
                        VerifiedAgainstChecksum = res.VerifiedAgainstChecksum
                    };
                }
            };
        }

        public void Dispose()
        {
            _mainVm.TimelineStepChanged -= HandleTimelineStepChanged;
            Synoptic.Dispose();
            Radar.Dispose();
            Satellite.Dispose();
            _tileCache.Dispose();
        }
    }
}

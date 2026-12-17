using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MeteoBarbucha.Core.Infrastructure;
using MeteoBarbucha.Core.Models;

namespace MeteoBarbucha.Desktop.ViewModels
{
    /// <summary>
    /// All 9 operational workspaces of MeteoBarbucha 2.0.
    /// Keyboard shortcuts 1–9 map directly to these enum values.
    /// </summary>
    public enum WorkspaceMode
    {
        CzechMaps = 1,
        ShiftOverview = 2,
        EuropeUpperAir = 3,
        Synoptic = 4,
        Soundings = 5,
        StationsDiagnostics = 6,
        Radar = 7,
        Satellite = 8,
        AlertsHydro = 9,
        LiveLog = 10
    }

    public sealed class WorkspacePlaceholderViewModel
    {
        public WorkspaceMode Mode { get; }
        public string Badge { get; }
        public string Title { get; }
        public string Description { get; }
        public string ShortcutHint { get; }

        public WorkspacePlaceholderViewModel(
            WorkspaceMode mode,
            string badge,
            string title,
            string description,
            string shortcutHint)
        {
            Mode = mode;
            Badge = badge;
            Title = title;
            Description = description;
            ShortcutHint = shortcutHint;
        }
    }

    public sealed class FilterDrawerPlaceholderViewModel
    {
        public WorkspaceMode Mode { get; }
        public string Title { get; }
        public string Summary { get; }

        public FilterDrawerPlaceholderViewModel(WorkspaceMode mode, string title, string summary)
        {
            Mode = mode;
            Title = title;
            Summary = summary;
        }
    }

    public partial class MainWindowViewModel : ObservableObject, IDisposable
    {
        private readonly string _settingsBaseDirOverride;
        private readonly object _refreshLock = new object();
        private readonly Dictionary<WorkspaceMode, object> _workspaceSlots = new Dictionary<WorkspaceMode, object>();
        private readonly Dictionary<WorkspaceMode, object> _drawerSlots = new Dictionary<WorkspaceMode, object>();

        private CancellationTokenSource _refreshCts;
        private Timer _playbackTimer;
        private long _refreshGeneration;
        private int _cancelledRefreshCount;
        private bool _disposed;

        /// <summary>
        /// UI-thread dispatcher hook used by the playback timer (wired to Dispatcher.UIThread.Post in App).
        /// </summary>
        public Action<Action> UiThreadInvoker { get; set; } = a => a();

        public AppSettingsV2 Settings { get; }

        /// <summary>
        /// Pluggable async refresh handler wired by Wave 3 workspace controllers or tests.
        /// </summary>
        public Func<WorkspaceMode, CancellationToken, Task> WorkspaceRefreshHandler { get; set; }

        public event Action<bool> ThemeChanged;
        public event Action BorderColorsChanged;
        public event Action<WorkspaceMode> ModeChanged;
        public event Action<WorkspaceMode, int> TimelineStepChanged;
        public event Action SettingsRequested;
        public event Action HelpRequested;
        public event Action UpdateRequested;
        public event Action FeedbackRequested;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(ActiveModeTitle))]
        [NotifyPropertyChangedFor(nameof(ActiveModeSubtitle))]
        [NotifyPropertyChangedFor(nameof(SupportsFilterDrawer))]
        [NotifyPropertyChangedFor(nameof(IsTimelineVisible))]
        [NotifyPropertyChangedFor(nameof(IsCzechMapsActive))]
        [NotifyPropertyChangedFor(nameof(IsShiftOverviewActive))]
        [NotifyPropertyChangedFor(nameof(IsEuropeUpperAirActive))]
        [NotifyPropertyChangedFor(nameof(IsSynopticActive))]
        [NotifyPropertyChangedFor(nameof(IsSoundingsActive))]
        [NotifyPropertyChangedFor(nameof(IsStationsDiagnosticsActive))]
        [NotifyPropertyChangedFor(nameof(IsRadarActive))]
        [NotifyPropertyChangedFor(nameof(IsSatelliteActive))]
        [NotifyPropertyChangedFor(nameof(IsAlertsHydroActive))]
        [NotifyPropertyChangedFor(nameof(IsLiveLogActive))]
        private WorkspaceMode _activeMode = WorkspaceMode.CzechMaps;

        [ObservableProperty]
        private bool _isFilterDrawerVisible = true;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(ThemeGlyph))]
        [NotifyPropertyChangedFor(nameof(ThemeToggleTooltip))]
        private bool _isDarkTheme = true;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(RefreshButtonLabel))]
        private bool _isRefreshing;

        [ObservableProperty]
        private string _refreshStatusText = "Připraveno";

        [ObservableProperty]
        private string _chmiStatusText = "ČHMÚ: připraveno";

        [ObservableProperty]
        private bool _isChmiOnline = true;

        [ObservableProperty]
        private object _activeWorkspaceContent;

        [ObservableProperty]
        private object _activeFilterDrawerContent;

        // Floating Point Inspector modal host (940x610, Esc to close)
        [ObservableProperty]
        private bool _isPointInspectorOpen;

        [ObservableProperty]
        private string _pointInspectorTitle = "Bodový inspektor — Meteogram / Nulová izoterma / Termodiagram";

        [ObservableProperty]
        private object _pointInspectorContent;

        // Unified Timeline Footer properties
        [ObservableProperty]
        private bool _isPlaying;

        [ObservableProperty]
        private int _playbackIntervalMs = 650;

        [ObservableProperty]
        private string _playbackSpeedLabel = "1×";

        [RelayCommand]
        public void CyclePlaybackSpeed()
        {
            if (PlaybackIntervalMs >= 550)
            {
                PlaybackIntervalMs = 325;
                PlaybackSpeedLabel = "2×";
            }
            else if (PlaybackIntervalMs >= 250)
            {
                PlaybackIntervalMs = 165;
                PlaybackSpeedLabel = "4×";
            }
            else
            {
                PlaybackIntervalMs = 650;
                PlaybackSpeedLabel = "1×";
            }

            if (IsPlaying && !_disposed)
                StartPlaybackTimer();
        }

        partial void OnIsPlayingChanged(bool value)
        {
            if (value && TimelineMaxStepIndex > 0 && !_disposed)
                StartPlaybackTimer();
            else
                StopPlaybackTimer();
        }

        private void StartPlaybackTimer()
        {
            StopPlaybackTimer();
            int interval = Math.Clamp(PlaybackIntervalMs, 150, 2500);
            _playbackTimer = new Timer(_ =>
            {
                if (_disposed || !IsPlaying) return;
                UiThreadInvoker?.Invoke(AdvancePlaybackStep);
            }, null, interval, interval);
        }

        private void StopPlaybackTimer()
        {
            var t = Interlocked.Exchange(ref _playbackTimer, null);
            if (t != null)
            {
                try { t.Dispose(); } catch { }
            }
        }

        public void AdvancePlaybackStep()
        {
            if (_disposed || !IsPlaying || TimelineMaxStepIndex <= 0)
            {
                IsPlaying = false;
                return;
            }

            // In CzechMaps mode index 0 is Summary and 1..Max are hourly steps: loop hourly steps smoothly.
            int minLoop = (ActiveMode == WorkspaceMode.CzechMaps && TimelineMaxStepIndex >= 1) ? 1 : 0;
            int next = TimelineStepIndex + 1;
            if (next > TimelineMaxStepIndex || next < minLoop)
                next = minLoop;
            TimelineStepIndex = next;
        }

        [ObservableProperty]
        private int _timelineStepIndex;

        [ObservableProperty]
        private int _timelineMaxStepIndex;

        public ObservableCollection<string> TimelineStepItems { get; } = new();

        [ObservableProperty]
        private string _timelineCurrentStepLabel = "Souhrn";

        [ObservableProperty]
        private string _timelineDataSpanText = "Data: vyberte modely a stiskněte Načíst (F5)";

        [ObservableProperty]
        private string _cursorReadoutText = "";

        [ObservableProperty]
        private string _footerStatusText = "MeteoBarbucha " + AppVersionInfo.CurrentVersion;

        public int CancelledRefreshCount => Volatile.Read(ref _cancelledRefreshCount);

        public bool SupportsFilterDrawer => ModeSupportsFilterDrawer(ActiveMode);

        public bool IsTimelineVisible =>
            ActiveMode != WorkspaceMode.StationsDiagnostics &&
            ActiveMode != WorkspaceMode.AlertsHydro &&
            ActiveMode != WorkspaceMode.LiveLog;

        public string ActiveModeTitle => GetModeTitle(ActiveMode);
        public string ActiveModeSubtitle => GetModeSubtitle(ActiveMode);
        public string RefreshButtonLabel => IsRefreshing ? "⏳ Načítám..." : "↻ Načíst (F5)";
        public string ThemeGlyph => IsDarkTheme ? "☀" : "🌙";
        public string ThemeToggleTooltip => IsDarkTheme
            ? "Přepnout na Světlý denní režim (T)"
            : "Přepnout na Tmavý noční kokpit (T)";

        public bool IsCzechMapsActive => ActiveMode == WorkspaceMode.CzechMaps;
        public bool IsShiftOverviewActive => ActiveMode == WorkspaceMode.ShiftOverview;
        public bool IsEuropeUpperAirActive => ActiveMode == WorkspaceMode.EuropeUpperAir;
        public bool IsSynopticActive => ActiveMode == WorkspaceMode.Synoptic;
        public bool IsSoundingsActive => ActiveMode == WorkspaceMode.Soundings;
        public bool IsStationsDiagnosticsActive => ActiveMode == WorkspaceMode.StationsDiagnostics;
        public bool IsRadarActive => ActiveMode == WorkspaceMode.Radar;
        public bool IsSatelliteActive => ActiveMode == WorkspaceMode.Satellite;
        public bool IsAlertsHydroActive => ActiveMode == WorkspaceMode.AlertsHydro;
        public bool IsLiveLogActive => ActiveMode == WorkspaceMode.LiveLog;

        public MainWindowViewModel()
            : this(null, null)
        {
        }

        public MainWindowViewModel(string settingsBaseDirOverride, AppSettingsV2 initialSettings = null)
        {
            _settingsBaseDirOverride = settingsBaseDirOverride;
            Settings = initialSettings ?? SettingsManager.Load(_settingsBaseDirOverride);
            MeteoBarbucha.Rendering.MapBorderTheme.ApplyHexColors(Settings.CzechBorderColorHex, Settings.RegionBorderColorHex);
            _isDarkTheme = Settings.IsDarkTheme;

            InitializeDefaultSlots();
            _isFilterDrawerVisible = ModeSupportsFilterDrawer(_activeMode);
            UpdateActiveSlots();
        }

        public static bool ModeSupportsFilterDrawer(WorkspaceMode mode)
        {
            return mode == WorkspaceMode.CzechMaps || mode == WorkspaceMode.ShiftOverview;
        }

        public void RegisterWorkspaceContent(WorkspaceMode mode, object content)
        {
            if (content == null) return;
            _workspaceSlots[mode] = content;
            if (ActiveMode == mode)
                ActiveWorkspaceContent = content;
        }

        public void RegisterFilterDrawerContent(WorkspaceMode mode, object drawerContent)
        {
            if (drawerContent == null) return;
            _drawerSlots[mode] = drawerContent;
            if (ActiveMode == mode)
                ActiveFilterDrawerContent = drawerContent;
        }

        public void OpenPointInspector(string title, object content = null)
        {
            PointInspectorTitle = string.IsNullOrWhiteSpace(title)
                ? "Bodový inspektor"
                : title;
            if (content != null)
                PointInspectorContent = content;
            IsPointInspectorOpen = true;
        }

        public void ConfigureTimeline(
            int stepCount,
            string dataSpanText,
            string stepLabel = null,
            IReadOnlyList<string> stepItems = null,
            int? initialStepIndex = null)
        {
            int maxIdx = Math.Max(0, stepCount - 1);
            TimelineMaxStepIndex = maxIdx;

            TimelineStepItems.Clear();
            if (stepItems != null)
            {
                for (int i = 0; i < stepItems.Count; i++)
                    TimelineStepItems.Add(stepItems[i]);
            }

            if (initialStepIndex.HasValue)
                TimelineStepIndex = Math.Clamp(initialStepIndex.Value, 0, maxIdx);
            else if (TimelineStepIndex > maxIdx)
                TimelineStepIndex = maxIdx;

            if (dataSpanText != null)
                TimelineDataSpanText = dataSpanText;
            if (stepLabel != null)
                TimelineCurrentStepLabel = stepLabel;
        }

        public void ApplySavedSettings(AppSettingsV2 updated)
        {
            if (updated == null) return;

            bool themeChanged = IsDarkTheme != updated.IsDarkTheme;
            IsDarkTheme = updated.IsDarkTheme;
            MeteoBarbucha.Rendering.MapBorderTheme.ApplyHexColors(updated.CzechBorderColorHex, updated.RegionBorderColorHex);
            SettingsManager.Save(updated, _settingsBaseDirOverride);
            BorderColorsChanged?.Invoke();
            if (themeChanged)
                ThemeChanged?.Invoke(IsDarkTheme);
        }

        partial void OnActiveModeChanged(WorkspaceMode value)
        {
            CancelActiveOperations();
            IsPlaying = false;
            IsFilterDrawerVisible = ModeSupportsFilterDrawer(value);
            UpdateActiveSlots();
            ModeChanged?.Invoke(value);
        }

        partial void OnTimelineStepIndexChanged(int value)
        {
            int clamped = Math.Clamp(value, 0, Math.Max(0, TimelineMaxStepIndex));
            if (clamped != value)
            {
                TimelineStepIndex = clamped;
                return;
            }
            TimelineStepChanged?.Invoke(ActiveMode, clamped);
        }

        [RelayCommand]
        public void SelectMode(WorkspaceMode mode)
        {
            if (!Enum.IsDefined(typeof(WorkspaceMode), mode))
                return;

            ActiveMode = mode;
        }

        [RelayCommand]
        public void SelectModeByNumber(int modeNumber)
        {
            if (modeNumber < 1 || modeNumber > 10)
                return;

            ActiveMode = (WorkspaceMode)modeNumber;
        }

        [RelayCommand]
        public void ToggleTheme()
        {
            IsDarkTheme = !IsDarkTheme;
            Settings.IsDarkTheme = IsDarkTheme;
            SettingsManager.Save(Settings, _settingsBaseDirOverride);
            ThemeChanged?.Invoke(IsDarkTheme);
        }

        [RelayCommand]
        public void ToggleFilterDrawer()
        {
            if (!SupportsFilterDrawer)
            {
                IsFilterDrawerVisible = false;
                return;
            }

            IsFilterDrawerVisible = !IsFilterDrawerVisible;
        }

        [RelayCommand]
        public async Task RefreshAsync()
        {
            if (_disposed)
                return;

            long myGen = Interlocked.Increment(ref _refreshGeneration);
            CancellationTokenSource myCts = new CancellationTokenSource();
            CancellationToken myToken = myCts.Token;
            CancellationTokenSource previousCts;

            lock (_refreshLock)
            {
                previousCts = _refreshCts;
                _refreshCts = myCts;
            }

            if (previousCts != null)
            {
                try { previousCts.Cancel(); } catch { }
                try { previousCts.Dispose(); } catch { }
            }

            IsRefreshing = true;
            RefreshStatusText = "Načítám " + ActiveModeTitle + "...";

            try
            {
                var handler = WorkspaceRefreshHandler;
                if (handler != null)
                {
                    await handler(ActiveMode, myToken);
                }

                myToken.ThrowIfCancellationRequested();

                if (Volatile.Read(ref _refreshGeneration) == myGen)
                {
                    RefreshStatusText = "Aktualizováno " + DateTime.Now.ToString("HH:mm");
                }
            }
            catch (OperationCanceledException)
            {
                Interlocked.Increment(ref _cancelledRefreshCount);
            }
            catch (Exception ex)
            {
                if (Volatile.Read(ref _refreshGeneration) == myGen)
                {
                    RefreshStatusText = "Chyba načítání";
                    AppLogger.Warn("Chyba při obnovení režimu " + ActiveMode + ": " + ex.Message);
                }
            }
            finally
            {
                bool shouldReleaseCts = false;
                lock (_refreshLock)
                {
                    if (ReferenceEquals(_refreshCts, myCts))
                    {
                        _refreshCts = null;
                        shouldReleaseCts = true;
                    }
                }

                if (shouldReleaseCts)
                {
                    try { myCts.Dispose(); } catch { }
                }

                if (Volatile.Read(ref _refreshGeneration) == myGen)
                {
                    IsRefreshing = false;
                }
            }
        }

        [RelayCommand]
        public void TogglePlay()
        {
            if (TimelineMaxStepIndex <= 0)
            {
                IsPlaying = false;
                return;
            }

            IsPlaying = !IsPlaying;
        }

        [RelayCommand]
        public void StepBack()
        {
            if (TimelineMaxStepIndex <= 0)
                return;

            IsPlaying = false;
            TimelineStepIndex = TimelineStepIndex > 0 ? TimelineStepIndex - 1 : TimelineMaxStepIndex;
        }

        [RelayCommand]
        public void StepForward()
        {
            if (TimelineMaxStepIndex <= 0)
                return;

            IsPlaying = false;
            TimelineStepIndex = TimelineStepIndex < TimelineMaxStepIndex ? TimelineStepIndex + 1 : 0;
        }

        [RelayCommand]
        public void CloseInspector()
        {
            if (IsPointInspectorOpen)
                IsPointInspectorOpen = false;
        }

        [RelayCommand]
        public void OpenSettings() => SettingsRequested?.Invoke();

        [RelayCommand]
        public void OpenHelp() => HelpRequested?.Invoke();

        [RelayCommand]
        public void OpenUpdate() => UpdateRequested?.Invoke();

        [RelayCommand]
        public void OpenFeedback() => FeedbackRequested?.Invoke();

        public void CancelActiveOperations()
        {
            Interlocked.Increment(ref _refreshGeneration);
            CancellationTokenSource oldCts;
            lock (_refreshLock)
            {
                oldCts = _refreshCts;
                _refreshCts = null;
            }

            if (oldCts != null)
            {
                try { oldCts.Cancel(); } catch { }
                try { oldCts.Dispose(); } catch { }
            }

            IsRefreshing = false;
        }

        private void InitializeDefaultSlots()
        {
            _workspaceSlots[WorkspaceMode.CzechMaps] = new WorkspacePlaceholderViewModel(
                WorkspaceMode.CzechMaps,
                "REŽIM 1 • MAPY ČR",
                "Mapy ČR (16 parametrů • 14 krajů • 206 ORP)",
                "GPU-akcelerované mapy ČR v čistém vektorovém stylu ČHMÚ, 16 čistých českých parametrů, synchronizované Multi-view, Tabulky krajů & ORP a živá verifikace stanic ČHMÚ.",
                "Zkratky: 1 • Ctrl+B (filtry) • F5 (načíst) • Space (přehrát) • ←/→ (kroky)");

            _workspaceSlots[WorkspaceMode.ShiftOverview] = new WorkspacePlaceholderViewModel(
                WorkspaceMode.ShiftOverview,
                "REŽIM 2 • PŘEHLED SMĚNY",
                "Přehled směny (6 klíčových parametrů)",
                "Tmin, Tmax, Srážky, Sníh, Vítr + nárazy a Převládající počasí v jednom dávkovém dotazu pro všech 14 krajů (ansámbl medián nebo konkrétní model) s exportem do CSV.",
                "Zkratky: 2 • Ctrl+B (období & zdroj) • F5 (načíst)");

            _workspaceSlots[WorkspaceMode.EuropeUpperAir] = new WorkspacePlaceholderViewModel(
                WorkspaceMode.EuropeUpperAir,
                "REŽIM 3 • VÝŠKOVÁ EVROPA",
                "Výšková analýza Evropy (850 / 700 / 500 hPa)",
                "Konformní Web Mercator (35°N–62°N, 20°W–40°E), Natural Earth 1:50m, srovnávací matice 1–5 evropských modelů (ECMWF, GFS, ICON-EU, GEM, ARPEGE) na 100 % šířky monitoru.",
                "Zkratky: 3 • F5 (načíst) • ←/→ (časové kroky)");

            _workspaceSlots[WorkspaceMode.Synoptic] = new WorkspacePlaceholderViewModel(
                WorkspaceMode.Synoptic,
                "REŽIM 4 • SYNOPTIKA",
                "Synoptické mapy & 6 živých textových bulletinů",
                "Analýza a předpověď z 5 evropských služeb (ČHMÚ, DWD, UK Met Office, KNMI, Met Éireann) doplněná o 6 živých synoptických rozborů na plné šířce obrazovky.",
                "Zkratky: 4 • F5 (načíst)");

            _workspaceSlots[WorkspaceMode.Soundings] = new WorkspacePlaceholderViewModel(
                WorkspaceMode.Soundings,
                "REŽIM 5 • SONDÁŽE & PROFILY",
                "Meteogram, Nulová izoterma (Tw0 / CCL) & Termodiagram",
                "Vertikální profily až 8 numerických modelů na 10 dní s překryvem živé radiosondáže ČHMÚ (Praha-Libuš / Prostějov) a možností odpojit okno na 2. monitor.",
                "Zkratky: 5 • F5 (načíst) • Esc (zavřít inspektor)");

            _workspaceSlots[WorkspaceMode.StationsDiagnostics] = new WorkspacePlaceholderViewModel(
                WorkspaceMode.StationsDiagnostics,
                "REŽIM 6 • ČHMÚ & DIAGNOSTIKA",
                "Stanice ČHMÚ OpenData, verifikace & síťová diagnostika",
                "Živá 10minutová měření ČHMÚ, 3-stupňový firemní proxy fallback, tabulka Bias / MAE / RMSE a provozní log aplikace.",
                "Zkratky: 6 • F5 (aktualizovat stanice)");

            _workspaceSlots[WorkspaceMode.Radar] = new WorkspacePlaceholderViewModel(
                WorkspaceMode.Radar,
                "REŽIM 7 • RADAR",
                "Radar — Střední Evropa (RainViewer) & Detail ČR (ČHMÚ CZRAD)",
                "Středoevropský radarový kompozit i 5minutové snímky ČHMÚ CZRAD (MaxZ, PseudoCAPPI 2 km, EchoTop, MERGE 1h, Nowcasting) přímo nad mapou ČÚZK.",
                "Zkratky: 7 • Space (animace) • ←/→ (snímky)");

            _workspaceSlots[WorkspaceMode.Satellite] = new WorkspacePlaceholderViewModel(
                WorkspaceMode.Satellite,
                "REŽIM 8 • DRUŽICE",
                "Družice — EUMETSAT MTG-I1 / MSG & ČHMÚ (7 kanálů)",
                "Celoevropská družicová projekce EPSG:3857 (MTG GeoColour, Airmass, 24h Microphysics, IR 10,8 µm) i všech 7 živých kanálů ČHMÚ OpenData.",
                "Zkratky: 8 • Space (animace) • ←/→ (snímky)");

            _workspaceSlots[WorkspaceMode.AlertsHydro] = new WorkspacePlaceholderViewModel(
                WorkspaceMode.AlertsHydro,
                "REŽIM 9 • VÝSTRAHY & HYDRO",
                "Výstrahy ČHMÚ (SIVS — 206 ORP) & Hydrologie (SPA 1–3)",
                "Živá mapa platných výstrah CAP po jednotlivých ORP a přehled hlásných profilů se stupni povodňové aktivity.",
                "Zkratky: 9 • F5 (obnovit výstrahy)");

            _workspaceSlots[WorkspaceMode.LiveLog] = new WorkspacePlaceholderViewModel(
                WorkspaceMode.LiveLog,
                "REŽIM 10 • ŽIVÝ PROVOZNÍ LOG",
                "Živý provozní log (AppLogger)",
                "Diagnostický záznam síťových dotazů, firemní proxy, cache a případných varování.",
                "Zkratky: 0");

            _drawerSlots[WorkspaceMode.CzechMaps] = new FilterDrawerPlaceholderViewModel(
                WorkspaceMode.CzechMaps,
                "Filtry — Mapy ČR",
                "Zde budou připojeny výběr ze 16 parametrů ČR, 3-režimové období (Předpovědi 10 skupin / Dny 1–7 / Vlastní čas + klouzavé okno) a výběr ze 16 modelů.");

            _drawerSlots[WorkspaceMode.ShiftOverview] = new FilterDrawerPlaceholderViewModel(
                WorkspaceMode.ShiftOverview,
                "Filtry — Přehled směny",
                "Zde budou připojeny plný 3-režimový výběr časového období (všech 10 směnových skupin ČHMÚ) a volba zdroje (Ansámbl medián vs. konkrétní model).");
        }

        private void UpdateActiveSlots()
        {
            if (_workspaceSlots.TryGetValue(ActiveMode, out object wsContent))
                ActiveWorkspaceContent = wsContent;

            if (SupportsFilterDrawer && _drawerSlots.TryGetValue(ActiveMode, out object drawerContent))
                ActiveFilterDrawerContent = drawerContent;
            else
                ActiveFilterDrawerContent = null;
        }

        private static string GetModeTitle(WorkspaceMode mode)
        {
            switch (mode)
            {
                case WorkspaceMode.CzechMaps: return "Mapy ČR";
                case WorkspaceMode.ShiftOverview: return "Přehled směny (6 parametrů)";
                case WorkspaceMode.EuropeUpperAir: return "Výšková analýza Evropy";
                case WorkspaceMode.Synoptic: return "Synoptika Evropy";
                case WorkspaceMode.Soundings: return "Sondáže & Profily";
                case WorkspaceMode.StationsDiagnostics: return "Stanice ČHMÚ & Verifikace";
                case WorkspaceMode.Radar: return "Radar — Střední Evropa & ČR";
                case WorkspaceMode.Satellite: return "Družice — EUMETSAT & ČHMÚ";
                case WorkspaceMode.AlertsHydro: return "Výstrahy ČHMÚ & Hydrologie";
                case WorkspaceMode.LiveLog: return "Živý provozní log";
                default: return "MeteoBarbucha ČR";
            }
        }

        private static string GetModeSubtitle(WorkspaceMode mode)
        {
            switch (mode)
            {
                case WorkspaceMode.CzechMaps: return "16 parametrů • 14 krajů / 206 ORP";
                case WorkspaceMode.ShiftOverview: return "Dávkový přehled pro předpovědní směnu";
                case WorkspaceMode.EuropeUpperAir: return "850 / 700 / 500 hPa • Web Mercator";
                case WorkspaceMode.Synoptic: return "5 služeb • 6 textových bulletinů";
                case WorkspaceMode.Soundings: return "Meteogram • Nulová izoterma • Termodiagram";
                case WorkspaceMode.StationsDiagnostics: return "Aktuální stanice OpenData • Žebříček Bias / MAE / RMSE";
                case WorkspaceMode.Radar: return "RainViewer CE • ČHMÚ CZRAD";
                case WorkspaceMode.Satellite: return "EUMETSAT MTG-I1/MSG • ČHMÚ 7 kanálů";
                case WorkspaceMode.AlertsHydro: return "SIVS CAP (206 ORP) • Hydrologie dle povodí";
                case WorkspaceMode.LiveLog: return "AppLogger • Diagnostika sítě a proxy";
                default: return "";
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            StopPlaybackTimer();
            CancelActiveOperations();
        }
    }
}

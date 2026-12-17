using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MeteoBarbucha.Core.Geo;
using MeteoBarbucha.Core.Infrastructure;
using MeteoBarbucha.Core.Models;
using MeteoBarbucha.Core.Physics;
using MeteoBarbucha.Core.Services;
using MeteoBarbucha.Rendering;
using SkiaSharp;

namespace MeteoBarbucha.Desktop.ViewModels
{
    public enum PointInspectorTab
    {
        Meteogram = 0,
        ZeroIsotherm = 1,
        Thermodiagram = 2
    }

    public sealed class SoundingLocationPreset
    {
        public string Name { get; set; }
        public double Lat { get; set; }
        public double Lon { get; set; }
        public string NearestSondeCode { get; set; }

        public SoundingLocationPreset(string name, double lat, double lon, string sondeCode)
        {
            Name = name;
            Lat = lat;
            Lon = lon;
            NearestSondeCode = sondeCode;
        }

        public override string ToString() => Name;
    }

    public partial class ThermoModelToggle : ObservableObject
    {
        public string ModelKey { get; }
        public string DisplayName { get; }
        public RgbaColor LineColor { get; }
        [ObservableProperty] private bool _isEnabled;

        public ThermoModelToggle(string modelKey, string displayName, RgbaColor color, bool enabled)
        {
            ModelKey = modelKey;
            DisplayName = displayName;
            LineColor = color;
            _isEnabled = enabled;
        }
    }

    public sealed class SoundingIndexRow
    {
        public string SourceName { get; set; }
        public RgbaColor AccentColor { get; set; }
        public string T850 { get; set; }
        public string T500 { get; set; }
        public string ZeroLevel { get; set; }
        public string Lcl { get; set; }
        public string Ccl { get; set; }
        public string TwZero { get; set; }
        public string Cape { get; set; }
        public bool IsRadiosonde { get; set; }
    }

    public partial class PointInspectorViewModel : ObservableObject
    {
        private static readonly CultureInfo Cz = CultureInfo.GetCultureInfo("cs-CZ");
        private readonly WeatherService _weatherService = new();
        private readonly AppSettingsV2 _settings;
        private readonly Func<ForecastResult> _activeGridForecastProvider;
        private readonly Func<PeriodSelectorViewModel> _periodProvider;
        private readonly Func<bool> _isDarkThemeProvider;

        private CancellationTokenSource _loadCts;
        private int _loadGeneration;

        public static readonly List<SoundingLocationPreset> LocationPresets = new()
        {
            new SoundingLocationPreset("Praha-Libuš (11520)", 50.007, 14.447, ChmiRadiosondeService.PrahaLibusCode),
            new SoundingLocationPreset("Prostějov (11747)", 49.452, 17.134, ChmiRadiosondeService.ProstejovCode),
            new SoundingLocationPreset("Brno-Tuřany", 49.159, 16.695, ChmiRadiosondeService.ProstejovCode),
            new SoundingLocationPreset("Ostrava-Mošnov", 49.692, 18.113, ChmiRadiosondeService.ProstejovCode),
            new SoundingLocationPreset("Karlovy Vary", 50.203, 12.915, ChmiRadiosondeService.PrahaLibusCode),
            new SoundingLocationPreset("Plzeň-Mikulka", 49.765, 13.379, ChmiRadiosondeService.PrahaLibusCode),
            new SoundingLocationPreset("České Budějovice", 48.952, 14.469, ChmiRadiosondeService.PrahaLibusCode),
            new SoundingLocationPreset("Hradec Králové", 50.242, 15.845, ChmiRadiosondeService.PrahaLibusCode),
            new SoundingLocationPreset("Liberec", 50.770, 15.024, ChmiRadiosondeService.PrahaLibusCode),
            new SoundingLocationPreset("Lysá hora (1324 m)", 49.546, 18.448, ChmiRadiosondeService.ProstejovCode),
            new SoundingLocationPreset("Sněžka (1603 m)", 50.736, 15.740, ChmiRadiosondeService.PrahaLibusCode)
        };

        public ObservableCollection<ThermoModelToggle> ThermoModels { get; } = new();
        public ObservableCollection<SoundingIndexRow> IndexRows { get; } = new();
        public ObservableCollection<string> AvailableIsoTimes { get; } = new();
        public string OutputDir => _settings?.OutputDir;

        public event Action DataUpdated;
        public event Action CloseRequested;
        public event Action DetachRequested;
        public event Action<int, string, string, IReadOnlyList<string>, int> TimelineUpdated;

        [ObservableProperty] private PointInspectorTab _activeTab = PointInspectorTab.Meteogram;
        [ObservableProperty] private double _latitude = 50.007;
        [ObservableProperty] private double _longitude = 14.447;
        [ObservableProperty] private string _locationTitle = "Praha-Libuš (50,01°N, 14,45°E)";
        [ObservableProperty] private CzechWeatherParameter _meteogramParameter = CzechWeatherParameter.Temperature2mMax;
        [ObservableProperty] private string _zeroModelId = ModelIds.EcmwfIfs;
        [ObservableProperty] private bool _showZeroTemp = true;
        [ObservableProperty] private bool _showWetBulbZero = true;
        [ObservableProperty] private bool _showCcl = true;
        [ObservableProperty] private bool _showLiveRadiosonde = true;
        [ObservableProperty] private bool _useEmagram;
        [ObservableProperty] private string _radiosondeStationCode = ChmiRadiosondeService.PrahaLibusCode;
        [ObservableProperty] private int _selectedThermoTimeIndex;
        [ObservableProperty] private string _statusText = "Připraveno k načtení profilu";
        [ObservableProperty] private bool _isLoading;
        [ObservableProperty] private bool _isStandaloneMode;

        public MeteogramRenderRequest CurrentMeteogram { get; private set; }
        public ZeroIsothermProfileData CurrentZeroProfile { get; private set; }
        public List<ModelSoundingData> LoadedSoundings { get; } = new();
        public RadiosondeProfile CurrentRadiosonde { get; private set; }

        public bool IsDarkTheme => _isDarkThemeProvider == null || _isDarkThemeProvider();

        public string ActiveThermoIsoTime =>
            SelectedThermoTimeIndex >= 0 && SelectedThermoTimeIndex < AvailableIsoTimes.Count
                ? AvailableIsoTimes[SelectedThermoTimeIndex]
                : null;

        public PointInspectorViewModel(
            AppSettingsV2 settings,
            Func<ForecastResult> activeGridForecastProvider = null,
            Func<PeriodSelectorViewModel> periodProvider = null,
            Func<bool> isDarkThemeProvider = null,
            bool standaloneMode = false)
        {
            _settings = settings ?? new AppSettingsV2();
            _activeGridForecastProvider = activeGridForecastProvider;
            _periodProvider = periodProvider;
            _isDarkThemeProvider = isDarkThemeProvider;
            _isStandaloneMode = standaloneMode;

            InitThermoModels();
        }

        private void InitThermoModels()
        {
            ThermoModels.Clear();
            var candidates = new[]
            {
                (ModelIds.AladinCe, "ALADIN 2 km", true),
                (ModelIds.IconD2, "ICON-D2", true),
                (ModelIds.IconEu, "ICON-EU", false),
                (ModelIds.EcmwfIfs, "ECMWF IFS", true),
                (ModelIds.GfsGlobal, "GFS", false),
                (ModelIds.ArpegeEurope, "ARPEGE EU", false),
                (ModelIds.UkmoSeamless, "UKMO", false),
                (ModelIds.GemGlobal, "GEM Global", false)
            };

            for (int i = 0; i < candidates.Length; i++)
            {
                var c = candidates[i];
                var col = ThermodiagramDataService.ModelColors[i % ThermodiagramDataService.ModelColors.Length];
                ThermoModels.Add(new ThermoModelToggle(c.Item1, c.Item2, col, c.Item3));
            }
        }

        public void SetLocation(double lat, double lon, string title, string preferredModelKey = null)
        {
            Interlocked.Increment(ref _loadGeneration);
            var pendingLoad = Interlocked.Exchange(ref _loadCts, null);
            if (pendingLoad != null)
            {
                try { pendingLoad.Cancel(); } catch { }
                pendingLoad.Dispose();
            }
            IsLoading = false;

            Latitude = lat;
            Longitude = lon;
            LocationTitle = string.IsNullOrWhiteSpace(title)
                ? string.Format(Cz, "Bod ({0:0.00}°N, {1:0.00}°E)", lat, lon)
                : title;

            // Choose nearest ČHMÚ radiosonde station (Praha-Libuš vs Prostějov)
            double dPraha = Math.Pow(lat - 50.007, 2) + Math.Pow(lon - 14.447, 2);
            double dProstejov = Math.Pow(lat - 49.452, 2) + Math.Pow(lon - 17.134, 2);
            RadiosondeStationCode = dProstejov < dPraha
                ? ChmiRadiosondeService.ProstejovCode
                : ChmiRadiosondeService.PrahaLibusCode;

            if (!string.IsNullOrEmpty(preferredModelKey) && !EnsembleStats.IsSummaryMapKey(preferredModelKey))
                ZeroModelId = preferredModelKey;

            CurrentZeroProfile = null;
            LoadedSoundings.Clear();
            DataUpdated?.Invoke();
        }

        public void SelectLocationPreset(SoundingLocationPreset preset)
        {
            if (preset == null) return;
            SetLocation(preset.Lat, preset.Lon, preset.Name);
            RadiosondeStationCode = preset.NearestSondeCode;
        }

        [RelayCommand]
        public void SetTab(PointInspectorTab tab)
        {
            ActiveTab = tab;
            PublishCurrentTimeline();
            DataUpdated?.Invoke();
            _ = LoadActiveTabAsync();
        }

        public void SetTimelineStep(int index)
        {
            if (AvailableIsoTimes.Count == 0) return;
            int clamped = Math.Clamp(index, 0, AvailableIsoTimes.Count - 1);
            if (SelectedThermoTimeIndex != clamped)
                SelectedThermoTimeIndex = clamped;
        }

        public string FormatThermoStepLabel(int index)
        {
            if (index < 0 || index >= AvailableIsoTimes.Count) return "";
            string iso = AvailableIsoTimes[index];
            if (DateTime.TryParse(iso, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime dt))
                return dt.ToString("dd.MM. HH:mm", Cz);
            return iso.Replace("T", " ");
        }

        public void PublishCurrentTimeline()
        {
            if (ActiveTab == PointInspectorTab.Thermodiagram && AvailableIsoTimes.Count > 0)
            {
                var labels = new List<string>(AvailableIsoTimes.Count);
                for (int i = 0; i < AvailableIsoTimes.Count; i++)
                    labels.Add(FormatThermoStepLabel(i));

                int idx = Math.Clamp(SelectedThermoTimeIndex, 0, AvailableIsoTimes.Count - 1);
                string span = string.Format(Cz, "Termodiagram: {0} – {1} ({2} kroků po 1 h)", labels[0], labels[^1], labels.Count);
                TimelineUpdated?.Invoke(labels.Count, span, labels[idx], labels, idx);
            }
            else
            {
                TimelineUpdated?.Invoke(1, "Profil za celé období", "", Array.Empty<string>(), 0);
            }
        }

        [RelayCommand]
        public void SetThermodiagramMode(bool emagram)
        {
            UseEmagram = emagram;
            DataUpdated?.Invoke();
        }

        [RelayCommand]
        public void RequestClose() => CloseRequested?.Invoke();

        [RelayCommand]
        public void RequestDetach() => DetachRequested?.Invoke();

        public async Task LoadActiveTabAsync(CancellationToken externalToken = default)
        {
            var nextCts = externalToken.CanBeCanceled
                ? CancellationTokenSource.CreateLinkedTokenSource(externalToken)
                : new CancellationTokenSource();
            int generation = Interlocked.Increment(ref _loadGeneration);
            var previous = Interlocked.Exchange(ref _loadCts, nextCts);
            if (previous != null)
            {
                try { previous.Cancel(); } catch { }
                previous.Dispose();
            }

            CancellationToken ct = nextCts.Token;
            IsLoading = true;
            try
            {
                if (ActiveTab == PointInspectorTab.Meteogram)
                    await LoadMeteogramAsync(ct);
                else if (ActiveTab == PointInspectorTab.ZeroIsotherm)
                    await LoadZeroIsothermAsync(ct);
                else
                    await LoadThermodiagramAsync(ct);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                if (generation == Volatile.Read(ref _loadGeneration))
                {
                    StatusText = "Chyba profilu: " + HttpNetworkHelper.FormatDetailedError(ex);
                    AppLogger.Warn("[Bodový inspektor] " + StatusText);
                }
            }
            finally
            {
                // A cancelled older request must never clear the loading indicator while
                // a newer request is still in flight.
                bool isLatest = generation == Volatile.Read(ref _loadGeneration);
                if (isLatest)
                {
                    IsLoading = false;
                    DataUpdated?.Invoke();
                }

                Interlocked.CompareExchange(ref _loadCts, null, nextCts);
                nextCts.Dispose();
            }
        }

        private async Task LoadMeteogramAsync(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            StatusText = "Načítám bodový meteogram...";
            ForecastResult source = _activeGridForecastProvider?.Invoke();
            CzechWeatherParameter param = source != null ? source.Parameter : MeteogramParameter;

            // If Mode 1 grid isn't loaded yet (e.g. standalone Mode 5), fetch single point quickly
            if (source == null || source.GridPoints == null || source.GridPoints.Count == 0 || source.TimeSteps == null || source.TimeSteps.Count == 0)
            {
                var period = _periodProvider?.Invoke();
                DateTime startLocal = DateTime.Now.Date;
                DateTime endLocal = startLocal.AddDays(3);
                if (period != null)
                    (startLocal, endLocal) = period.ResolveRangeLocal();

                var modelIds = new List<string> { ModelIds.AladinCe, ModelIds.IconD2, ModelIds.IconEu, ModelIds.EcmwfIfs };
                source = await _weatherService.FetchSinglePointAsync(
                    Latitude, Longitude, param, modelIds, startLocal, endLocal, ct,
                    windInMs: !_settings.WindUseKmh,
                    openMeteoCustomKeyOrUrl: _settings.OpenMeteoCustomKeyOrUrl,
                    log: msg => AppLogger.Info("[Meteogram] " + msg));
                ct.ThrowIfCancellationRequested();
            }

            ct.ThrowIfCancellationRequested();
            if (source == null || source.GridPoints == null || source.GridPoints.Count == 0)
            {
                CurrentMeteogram = null;
                StatusText = "Pro tento bod nejsou k dispozici hodinová data.";
                return;
            }

            // Find nearest grid point to clicked coordinates
            GeoGridPoint nearest = source.GridPoints[0];
            double bestD2 = double.MaxValue;
            foreach (var gp in source.GridPoints)
            {
                double d2 = Math.Pow(gp.Latitude - Latitude, 2) + Math.Pow((gp.Longitude - Longitude) * 0.65, 2);
                if (d2 < bestD2) { bestD2 = d2; nearest = gp; }
            }

            var seriesList = new List<MeteogramSeriesItem>();
            for (int i = 0; i < source.Models.Count; i++)
            {
                var m = source.Models[i];
                if (nearest.ModelSeries == null || !nearest.ModelSeries.TryGetValue(m.Id, out var arr) || arr == null)
                    continue;
                seriesList.Add(new MeteogramSeriesItem
                {
                    ModelId = m.Id,
                    DisplayName = m.DisplayName,
                    RunBadge = EnsembleStats.FormatShortModelRun(source, m.Id, false) ?? "",
                    Color = MeteogramSkiaRenderer.Palette[i % MeteogramSkiaRenderer.Palette.Length],
                    Values = arr
                });
            }

            double?[] chmiObs = null;
            string chmiName = null;
            if (source.ChmiStations != null && source.ChmiStations.Count > 0 && source.TimeSteps != null)
            {
                var st = ChmiOpenDataService.FindNearestStation(source.ChmiStations, Latitude, Longitude, 40.0, out _);
                if (st != null && st.HourlyValues != null)
                {
                    chmiName = st.Name;
                    chmiObs = new double?[source.TimeSteps.Count];
                    bool isWind = source.Parameter == CzechWeatherParameter.WindSpeed10m || source.Parameter == CzechWeatherParameter.WindGusts10m;
                    double scale = (isWind && !source.WindInMs) ? 3.6 : 1.0;
                    for (int t = 0; t < source.TimeSteps.Count; t++)
                    {
                        if (st.HourlyValues.TryGetValue(source.TimeSteps[t], out double? v) && v.HasValue)
                            chmiObs[t] = v.Value * scale;
                    }
                }
            }

            ct.ThrowIfCancellationRequested();
            CurrentMeteogram = new MeteogramRenderRequest
            {
                LocationTitle = LocationTitle,
                Parameter = source.Parameter,
                Unit = source.Unit,
                TimeSteps = source.TimeSteps,
                Series = seriesList,
                ObservedChmiValues = chmiObs,
                ChmiStationName = chmiName,
                IsDarkTheme = IsDarkTheme
            };

            StatusText = string.Format(Cz, "Meteogram: {0} modelů • {1} kroků", seriesList.Count, source.TimeSteps?.Count ?? 0);
        }

        private async Task LoadZeroIsothermAsync(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            StatusText = "Stahuji profil nulové izotermy (1000–500 hPa | Tw 0 °C | CCL)...";
            var mInfo = CzechData.AvailableModels.FirstOrDefault(m => m.Id == ZeroModelId);
            var profile = await ThermodiagramDataService.FetchZeroIsothermProfileAsync(
                Latitude,
                Longitude,
                ZeroModelId,
                forecastDays: 5,
                displayName: mInfo?.DisplayName ?? ZeroModelId,
                openMeteoCustomKeyOrUrl: _settings.OpenMeteoCustomKeyOrUrl,
                ct: ct);

            ct.ThrowIfCancellationRequested();
            CurrentZeroProfile = profile;

            if (CurrentZeroProfile != null && CurrentZeroProfile.Times != null && CurrentZeroProfile.Times.Count > 0)
            {
                StatusText = string.Format(
                    Cz,
                    "Nulová izoterma ({0}): {1} hodin • T=0 °C, Tw=0 °C, CCL",
                    CurrentZeroProfile.DisplayName,
                    CurrentZeroProfile.Times.Count);
            }
            else
            {
                StatusText = "Nepodařilo se načíst výškový profil nulové izotermy.";
            }
        }

        public async Task LoadThermodiagramAsync(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            StatusText = "Stahuji vertikální profily modelů + živou radiosondáž ČHMÚ...";
            var activeToggles = ThermoModels.Where(m => m.IsEnabled).ToList();
            if (activeToggles.Count == 0 && ThermoModels.Count > 0)
            {
                ThermoModels[0].IsEnabled = true;
                activeToggles.Add(ThermoModels[0]);
            }

            var reqs = activeToggles.Select(t => (t.ModelKey, t.DisplayName, t.LineColor)).ToList();
            Task<List<ModelSoundingData>> modelsTask = ThermodiagramDataService.FetchMultipleProfilesAsync(
                Latitude, Longitude, reqs, ct, _settings.OpenMeteoCustomKeyOrUrl);

            Task<RadiosondeProfile> sondeTask = ShowLiveRadiosonde
                ? ChmiRadiosondeService.FetchLatestSoundingAsync(RadiosondeStationCode, ct)
                : Task.FromResult<RadiosondeProfile>(null);

            var loadedList = await modelsTask;
            ct.ThrowIfCancellationRequested();

            RadiosondeProfile sonde = null;
            try { sonde = await sondeTask; }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { AppLogger.Warn("[Radiosonda] " + ex.Message); }

            ct.ThrowIfCancellationRequested();
            LoadedSoundings.Clear();
            foreach (var d in loadedList)
            {
                if (d != null && d.Times.Count > 0 && string.IsNullOrEmpty(d.LoadError))
                    LoadedSoundings.Add(d);
            }
            CurrentRadiosonde = sonde;

            // Build merged ISO time axis across loaded models
            var mergedTimes = LoadedSoundings
                .SelectMany(s => s.Times)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(x => x, StringComparer.Ordinal)
                .ToList();

            AvailableIsoTimes.Clear();
            foreach (var ts in mergedTimes)
                AvailableIsoTimes.Add(ts);

            if (AvailableIsoTimes.Count > 0)
            {
                // Snap to current hour or index 0
                string nowIso = DateTime.Now.ToString("yyyy-MM-ddTHH:00", CultureInfo.InvariantCulture);
                int idx = mergedTimes.FindIndex(t => string.CompareOrdinal(t, nowIso) >= 0);
                SelectedThermoTimeIndex = idx >= 0 ? idx : 0;
            }
            else
            {
                SelectedThermoTimeIndex = 0;
            }

            RebuildIndicesTable();

            string sondeNote = sonde != null
                ? string.Format(Cz, " + ČHMÚ {0} ({1:HH:mm} UTC)", sonde.StationName, sonde.ObservedAtUtc)
                : "";
            StatusText = string.Format(Cz, "Termodiagram: {0} modelů{1}", LoadedSoundings.Count, sondeNote);
            PublishCurrentTimeline();
        }

        partial void OnSelectedThermoTimeIndexChanged(int value)
        {
            RebuildIndicesTable();
            DataUpdated?.Invoke();
        }

        public void RebuildIndicesTable()
        {
            IndexRows.Clear();
            string iso = ActiveThermoIsoTime;

            if (ShowLiveRadiosonde && CurrentRadiosonde != null && CurrentRadiosonde.Levels.Count > 0)
            {
                double? t850 = CurrentRadiosonde.T850;
                double? t500 = CurrentRadiosonde.T500;
                double? z0 = FindRadiosondeZeroAltitudeM(CurrentRadiosonde);

                IndexRows.Add(new SoundingIndexRow
                {
                    SourceName = string.Format(Cz, "🎈 ČHMÚ {0} ({1:dd.MM. HH}Z)", CurrentRadiosonde.StationName, CurrentRadiosonde.ObservedAtUtc),
                    AccentColor = new RgbaColor(248, 250, 252, 255),
                    T850 = FormatOpt(t850, "0.0", " °C"),
                    T500 = FormatOpt(t500, "0.0", " °C"),
                    ZeroLevel = z0.HasValue ? string.Format(Cz, "{0:0} m", z0.Value) : "—",
                    Lcl = "—",
                    Ccl = CurrentRadiosonde.ConvectiveTempC.HasValue ? string.Format(Cz, "Tc {0:0.0} °C", CurrentRadiosonde.ConvectiveTempC.Value) : "—",
                    TwZero = "—",
                    Cape = CurrentRadiosonde.MuCape.HasValue ? string.Format(Cz, "{0:0} J/kg", CurrentRadiosonde.MuCape.Value) : "—",
                    IsRadiosonde = true
                });
            }

            foreach (var ms in LoadedSoundings)
            {
                int ti = !string.IsNullOrEmpty(iso) ? ms.GetTimeIndexForIso(iso) : 0;
                if (ti < 0 && ms.Times.Count > 0) ti = 0;
                if (ti < 0) continue;

                double? t850 = ms.GetTemp(850, ti);
                double? t500 = ms.GetTemp(500, ti);
                double? fzl = (ms.FreezingSeries != null && ti < ms.FreezingSeries.Length) ? ms.FreezingSeries[ti] : null;
                double? cape = (ms.CapeSeries != null && ti < ms.CapeSeries.Length) ? ms.CapeSeries[ti] : null;

                double? tSurf = ms.GetTemp(1000, ti) ?? ms.GetTemp(975, ti) ?? ms.GetTemp(950, ti);
                double? tdSurf = ms.GetDewPoint(1000, ti) ?? ms.GetDewPoint(975, ti) ?? ms.GetDewPoint(950, ti);
                double? lclHpa = null;
                if (tSurf.HasValue && tdSurf.HasValue)
                {
                    var parcel = ThermodiagramDataService.ComputeParcelProfile(1000, tSurf.Value, tdSurf.Value, p => ms.InterpolateEnvTemp(p, ti));
                    lclHpa = parcel?.LclHpa;
                }

                // Compute CCL and Tw0 from model column
                double? tw0Hpa = ZeroIsothermPhysics.FindPrimaryZeroCrossingHpa(p =>
                {
                    double? tv = ms.GetTemp(p, ti);
                    if (!tv.HasValue) return null;
                    if (ms.RhByLevel.TryGetValue(p, out var rhArr) && rhArr != null && ti < rhArr.Length && rhArr[ti].HasValue)
                        return ZeroIsothermPhysics.ComputeIsobaricWetBulbC(tv.Value, rhArr[ti].Value, p);
                    return null;
                }, out _);

                double? cclHpa = null;
                if (tSurf.HasValue && tdSurf.HasValue)
                {
                    cclHpa = ZeroIsothermPhysics.ComputeCcl(1000.0, tdSurf.Value, p => ms.InterpolateEnvTemp(p, ti), out _);
                }

                IndexRows.Add(new SoundingIndexRow
                {
                    SourceName = ms.ShortName ?? ms.DisplayName,
                    AccentColor = ms.LineColor,
                    T850 = FormatOpt(t850, "0.0", " °C"),
                    T500 = FormatOpt(t500, "0.0", " °C"),
                    ZeroLevel = fzl.HasValue ? string.Format(Cz, "{0:0} m", fzl.Value) : "—",
                    Lcl = lclHpa.HasValue ? string.Format(Cz, "{0:0} hPa ({1} m)", lclHpa.Value, ms.InterpolateAltitudeMeters(lclHpa.Value, ti)) : "—",
                    Ccl = cclHpa.HasValue ? string.Format(Cz, "{0:0} hPa", cclHpa.Value) : "—",
                    TwZero = tw0Hpa.HasValue ? string.Format(Cz, "{0:0} hPa ({1} m)", tw0Hpa.Value, ms.InterpolateAltitudeMeters(tw0Hpa.Value, ti)) : "—",
                    Cape = cape.HasValue ? string.Format(Cz, "{0:0} J/kg", cape.Value) : "—"
                });
            }
        }

        public ZeroIsothermRenderRequest BuildZeroIsothermRequest()
        {
            return new ZeroIsothermRenderRequest
            {
                Profile = CurrentZeroProfile,
                ShowZeroTemp = ShowZeroTemp,
                ShowWetBulbZero = ShowWetBulbZero,
                ShowCcl = ShowCcl,
                IsDarkTheme = IsDarkTheme
            };
        }

        public ThermodiagramRenderRequest BuildThermodiagramRequest()
        {
            return new ThermodiagramRenderRequest
            {
                LocationTitle = LocationTitle,
                ActiveIsoTime = ActiveThermoIsoTime,
                Models = LoadedSoundings,
                LiveRadiosonde = CurrentRadiosonde,
                ShowLiveRadiosonde = ShowLiveRadiosonde,
                UseEmagram = UseEmagram,
                IsDarkTheme = IsDarkTheme
            };
        }

        private static double? FindRadiosondeZeroAltitudeM(RadiosondeProfile sonde)
        {
            if (sonde?.Levels == null || sonde.Levels.Count < 2) return null;
            for (int i = 0; i < sonde.Levels.Count - 1; i++)
            {
                var a = sonde.Levels[i];
                var b = sonde.Levels[i + 1];
                if ((a.TempC >= 0 && b.TempC <= 0) || (a.TempC <= 0 && b.TempC >= 0))
                {
                    double dt = b.TempC - a.TempC;
                    double frac = Math.Abs(dt) < 1e-6 ? 0.5 : (0.0 - a.TempC) / dt;
                    return a.AltitudeM + frac * (b.AltitudeM - a.AltitudeM);
                }
            }
            return null;
        }

        private static string FormatOpt(double? v, string fmt, string suffix)
        {
            return v.HasValue ? v.Value.ToString(fmt, Cz) + suffix : "—";
        }
    }
}

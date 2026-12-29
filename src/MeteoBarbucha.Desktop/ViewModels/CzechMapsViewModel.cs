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
using MeteoBarbucha.Desktop.Infrastructure;
using MeteoBarbucha.Rendering;

namespace MeteoBarbucha.Desktop.ViewModels
{
    public enum CzechSubViewMode
    {
        MultiView = 0,
        KrajeTable = 1,
        OrpTable = 2
    }

    public partial class SelectableModelItem : ObservableObject
    {
        public WeatherModelInfo Info { get; }
        public string Id => Info.Id;
        public string DisplayName => Info.DisplayName;
        public string CategoryTag => CzechData.IsHighResModel(Info.Id) ? "Hi-Res"
            : CzechData.IsNeighborCountryModel(Info.Id) ? "Okolní"
            : CzechData.IsGlobalModel(Info.Id) ? "Globální" : "Alt";

        [ObservableProperty] private bool _isSelected;
        [ObservableProperty] private string _runBadge = "";

        public SelectableModelItem(WeatherModelInfo info, bool isSelected)
        {
            Info = info;
            _isSelected = isSelected;
        }
    }

    public sealed class RegionTableRow
    {
        public string RegionName { get; set; }
        public string RegionCode { get; set; }
        public List<string> ModelCells { get; set; } = new();
        public string MedianText { get; set; }
        public string MeanText { get; set; }
        public string SpreadText { get; set; }
        public bool IsVerificationRow { get; set; }
    }

    public partial class CzechMapsViewModel : ObservableObject
    {
        private readonly WeatherService _weatherService = new();
        private readonly CuzkTileCacheManager _tileCache;
        private readonly AppSettingsV2 _settings;
        private bool _batchChangingModels;
        private bool _isInitializingSettings = true;
        private CancellationTokenSource _modelRefreshDebounceCts;
        private readonly Dictionary<string, (DateTime SavedUtc, ForecastResult Result)> _sessionForecastCache = new(StringComparer.Ordinal);
        private static readonly TimeSpan SessionForecastCacheTtl = TimeSpan.FromMinutes(10);
        private const int MaxSessionForecastCacheEntries = 20;
        private bool _orpTableDirty;

        public PeriodSelectorViewModel Period { get; }
        public ObservableCollection<WeatherParameterInfo> Parameters { get; } = new();
        public ObservableCollection<SelectableModelItem> Models { get; } = new();
        public ObservableCollection<RegionTableRow> KrajeRows { get; } = new();
        public ObservableCollection<RegionTableRow> OrpRows { get; } = new();
        public ObservableCollection<string> TableColumns { get; } = new();

        public event Action DataUpdated;
        public event Action VisualStepUpdated;
        public event Action AutoRefreshRequested;
        public event Action<double, double, string, string> PointClicked;
        public event Action<string> CursorHoverReported;
        public event Action<string> StatusReported;
        public event Action<int, string, string> TimelineUpdated;
        public event Action<string, bool> ChmiStatusUpdated;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(IsMultiView))]
        [NotifyPropertyChangedFor(nameof(IsKrajeTableView))]
        [NotifyPropertyChangedFor(nameof(IsOrpTableView))]
        private CzechSubViewMode _subView = CzechSubViewMode.MultiView;

        [ObservableProperty] private CzechWeatherParameter _selectedParameter = CzechWeatherParameter.TotalPrecipitation;
        [ObservableProperty] private ComparisonMode _comparisonMode = ComparisonMode.StandardValues;
        [ObservableProperty] private bool _showChmiStations = true;
        [ObservableProperty] private bool _showOrpBorders;
        [ObservableProperty] private bool _showDistrictTowns;
        [ObservableProperty] private bool _showHighways;
        [ObservableProperty] private double _zoomLevel = 1.0;
        [ObservableProperty] private string _orpSearchFilter = "";
        [ObservableProperty] private string _verificationSummaryText = "Verifikace ČHMÚ: čeká na data";
        [ObservableProperty] private int _activeTimelineStep = -1;

        public ForecastResult CurrentForecast { get; private set; }
        public ChmiVerificationSummary LastVerification { get; private set; }
        public CuzkTileCacheManager TileCache => _tileCache;

        public bool IsMultiView => SubView == CzechSubViewMode.MultiView;
        public bool IsKrajeTableView => SubView == CzechSubViewMode.KrajeTable;
        public bool IsOrpTableView => SubView == CzechSubViewMode.OrpTable;

        public CzechMapsViewModel(AppSettingsV2 settings, CuzkTileCacheManager tileCache, PeriodSelectorViewModel sharedPeriod = null)
        {
            _settings = settings ?? new AppSettingsV2();
            _tileCache = tileCache ?? new CuzkTileCacheManager();
            Period = sharedPeriod ?? new PeriodSelectorViewModel();

            foreach (var p in CzechData.Parameters)
                Parameters.Add(p);

            if (Parameters.Any(p => p.Parameter == _settings.GetSelectedParameter()))
                SelectedParameter = _settings.GetSelectedParameter();

            ShowOrpBorders = _settings.ShowOrpBorders;
            ShowDistrictTowns = _settings.ShowDistrictTowns;
            ShowHighways = _settings.ShowHighways;

            var defaultSelected = new HashSet<string>(_settings.SelectedModelIds ?? new List<string>(), StringComparer.OrdinalIgnoreCase);
            if (defaultSelected.Count == 0)
            {
                defaultSelected.Add(ModelIds.AladinCz);
                defaultSelected.Add(ModelIds.IconD2);
                defaultSelected.Add(ModelIds.IconEu);
                defaultSelected.Add(ModelIds.EcmwfIfs);
            }

            foreach (var m in CzechData.AvailableModels)
            {
                var item = new SelectableModelItem(m, defaultSelected.Contains(m.Id));
                item.PropertyChanged += OnModelSelectionChanged;
                Models.Add(item);
            }

            _isInitializingSettings = false;
            Period.PeriodChanged += OnPeriodChanged;
            Period.RollingWindowChanged += OnRollingWindowChanged;
            Period.SettingsChanged += OnPeriodSettingsChanged;
        }

        [RelayCommand]
        public void SetSubView(CzechSubViewMode mode)
        {
            SubView = mode;
            if (mode == CzechSubViewMode.OrpTable && _orpTableDirty)
                RebuildOrpRowsOnly();
            DataUpdated?.Invoke();
        }

        public void DataUpdatedInvokeSafe() => DataUpdated?.Invoke();

        public void RequestAutoRefreshForParameterChange()
        {
            CancelPendingModelRefresh();
            if (GetSelectedModels().Count > 0)
                AutoRefreshRequested?.Invoke();
        }

        [RelayCommand]
        public void ClearModelSelection()
        {
            CancelPendingModelRefresh();
            _batchChangingModels = true;
            try
            {
                foreach (var m in Models)
                    m.IsSelected = false;
            }
            finally
            {
                _batchChangingModels = false;
            }

            SaveCurrentPreferences();
            StatusReported?.Invoke("Výběr modelů zrušen — vyberte alespoň jeden model.");
            DataUpdated?.Invoke();
        }

        [RelayCommand]
        public void SelectModelPreset(string preset)
        {
            _batchChangingModels = true;
            try
            {
                foreach (var m in Models)
                {
                    m.IsSelected = preset switch
                    {
                        "hires" => CzechData.IsHighResModel(m.Id),
                        "neighbor" => CzechData.IsNeighborCountryModel(m.Id),
                        "global" => CzechData.IsGlobalModel(m.Id),
                        "alt" => !CzechData.IsOpenMeteoModel(m.Id),
                        _ => m.IsSelected
                    };
                }
            }
            finally
            {
                _batchChangingModels = false;
            }

            SaveCurrentPreferences();
            HandleModelsSelectionUpdated();
        }

        [RelayCommand]
        public void AdjustZoom(double delta)
        {
            ZoomLevel = Math.Clamp(Math.Round(ZoomLevel + delta, 2), 1.0, 4.0);
            DataUpdated?.Invoke();
        }

        public List<WeatherModelInfo> GetSelectedModels()
        {
            return Models.Where(m => m.IsSelected).Select(m => m.Info).ToList();
        }

        private void OnModelSelectionChanged(object sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (!_isInitializingSettings && !_batchChangingModels && e.PropertyName == nameof(SelectableModelItem.IsSelected))
            {
                SaveCurrentPreferences();
                HandleModelsSelectionUpdated();
            }
        }

        private void CancelPendingModelRefresh()
        {
            var prev = Interlocked.Exchange(ref _modelRefreshDebounceCts, null);
            if (prev != null)
            {
                try { prev.Cancel(); } catch { }
                prev.Dispose();
            }
        }

        private void HandleModelsSelectionUpdated()
        {
            CancelPendingModelRefresh();
            var selected = GetSelectedModels();
            if (selected.Count == 0)
            {
                StatusReported?.Invoke("Není vybrán žádný model — vyberte alespoň jeden model.");
                DataUpdated?.Invoke();
                return;
            }

            // Immediately update Multi-view cards so unchecked models disappear with zero latency
            DataUpdated?.Invoke();

            // Check if every selected model already exists in CurrentForecast for the current parameter
            bool needsFetch = CurrentForecast == null ||
                              CurrentForecast.Parameter != SelectedParameter ||
                              CurrentForecast.Models == null;
            if (!needsFetch)
            {
                var loadedIds = new HashSet<string>(CurrentForecast.Models.Select(m => m.Id), StringComparer.OrdinalIgnoreCase);
                foreach (var m in selected)
                {
                    if (!loadedIds.Contains(m.Id))
                    {
                        needsFetch = true;
                        break;
                    }
                }
            }

            if (!needsFetch)
            {
                RebuildTables();
                DataUpdated?.Invoke();
                return;
            }

            ScheduleDebouncedAutoRefresh(420);
        }

        private void OnPeriodChanged()
        {
            if (_isInitializingSettings || GetSelectedModels().Count == 0)
                return;

            ScheduleDebouncedAutoRefresh(280);
        }

        private void ScheduleDebouncedAutoRefresh(int delayMs)
        {
            CancelPendingModelRefresh();
            var cts = new CancellationTokenSource();
            _modelRefreshDebounceCts = cts;
            _ = TriggerDebouncedModelRefreshAsync(cts, delayMs);
        }

        private async Task TriggerDebouncedModelRefreshAsync(CancellationTokenSource cts, int delayMs)
        {
            try
            {
                await Task.Delay(delayMs, cts.Token);
                if (!cts.IsCancellationRequested && GetSelectedModels().Count > 0)
                    AutoRefreshRequested?.Invoke();
            }
            catch (OperationCanceledException)
            {
            }
            finally
            {
                Interlocked.CompareExchange(ref _modelRefreshDebounceCts, null, cts);
                cts.Dispose();
            }
        }

        private void OnPeriodSettingsChanged()
        {
            SaveCurrentPreferences();
        }

        private void SaveCurrentPreferences()
        {
            _settings.SelectedParameterKey = SelectedParameter.ToString();
            _settings.ShowOrpBorders = ShowOrpBorders;
            _settings.ShowDistrictTowns = ShowDistrictTowns;
            _settings.ShowHighways = ShowHighways;
            _settings.SelectedModelIds = Models
                .Where(m => m.IsSelected)
                .Select(m => m.Id)
                .ToList();
            Period.SaveToSettings(_settings);
            SettingsManager.Save(_settings);
        }

        partial void OnShowChmiStationsChanged(bool value)
        {
            VisualStepUpdated?.Invoke();
        }

        partial void OnShowOrpBordersChanged(bool value)
        {
            if (!_isInitializingSettings && _settings != null)
            {
                _settings.ShowOrpBorders = value;
                SettingsManager.Save(_settings);
            }
            VisualStepUpdated?.Invoke();
        }

        partial void OnShowDistrictTownsChanged(bool value)
        {
            if (!_isInitializingSettings && _settings != null)
            {
                _settings.ShowDistrictTowns = value;
                SettingsManager.Save(_settings);
            }
            VisualStepUpdated?.Invoke();
        }

        partial void OnShowHighwaysChanged(bool value)
        {
            if (!_isInitializingSettings && _settings != null)
            {
                _settings.ShowHighways = value;
                SettingsManager.Save(_settings);
            }
            VisualStepUpdated?.Invoke();
        }

        partial void OnSelectedParameterChanged(CzechWeatherParameter value)
        {
            if (!_isInitializingSettings && _settings != null && Models != null)
                SaveCurrentPreferences();
        }

        public async Task FetchAsync(CancellationToken ct = default, bool forceRefresh = false)
        {
            var selected = GetSelectedModels();
            if (selected.Count == 0)
            {
                StatusReported?.Invoke("Vyberte alespoň jeden model ČR v levém panelu.");
                DataUpdated?.Invoke();
                return;
            }
            var (startLocal, endLocal) = Period.ResolveRangeLocal();
            int days = Period.ResolveForecastDays();

            DateTime? startArg = Period.Mode == PeriodSelectionMode.Days ? null : startLocal;
            DateTime? endArg = Period.Mode == PeriodSelectionMode.Days ? null : endLocal;

            string sessionKey = BuildSessionCacheKey(selected, startLocal, endLocal, days);
            ForecastResult result = null;
            bool hitSessionCache = false;
            if (!forceRefresh && _sessionForecastCache.TryGetValue(sessionKey, out var cachedEntry) &&
                (DateTime.UtcNow - cachedEntry.SavedUtc) <= SessionForecastCacheTtl)
            {
                result = cachedEntry.Result;
                hitSessionCache = true;
            }

            if (result == null)
            {
                StatusReported?.Invoke("Stahuji modely ČR (" + CzechData.GetParameterInfo(SelectedParameter).DisplayName + ")...");

                result = await _weatherService.FetchPrecipitationAsync(
                    selected,
                    days,
                    startArg,
                    endArg,
                    SelectedParameter,
                    _settings.MeteologixApiKey,
                    msg => AppLogger.Info("[Mapy ČR] " + msg),
                    ct,
                    _settings.GetDataSourcePreference(),
                    _settings.OpenMeteoCustomKeyOrUrl,
                    null,
                    !_settings.WindUseKmh,
                    _settings.ImgwSparse6hStep,
                    forceRefresh: forceRefresh);

                if (ShowChmiStations && CzechData.IsChmiStationSupported(SelectedParameter))
                {
                    try
                    {
                        var stations = await ChmiOpenDataService.FetchObservationsAsync(
                            SelectedParameter,
                            msg => AppLogger.Info("[ČHMÚ] " + msg),
                            ct,
                            forceRefresh: forceRefresh);
                        result.ChmiStations = stations ?? new List<ChmiStationObservation>();
                        bool online = result.ChmiStations.Count > 0;
                        string transport = ChmiOpenDataService.LastTransportUsed ?? "přímé";
                        ChmiStatusUpdated?.Invoke(
                            online ? string.Format(ColorRamps.CzCulture, "ČHMÚ Live ({0} st. • {1})", result.ChmiStations.Count, transport) : "ČHMÚ (bez aktivních měření)",
                            online);
                    }
                    catch (Exception ex)
                    {
                        AppLogger.Warn("ChmiOpenDataService selhalo: " + HttpNetworkHelper.FormatDetailedError(ex));
                        ChmiStatusUpdated?.Invoke("ČHMÚ nedostupné (viz Log)", false);
                    }
                }

                EnsembleStats.SnapshotBaseValues(result);

                if (_sessionForecastCache.Count >= MaxSessionForecastCacheEntries)
                {
                    string oldestKey = _sessionForecastCache.OrderBy(kv => kv.Value.SavedUtc).First().Key;
                    _sessionForecastCache.Remove(oldestKey);
                }
                _sessionForecastCache[sessionKey] = (DateTime.UtcNow, result);
            }

            result.ActiveComparisonMode = ComparisonMode;
            result.ShowChmiStations = ShowChmiStations;
            result.SelectedTimeStepIndex = -1;
            if (result.RollingWindowHours != Period.RollingWindowHours)
            {
                result.RollingWindowHours = Period.RollingWindowHours;
                EnsembleStats.ApplyRollingWindow(result, result.RollingWindowHours);
            }

            // Pre-build all Multi-view IDW field SKImages in parallel OFF the UI thread so switching
            // parameters paints every card from the hot LRU cache with zero UI-thread stall!
            var visibleKeys = new List<string>(result.Models.Count + 1);
            var selectedIdSet = new HashSet<string>(selected.Select(s => s.Id), StringComparer.OrdinalIgnoreCase);
            foreach (var m in result.Models)
            {
                if (selectedIdSet.Contains(m.Id))
                    visibleKeys.Add(m.Id);
            }
            if (visibleKeys.Count >= 2)
            {
                visibleKeys.Add(EnsembleStats.KeyMin);
                visibleKeys.Add(EnsembleStats.KeyMedian);
                visibleKeys.Add(EnsembleStats.KeyMaxValue);
            }

            await Task.Run(() => CzechMapSkiaRenderer.PrewarmFieldImages(result, visibleKeys, hasCuzkBasemap: false, ct), ct);

            CurrentForecast = result;
            ActiveTimelineStep = -1;

            // Update model run badges
            foreach (var m in Models)
            {
                m.RunBadge = EnsembleStats.FormatShortModelRun(result, m.Id, false) ?? "";
            }

            RebuildTables();

            int steps = result.TimeSteps != null ? result.TimeSteps.Count + 1 : 1;
            string span = FormatDataSpan(result);
            TimelineUpdated?.Invoke(steps, span, "Souhrn");
            string cacheHint = hitSessionCache ? " • z rychlé paměti" : "";
            StatusReported?.Invoke(string.Format(ColorRamps.CzCulture, "Načteno {0} modelů • {1} • {2}{3}", result.Models.Count, CzechData.GetParameterInfo(SelectedParameter).MapTitle, span, cacheHint));
            DataUpdated?.Invoke();
        }

        private string BuildSessionCacheKey(List<WeatherModelInfo> selected, DateTime startLocal, DateTime endLocal, int days)
        {
            string modelKey = string.Join(",", selected.Select(m => m.Id).OrderBy(id => id, StringComparer.OrdinalIgnoreCase));
            string timeKey = Period.Mode == PeriodSelectionMode.Days
                ? "D" + days.ToString(CultureInfo.InvariantCulture) + "|" + DateTime.Now.ToString("yyyyMMddHH", CultureInfo.InvariantCulture)
                : startLocal.ToString("yyyyMMddHH", CultureInfo.InvariantCulture) + "-" + endLocal.ToString("yyyyMMddHH", CultureInfo.InvariantCulture);
            return string.Concat(
                SelectedParameter.ToString(), "|",
                timeKey, "|",
                modelKey, "|",
                _settings.WindUseKmh ? "kmh" : "ms", "|",
                _settings.GetDataSourcePreference().ToString(), "|",
                ShowChmiStations ? "chmi1" : "chmi0", "|",
                string.IsNullOrWhiteSpace(_settings.MeteologixApiKey) ? "nomlx" : "mlx");
        }

        public void SetTimelineStep(int sliderIndex)
        {
            if (CurrentForecast == null) return;
            // Index 0 = Summary (-1), Index 1..N = hourly step 0..N-1
            int stepIdx = sliderIndex <= 0 ? -1 : Math.Min(sliderIndex - 1, (CurrentForecast.TimeSteps?.Count ?? 1) - 1);
            ActiveTimelineStep = stepIdx;
            CurrentForecast.SelectedTimeStepIndex = stepIdx;
            if (IsKrajeTableView || IsOrpTableView)
            {
                RebuildTables();
                DataUpdated?.Invoke();
            }
            else
            {
                VisualStepUpdated?.Invoke();
            }
        }

        partial void OnOrpSearchFilterChanged(string value)
        {
            if (CurrentForecast == null) return;
            RebuildOrpRowsOnly();
            if (IsOrpTableView)
                DataUpdated?.Invoke();
        }

        public void ReportCursorHover(string text)
        {
            CursorHoverReported?.Invoke(text ?? "");
        }

        public void NotifyPointClicked(double lat, double lon, string modelKey)
        {
            string title = string.Format(ColorRamps.CzCulture, "Bod ({0:0.00}°N, {1:0.00}°E)", lat, lon);
            if (CurrentForecast?.ChmiStations != null && CurrentForecast.ChmiStations.Count > 0)
            {
                var nearest = ChmiOpenDataService.FindNearestStation(CurrentForecast.ChmiStations, lat, lon, 35.0, out double km);
                if (nearest != null)
                    title = string.Format(ColorRamps.CzCulture, "{0} ({1:0.00}°N, {2:0.00}°E • ČHMÚ {3:0.0} km)", nearest.Name, lat, lon, km);
            }
            PointClicked?.Invoke(lat, lon, title, modelKey);
        }

        public string ExportKrajeCsv(string path)
        {
            if (CurrentForecast == null) return null;
            return CsvExporter.ExportToCsv(path, CurrentForecast, RegionAggregationMode.RegionAverage);
        }

        private void OnRollingWindowChanged()
        {
            if (CurrentForecast == null) return;
            CurrentForecast.RollingWindowHours = Period.RollingWindowHours;
            ActiveTimelineStep = -1;
            CurrentForecast.SelectedTimeStepIndex = -1;
            EnsembleStats.ApplyRollingWindow(CurrentForecast, Period.RollingWindowHours);
            RebuildTables();
            int steps = CurrentForecast.TimeSteps != null ? CurrentForecast.TimeSteps.Count + 1 : 1;
            TimelineUpdated?.Invoke(steps, FormatDataSpan(CurrentForecast), "Souhrn");
            DataUpdated?.Invoke();
        }

        private void RebuildTables()
        {
            KrajeRows.Clear();
            OrpRows.Clear();
            TableColumns.Clear();
            if (CurrentForecast == null) return;

            var f = CurrentForecast;
            foreach (var m in f.Models)
            {
                string run = EnsembleStats.FormatShortModelRun(f, m.Id, false) ?? "";
                TableColumns.Add(string.IsNullOrEmpty(run) ? m.DisplayName : m.DisplayName + " [" + run + "]");
            }

            foreach (var reg in CzechData.Regions)
            {
                var row = new RegionTableRow { RegionName = reg.Name, RegionCode = reg.Code };
                var vals = new List<double>();
                foreach (var m in f.Models)
                {
                    double? v = GetRegionEffectiveValue(f, reg.Code, m.Id);
                    row.ModelCells.Add(v.HasValue ? ColorRamps.FormatCz(v.Value, "0.0") : "—");
                    if (v.HasValue) vals.Add(v.Value);
                }
                if (vals.Count > 0)
                {
                    vals.Sort();
                    double med = vals.Count % 2 == 1 ? vals[vals.Count / 2] : 0.5 * (vals[vals.Count / 2 - 1] + vals[vals.Count / 2]);
                    row.MedianText = ColorRamps.FormatCz(med, "0.0");
                    row.MeanText = ColorRamps.FormatCz(vals.Average(), "0.0");
                    row.SpreadText = ColorRamps.FormatCz(vals[vals.Count - 1] - vals[0], "0.0");
                }
                else { row.MedianText = row.MeanText = row.SpreadText = "—"; }
                KrajeRows.Add(row);
            }

            // Live ČHMÚ Bias/MAE/RMSE Verification rows
            LastVerification = EnsembleStats.ComputeChmiVerification(f);
            if (LastVerification != null && LastVerification.ByModel.Count > 0)
            {
                var biasRow = new RegionTableRow { RegionName = "Bias vs. ČHMÚ (M − O)", IsVerificationRow = true };
                var maeRow = new RegionTableRow { RegionName = "MAE vs. ČHMÚ (přesnost)", IsVerificationRow = true };
                foreach (var m in f.Models)
                {
                    if (LastVerification.ByModel.TryGetValue(m.Id, out var st) && st.SampleCount > 0)
                    {
                        biasRow.ModelCells.Add((st.Bias >= 0 ? "+" : "") + ColorRamps.FormatCz(st.Bias, "0.0"));
                        maeRow.ModelCells.Add(ColorRamps.FormatCz(st.Mae, "0.0") + (st.IsBestMae ? " ★" : ""));
                    }
                    else { biasRow.ModelCells.Add("—"); maeRow.ModelCells.Add("—"); }
                }
                if (LastVerification.EnsembleMedian != null && LastVerification.EnsembleMedian.SampleCount > 0)
                {
                    biasRow.MedianText = (LastVerification.EnsembleMedian.Bias >= 0 ? "+" : "") + ColorRamps.FormatCz(LastVerification.EnsembleMedian.Bias, "0.0");
                    maeRow.MedianText = ColorRamps.FormatCz(LastVerification.EnsembleMedian.Mae, "0.0");
                }
                KrajeRows.Add(biasRow);
                KrajeRows.Add(maeRow);
                VerificationSummaryText = string.Format(ColorRamps.CzCulture, "Verifikace ČHMÚ: {0} stanic • nejlepší: {1}", LastVerification.MatchedStations, LastVerification.BestModelName ?? "—");
            }

            if (IsOrpTableView)
                RebuildOrpRowsOnly();
            else
                _orpTableDirty = true;
        }

        private void RebuildOrpRowsOnly()
        {
            _orpTableDirty = false;
            OrpRows.Clear();
            var f = CurrentForecast;
            if (f == null) return;
            var orpData = OrpCatalog.ComputeOrpTable(f, RegionAggregationMode.RegionAverage);
            string filter = (OrpSearchFilter ?? "").Trim();
            foreach (var orp in OrpCatalog.GetAllOrps())
            {
                if (!string.IsNullOrEmpty(filter) && !orp.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)) continue;
                var row = new RegionTableRow { RegionName = orp.Name, RegionCode = orp.RegionCode };
                if (orpData.TryGetValue(orp.Name, out var byKey))
                {
                    foreach (var m in f.Models)
                        row.ModelCells.Add(byKey.TryGetValue(m.Id, out double? v) && v.HasValue ? ColorRamps.FormatCz(v.Value, "0.0") : "—");
                    row.MedianText = byKey.TryGetValue(EnsembleStats.KeyMedian, out double? mv) && mv.HasValue ? ColorRamps.FormatCz(mv.Value, "0.0") : "—";
                    row.MeanText = byKey.TryGetValue(EnsembleStats.KeyMean, out double? av) && av.HasValue ? ColorRamps.FormatCz(av.Value, "0.0") : "—";
                    row.SpreadText = byKey.TryGetValue(EnsembleStats.KeySpread, out double? sv) && sv.HasValue ? ColorRamps.FormatCz(sv.Value, "0.0") : "—";
                }
                OrpRows.Add(row);
            }
        }

        public static double? GetRegionEffectiveValue(ForecastResult f, string regionCode, string modelKey)
        {
            if (f == null) return null;
            if (f.SelectedTimeStepIndex < 0 && f.RegionModelSums != null && f.RegionModelSums.TryGetValue(regionCode, out var byM) && byM.TryGetValue(modelKey, out double? direct))
                return direct;

            double sum = 0; int cnt = 0;
            foreach (var gp in f.GridPoints)
            {
                if (gp.RegionCode != regionCode) continue;
                double? v = WeatherService.GetEffectiveGridPointValue(f, gp, modelKey, f.SelectedTimeStepIndex);
                if (v.HasValue) { sum += v.Value; cnt++; }
            }
            return cnt > 0 ? sum / cnt : (double?)null;
        }

        public static string FormatDataSpan(ForecastResult f)
        {
            if (f?.TimeSteps == null || f.TimeSteps.Count == 0) return f?.PeriodDescription ?? "";
            if (DateTime.TryParse(f.TimeSteps[0], CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime s) &&
                DateTime.TryParse(f.TimeSteps[f.TimeSteps.Count - 1], CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime eLast))
            {
                DateTime eExcl = eLast.AddHours(1);
                return string.Format(ColorRamps.CzCulture, "Data: {0:dd.MM. HH:mm} – {1:dd.MM. HH:mm} ({2:0} h)", s, eExcl, Math.Max(1, (eExcl - s).TotalHours));
            }
            return f.PeriodDescription ?? "";
        }
    }
}

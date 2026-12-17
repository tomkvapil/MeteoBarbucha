using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Text;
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
    public sealed class ShiftOverviewRow
    {
        public string RegionName { get; set; }
        public string Tmin { get; set; }
        public string Tmax { get; set; }
        public string Precip { get; set; }
        public string Snow { get; set; }
        public string Wind { get; set; }
        public string Weather { get; set; }
    }

    public partial class ShiftOverviewViewModel : ObservableObject
    {
        private readonly AppSettingsV2 _settings;
        private readonly CuzkTileCacheManager _tileCache;
        private readonly Func<List<WeatherModelInfo>> _modelsProvider;
        private CancellationTokenSource _periodRefreshDebounceCts;

        public PeriodSelectorViewModel Period { get; }
        public ObservableCollection<ShiftOverviewRow> Rows { get; } = new();
        public ObservableCollection<string> SourceKeys { get; } = new();
        public ObservableCollection<string> SourceLabels { get; } = new();

        public event Action DataUpdated;
        public event Action AutoRefreshRequested;
        public event Action<string> StatusReported;
        public event Action<string> CursorHoverReported;

        [ObservableProperty] private bool _isTableMode = true;
        [ObservableProperty] private int _selectedSourceIndex;
        [ObservableProperty] private bool _showOrpBorders;
        [ObservableProperty] private bool _showDistrictTowns;
        [ObservableProperty] private bool _showHighways;
        [ObservableProperty] private CuzkMapStyle _basemapStyle = CuzkMapStyle.GrayDesaturated;

        public ForecastOverviewBundle CurrentBundle { get; private set; }
        public CuzkTileCacheManager TileCache => _tileCache;

        public string ActiveSourceKey =>
            SelectedSourceIndex >= 0 && SelectedSourceIndex < SourceKeys.Count
                ? SourceKeys[SelectedSourceIndex]
                : EnsembleStats.KeyMedian;

        public ShiftOverviewViewModel(
            AppSettingsV2 settings,
            CuzkTileCacheManager tileCache,
            PeriodSelectorViewModel sharedPeriod,
            Func<List<WeatherModelInfo>> modelsProvider)
        {
            _settings = settings ?? new AppSettingsV2();
            _tileCache = tileCache ?? new CuzkTileCacheManager();
            Period = sharedPeriod ?? new PeriodSelectorViewModel();
            _modelsProvider = modelsProvider;
            _showOrpBorders = _settings.ShowOrpBorders;
            _showDistrictTowns = _settings.ShowDistrictTowns;
            _showHighways = _settings.ShowHighways;

            SourceKeys.Add(EnsembleStats.KeyMedian);
            SourceLabels.Add("Ansámbl — Medián");

            Period.PeriodChanged += OnPeriodChanged;
        }

        private void OnPeriodChanged()
        {
            var prev = Interlocked.Exchange(ref _periodRefreshDebounceCts, null);
            if (prev != null)
            {
                try { prev.Cancel(); } catch { }
                prev.Dispose();
            }
            var cts = new CancellationTokenSource();
            _periodRefreshDebounceCts = cts;
            _ = TriggerDebouncedPeriodRefreshAsync(cts);
        }

        private async Task TriggerDebouncedPeriodRefreshAsync(CancellationTokenSource cts)
        {
            try
            {
                await Task.Delay(280, cts.Token);
                if (!cts.IsCancellationRequested)
                    AutoRefreshRequested?.Invoke();
            }
            catch (OperationCanceledException)
            {
            }
            finally
            {
                Interlocked.CompareExchange(ref _periodRefreshDebounceCts, null, cts);
                cts.Dispose();
            }
        }

        public void NotifyVisualRefresh() => DataUpdated?.Invoke();
        public void ReportCursorHover(string text) => CursorHoverReported?.Invoke(text ?? "");

        [RelayCommand]
        public void SetViewMode(bool tableMode)
        {
            IsTableMode = tableMode;
            DataUpdated?.Invoke();
        }

        public async Task FetchAsync(CancellationToken ct = default)
        {
            var (startLocal, endLocal) = Period.ResolveRangeLocal();
            var models = _modelsProvider?.Invoke();
            if (models == null || models.Count == 0)
                models = CzechData.AvailableModels.FindAll(m => CzechData.IsHighResModel(m.Id));
            StatusReported?.Invoke("Stahuji přehled směny (6 parametrů jedním dotazem)...");

            var bundle = await ForecastOverviewService.FetchOverviewAsync(
                models, startLocal, endLocal, !_settings.WindUseKmh, _settings.OpenMeteoCustomKeyOrUrl,
                msg => AppLogger.Info("[Přehled 6×] " + msg), ct);

            CurrentBundle = bundle;
            SourceKeys.Clear();
            SourceLabels.Clear();
            SourceKeys.Add(EnsembleStats.KeyMedian);
            SourceLabels.Add("Ansámbl — Medián (" + bundle.Models.Count + " mod.)");
            foreach (var m in bundle.Models)
            {
                string run = EnsembleStats.FormatShortModelRun(bundle.Tmax ?? bundle.Precip, m.Id, false) ?? "";
                SourceKeys.Add(m.Id);
                SourceLabels.Add(string.IsNullOrEmpty(run) ? m.DisplayName : m.DisplayName + " [" + run + "]");
            }
            SelectedSourceIndex = 0;

            RebuildRows();
            StatusReported?.Invoke("Přehled 6 parametrů načten: " + bundle.PeriodDescription);
            DataUpdated?.Invoke();
        }

        partial void OnSelectedSourceIndexChanged(int value)
        {
            RebuildRows();
            DataUpdated?.Invoke();
        }

        partial void OnShowOrpBordersChanged(bool value)
        {
            if (_settings != null)
            {
                _settings.ShowOrpBorders = value;
                SettingsManager.Save(_settings);
            }
            DataUpdated?.Invoke();
        }

        partial void OnShowDistrictTownsChanged(bool value)
        {
            if (_settings != null)
            {
                _settings.ShowDistrictTowns = value;
                SettingsManager.Save(_settings);
            }
            DataUpdated?.Invoke();
        }

        partial void OnShowHighwaysChanged(bool value)
        {
            if (_settings != null)
            {
                _settings.ShowHighways = value;
                SettingsManager.Save(_settings);
            }
            DataUpdated?.Invoke();
        }

        private void RebuildRows()
        {
            Rows.Clear();
            var b = CurrentBundle;
            if (b == null) return;
            string key = ActiveSourceKey;
            string wUnit = b.WindInMs ? "m/s" : "km/h";

            foreach (var reg in CzechData.Regions)
            {
                double? tmin = GetVal(b.Tmin, reg.Code, key);
                double? tmax = GetVal(b.Tmax, reg.Code, key);
                double? prec = GetVal(b.Precip, reg.Code, key);
                double? snow = GetVal(b.Snow, reg.Code, key);
                double? wind = GetVal(b.Wind, reg.Code, key);
                double? gust = GetVal(b.WindGusts, reg.Code, key);
                double? wmo = GetVal(b.Weather, reg.Code, key);

                Rows.Add(new ShiftOverviewRow
                {
                    RegionName = reg.Name,
                    Tmin = tmin.HasValue ? ColorRamps.FormatCz(tmin.Value, "0.0") + " °C" : "—",
                    Tmax = tmax.HasValue ? ColorRamps.FormatCz(tmax.Value, "0.0") + " °C" : "—",
                    Precip = prec.HasValue ? ColorRamps.FormatCz(prec.Value, "0.0") + " mm" : "—",
                    Snow = snow.HasValue ? ColorRamps.FormatCz(snow.Value, "0.0") + " cm" : "—",
                    Wind = wind.HasValue
                        ? ColorRamps.FormatCz(wind.Value, "0.0") + (gust.HasValue ? " / " + ColorRamps.FormatCz(gust.Value, "0.0") : "") + " " + wUnit
                        : "—",
                    Weather = wmo.HasValue ? CzechData.GetWmoShortLabel(wmo.Value) : "—"
                });
            }
        }

        public string ExportCsv(string filePath)
        {
            var sb = new StringBuilder();
            sb.AppendLine("Kraj;Tmin;Tmax;Srazky;Snih;Vitr_Narazy;Prevladajici_pocasi");
            foreach (var r in Rows)
                sb.AppendLine(string.Join(";", r.RegionName, r.Tmin, r.Tmax, r.Precip, r.Snow, r.Wind, r.Weather));
            File.WriteAllText(filePath, sb.ToString(), new UTF8Encoding(true));
            return filePath;
        }

        private static double? GetVal(ForecastResult f, string regionCode, string modelKey)
        {
            if (f == null) return null;
            if (modelKey == EnsembleStats.KeyMedian)
            {
                var vals = new List<double>();
                foreach (var m in f.Models)
                {
                    double? v = CzechMapsViewModel.GetRegionEffectiveValue(f, regionCode, m.Id);
                    if (v.HasValue) vals.Add(v.Value);
                }
                if (vals.Count == 0) return null;
                vals.Sort();
                return vals.Count % 2 == 1 ? vals[vals.Count / 2] : 0.5 * (vals[vals.Count / 2 - 1] + vals[vals.Count / 2]);
            }
            return CzechMapsViewModel.GetRegionEffectiveValue(f, regionCode, modelKey);
        }
    }
}

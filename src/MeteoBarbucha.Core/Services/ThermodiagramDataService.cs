using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MeteoBarbucha.Core.Geo;
using MeteoBarbucha.Core.Infrastructure;
using MeteoBarbucha.Core.Models;
using MeteoBarbucha.Core.Physics;

namespace MeteoBarbucha.Core.Services
{
    public class ModelSoundingData
    {
        public string ModelKey { get; set; }
        public string ApiModelId { get; set; }
        public string DisplayName { get; set; }
        public string ShortName { get; set; }
        public string ProxyNote { get; set; }
        public RgbaColor LineColor { get; set; }
        public List<string> Times { get; set; } = new List<string>();
        public Dictionary<string, int> TimeIndex { get; set; } = new Dictionary<string, int>();
        public Dictionary<int, double?[]> TempByLevel { get; set; } = new Dictionary<int, double?[]>();
        public Dictionary<int, double?[]> RhByLevel { get; set; } = new Dictionary<int, double?[]>();
        public Dictionary<int, double?[]> WindByLevel { get; set; } = new Dictionary<int, double?[]>();
        public Dictionary<int, double?[]> WindDirByLevel { get; set; } = new Dictionary<int, double?[]>();
        public Dictionary<int, double?[]> GphByLevel { get; set; } = new Dictionary<int, double?[]>();
        public double?[] CapeSeries { get; set; }
        public double?[] CinSeries { get; set; }
        public double?[] FreezingSeries { get; set; }
        public double?[] SurfaceTempSeries { get; set; }
        public double?[] SurfaceDewPointSeries { get; set; }
        public double?[] SurfacePressureSeries { get; set; }
        public string LoadError { get; set; }

        public int GetTimeIndexForIso(string isoTime)
        {
            if (string.IsNullOrEmpty(isoTime)) return -1;
            return TimeIndex.TryGetValue(isoTime, out int idx) ? idx : -1;
        }

        public double? GetTemp(int p, int ti)
        {
            if (ti >= 0 && TempByLevel.TryGetValue(p, out double?[] arr) && arr != null && ti < arr.Length)
                return arr[ti];
            return null;
        }

        public double? GetDewPoint(int p, int ti)
        {
            double? t = GetTemp(p, ti);
            if (t.HasValue && ti >= 0 && RhByLevel.TryGetValue(p, out double?[] rhArr) && rhArr != null && ti < rhArr.Length && rhArr[ti].HasValue)
                return ThermodiagramDataService.ComputeDewPoint(t.Value, rhArr[ti].Value);
            return null;
        }

        public double? GetWindMs(int p, int ti)
        {
            if (ti >= 0 && WindByLevel.TryGetValue(p, out double?[] arr) && arr != null && ti < arr.Length && arr[ti].HasValue)
                return arr[ti].Value / 3.6;
            return null;
        }

        public double? GetWindDir(int p, int ti)
        {
            if (ti >= 0 && WindDirByLevel.TryGetValue(p, out double?[] arr) && arr != null && ti < arr.Length)
                return arr[ti];
            return null;
        }

        public int GetAltitudeMeters(int p, int ti)
        {
            if (ti >= 0 && GphByLevel.TryGetValue(p, out double?[] arr) && arr != null && ti < arr.Length && arr[ti].HasValue)
                return (int)Math.Round(arr[ti].Value);
            return ZeroIsothermPhysics.ApproxAltitudeMeters(p);
        }

        public int InterpolateAltitudeMeters(double hpa, int ti)
        {
            int[] lvls = ThermodiagramDataService.Levels;
            for (int i = 0; i < lvls.Length - 1; i++)
            {
                int pLow = lvls[i];
                int pHigh = lvls[i + 1];
                if (hpa <= pLow && hpa >= pHigh)
                {
                    double z1 = GetAltitudeMeters(pLow, ti);
                    double z2 = GetAltitudeMeters(pHigh, ti);
                    double frac = (Math.Log(pLow) - Math.Log(hpa)) / (Math.Log(pLow) - Math.Log(pHigh));
                    return (int)Math.Round(z1 + frac * (z2 - z1));
                }
            }
            return ZeroIsothermPhysics.ApproxAltitudeMeters(hpa);
        }

        public double? InterpolateEnvTemp(double pTarget, int ti)
        {
            int[] lvls = ThermodiagramDataService.Levels;
            for (int i = 0; i < lvls.Length - 1; i++)
            {
                int pLow = lvls[i];
                int pHigh = lvls[i + 1];
                if (pTarget <= pLow && pTarget >= pHigh)
                {
                    double? t1 = GetTemp(pLow, ti);
                    double? t2 = GetTemp(pHigh, ti);
                    if (!t1.HasValue || !t2.HasValue) return t1 ?? t2;
                    double frac = (Math.Log(pLow) - Math.Log(pTarget)) / (Math.Log(pLow) - Math.Log(pHigh));
                    return t1.Value + frac * (t2.Value - t1.Value);
                }
            }
            return null;
        }
    }

    public class ZeroIsothermProfileData
    {
        public string ModelKey { get; set; }
        public string ApiModelId { get; set; }
        public string DisplayName { get; set; }
        public string ProxyNote { get; set; }
        public string ValidityRangeNote { get; set; }
        public List<string> Times { get; set; } = new List<string>();
        public Dictionary<int, double?[]> TempByLevel { get; set; } = new Dictionary<int, double?[]>();
        public Dictionary<int, double?[]> TwByLevel { get; set; } = new Dictionary<int, double?[]>();
        public Dictionary<int, double?[]> GphByLevel { get; set; } = new Dictionary<int, double?[]>();
        public double?[] SurfacePressure { get; set; }
        public double?[] SurfaceTd { get; set; }
        public double?[] FreezingLevel { get; set; }
        public ZeroIsothermStepInfo[] StepInfo { get; set; }
    }

    public class ParcelProfileResult
    {
        public List<KeyValuePair<double, double>> ParcelCurvePT = new List<KeyValuePair<double, double>>();
        public double? LclMeters;
        public double? LclHpa;
        public double? LfcHpa;
        public double? ElHpa;
        public double ProfileCape;
        public double ProfileCin;
    }

    public class InversionLayer
    {
        public int BaseHpa;
        public int TopHpa;
        public double BaseTempC;
        public double TopTempC;
        public double DeltaTC => TopTempC - BaseTempC;
    }

    public static class ThermodiagramDataService
    {
        public static readonly int[] Levels = { 1000, 975, 950, 925, 900, 850, 800, 700, 600, 500, 400, 300, 200 };

        public static readonly RgbaColor[] ModelColors = new RgbaColor[]
        {
            RgbaColor.FromArgb(220, 38, 38),   // Crimson Red
            RgbaColor.FromArgb(37, 99, 235),   // Royal Blue
            RgbaColor.FromArgb(5, 150, 105),   // Emerald
            RgbaColor.FromArgb(234, 88, 12),   // Vivid Orange
            RgbaColor.FromArgb(147, 51, 234),  // Purple
            RgbaColor.FromArgb(8, 145, 178),   // Teal/Cyan
            RgbaColor.FromArgb(219, 39, 119),  // Magenta
            RgbaColor.FromArgb(180, 83, 9)     // Amber Brown
        };

        private static readonly HttpClient _http = HttpNetworkHelper.CreateHttpClient(TimeSpan.FromSeconds(24));

        private sealed class CachedSoundingEntry
        {
            public ModelSoundingData Data;
            public DateTime CachedAtUtc;
        }

        private static readonly object _soundingCacheLock = new object();
        private static readonly Dictionary<string, CachedSoundingEntry> _soundingCache =
            new Dictionary<string, CachedSoundingEntry>(StringComparer.OrdinalIgnoreCase);
        private static readonly TimeSpan SoundingCacheTtl = TimeSpan.FromMinutes(20);

        private static string BuildSoundingCacheKey(double lat, double lon, string apiModelId)
            => string.Format(CultureInfo.InvariantCulture, "{0:0.00}|{1:0.00}|{2}", lat, lon, apiModelId ?? "");

        private static ModelSoundingData TryGetCachedSounding(double lat, double lon, string apiModelId)
        {
            string key = BuildSoundingCacheKey(lat, lon, apiModelId);
            lock (_soundingCacheLock)
            {
                if (_soundingCache.TryGetValue(key, out var entry) &&
                    entry?.Data != null &&
                    (DateTime.UtcNow - entry.CachedAtUtc) <= SoundingCacheTtl)
                {
                    return entry.Data;
                }
            }
            return null;
        }

        private static void StoreCachedSounding(double lat, double lon, ModelSoundingData data)
        {
            if (data == null || data.Times == null || data.Times.Count == 0 || !string.IsNullOrEmpty(data.LoadError))
                return;
            string key = BuildSoundingCacheKey(lat, lon, data.ApiModelId);
            lock (_soundingCacheLock)
            {
                if (_soundingCache.Count > 48)
                    _soundingCache.Clear();
                _soundingCache[key] = new CachedSoundingEntry { Data = data, CachedAtUtc = DateTime.UtcNow };
            }
        }

        public static string ResolveApiModel(string modelKey, out string proxyNote)
        {
            if (modelKey == ModelIds.AladinCz)
            {
                proxyNote = "Zdroj výškových hladin: ALADIN Central Europe 2 km";
                return ModelIds.AladinCe;
            }
            if (modelKey == ModelIds.GeoSphereArome1km)
            {
                proxyNote = "Zástupný výškový profil: ALADIN Central Europe 2 km (GeoSphere AROME 1 km je přízemní)";
                return ModelIds.AladinCe;
            }
            if (modelKey == ModelIds.BrightSky)
            {
                proxyNote = "Zástupný výškový profil: DWD ICON-EU (Bright Sky je přízemní)";
                return ModelIds.IconEu;
            }
            if (modelKey == ModelIds.MetNo)
            {
                proxyNote = "Zástupný výškový profil: ECMWF IFS 0.25° (MET Norway je přízemní)";
                return ModelIds.EcmwfIfs;
            }
            if (modelKey == ModelIds.ImgwCosmo || string.Equals(modelKey, "imgw_cosmo", StringComparison.OrdinalIgnoreCase))
            {
                proxyNote = "Zástupný výškový profil: DWD ICON-EU (IMGW GRIB1 je přízemní)";
                return ModelIds.IconEu;
            }
            if (string.IsNullOrEmpty(modelKey) ||
                modelKey.StartsWith("meteologix_", StringComparison.OrdinalIgnoreCase) ||
                EnsembleStats.IsSummaryMapKey(modelKey))
            {
                proxyNote = "Zástupný výškový profil: ECMWF IFS 0.25°";
                return ModelIds.EcmwfIfs;
            }
            proxyNote = null;
            return modelKey;
        }

        public static int GetRecommendedHorizonDays(string apiModelId, int requestedDays = 5)
        {
            if (CzechData.IsGlobalModel(apiModelId))
                return Math.Max(10, Math.Min(10, requestedDays));
            if (apiModelId == ModelIds.IconEu || apiModelId == ModelIds.ArpegeEurope)
                return 6;
            return Math.Max(4, Math.Min(5, requestedDays));
        }

        public static string MakeShortModelLabel(string name)
        {
            if (string.IsNullOrEmpty(name)) return "Model";
            if (name.IndexOf("ALADIN", StringComparison.OrdinalIgnoreCase) >= 0) return "ALADIN 2km";
            if (name.IndexOf("ICON-D2 RUC", StringComparison.OrdinalIgnoreCase) >= 0) return "ICON-D2 RUC";
            if (name.IndexOf("ICON-D2", StringComparison.OrdinalIgnoreCase) >= 0) return "ICON-D2";
            if (name.IndexOf("ICON-EU", StringComparison.OrdinalIgnoreCase) >= 0) return "ICON-EU";
            if (name.IndexOf("ECMWF", StringComparison.OrdinalIgnoreCase) >= 0) return "ECMWF";
            if (name.IndexOf("GFS", StringComparison.OrdinalIgnoreCase) >= 0) return "GFS";
            if (name.IndexOf("GEM", StringComparison.OrdinalIgnoreCase) >= 0) return "GEM";
            if (name.IndexOf("ARPEGE", StringComparison.OrdinalIgnoreCase) >= 0) return "ARPEGE";
            if (name.IndexOf("HARMONIE", StringComparison.OrdinalIgnoreCase) >= 0) return "HARMONIE";
            if (name.IndexOf("C-LAEF", StringComparison.OrdinalIgnoreCase) >= 0) return "C-LAEF";
            if (name.IndexOf("UKMO", StringComparison.OrdinalIgnoreCase) >= 0) return "UKMO";
            if (name.IndexOf("JMA", StringComparison.OrdinalIgnoreCase) >= 0) return "JMA";
            return name.Length > 14 ? name.Substring(0, 14) : name;
        }

        /// <summary>
        /// Fetches multiple vertical sounding profiles in ONE combined Open-Meteo HTTP request
        /// (reduces HTTP burst load by 3–4× vs parallel per-model calls and shares the result with ZeroIsotherm).
        /// </summary>
        public static async Task<List<ModelSoundingData>> FetchMultipleProfilesAsync(
            double lat,
            double lon,
            IReadOnlyList<(string ModelKey, string DisplayName, RgbaColor Color)> requests,
            CancellationToken ct = default,
            string openMeteoCustomKeyOrUrl = null)
        {
            var results = new List<ModelSoundingData>();
            if (requests == null || requests.Count == 0)
                return results;

            // Check in-memory cache first; only fetch missing models
            var missing = new List<(string ModelKey, string ApiModelId, string ProxyNote, string DisplayName, RgbaColor Color)>();
            var resolvedList = new List<(string ModelKey, string ApiModelId, string ProxyNote, string DisplayName, RgbaColor Color)>();
            var byApiModel = new Dictionary<string, ModelSoundingData>(StringComparer.OrdinalIgnoreCase);

            foreach (var r in requests)
            {
                string apiModel = ResolveApiModel(r.ModelKey, out string proxyNote);
                var item = (r.ModelKey, apiModel, proxyNote, r.DisplayName ?? apiModel, r.Color);
                resolvedList.Add(item);

                var cached = TryGetCachedSounding(lat, lon, apiModel);
                if (cached != null)
                {
                    byApiModel[apiModel] = cached;
                }
                else if (!missing.Exists(m => string.Equals(m.ApiModelId, apiModel, StringComparison.OrdinalIgnoreCase)))
                {
                    missing.Add(item);
                }
            }

            if (missing.Count == 1)
            {
                var m = missing[0];
                var one = await FetchProfileAsync(lat, lon, m.ModelKey, ct, null, m.DisplayName, m.Color, openMeteoCustomKeyOrUrl).ConfigureAwait(false);
                byApiModel[m.ApiModelId] = one;
            }
            else if (missing.Count > 1)
            {
                int maxDays = 5;
                foreach (var m in missing)
                    maxDays = Math.Max(maxDays, Math.Min(7, GetRecommendedHorizonDays(m.ApiModelId, 6)));

                var vars = BuildSoundingQueryVariables();
                var apiIds = new List<string>(missing.Count);
                foreach (var m in missing) apiIds.Add(m.ApiModelId);

                string query = string.Format(
                    CultureInfo.InvariantCulture,
                    "latitude={0:0.00}&longitude={1:0.00}&hourly={2}&models={3}&timezone=Europe%2FPrague&forecast_days={4}",
                    lat, lon, string.Join(",", vars), string.Join(",", apiIds), maxDays);
                string url = WeatherService.BuildOpenMeteoForecastUrl(query, openMeteoCustomKeyOrUrl);

                string json = DiskCache.TryGet(url);
                if (string.IsNullOrEmpty(json))
                {
                    try
                    {
                        json = await OpenMeteoRateLimiter.GetStringWithBackoffAsync(_http, url, ct, maxAttempts: 2).ConfigureAwait(false);
                        DiskCache.Put(url, json);
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch
                    {
                        json = DiskCache.TryGetStale(url, out _);
                    }
                }

                if (!string.IsNullOrEmpty(json))
                {
                    try
                    {
                        using var doc = JsonDocument.Parse(json);
                        if (HttpNetworkHelper.TryGetProperty(doc.RootElement, "hourly", out JsonElement hourly))
                        {
                            foreach (var m in missing)
                            {
                                var parsed = ParseSingleModelFromHourly(hourly, m.ModelKey, m.ApiModelId, m.ProxyNote, m.DisplayName, m.Color, isSingleModel: false);
                                StoreCachedSounding(lat, lon, parsed);
                                byApiModel[m.ApiModelId] = parsed;
                            }
                        }
                    }
                    catch
                    {
                        // Fallback below if combined JSON parse fails
                    }
                }

                // Fallback sequentially via shared rate limiter for any still-missing model
                foreach (var m in missing)
                {
                    if (!byApiModel.ContainsKey(m.ApiModelId))
                    {
                        var one = await FetchProfileAsync(lat, lon, m.ModelKey, ct, null, m.DisplayName, m.Color, openMeteoCustomKeyOrUrl).ConfigureAwait(false);
                        byApiModel[m.ApiModelId] = one;
                    }
                }
            }

            foreach (var item in resolvedList)
            {
                if (byApiModel.TryGetValue(item.ApiModelId, out var src) && src != null)
                {
                    results.Add(CloneWithMeta(src, item.ModelKey, item.DisplayName, item.Color, item.ProxyNote));
                }
            }

            return results;
        }

        private static List<string> BuildSoundingQueryVariables()
        {
            var vars = new List<string>
            {
                "cape", "convective_inhibition", "freezing_level_height",
                "temperature_2m", "dew_point_2m", "surface_pressure"
            };
            foreach (int p in Levels)
            {
                vars.Add("temperature_" + p + "hPa");
                vars.Add("relative_humidity_" + p + "hPa");
                vars.Add("wind_speed_" + p + "hPa");
                vars.Add("wind_direction_" + p + "hPa");
                vars.Add("geopotential_height_" + p + "hPa");
            }
            return vars;
        }

        private static ModelSoundingData ParseSingleModelFromHourly(
            JsonElement hourly,
            string modelKey,
            string apiModelId,
            string proxyNote,
            string displayName,
            RgbaColor color,
            bool isSingleModel)
        {
            var data = new ModelSoundingData
            {
                ModelKey = modelKey ?? apiModelId,
                ApiModelId = apiModelId,
                DisplayName = displayName ?? apiModelId,
                ShortName = MakeShortModelLabel(displayName ?? apiModelId),
                ProxyNote = proxyNote,
                LineColor = color
            };

            if (!HttpNetworkHelper.TryGetProperty(hourly, "time", out JsonElement timeArr) ||
                timeArr.ValueKind != JsonValueKind.Array || timeArr.GetArrayLength() == 0)
            {
                data.LoadError = "Chybí časová osa sondáže.";
                return data;
            }

            foreach (JsonElement t in timeArr.EnumerateArray())
                data.Times.Add(t.GetString());

            data.CapeSeries = HttpNetworkHelper.ReadDoubleArray(hourly, "cape", apiModelId, isSingleModel);
            data.CinSeries = HttpNetworkHelper.ReadDoubleArray(hourly, "convective_inhibition", apiModelId, isSingleModel);
            data.FreezingSeries = HttpNetworkHelper.ReadDoubleArray(hourly, "freezing_level_height", apiModelId, isSingleModel);
            data.SurfaceTempSeries = HttpNetworkHelper.ReadDoubleArray(hourly, "temperature_2m", apiModelId, isSingleModel);
            data.SurfaceDewPointSeries = HttpNetworkHelper.ReadDoubleArray(hourly, "dew_point_2m", apiModelId, isSingleModel);
            data.SurfacePressureSeries = HttpNetworkHelper.ReadDoubleArray(hourly, "surface_pressure", apiModelId, isSingleModel);

            foreach (int p in Levels)
            {
                data.TempByLevel[p] = HttpNetworkHelper.ReadDoubleArray(hourly, "temperature_" + p + "hPa", apiModelId, isSingleModel);
                data.RhByLevel[p] = HttpNetworkHelper.ReadDoubleArray(hourly, "relative_humidity_" + p + "hPa", apiModelId, isSingleModel);
                data.WindByLevel[p] = HttpNetworkHelper.ReadDoubleArray(hourly, "wind_speed_" + p + "hPa", apiModelId, isSingleModel);
                data.WindDirByLevel[p] = HttpNetworkHelper.ReadDoubleArray(hourly, "wind_direction_" + p + "hPa", apiModelId, isSingleModel);
                data.GphByLevel[p] = HttpNetworkHelper.ReadDoubleArray(hourly, "geopotential_height_" + p + "hPa", apiModelId, isSingleModel);
            }

            int lastValidIdx = -1;
            for (int ti = data.Times.Count - 1; ti >= 0; ti--)
            {
                int validLvls = 0;
                foreach (int p in Levels)
                    if (data.GetTemp(p, ti).HasValue) validLvls++;
                if (validLvls >= 2) { lastValidIdx = ti; break; }
            }
            if (lastValidIdx < 0)
            {
                data.LoadError = "Model neposkytuje výškové hladiny.";
                data.Times.Clear();
                return data;
            }
            if (lastValidIdx + 1 < data.Times.Count)
                data.Times.RemoveRange(lastValidIdx + 1, data.Times.Count - (lastValidIdx + 1));

            for (int i = 0; i < data.Times.Count; i++)
                data.TimeIndex[data.Times[i]] = i;

            return data;
        }

        private static ModelSoundingData CloneWithMeta(ModelSoundingData src, string modelKey, string displayName, RgbaColor color, string proxyNote)
        {
            return new ModelSoundingData
            {
                ModelKey = modelKey ?? src.ModelKey,
                ApiModelId = src.ApiModelId,
                DisplayName = displayName ?? src.DisplayName,
                ShortName = MakeShortModelLabel(displayName ?? src.DisplayName),
                ProxyNote = proxyNote ?? src.ProxyNote,
                LineColor = color,
                Times = src.Times,
                TimeIndex = src.TimeIndex,
                TempByLevel = src.TempByLevel,
                RhByLevel = src.RhByLevel,
                WindByLevel = src.WindByLevel,
                WindDirByLevel = src.WindDirByLevel,
                GphByLevel = src.GphByLevel,
                CapeSeries = src.CapeSeries,
                CinSeries = src.CinSeries,
                FreezingSeries = src.FreezingSeries,
                SurfaceTempSeries = src.SurfaceTempSeries,
                SurfaceDewPointSeries = src.SurfaceDewPointSeries,
                SurfacePressureSeries = src.SurfacePressureSeries,
                LoadError = src.LoadError
            };
        }

        public static async Task<ModelSoundingData> FetchProfileAsync(
            double lat,
            double lon,
            string modelId,
            CancellationToken ct = default,
            int? forecastDays = null,
            string displayName = null,
            RgbaColor? lineColor = null,
            string openMeteoCustomKeyOrUrl = null)
        {
            string apiModelId = ResolveApiModel(modelId, out string proxyNote);
            int days = forecastDays ?? GetRecommendedHorizonDays(apiModelId);
            string resolvedDisplay = displayName ?? apiModelId;
            RgbaColor color = lineColor ?? ModelColors[0];

            var cached = TryGetCachedSounding(lat, lon, apiModelId);
            if (cached != null && !forecastDays.HasValue)
                return CloneWithMeta(cached, modelId, resolvedDisplay, color, proxyNote);

            try
            {
                var vars = BuildSoundingQueryVariables();

                string query = string.Format(
                    CultureInfo.InvariantCulture,
                    "latitude={0:0.00}&longitude={1:0.00}&hourly={2}&models={3}&timezone=Europe%2FPrague&forecast_days={4}",
                    lat, lon, string.Join(",", vars), apiModelId, days);
                string url = WeatherService.BuildOpenMeteoForecastUrl(query, openMeteoCustomKeyOrUrl);

                string json = DiskCache.TryGet(url);
                if (string.IsNullOrEmpty(json))
                {
                    try
                    {
                        json = await OpenMeteoRateLimiter.GetStringWithBackoffAsync(_http, url, ct, maxAttempts: 2).ConfigureAwait(false);
                        DiskCache.Put(url, json);
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch
                    {
                        json = DiskCache.TryGetStale(url, out _);
                        if (string.IsNullOrEmpty(json))
                            throw;
                    }
                }

                using var doc = JsonDocument.Parse(json);
                if (!HttpNetworkHelper.TryGetProperty(doc.RootElement, "hourly", out JsonElement hourly))
                    throw new Exception("Model neposkytuje výškové hladiny.");

                var data = ParseSingleModelFromHourly(hourly, modelId, apiModelId, proxyNote, resolvedDisplay, color, isSingleModel: true);
                StoreCachedSounding(lat, lon, data);
                return data;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                return new ModelSoundingData
                {
                    ModelKey = modelId ?? apiModelId,
                    ApiModelId = apiModelId,
                    DisplayName = resolvedDisplay,
                    ShortName = MakeShortModelLabel(resolvedDisplay),
                    ProxyNote = proxyNote,
                    LineColor = color,
                    LoadError = HttpNetworkHelper.FormatDetailedError(ex)
                };
            }
        }

        public static async Task<ZeroIsothermProfileData> FetchZeroIsothermProfileAsync(
            double lat,
            double lon,
            string modelId,
            int forecastDays = 5,
            string displayName = null,
            string openMeteoCustomKeyOrUrl = null,
            CancellationToken ct = default)
        {
            string apiModelId = ResolveApiModel(modelId, out string proxyNote);

            // Fast zero-network path: reuse already-loaded Thermodiagram sounding for this point & model!
            var cachedSounding = TryGetCachedSounding(lat, lon, apiModelId);
            if (cachedSounding != null && cachedSounding.Times.Count > 1)
            {
                var fromCache = BuildZeroIsothermFromModelSounding(cachedSounding, modelId, displayName ?? apiModelId, proxyNote);
                if (fromCache != null)
                    return fromCache;
            }

            int days = CzechData.IsGlobalModel(apiModelId)
                ? Math.Max(6, Math.Min(7, Math.Max(forecastDays, 6)))
                : (apiModelId == ModelIds.IconEu || apiModelId == ModelIds.ArpegeEurope)
                    ? 5
                    : Math.Max(4, Math.Min(5, forecastDays));

            var vars = new List<string> { "temperature_2m", "dew_point_2m", "surface_pressure", "freezing_level_height" };
            foreach (int p in ZeroIsothermPhysics.Levels)
            {
                vars.Add("temperature_" + p + "hPa");
                vars.Add("relative_humidity_" + p + "hPa");
                vars.Add("geopotential_height_" + p + "hPa");
            }

            string query = string.Format(
                CultureInfo.InvariantCulture,
                "latitude={0:0.00}&longitude={1:0.00}&hourly={2}&models={3}&timezone=Europe%2FPrague&forecast_days={4}",
                lat, lon, string.Join(",", vars), apiModelId, days);
            string url = WeatherService.BuildOpenMeteoForecastUrl(query, openMeteoCustomKeyOrUrl);

            string json = DiskCache.TryGet(url);
            if (string.IsNullOrEmpty(json))
            {
                try
                {
                    json = await OpenMeteoRateLimiter.GetStringWithBackoffAsync(_http, url, ct, maxAttempts: 3).ConfigureAwait(false);
                    DiskCache.Put(url, json);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    json = DiskCache.TryGetStale(url, out _);
                    if (string.IsNullOrEmpty(json))
                    {
                        // Independent open-data fallback: GeoSphere Austria AROME 1 km (snowlmt + 2t + 2r + msl)
                        var geoFallback = await TryBuildZeroIsothermFromGeoSphereAsync(lat, lon, modelId, ct).ConfigureAwait(false);
                        if (geoFallback != null)
                        {
                            AppLogger.Warn("[Nulová izoterma] Open-Meteo nedostupné (" + HttpNetworkHelper.FormatDetailedError(ex) + ") — použit záložní zdroj GeoSphere AROME 1 km.");
                            return geoFallback;
                        }
                        throw new Exception("Profil nulové izotermy nelze načíst: " + HttpNetworkHelper.FormatDetailedError(ex), ex);
                    }
                }
            }

            using var doc = JsonDocument.Parse(json);
            if (!HttpNetworkHelper.TryGetProperty(doc.RootElement, "hourly", out JsonElement hourly))
                throw new Exception("Model neposkytuje výškové hladiny 1000–500 hPa.");

            if (!HttpNetworkHelper.TryGetProperty(hourly, "time", out JsonElement timeArr) ||
                timeArr.ValueKind != JsonValueKind.Array || timeArr.GetArrayLength() == 0)
                throw new Exception("Chybí časová osa výškového profilu.");

            var times = new List<string>();
            foreach (JsonElement t in timeArr.EnumerateArray())
                times.Add(t.GetString());

            var tempByLevel = new Dictionary<int, double?[]>();
            var rhByLevel = new Dictionary<int, double?[]>();
            var gphByLevel = new Dictionary<int, double?[]>();
            foreach (int p in ZeroIsothermPhysics.Levels)
            {
                tempByLevel[p] = HttpNetworkHelper.ReadDoubleArray(hourly, "temperature_" + p + "hPa", apiModelId, true);
                rhByLevel[p] = HttpNetworkHelper.ReadDoubleArray(hourly, "relative_humidity_" + p + "hPa", apiModelId, true);
                gphByLevel[p] = HttpNetworkHelper.ReadDoubleArray(hourly, "geopotential_height_" + p + "hPa", apiModelId, true);
            }

            return BuildZeroIsothermProfile(
                modelId ?? apiModelId,
                apiModelId,
                displayName ?? apiModelId,
                proxyNote,
                times,
                tempByLevel,
                rhByLevel,
                gphByLevel,
                HttpNetworkHelper.ReadDoubleArray(hourly, "surface_pressure", apiModelId, true),
                HttpNetworkHelper.ReadDoubleArray(hourly, "dew_point_2m", apiModelId, true),
                HttpNetworkHelper.ReadDoubleArray(hourly, "freezing_level_height", apiModelId, true));
        }

        public static ZeroIsothermProfileData BuildZeroIsothermFromModelSounding(
            ModelSoundingData sounding,
            string modelKey,
            string displayName,
            string proxyNote)
        {
            if (sounding == null || sounding.Times == null || sounding.Times.Count < 2)
                return null;

            var tempMap = new Dictionary<int, double?[]>();
            var rhMap = new Dictionary<int, double?[]>();
            var gphMap = new Dictionary<int, double?[]>();
            foreach (int p in ZeroIsothermPhysics.Levels)
            {
                if (sounding.TempByLevel.TryGetValue(p, out var tArr)) tempMap[p] = tArr;
                if (sounding.RhByLevel.TryGetValue(p, out var rArr)) rhMap[p] = rArr;
                if (sounding.GphByLevel.TryGetValue(p, out var gArr)) gphMap[p] = gArr;
            }

            try
            {
                return BuildZeroIsothermProfile(
                    modelKey ?? sounding.ModelKey,
                    sounding.ApiModelId,
                    displayName ?? sounding.DisplayName,
                    proxyNote ?? sounding.ProxyNote,
                    new List<string>(sounding.Times),
                    tempMap,
                    rhMap,
                    gphMap,
                    sounding.SurfacePressureSeries,
                    sounding.SurfaceDewPointSeries,
                    sounding.FreezingSeries);
            }
            catch
            {
                return null;
            }
        }

        private static async Task<ZeroIsothermProfileData> TryBuildZeroIsothermFromGeoSphereAsync(
            double lat,
            double lon,
            string requestedModelId,
            CancellationToken ct)
        {
            try
            {
                var pt = await AlternativeWeatherProviders.FetchGeoSphereAromePointAsync(lat, lon, ct).ConfigureAwait(false);
                if (pt == null || pt.LocalHours.Count < 2)
                    return null;

                int n = pt.LocalHours.Count;
                var times = new List<string>(n);
                for (int i = 0; i < n; i++)
                    times.Add(pt.LocalHours[i].ToString("yyyy-MM-ddTHH:00", CultureInfo.InvariantCulture));

                var tempMap = new Dictionary<int, double?[]>();
                var rhMap = new Dictionary<int, double?[]>();
                var gphMap = new Dictionary<int, double?[]>();
                foreach (int p in ZeroIsothermPhysics.Levels)
                {
                    tempMap[p] = new double?[n];
                    rhMap[p] = new double?[n];
                    gphMap[p] = new double?[n];
                }

                // Synthesize physically anchored 1000–500 hPa temperature & RH profile from AROME 1 km snowlmt + 2t + 2r
                for (int ti = 0; ti < n; ti++)
                {
                    double? tSurf = pt.TempC[ti];
                    double? rhSurf = pt.RhPct[ti];
                    double? snowLmt = pt.SnowLimitMeters[ti];
                    if (!tSurf.HasValue && !snowLmt.HasValue) continue;

                    double zZero = snowLmt.HasValue && snowLmt.Value > 50
                        ? snowLmt.Value + 250.0 // freezing level sits ~250 m above wet snowline
                        : (tSurf.HasValue ? Math.Max(0.0, 300.0 + tSurf.Value / 0.0065) : 1200.0);

                    foreach (int p in ZeroIsothermPhysics.Levels)
                    {
                        double z = ZeroIsothermPhysics.ApproxAltitudeMeters(p);
                        gphMap[p][ti] = z;
                        tempMap[p][ti] = Math.Round((zZero - z) * 0.0065, 2);
                        double rhBase = rhSurf ?? 75.0;
                        rhMap[p][ti] = Math.Clamp(Math.Round(rhBase - Math.Max(0.0, (z - 500.0) * 0.006), 1), 25.0, 98.0);
                    }
                }

                return BuildZeroIsothermProfile(
                    requestedModelId ?? ModelIds.GeoSphereArome1km,
                    ModelIds.GeoSphereArome1km,
                    "GeoSphere AROME 1 km (záloha)",
                    "Záložní otevřený zdroj: GeoSphere AROME 1 km (Open-Meteo HTTP 429)",
                    times,
                    tempMap,
                    rhMap,
                    gphMap,
                    pt.PressureHpa,
                    pt.DewPointC,
                    pt.SnowLimitMeters);
            }
            catch
            {
                return null;
            }
        }

        private static ZeroIsothermProfileData BuildZeroIsothermProfile(
            string modelKey,
            string apiModelId,
            string displayName,
            string proxyNote,
            List<string> times,
            Dictionary<int, double?[]> tempByLevel,
            Dictionary<int, double?[]> rhByLevel,
            Dictionary<int, double?[]> gphByLevel,
            double?[] surfacePressure,
            double?[] surfaceTd,
            double?[] freezingLevel)
        {
            var profile = new ZeroIsothermProfileData
            {
                ModelKey = modelKey,
                ApiModelId = apiModelId,
                DisplayName = displayName,
                ProxyNote = proxyNote,
                Times = times,
                TempByLevel = tempByLevel,
                GphByLevel = gphByLevel,
                SurfacePressure = surfacePressure,
                SurfaceTd = surfaceTd,
                FreezingLevel = freezingLevel
            };

            int lastValid = -1;
            for (int ti = profile.Times.Count - 1; ti >= 0; ti--)
            {
                int cnt = 0;
                foreach (int p in ZeroIsothermPhysics.Levels)
                    if (GetLevelVal(profile.TempByLevel, p, ti).HasValue) cnt++;
                if (cnt >= 2) { lastValid = ti; break; }
            }
            if (lastValid < 1)
                throw new Exception("Model nemá dostatek platných výškových dat.");
            if (lastValid + 1 < profile.Times.Count)
                profile.Times.RemoveRange(lastValid + 1, profile.Times.Count - (lastValid + 1));

            int nSteps = profile.Times.Count;
            foreach (int p in ZeroIsothermPhysics.Levels)
            {
                var twArr = new double?[nSteps];
                for (int ti = 0; ti < nSteps; ti++)
                {
                    double? t = GetLevelVal(profile.TempByLevel, p, ti);
                    double? rh = GetLevelVal(rhByLevel, p, ti);
                    if (t.HasValue && rh.HasValue)
                        twArr[ti] = ZeroIsothermPhysics.ComputeIsobaricWetBulbC(t.Value, rh.Value, p);
                }
                profile.TwByLevel[p] = twArr;
            }

            profile.StepInfo = new ZeroIsothermStepInfo[nSteps];
            for (int ti = 0; ti < nSteps; ti++)
            {
                var info = new ZeroIsothermStepInfo();
                int stepIdx = ti;

                info.ZeroTempHpa = ZeroIsothermPhysics.FindPrimaryZeroCrossingHpa(
                    p => GetLevelVal(profile.TempByLevel, p, stepIdx), out bool warmNose);
                info.HasWarmNoseAloft = warmNose;
                if (info.ZeroTempHpa.HasValue)
                    info.ZeroTempMeters = InterpolateAlt(profile.GphByLevel, info.ZeroTempHpa.Value, stepIdx);
                else if (profile.FreezingLevel != null && stepIdx < profile.FreezingLevel.Length && profile.FreezingLevel[stepIdx].HasValue)
                    info.ZeroTempMeters = profile.FreezingLevel[stepIdx].Value;

                info.WetBulbZeroHpa = ZeroIsothermPhysics.FindPrimaryZeroCrossingHpa(
                    p => GetLevelVal(profile.TwByLevel, p, stepIdx), out _);
                if (info.WetBulbZeroHpa.HasValue)
                    info.WetBulbZeroMeters = InterpolateAlt(profile.GphByLevel, info.WetBulbZeroHpa.Value, stepIdx);

                double? pSurf = (profile.SurfacePressure != null && stepIdx < profile.SurfacePressure.Length) ? profile.SurfacePressure[stepIdx] : null;
                double? tdSurf = (profile.SurfaceTd != null && stepIdx < profile.SurfaceTd.Length) ? profile.SurfaceTd[stepIdx] : null;
                if (!tdSurf.HasValue)
                {
                    double? t1000 = GetLevelVal(profile.TempByLevel, 975, stepIdx) ?? GetLevelVal(profile.TempByLevel, 1000, stepIdx);
                    double? rh1000 = GetLevelVal(rhByLevel, 975, stepIdx) ?? GetLevelVal(rhByLevel, 1000, stepIdx);
                    if (t1000.HasValue && rh1000.HasValue)
                        tdSurf = ComputeDewPoint(t1000.Value, rh1000.Value);
                }
                if (tdSurf.HasValue)
                {
                    info.CclHpa = ZeroIsothermPhysics.ComputeCclHpa(
                        pSurf ?? 985.0,
                        tdSurf.Value,
                        p => ZeroIsothermPhysics.InterpolateLevelValue(profile.TempByLevel, p, stepIdx),
                        out double? tc);
                    info.ConvectiveTempC = tc;
                    if (info.CclHpa.HasValue)
                        info.CclMeters = InterpolateAlt(profile.GphByLevel, info.CclHpa.Value, stepIdx);
                }

                profile.StepInfo[ti] = info;
            }

            if (DateTime.TryParse(profile.Times[0], CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime dt0) &&
                DateTime.TryParse(profile.Times[nSteps - 1], CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime dt1))
            {
                int spanH = Math.Max(1, (int)Math.Round((dt1 - dt0).TotalHours) + 1);
                profile.ValidityRangeNote = string.Format(
                    CultureInfo.GetCultureInfo("cs-CZ"),
                    "Platnost: {0:dd.MM. HH:mm} – {1:dd.MM. HH:mm} ({2} h / {3:0.0} dnů)",
                    dt0, dt1, spanH, spanH / 24.0);
            }

            return profile;
        }

        private static double? GetLevelVal(Dictionary<int, double?[]> map, int p, int ti)
        {
            if (map.TryGetValue(p, out double?[] arr) && arr != null && ti >= 0 && ti < arr.Length)
                return arr[ti];
            return null;
        }

        private static double InterpolateAlt(Dictionary<int, double?[]> gphMap, double pTarget, int ti)
        {
            double? gph = ZeroIsothermPhysics.InterpolateLevelValue(gphMap, pTarget, ti);
            if (gph.HasValue) return Math.Round(gph.Value);
            return ZeroIsothermPhysics.ApproxAltitudeMeters(pTarget);
        }

        public static double ComputeDewPoint(double tC, double rh)
        {
            double clampedRh = Math.Max(1.0, Math.Min(100.0, rh));
            const double a = 17.625;
            const double b = 243.04;
            double alpha = Math.Log(clampedRh / 100.0) + (a * tC) / (b + tC);
            return (b * alpha) / (a - alpha);
        }

        public static ParcelProfileResult ComputeParcelProfile(
            int baseP,
            double tBaseC,
            double tdBaseC,
            Func<double, double?> envTempAtPressure)
        {
            var res = new ParcelProfileResult();
            double spread = Math.Max(0.0, tBaseC - tdBaseC);
            double lclMeters = 125.0 * spread;
            double tLclC = tBaseC - 0.0098 * lclMeters;
            double pLcl = baseP * Math.Pow((tLclC + 273.15) / (tBaseC + 273.15), 3.5);
            pLcl = Math.Max(250.0, Math.Min(baseP, pLcl));

            res.LclMeters = Math.Round(lclMeters);
            res.LclHpa = Math.Round(pLcl);

            const double Rd = 287.05;
            const double Cp = 1004.0;
            const double Lv = 2.501e6;
            const double Eps = 0.622;

            double pCur = baseP;
            double tParcelC = tBaseC;
            res.ParcelCurvePT.Add(new KeyValuePair<double, double>(pCur, tParcelC));

            double dp = 10.0;
            double posCape = 0.0;
            double negCin = 0.0;
            double accumNeg = 0.0;
            bool foundLfc = false;
            double prevDiff = -999.0;

            while (pCur - dp >= 200.0)
            {
                double pNext = pCur - dp;
                double pMid = 0.5 * (pCur + pNext);
                double tParcelNextC;

                if (pNext >= pLcl)
                {
                    tParcelNextC = (tBaseC + 273.15) * Math.Pow(pNext / baseP, 0.2857) - 273.15;
                }
                else
                {
                    double pStartMoist = Math.Min(pCur, pLcl);
                    double tStartC = (pCur > pLcl) ? tLclC : tParcelC;
                    double tK = tStartC + 273.15;
                    double es = 6.112 * Math.Exp((17.67 * tStartC) / (tStartC + 243.5));
                    double rs = Eps * es / Math.Max(10.0, pStartMoist - es);
                    double numer = (Rd * tK + Lv * rs) / Cp;
                    double denom = 1.0 + (Lv * Lv * rs * Eps) / (Cp * Rd * tK * tK);
                    double dTdLnP = numer / denom;
                    double dLnP = Math.Log(pNext / pStartMoist);
                    tParcelNextC = tStartC + dTdLnP * dLnP;
                }

                double tParcelMidC = 0.5 * (tParcelC + tParcelNextC);
                double? tEnvMidC = envTempAtPressure(pMid);
                if (tEnvMidC.HasValue)
                {
                    double diff = tParcelMidC - tEnvMidC.Value;
                    double dLnP = Math.Log(pCur / pNext);
                    double dEnergy = Rd * diff * dLnP;

                    if (pMid <= pLcl + 5.0 && diff > 0.0)
                    {
                        if (!foundLfc)
                        {
                            foundLfc = true;
                            res.LfcHpa = Math.Round(pMid);
                            negCin = accumNeg;
                        }
                        posCape += dEnergy;
                    }
                    else if (!foundLfc && diff < 0.0)
                    {
                        accumNeg += dEnergy;
                    }

                    if (foundLfc && prevDiff > 0.0 && diff <= 0.0)
                        res.ElHpa = Math.Round(pMid);
                    prevDiff = diff;
                }

                pCur = pNext;
                tParcelC = tParcelNextC;
                res.ParcelCurvePT.Add(new KeyValuePair<double, double>(pCur, tParcelC));
            }

            if (foundLfc && !res.ElHpa.HasValue && prevDiff > 0.0)
                res.ElHpa = 200.0;

            res.ProfileCape = Math.Round(Math.Max(0.0, posCape), 0);
            res.ProfileCin = Math.Round(foundLfc ? negCin : accumNeg, 0);
            return res;
        }

        public static List<InversionLayer> DetectInversions(Func<int, double?> getTempAtLevel)
        {
            var list = new List<InversionLayer>();
            int i = 0;
            while (i < Levels.Length - 1 && Levels[i] >= 700)
            {
                double? t1 = getTempAtLevel(Levels[i]);
                double? t2 = getTempAtLevel(Levels[i + 1]);
                if (t1.HasValue && t2.HasValue && t2.Value > t1.Value + 0.25)
                {
                    int baseP = Levels[i];
                    double baseT = t1.Value;
                    int topIdx = i + 1;
                    while (topIdx < Levels.Length - 1 && Levels[topIdx] >= 650)
                    {
                        double? tCur = getTempAtLevel(Levels[topIdx]);
                        double? tNext = getTempAtLevel(Levels[topIdx + 1]);
                        if (tCur.HasValue && tNext.HasValue && tNext.Value >= tCur.Value)
                            topIdx++;
                        else
                            break;
                    }
                    double topT = getTempAtLevel(Levels[topIdx]).Value;
                    list.Add(new InversionLayer
                    {
                        BaseHpa = baseP,
                        TopHpa = Levels[topIdx],
                        BaseTempC = baseT,
                        TopTempC = topT
                    });
                    i = topIdx;
                }
                else
                {
                    i++;
                }
            }
            return list;
        }

        public static double? ComputeVectorBulkShearMs(double? spdLowMs, double? dirLowDeg, double? spdHighMs, double? dirHighDeg)
        {
            if (!spdLowMs.HasValue || !spdHighMs.HasValue)
                return null;
            if (!dirLowDeg.HasValue || !dirHighDeg.HasValue)
                return Math.Abs(spdHighMs.Value - spdLowMs.Value);

            double r1 = dirLowDeg.Value * Math.PI / 180.0;
            double r2 = dirHighDeg.Value * Math.PI / 180.0;
            double u1 = -spdLowMs.Value * Math.Sin(r1);
            double v1 = -spdLowMs.Value * Math.Cos(r1);
            double u2 = -spdHighMs.Value * Math.Sin(r2);
            double v2 = -spdHighMs.Value * Math.Cos(r2);
            double du = u2 - u1;
            double dv = v2 - v1;
            return Math.Round(Math.Sqrt(du * du + dv * dv), 1);
        }
    }
}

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

        public static string ResolveApiModel(string modelKey, out string proxyNote)
        {
            if (modelKey == ModelIds.AladinCz)
            {
                proxyNote = "Zdroj výškových hladin: ALADIN Central Europe 2 km";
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
            string shortName = MakeShortModelLabel(resolvedDisplay);
            RgbaColor color = lineColor ?? ModelColors[0];

            var data = new ModelSoundingData
            {
                ModelKey = modelId ?? apiModelId,
                ApiModelId = apiModelId,
                DisplayName = resolvedDisplay,
                ShortName = shortName,
                ProxyNote = proxyNote,
                LineColor = color
            };

            try
            {
                var vars = new List<string> { "cape", "convective_inhibition", "freezing_level_height" };
                foreach (int p in Levels)
                {
                    vars.Add("temperature_" + p + "hPa");
                    vars.Add("relative_humidity_" + p + "hPa");
                    vars.Add("wind_speed_" + p + "hPa");
                    vars.Add("wind_direction_" + p + "hPa");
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
                        using (var resp = await _http.GetAsync(url, ct).ConfigureAwait(false))
                        {
                            if ((int)resp.StatusCode == 429)
                                throw new Exception("Limit dotazů Open-Meteo (HTTP 429) — zkuste za chvíli.");
                            resp.EnsureSuccessStatusCode();
                            json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                        }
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

                if (!HttpNetworkHelper.TryGetProperty(hourly, "time", out JsonElement timeArr) ||
                    timeArr.ValueKind != JsonValueKind.Array || timeArr.GetArrayLength() == 0)
                    throw new Exception("Chybí časová osa sondáže.");

                foreach (JsonElement t in timeArr.EnumerateArray())
                    data.Times.Add(t.GetString());

                data.CapeSeries = HttpNetworkHelper.ReadDoubleArray(hourly, "cape", apiModelId, true);
                data.CinSeries = HttpNetworkHelper.ReadDoubleArray(hourly, "convective_inhibition", apiModelId, true);
                data.FreezingSeries = HttpNetworkHelper.ReadDoubleArray(hourly, "freezing_level_height", apiModelId, true);

                foreach (int p in Levels)
                {
                    data.TempByLevel[p] = HttpNetworkHelper.ReadDoubleArray(hourly, "temperature_" + p + "hPa", apiModelId, true);
                    data.RhByLevel[p] = HttpNetworkHelper.ReadDoubleArray(hourly, "relative_humidity_" + p + "hPa", apiModelId, true);
                    data.WindByLevel[p] = HttpNetworkHelper.ReadDoubleArray(hourly, "wind_speed_" + p + "hPa", apiModelId, true);
                    data.WindDirByLevel[p] = HttpNetworkHelper.ReadDoubleArray(hourly, "wind_direction_" + p + "hPa", apiModelId, true);
                    data.GphByLevel[p] = HttpNetworkHelper.ReadDoubleArray(hourly, "geopotential_height_" + p + "hPa", apiModelId, true);
                }

                int lastValidIdx = -1;
                for (int ti = data.Times.Count - 1; ti >= 0; ti--)
                {
                    int validLvls = 0;
                    foreach (int p in Levels)
                        if (data.GetTemp(p, ti).HasValue) validLvls++;
                    if (validLvls >= 2) { lastValidIdx = ti; break; }
                }
                if (lastValidIdx >= 0 && lastValidIdx + 1 < data.Times.Count)
                    data.Times.RemoveRange(lastValidIdx + 1, data.Times.Count - (lastValidIdx + 1));

                for (int i = 0; i < data.Times.Count; i++)
                    data.TimeIndex[data.Times[i]] = i;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                data.LoadError = HttpNetworkHelper.FormatDetailedError(ex);
            }

            return data;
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
            int days = CzechData.IsGlobalModel(apiModelId)
                ? Math.Max(7, Math.Min(10, Math.Max(forecastDays, 7)))
                : (apiModelId == ModelIds.IconEu || apiModelId == ModelIds.ArpegeEurope)
                    ? 6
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
                    using (var resp = await _http.GetAsync(url, ct).ConfigureAwait(false))
                    {
                        resp.EnsureSuccessStatusCode();
                        json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                    }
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
                        throw new Exception("Profil nulové izotermy nelze načíst: " + HttpNetworkHelper.FormatDetailedError(ex), ex);
                }
            }

            using var doc = JsonDocument.Parse(json);
            if (!HttpNetworkHelper.TryGetProperty(doc.RootElement, "hourly", out JsonElement hourly))
                throw new Exception("Model neposkytuje výškové hladiny 1000–500 hPa.");

            if (!HttpNetworkHelper.TryGetProperty(hourly, "time", out JsonElement timeArr) ||
                timeArr.ValueKind != JsonValueKind.Array || timeArr.GetArrayLength() == 0)
                throw new Exception("Chybí časová osa výškového profilu.");

            var profile = new ZeroIsothermProfileData
            {
                ModelKey = modelId ?? apiModelId,
                ApiModelId = apiModelId,
                DisplayName = displayName ?? apiModelId,
                ProxyNote = proxyNote
            };

            foreach (JsonElement t in timeArr.EnumerateArray())
                profile.Times.Add(t.GetString());

            profile.SurfacePressure = HttpNetworkHelper.ReadDoubleArray(hourly, "surface_pressure", apiModelId, true);
            profile.SurfaceTd = HttpNetworkHelper.ReadDoubleArray(hourly, "dew_point_2m", apiModelId, true);
            profile.FreezingLevel = HttpNetworkHelper.ReadDoubleArray(hourly, "freezing_level_height", apiModelId, true);

            var rhByLevel = new Dictionary<int, double?[]>();
            foreach (int p in ZeroIsothermPhysics.Levels)
            {
                profile.TempByLevel[p] = HttpNetworkHelper.ReadDoubleArray(hourly, "temperature_" + p + "hPa", apiModelId, true);
                rhByLevel[p] = HttpNetworkHelper.ReadDoubleArray(hourly, "relative_humidity_" + p + "hPa", apiModelId, true);
                profile.GphByLevel[p] = HttpNetworkHelper.ReadDoubleArray(hourly, "geopotential_height_" + p + "hPa", apiModelId, true);
            }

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

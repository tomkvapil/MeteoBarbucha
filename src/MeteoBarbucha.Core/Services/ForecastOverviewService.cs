using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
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
    public class ForecastOverviewBundle
    {
        public string PeriodDescription { get; set; }
        public DateTime FetchedAt { get; set; }
        public bool WindInMs { get; set; }
        public List<WeatherModelInfo> Models { get; set; }
        public Dictionary<string, string> ModelRunTimes { get; set; }
        public Dictionary<string, DateTime> ModelRunUtcTimes { get; set; }

        public ForecastResult Tmin { get; set; }
        public ForecastResult Tmax { get; set; }
        public ForecastResult Precip { get; set; }
        public ForecastResult Snow { get; set; }
        public ForecastResult Wind { get; set; }
        public ForecastResult WindGusts { get; set; }
        public ForecastResult Weather { get; set; }

        public ForecastOverviewBundle()
        {
            Models = new List<WeatherModelInfo>();
            ModelRunTimes = new Dictionary<string, string>();
            ModelRunUtcTimes = new Dictionary<string, DateTime>();
        }
    }

    public static class ForecastOverviewService
    {
        private static readonly HttpClient _http = HttpNetworkHelper.CreateHttpClient(TimeSpan.FromSeconds(45));

        public static async Task<ForecastOverviewBundle> FetchOverviewAsync(
            List<WeatherModelInfo> selectedModels,
            DateTime startHour,
            DateTime endHour,
            bool windInMs,
            string openMeteoCustomKeyOrUrl = null,
            Action<string> log = null,
            CancellationToken ct = default)
        {
            var omModels = new List<WeatherModelInfo>();
            if (selectedModels != null)
            {
                foreach (var m in selectedModels)
                {
                    if (CzechData.IsOpenMeteoModel(m.Id))
                        omModels.Add(m);
                }
            }
            if (omModels.Count == 0)
            {
                foreach (var m in CzechData.AvailableModels)
                {
                    if (m.Id == ModelIds.AladinCz || m.Id == ModelIds.IconD2 || m.Id == ModelIds.EcmwfIfs)
                        omModels.Add(m);
                }
            }

            DateTime cleanStart = new DateTime(startHour.Year, startHour.Month, startHour.Day, startHour.Hour, 0, 0);
            DateTime exclusiveEnd = new DateTime(endHour.Year, endHour.Month, endHour.Day, endHour.Hour, 0, 0);
            if (exclusiveEnd <= cleanStart)
                exclusiveEnd = cleanStart.AddHours(24);
            DateTime cleanEnd = exclusiveEnd.AddHours(-1);

            var latList = new List<string>();
            var lonList = new List<string>();
            foreach (var r in CzechData.Regions)
            {
                latList.Add(r.Latitude.ToString("0.0000", CultureInfo.InvariantCulture));
                lonList.Add(r.Longitude.ToString("0.0000", CultureInfo.InvariantCulture));
            }

            bool hasIconD2 = omModels.Any(m => m.Id == ModelIds.IconD2 || m.Id == ModelIds.IconD2Ruc);
            double maxGridLon = hasIconD2 ? 18.50 : 18.85;

            // Quota-friendly Czechia overview grid (~35 total points incl. 14 regions -> safely fits 8 models under 600/min quota)
            var gridCoords = new List<Tuple<double, double, string>>();
            for (double lat = 48.62; lat <= 51.02; lat += 0.58)
            {
                for (double lon = 12.18; lon <= maxGridLon; lon += 0.80)
                {
                    double rLat = Math.Round(lat, 2);
                    double rLon = Math.Round(lon, 2);
                    if (!CzechData.IsNearOrInsideCzechia(rLat, rLon, 0.24))
                        continue;
                    bool nearRegion = false;
                    foreach (var reg in CzechData.Regions)
                    {
                        if (Math.Abs(reg.Latitude - rLat) < 0.18 && Math.Abs(reg.Longitude - rLon) < 0.24)
                        {
                            nearRegion = true;
                            break;
                        }
                    }
                    if (nearRegion)
                        continue;
                    latList.Add(rLat.ToString("0.00", CultureInfo.InvariantCulture));
                    lonList.Add(rLon.ToString("0.00", CultureInfo.InvariantCulture));
                    gridCoords.Add(Tuple.Create(rLat, rLon, CzechData.FindRegionCode(rLat, rLon)));
                }
            }

            const string vars = "temperature_2m,precipitation,snowfall,wind_speed_10m,wind_gusts_10m,wind_direction_10m,weather_code";
            var (canonicalDays, pastDays, todayLocal) = WeatherService.ResolveCanonicalOpenMeteoHorizon(cleanStart, cleanEnd);
            string baseQuery = string.Format(
                CultureInfo.InvariantCulture,
                "latitude={0}&longitude={1}&hourly={2}&models={3}&timezone=Europe%2FPrague",
                string.Join(",", latList),
                string.Join(",", lonList),
                vars,
                string.Join(",", omModels.Select(m => m.Id)));

            string json = WeatherService.TryGetCanonicalOpenMeteoCache(
                baseQuery, canonicalDays, pastDays, todayLocal, openMeteoCustomKeyOrUrl,
                out string url, out string cacheKey);
            if (!string.IsNullOrEmpty(json))
            {
                log?.Invoke("Přehled 6 parametrů načten z 12h diskové mezipaměti (0 síťových dotazů).");
            }
            else
            {
                log?.Invoke("Stahuji přehled 6 parametrů (" + latList.Count + " bodů × " + omModels.Count + " modelů, " + canonicalDays + "d kanonická dávka)...");
                try
                {
                    json = await OpenMeteoRateLimiter.GetStringWithBackoffAsync(_http, url, ct, log, maxAttempts: 2).ConfigureAwait(false);
                    DiskCache.Put(cacheKey, json);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    json = DiskCache.TryGetStale(cacheKey, out _);
                    if (string.IsNullOrEmpty(json))
                    {
                        bool isCooldownSkip = ex is OpenMeteoRateLimitException omEx && omEx.IsCooldownSkip;
                        if (isCooldownSkip)
                        {
                            log?.Invoke("Open-Meteo v ochranné pauze (HTTP 429) — načítám Přehled směny ze záložních zdrojů (Bright Sky + MET Norway)...");
                        }
                        else
                        {
                            log?.Invoke("⚠ Open-Meteo nedostupné (" + HttpNetworkHelper.FormatDetailedError(ex) + ") — přepínám Přehled směny na otevřené alternativní zdroje (Bright Sky + MET Norway / GeoSphere)!");
                            AppLogger.Warn("[Přehled směny] Open-Meteo selhalo (" + ex.Message + ") — použit automatický fallback na alternativní zdroje.");
                        }
                        var altBundle = await BuildOverviewFromAlternativeProvidersAsync(cleanStart, exclusiveEnd, cleanEnd, windInMs, log, ct).ConfigureAwait(false);
                        if (altBundle != null && altBundle.Models.Count > 0)
                            return altBundle;

                        throw new Exception("Přehled 6 parametrů nelze načíst: " + HttpNetworkHelper.FormatDetailedError(ex), ex);
                    }
                }
            }

            string periodDesc = string.Format(
                CultureInfo.InvariantCulture,
                "{0:dd.MM.yyyy HH:00} – {1:dd.MM.yyyy HH:00} ({2:0} h)",
                cleanStart, exclusiveEnd, (exclusiveEnd - cleanStart).TotalHours);

            int days = Math.Max(1, (int)Math.Ceiling((exclusiveEnd - cleanStart).TotalDays));
            var bundle = new ForecastOverviewBundle
            {
                PeriodDescription = periodDesc,
                FetchedAt = DateTime.Now,
                WindInMs = windInMs,
                Models = new List<WeatherModelInfo>(omModels)
            };

            bundle.Tmin = CreateSubResult(CzechWeatherParameter.Temperature2mMin, "°C", windInMs, days, periodDesc, omModels);
            bundle.Tmax = CreateSubResult(CzechWeatherParameter.Temperature2mMax, "°C", windInMs, days, periodDesc, omModels);
            bundle.Precip = CreateSubResult(CzechWeatherParameter.TotalPrecipitation, "mm", windInMs, days, periodDesc, omModels);
            bundle.Snow = CreateSubResult(CzechWeatherParameter.Snowfall, "cm", windInMs, days, periodDesc, omModels);
            bundle.Wind = CreateSubResult(CzechWeatherParameter.WindSpeed10m, windInMs ? "m/s" : "km/h", windInMs, days, periodDesc, omModels);
            bundle.WindGusts = CreateSubResult(CzechWeatherParameter.WindGusts10m, windInMs ? "m/s" : "km/h", windInMs, days, periodDesc, omModels);
            bundle.Weather = CreateSubResult(CzechWeatherParameter.SignificantWeather, "WMO", windInMs, days, periodDesc, omModels);

            using var doc = JsonDocument.Parse(json);
            var items = new List<JsonElement>();
            if (doc.RootElement.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement el in doc.RootElement.EnumerateArray())
                    items.Add(el);
            }
            else
            {
                items.Add(doc.RootElement);
            }

            int regionCount = CzechData.Regions.Count;
            bool singleModel = omModels.Count == 1;
            double windScale = windInMs ? (1.0 / 3.6) : 1.0;

            var allSubs = new[] { bundle.Tmin, bundle.Tmax, bundle.Precip, bundle.Snow, bundle.Wind, bundle.WindGusts, bundle.Weather };

            var fullTimes = new List<string>();
            if (items.Count > 0 &&
                HttpNetworkHelper.TryGetProperty(items[0], "hourly", out JsonElement firstHourly) &&
                HttpNetworkHelper.TryGetProperty(firstHourly, "time", out JsonElement tArr) &&
                tArr.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement t in tArr.EnumerateArray())
                    fullTimes.Add(t.GetString());
            }

            List<int> sliceIndices = WeatherService.ComputeTimeSliceIndices(fullTimes, cleanStart, cleanEnd);
            foreach (int idx in sliceIndices)
            {
                string ts = fullTimes[idx];
                foreach (var sub in allSubs)
                {
                    sub.Dates.Add(ts);
                    sub.TimeSteps.Add(ts);
                }
            }

            static double?[] SliceOrNull(double?[] arr, List<int> idxs)
                => arr != null ? WeatherService.SliceSeriesArray(arr, idxs) : null;

            for (int i = 0; i < Math.Min(items.Count, regionCount); i++)
            {
                var r = CzechData.Regions[i];
                if (!HttpNetworkHelper.TryGetProperty(items[i], "hourly", out JsonElement hourly)) continue;

                var gpTmin = new GeoGridPoint { Latitude = r.Latitude, Longitude = r.Longitude, RegionCode = r.Code };
                var gpTmax = new GeoGridPoint { Latitude = r.Latitude, Longitude = r.Longitude, RegionCode = r.Code };
                var gpPrec = new GeoGridPoint { Latitude = r.Latitude, Longitude = r.Longitude, RegionCode = r.Code };
                var gpSnow = new GeoGridPoint { Latitude = r.Latitude, Longitude = r.Longitude, RegionCode = r.Code };
                var gpWind = new GeoGridPoint { Latitude = r.Latitude, Longitude = r.Longitude, RegionCode = r.Code };
                var gpGust = new GeoGridPoint { Latitude = r.Latitude, Longitude = r.Longitude, RegionCode = r.Code };
                var gpWx = new GeoGridPoint { Latitude = r.Latitude, Longitude = r.Longitude, RegionCode = r.Code };

                foreach (var m in omModels)
                {
                    double?[] tSer = SliceOrNull(HttpNetworkHelper.ReadDoubleArray(hourly, "temperature_2m", m.Id, singleModel, 1.0), sliceIndices);
                    double?[] pSer = SliceOrNull(HttpNetworkHelper.ReadDoubleArray(hourly, "precipitation", m.Id, singleModel, 1.0), sliceIndices);
                    double?[] sSer = SliceOrNull(HttpNetworkHelper.ReadDoubleArray(hourly, "snowfall", m.Id, singleModel, 1.0), sliceIndices);
                    double?[] wSer = SliceOrNull(HttpNetworkHelper.ReadDoubleArray(hourly, "wind_speed_10m", m.Id, singleModel, windScale), sliceIndices);
                    double?[] gSer = SliceOrNull(HttpNetworkHelper.ReadDoubleArray(hourly, "wind_gusts_10m", m.Id, singleModel, windScale), sliceIndices);
                    double?[] dSer = SliceOrNull(HttpNetworkHelper.ReadDoubleArray(hourly, "wind_direction_10m", m.Id, singleModel, 1.0), sliceIndices);
                    double?[] wxSer = SliceOrNull(HttpNetworkHelper.ReadDoubleArray(hourly, "weather_code", m.Id, singleModel, 1.0), sliceIndices);

                    double? tMinVal = Aggregate(tSer, TimeAggregation.Min);
                    double? tMaxVal = Aggregate(tSer, TimeAggregation.Max);
                    double? pVal = Aggregate(pSer, TimeAggregation.Sum);
                    double? sVal = Aggregate(sSer, TimeAggregation.Sum);
                    double? wVal = Aggregate(wSer, TimeAggregation.Max);
                    double? gVal = Aggregate(gSer, TimeAggregation.Max);
                    double? wxVal = ComputePrevailingWeatherCode(wxSer);

                    SetRegionData(bundle.Tmin, r.Code, m.Id, tSer, tMinVal);
                    SetRegionData(bundle.Tmax, r.Code, m.Id, tSer, tMaxVal);
                    SetRegionData(bundle.Precip, r.Code, m.Id, pSer, pVal);
                    SetRegionData(bundle.Snow, r.Code, m.Id, sSer, sVal);
                    SetRegionData(bundle.Wind, r.Code, m.Id, wSer, wVal);
                    SetRegionData(bundle.WindGusts, r.Code, m.Id, gSer, gVal);
                    SetRegionData(bundle.Weather, r.Code, m.Id, wxSer, wxVal);

                    gpTmin.ModelSeries[m.Id] = tSer; gpTmin.ModelValues[m.Id] = tMinVal;
                    gpTmax.ModelSeries[m.Id] = tSer; gpTmax.ModelValues[m.Id] = tMaxVal;
                    gpPrec.ModelSeries[m.Id] = pSer; gpPrec.ModelValues[m.Id] = pVal;
                    gpSnow.ModelSeries[m.Id] = sSer; gpSnow.ModelValues[m.Id] = sVal;
                    gpWind.ModelSeries[m.Id] = wSer; gpWind.ModelValues[m.Id] = wVal;
                    gpWind.WindDirectionSeries[m.Id] = dSer; gpWind.WindDirectionValues[m.Id] = DominantWindDir(wSer, dSer);
                    gpGust.ModelSeries[m.Id] = gSer; gpGust.ModelValues[m.Id] = gVal;
                    gpGust.WindDirectionSeries[m.Id] = dSer; gpGust.WindDirectionValues[m.Id] = DominantWindDir(gSer, dSer);
                    gpWx.ModelSeries[m.Id] = wxSer; gpWx.ModelValues[m.Id] = wxVal;
                }

                bundle.Tmin.GridPoints.Add(gpTmin);
                bundle.Tmax.GridPoints.Add(gpTmax);
                bundle.Precip.GridPoints.Add(gpPrec);
                bundle.Snow.GridPoints.Add(gpSnow);
                bundle.Wind.GridPoints.Add(gpWind);
                bundle.WindGusts.GridPoints.Add(gpGust);
                bundle.Weather.GridPoints.Add(gpWx);
            }

            for (int gi = 0; gi < gridCoords.Count && (regionCount + gi) < items.Count; gi++)
            {
                if (!HttpNetworkHelper.TryGetProperty(items[regionCount + gi], "hourly", out JsonElement hourly)) continue;

                double lat = gridCoords[gi].Item1;
                double lon = gridCoords[gi].Item2;
                string rc = gridCoords[gi].Item3;

                var gpTmin = new GeoGridPoint { Latitude = lat, Longitude = lon, RegionCode = rc };
                var gpTmax = new GeoGridPoint { Latitude = lat, Longitude = lon, RegionCode = rc };
                var gpPrec = new GeoGridPoint { Latitude = lat, Longitude = lon, RegionCode = rc };
                var gpSnow = new GeoGridPoint { Latitude = lat, Longitude = lon, RegionCode = rc };
                var gpWind = new GeoGridPoint { Latitude = lat, Longitude = lon, RegionCode = rc };
                var gpGust = new GeoGridPoint { Latitude = lat, Longitude = lon, RegionCode = rc };
                var gpWx = new GeoGridPoint { Latitude = lat, Longitude = lon, RegionCode = rc };

                foreach (var m in omModels)
                {
                    double?[] tSer = SliceOrNull(HttpNetworkHelper.ReadDoubleArray(hourly, "temperature_2m", m.Id, singleModel, 1.0), sliceIndices);
                    double?[] pSer = SliceOrNull(HttpNetworkHelper.ReadDoubleArray(hourly, "precipitation", m.Id, singleModel, 1.0), sliceIndices);
                    double?[] sSer = SliceOrNull(HttpNetworkHelper.ReadDoubleArray(hourly, "snowfall", m.Id, singleModel, 1.0), sliceIndices);
                    double?[] wSer = SliceOrNull(HttpNetworkHelper.ReadDoubleArray(hourly, "wind_speed_10m", m.Id, singleModel, windScale), sliceIndices);
                    double?[] gSer = SliceOrNull(HttpNetworkHelper.ReadDoubleArray(hourly, "wind_gusts_10m", m.Id, singleModel, windScale), sliceIndices);
                    double?[] dSer = SliceOrNull(HttpNetworkHelper.ReadDoubleArray(hourly, "wind_direction_10m", m.Id, singleModel, 1.0), sliceIndices);
                    double?[] wxSer = SliceOrNull(HttpNetworkHelper.ReadDoubleArray(hourly, "weather_code", m.Id, singleModel, 1.0), sliceIndices);

                    gpTmin.ModelSeries[m.Id] = tSer;
                    gpTmin.ModelValues[m.Id] = Aggregate(tSer, TimeAggregation.Min);

                    gpTmax.ModelSeries[m.Id] = tSer;
                    gpTmax.ModelValues[m.Id] = Aggregate(tSer, TimeAggregation.Max);

                    gpPrec.ModelSeries[m.Id] = pSer;
                    gpPrec.ModelValues[m.Id] = Aggregate(pSer, TimeAggregation.Sum);

                    gpSnow.ModelSeries[m.Id] = sSer;
                    gpSnow.ModelValues[m.Id] = Aggregate(sSer, TimeAggregation.Sum);

                    gpWind.ModelSeries[m.Id] = wSer;
                    gpWind.ModelValues[m.Id] = Aggregate(wSer, TimeAggregation.Max);
                    gpWind.WindDirectionSeries[m.Id] = dSer;
                    gpWind.WindDirectionValues[m.Id] = DominantWindDir(wSer, dSer);

                    gpGust.ModelSeries[m.Id] = gSer;
                    gpGust.ModelValues[m.Id] = Aggregate(gSer, TimeAggregation.Max);
                    gpGust.WindDirectionSeries[m.Id] = dSer;
                    gpGust.WindDirectionValues[m.Id] = DominantWindDir(gSer, dSer);

                    gpWx.ModelSeries[m.Id] = wxSer;
                    gpWx.ModelValues[m.Id] = ComputePrevailingWeatherCode(wxSer);
                }

                bundle.Tmin.GridPoints.Add(gpTmin);
                bundle.Tmax.GridPoints.Add(gpTmax);
                bundle.Precip.GridPoints.Add(gpPrec);
                bundle.Snow.GridPoints.Add(gpSnow);
                bundle.Wind.GridPoints.Add(gpWind);
                bundle.WindGusts.GridPoints.Add(gpGust);
                bundle.Weather.GridPoints.Add(gpWx);
            }

            foreach (var sub in allSubs)
                EnsembleStats.SnapshotBaseValues(sub);

            return bundle;
        }

        private static ForecastResult CreateSubResult(
            CzechWeatherParameter param,
            string unit,
            bool windInMs,
            int days,
            string periodDesc,
            List<WeatherModelInfo> models)
        {
            return CreateSubResultImpl(param, unit, windInMs, days, periodDesc, models);
        }

        private static async Task<ForecastOverviewBundle> BuildOverviewFromAlternativeProvidersAsync(
            DateTime cleanStart,
            DateTime exclusiveEnd,
            DateTime cleanEnd,
            bool windInMs,
            Action<string> log,
            CancellationToken ct)
        {
            var altModels = AlternativeWeatherProviders.GetDefaultAlternativeModels();
            if (altModels.Count == 0)
                return null;

            string periodDesc = string.Format(
                CultureInfo.InvariantCulture,
                "{0:dd.MM.yyyy HH:00} – {1:dd.MM.yyyy HH:00} ({2:0} h) • Záloha: GeoSphere/DWD/Yr",
                cleanStart, exclusiveEnd, (exclusiveEnd - cleanStart).TotalHours);
            int days = Math.Max(1, (int)Math.Ceiling((exclusiveEnd - cleanStart).TotalDays));
            string windUnit = windInMs ? "m/s" : "km/h";

            async Task<ForecastResult> FetchAltSubAsync(CzechWeatherParameter p, string unit)
            {
                var pInfo = CzechData.GetParameterInfo(p);
                var sub = CreateSubResultImpl(p, unit, windInMs, days, periodDesc, new List<WeatherModelInfo>());
                await AlternativeWeatherProviders.PopulateAlternativeModelsAsync(
                    altModels, sub, cleanStart, cleanEnd, pInfo, null, null, ct).ConfigureAwait(false);
                EnsembleStats.SnapshotBaseValues(sub);
                return sub;
            }

            // Populate Tmin first so DiskCache warms all GeoSphere/BrightSky/MetNo HTTP responses in one pass,
            // then the remaining 6 parameters evaluate purely from DiskCache in milliseconds!
            var tmin = await FetchAltSubAsync(CzechWeatherParameter.Temperature2mMin, "°C").ConfigureAwait(false);
            if (tmin.Models == null || tmin.Models.Count == 0)
                return null;

            var tmax = await FetchAltSubAsync(CzechWeatherParameter.Temperature2mMax, "°C").ConfigureAwait(false);
            var precip = await FetchAltSubAsync(CzechWeatherParameter.TotalPrecipitation, "mm").ConfigureAwait(false);
            var snow = await FetchAltSubAsync(CzechWeatherParameter.Snowfall, "cm").ConfigureAwait(false);
            var wind = await FetchAltSubAsync(CzechWeatherParameter.WindSpeed10m, windUnit).ConfigureAwait(false);
            var gusts = await FetchAltSubAsync(CzechWeatherParameter.WindGusts10m, windUnit).ConfigureAwait(false);
            var weather = await FetchAltSubAsync(CzechWeatherParameter.SignificantWeather, "WMO").ConfigureAwait(false);

            var bundle = new ForecastOverviewBundle
            {
                PeriodDescription = periodDesc,
                FetchedAt = DateTime.Now,
                WindInMs = windInMs,
                Models = new List<WeatherModelInfo>(tmin.Models),
                Tmin = tmin,
                Tmax = tmax,
                Precip = precip,
                Snow = snow,
                Wind = wind,
                WindGusts = gusts,
                Weather = weather
            };
            foreach (var kv in tmin.ModelRunTimes) bundle.ModelRunTimes[kv.Key] = kv.Value;
            foreach (var kv in tmin.ModelRunUtcTimes) bundle.ModelRunUtcTimes[kv.Key] = kv.Value;
            log?.Invoke("Přehled směny načten ze záložních otevřených zdrojů (" + bundle.Models.Count + " mod.).");
            return bundle;
        }

        private static ForecastResult CreateSubResultImpl(
            CzechWeatherParameter param,
            string unit,
            bool windInMs,
            int days,
            string periodDesc,
            List<WeatherModelInfo> models)
        {
            var r = new ForecastResult
            {
                FetchedAt = DateTime.Now,
                ForecastDays = days,
                Parameter = param,
                Unit = unit,
                WindInMs = windInMs,
                PeriodDescription = periodDesc,
                DataSourceLabel = "Open-Meteo (přehled)",
                Models = new List<WeatherModelInfo>(models)
            };
            foreach (var reg in CzechData.Regions)
            {
                r.RegionModelSums[reg.Code] = new Dictionary<string, double?>();
                r.RegionModelSeries[reg.Code] = new Dictionary<string, double?[]>();
            }
            return r;
        }

        private static void SetRegionData(ForecastResult res, string regCode, string modelId, double?[] series, double? val)
        {
            res.RegionModelSeries[regCode][modelId] = series;
            res.RegionModelSums[regCode][modelId] = val;
        }

        private static double? Aggregate(double?[] ser, TimeAggregation agg)
        {
            if (ser == null || ser.Length == 0) return null;
            double sum = 0, min = double.MaxValue, max = double.MinValue;
            int cnt = 0;
            for (int i = 0; i < ser.Length; i++)
            {
                if (!ser[i].HasValue) continue;
                double v = ser[i].Value;
                sum += v;
                if (v < min) min = v;
                if (v > max) max = v;
                cnt++;
            }
            if (cnt == 0) return null;
            if (agg == TimeAggregation.Min) return Math.Round(min, 2);
            if (agg == TimeAggregation.Max) return Math.Round(max, 2);
            if (agg == TimeAggregation.Mean) return Math.Round(sum / cnt, 2);
            return Math.Round(sum, 2);
        }

        private static double? DominantWindDir(double?[] spd, double?[] dir)
        {
            if (spd == null || dir == null) return null;
            int n = Math.Min(spd.Length, dir.Length);
            double maxSpd = double.MinValue;
            double? best = null;
            for (int i = 0; i < n; i++)
            {
                if (spd[i].HasValue && dir[i].HasValue && spd[i].Value >= maxSpd)
                {
                    maxSpd = spd[i].Value;
                    best = dir[i].Value;
                }
            }
            return best;
        }

        public static double? ComputePrevailingWeatherCode(double?[] ser)
        {
            if (ser == null || ser.Length == 0) return null;
            double maxSig = -1;
            int sigCount = 0;
            var skyFreq = new Dictionary<int, int>();
            int valid = 0;

            for (int i = 0; i < ser.Length; i++)
            {
                if (!ser[i].HasValue) continue;
                int c = (int)Math.Round(ser[i].Value);
                valid++;
                if (c >= 45)
                {
                    sigCount++;
                    if (c > maxSig) maxSig = c;
                }
                else
                {
                    skyFreq.TryGetValue(c, out int cur);
                    skyFreq[c] = cur + 1;
                }
            }
            if (valid == 0) return null;
            if (maxSig >= 95 || (sigCount >= Math.Max(1, valid / 5) && maxSig >= 45))
                return maxSig;

            int bestSky = 0;
            int bestFreq = -1;
            foreach (var kv in skyFreq)
            {
                if (kv.Value > bestFreq || (kv.Value == bestFreq && kv.Key > bestSky))
                {
                    bestFreq = kv.Value;
                    bestSky = kv.Key;
                }
            }
            return bestFreq >= 0 ? (double?)bestSky : maxSig;
        }
    }
}

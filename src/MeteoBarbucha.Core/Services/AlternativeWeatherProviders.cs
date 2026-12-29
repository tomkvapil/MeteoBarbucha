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
    public static class AlternativeWeatherProviders
    {
        public const string MetNoId = ModelIds.MetNo;
        public const string BrightSkyId = ModelIds.BrightSky;
        public const string GeoSphereAromeId = ModelIds.GeoSphereArome1km;

        private const string GeoSphereAromeBaseUrl =
            "https://dataset.api.hub.geosphere.at/v1/timeseries/forecast/nwp-v2-1h-1km";
        private const string GeoSphereAromeParams =
            "2t,2r,tp,sf,10u,10v,10fg,tcc,cape,snowlmt,sund,ssrd,sy,msl";

        public sealed class GeoSpherePointSeries
        {
            public string RunLabel { get; set; }
            public DateTime? RunUtc { get; set; }
            public List<DateTime> LocalHours { get; set; } = new List<DateTime>();
            public double?[] TempC { get; set; }
            public double?[] RhPct { get; set; }
            public double?[] DewPointC { get; set; }
            public double?[] PressureHpa { get; set; }
            public double?[] SnowLimitMeters { get; set; }
            public double?[] CapeJkg { get; set; }
        }

        private static readonly HttpClient _http = HttpNetworkHelper.CreateHttpClient(
            TimeSpan.FromSeconds(18),
            HttpNetworkHelper.ContactUserAgent);

        private static readonly HttpClient _geoSphereHttp = HttpNetworkHelper.CreateHttpClient(
            TimeSpan.FromSeconds(5),
            HttpNetworkHelper.ContactUserAgent);

        private static readonly object _geoBreakerLock = new object();
        private static DateTime _geoSphereDisabledUntilUtc = DateTime.MinValue;
        private static readonly TimeSpan GeoSphereCooldown = TimeSpan.FromMinutes(15);

        public static bool IsGeoSphereTemporarilyUnavailable
        {
            get
            {
                lock (_geoBreakerLock) return DateTime.UtcNow < _geoSphereDisabledUntilUtc;
            }
        }

        private static void TripGeoSphereBreaker(string reason)
        {
            bool shouldWarn = false;
            lock (_geoBreakerLock)
            {
                if (DateTime.UtcNow >= _geoSphereDisabledUntilUtc)
                    shouldWarn = true;
                _geoSphereDisabledUntilUtc = DateTime.UtcNow.Add(GeoSphereCooldown);
            }
            if (shouldWarn)
                AppLogger.Warn($"[GeoSphere AROME] Server nedostupný ({reason}) — aktivuji 15min ochranu proti zpomalování, data dodají ostatní modely.");
        }

        private static string SelectGeoSphereParamsForParameter(CzechWeatherParameter param)
        {
            return param switch
            {
                CzechWeatherParameter.Temperature2mMax or CzechWeatherParameter.Temperature2mMin => "2t",
                CzechWeatherParameter.DewPoint2m => "2t,2r",
                CzechWeatherParameter.TotalPrecipitation => "tp",
                CzechWeatherParameter.Snowfall => "2t,tp,sf",
                CzechWeatherParameter.CloudCover => "tcc",
                CzechWeatherParameter.SunshineDuration => "sund",
                CzechWeatherParameter.WindSpeed10m => "10u,10v",
                CzechWeatherParameter.WindGusts10m => "10u,10v,10fg",
                CzechWeatherParameter.Cape => "cape",
                CzechWeatherParameter.FreezingLevelHeight => "snowlmt",
                CzechWeatherParameter.UtciMax or CzechWeatherParameter.UtciMin => "2t,2r,10u,10v,ssrd",
                CzechWeatherParameter.WinterRoadIndex => "2t,2r,tp,sf,sy",
                CzechWeatherParameter.SignificantWeather => "tcc,tp,sf,sy",
                _ => GeoSphereAromeParams
            };
        }

        private class HourlyRecord
        {
            public DateTime LocalHour;
            public double? TempC;
            public double? RhPct;
            public double? DewPointC;
            public double? WindKmh;
            public double? GustKmh;
            public double? WindDirDeg;
            public double? CloudPct;
            public double? SunshinePctOfHour;
            public double? PrecipMm;
            public double? SnowCm;
            public double? SolarWm2;
            public double? WmoCode;
            public double? CapeJkg;
            public double? FreezingLevelMeters;
            public double? PressureHpa;
        }

        private class SamplePoint
        {
            public double Latitude;
            public double Longitude;
            public string RegionCode;
            public Dictionary<string, List<HourlyRecord>> RecordsByModel = new Dictionary<string, List<HourlyRecord>>();
            public Dictionary<string, double?> AggValueByModel = new Dictionary<string, double?>();
            public Dictionary<string, double?[]> SeriesByModel = new Dictionary<string, double?[]>();
            public Dictionary<string, double?> WindDirByModel = new Dictionary<string, double?>();
            public Dictionary<string, double?[]> WindDirSeriesByModel = new Dictionary<string, double?[]>();
        }

        public static List<WeatherModelInfo> GetDefaultAlternativeModels()
        {
            var list = new List<WeatherModelInfo>();
            // Fast & reliable Bright Sky (DWD) + MET Norway first; GeoSphere AROME 1 km only if not in outage cooldown
            foreach (var m in CzechData.AvailableModels)
            {
                if (m.Id == BrightSkyId || m.Id == MetNoId)
                    list.Add(m);
            }
            if (!IsGeoSphereTemporarilyUnavailable)
            {
                foreach (var m in CzechData.AvailableModels)
                {
                    if (m.Id == GeoSphereAromeId)
                        list.Add(m);
                }
            }
            return list;
        }

        public static List<WeatherModelInfo> MergeFallbackAlternativeModels(List<WeatherModelInfo> existingAltModels)
        {
            var merged = new List<WeatherModelInfo>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // Always put fast & reliable Bright Sky (DWD) + MET Norway first so Open-Meteo 429 fallback
            // still returns complete Czechia data even when the user had only GeoSphere AROME selected
            // and GeoSphere is currently paused by its outage circuit-breaker.
            foreach (var m in GetDefaultAlternativeModels())
            {
                if (seen.Add(m.Id))
                    merged.Add(m);
            }

            if (existingAltModels != null)
            {
                foreach (var m in existingAltModels)
                {
                    if (m != null && seen.Add(m.Id))
                        merged.Add(m);
                }
            }

            return merged;
        }

        /// <summary>
        /// Fast single-point (lat, lon) alternative fetch (Bright Sky DWD + MET Norway + healthy GeoSphere)
        /// used as automatic 429/network fallback for Point Inspector / Meteogram.
        /// </summary>
        public static async Task<int> PopulateSinglePointAlternativeModelsAsync(
            double lat,
            double lon,
            ForecastResult result,
            DateTime windowStart,
            DateTime windowEnd,
            WeatherParameterInfo paramInfo,
            Action<string> log,
            CancellationToken ct)
        {
            if (result == null || paramInfo == null)
                return 0;

            var altModels = GetDefaultAlternativeModels();
            if (altModels.Count == 0)
                return 0;

            if (result.TimeSteps.Count == 0)
            {
                DateTime cur = windowStart;
                while (cur <= windowEnd)
                {
                    string ts = cur.ToString("yyyy-MM-ddTHH:00", CultureInfo.InvariantCulture);
                    result.Dates.Add(ts);
                    result.TimeSteps.Add(ts);
                    cur = cur.AddHours(1);
                }
            }

            string regCode = CzechData.FindRegionCode(lat, lon) ?? "PH";
            GeoGridPoint gp;
            if (result.GridPoints.Count > 0)
            {
                gp = result.GridPoints[0];
            }
            else
            {
                gp = new GeoGridPoint { Latitude = Math.Round(lat, 4), Longitude = Math.Round(lon, 4), RegionCode = regCode };
                result.GridPoints.Add(gp);
            }

            string bsStartDate = windowStart.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            string bsLastDate = windowEnd.AddDays(1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            bool isWindParam = (paramInfo.Parameter == CzechWeatherParameter.WindSpeed10m ||
                                paramInfo.Parameter == CzechWeatherParameter.WindGusts10m);
            int addedModels = 0;

            foreach (var model in altModels)
            {
                ct.ThrowIfCancellationRequested();

                bool unsupported = paramInfo.Parameter == CzechWeatherParameter.Temperature850hPa ||
                    (model.Id != GeoSphereAromeId &&
                     (paramInfo.Parameter == CzechWeatherParameter.Cape ||
                      paramInfo.Parameter == CzechWeatherParameter.FreezingLevelHeight));
                if (unsupported)
                    continue;
                if (model.Id == GeoSphereAromeId && IsGeoSphereTemporarilyUnavailable)
                    continue;

                string json = null;
                List<HourlyRecord> recs = null;
                string extractedRun = null;
                DateTime? extractedUtc = null;

                if (model.Id == GeoSphereAromeId)
                {
                    string neededParams = SelectGeoSphereParamsForParameter(paramInfo.Parameter);
                    string url = string.Format(
                        CultureInfo.InvariantCulture,
                        "{0}?parameters={1}&lat_lon={2:0.0000},{3:0.0000}",
                        GeoSphereAromeBaseUrl, neededParams, gp.Latitude, gp.Longitude);
                    json = DiskCache.TryGet(url);
                    if (string.IsNullOrEmpty(json) && !IsGeoSphereTemporarilyUnavailable)
                    {
                        json = await FetchGeoSphereFailFastAsync(url, ct).ConfigureAwait(false);
                        if (!string.IsNullOrEmpty(json)) DiskCache.Put(url, json);
                    }
                    if (string.IsNullOrEmpty(json))
                        json = DiskCache.TryGetStale(url, out _);
                    if (!string.IsNullOrEmpty(json))
                    {
                        var batch = ParseGeoSphereAromeBatchJson(json, out extractedRun, out extractedUtc);
                        if (batch != null && batch.Count > 0) recs = batch[0];
                    }
                }
                else
                {
                    string url = model.Id == MetNoId
                        ? string.Format(CultureInfo.InvariantCulture, "https://api.met.no/weatherapi/locationforecast/2.0/complete?lat={0:0.0000}&lon={1:0.0000}", gp.Latitude, gp.Longitude)
                        : string.Format(CultureInfo.InvariantCulture, "https://api.brightsky.dev/weather?lat={0:0.0000}&lon={1:0.0000}&date={2}&last_date={3}", gp.Latitude, gp.Longitude, bsStartDate, bsLastDate);

                    json = DiskCache.TryGet(url);
                    if (string.IsNullOrEmpty(json))
                    {
                        json = await FetchStringSafeAsync(url, ct).ConfigureAwait(false);
                        if (!string.IsNullOrEmpty(json)) DiskCache.Put(url, json);
                        else json = DiskCache.TryGetStale(url, out _);
                    }

                    if (!string.IsNullOrEmpty(json))
                    {
                        recs = model.Id == MetNoId
                            ? ParseMetNoJson(json, gp.Latitude, gp.Longitude, out extractedRun, out extractedUtc)
                            : ParseBrightSkyJson(json, gp.Latitude, gp.Longitude, out extractedRun, out extractedUtc);
                    }
                }

                if (recs == null || recs.Count == 0)
                    continue;

                double? aggVal = EvaluateWindowAggregate(recs, windowStart, windowEnd, paramInfo, gp.Latitude, gp.Longitude);
                double?[] series = EvaluateTimelineSeries(recs, result.TimeSteps, paramInfo, gp.Latitude, gp.Longitude);

                bool hasSeriesVal = series != null && Array.Exists(series, v => v.HasValue);
                if (!aggVal.HasValue && !hasSeriesVal)
                    continue;

                if (isWindParam && result.WindInMs)
                {
                    if (aggVal.HasValue) aggVal = Math.Round(aggVal.Value / 3.6, 2);
                    if (series != null)
                    {
                        for (int i = 0; i < series.Length; i++)
                            if (series[i].HasValue) series[i] = Math.Round(series[i].Value / 3.6, 2);
                    }
                }

                EnsureModelAdded(result, model);
                if (!string.IsNullOrEmpty(extractedRun)) result.ModelRunTimes[model.Id] = extractedRun;
                if (extractedUtc.HasValue) result.ModelRunUtcTimes[model.Id] = extractedUtc.Value;
                string note = GetDerivedParameterNote(model.Id, paramInfo.Parameter);
                if (!string.IsNullOrEmpty(note)) result.ModelNotes[model.Id] = note;

                gp.ModelValues[model.Id] = aggVal;
                gp.ModelSeries[model.Id] = series;
                if (isWindParam)
                {
                    gp.WindDirectionValues[model.Id] = EvaluatePeakWindDirection(recs, windowStart, windowEnd, paramInfo.Parameter);
                    gp.WindDirectionSeries[model.Id] = EvaluateWindDirectionSeries(recs, result.TimeSteps);
                }

                addedModels++;
            }

            if (addedModels > 0)
                log?.Invoke($"Bodový meteogram načten ze záložních otevřených zdrojů ({addedModels} mod.).");

            return addedModels;
        }

        public static string GetDerivedParameterNote(string modelId, CzechWeatherParameter param)
        {
            if (modelId == GeoSphereAromeId)
            {
                switch (param)
                {
                    case CzechWeatherParameter.FreezingLevelHeight:
                        return "GeoSphere AROME 1 km (snowlmt)";
                    case CzechWeatherParameter.DewPoint2m:
                        return "odvozeno z 2t a 2r (AROME 1 km)";
                    case CzechWeatherParameter.SignificantWeather:
                        return "převod ze symbolů GeoSphere";
                    case CzechWeatherParameter.UtciMax:
                    case CzechWeatherParameter.UtciMin:
                        return "vypočteno z 2t, 2r, větru a ssrd";
                    case CzechWeatherParameter.WinterRoadIndex:
                        return "odvozeno z AROME 1 km";
                    default:
                        return "přímé OpenData GeoSphere AT";
                }
            }
            switch (param)
            {
                case CzechWeatherParameter.Snowfall:
                    return "odvozeno ze srážek a T2m";
                case CzechWeatherParameter.SignificantWeather:
                    return modelId == MetNoId ? "převod ze symbolů YR.no" : "převod ze stavů DWD";
                case CzechWeatherParameter.UtciMax:
                case CzechWeatherParameter.UtciMin:
                    return modelId == MetNoId ? "záření odhadnuto z oblačnosti" : "vypočteno z T, RH, větru a záření";
                case CzechWeatherParameter.DewPoint2m:
                    return "odvozeno z T2m a RH";
                case CzechWeatherParameter.SunshineDuration:
                    return modelId == MetNoId ? "odvozeno z oblačnosti a délky dne" : "DWD MOSMIX / délka dne";
                case CzechWeatherParameter.WinterRoadIndex:
                    return "odvozeno z T2m, Td, srážek a sněhu";
                default:
                    return null;
            }
        }

        public static async Task PopulateAlternativeModelsAsync(
            List<WeatherModelInfo> altModels,
            ForecastResult result,
            DateTime windowStart,
            DateTime windowEnd,
            WeatherParameterInfo paramInfo,
            Action<string> log,
            Action<int, int, string> progress,
            CancellationToken ct)
        {
            if (altModels == null || altModels.Count == 0)
                return;

            bool standaloneGrid = (result.GridPoints == null || result.GridPoints.Count == 0);

            if (result.TimeSteps.Count == 0)
            {
                DateTime cur = windowStart;
                while (cur <= windowEnd)
                {
                    string ts = cur.ToString("yyyy-MM-ddTHH:00", CultureInfo.InvariantCulture);
                    result.Dates.Add(ts);
                    result.TimeSteps.Add(ts);
                    cur = cur.AddHours(1);
                }
            }

            var samples = new List<SamplePoint>();
            foreach (var r in CzechData.Regions)
            {
                samples.Add(new SamplePoint
                {
                    Latitude = Math.Round(r.Latitude, 4),
                    Longitude = Math.Round(r.Longitude, 4),
                    RegionCode = r.Code
                });
            }

            for (double lat = 48.60; lat <= 51.02; lat += 0.50)
            {
                for (double lon = 12.15; lon <= 18.80; lon += 0.70)
                {
                    double rLat = Math.Round(lat, 2);
                    double rLon = Math.Round(lon, 2);
                    if (!CzechData.IsNearOrInsideCzechia(rLat, rLon, 0.28))
                        continue;

                    samples.Add(new SamplePoint
                    {
                        Latitude = rLat,
                        Longitude = rLon,
                        RegionCode = CzechData.FindRegionCode(rLat, rLon)
                    });
                }
            }

            foreach (var model in altModels)
            {
                ct.ThrowIfCancellationRequested();

                bool unsupported = paramInfo.Parameter == CzechWeatherParameter.Temperature850hPa ||
                    (model.Id != GeoSphereAromeId &&
                     (paramInfo.Parameter == CzechWeatherParameter.Cape ||
                      paramInfo.Parameter == CzechWeatherParameter.FreezingLevelHeight));

                if (unsupported)
                {
                    EnsureModelAdded(result, model);
                    foreach (var r in CzechData.Regions)
                        result.RegionModelSums[r.Code][model.Id] = null;

                    if (standaloneGrid)
                        EnsureStandaloneGridCreated(result, samples);

                    foreach (var gp in result.GridPoints)
                    {
                        gp.ModelValues[model.Id] = null;
                        gp.ModelSeries[model.Id] = null;
                    }
                    log?.Invoke(model.DisplayName + ": parametr '" + paramInfo.DisplayName + "' není v tomto zdroji k dispozici (vynecháno ze souhrnů).");
                    continue;
                }

                int cacheHits = 0;
                int netCalls = 0;
                int offlineHits = 0;
                int completedPts = 0;
                DateTime oldestOffline = DateTime.MaxValue;
                string runTimeStr = null;
                DateTime? runTimeUtc = null;
                var runLock = new object();
                var sem = new SemaphoreSlim(8);
                var tasks = new List<Task>();

                string bsStartDate = windowStart.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                string bsLastDate = windowEnd.AddDays(1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                int totalPts = samples.Count;

                if (model.Id == GeoSphereAromeId && IsGeoSphereTemporarilyUnavailable)
                {
                    log?.Invoke("GeoSphere AROME (1 km): dočasně pozastaveno (ochrana proti výpadku serveru).");
                    continue;
                }

                log?.Invoke("Načítám " + model.DisplayName + " (" + totalPts + " bodů ČR)...");
                progress?.Invoke(0, totalPts, "Stahuji " + model.DisplayName + ": 0 / " + totalPts + " bodů...");

                if (model.Id == GeoSphereAromeId)
                {
                    // GeoSphere Austria nwp-v2-1h-1km: request ONLY parameters needed for this metric (3-5x faster),
                    // 8s fail-fast timeout + 5min circuit-breaker so an Austrian server outage never blocks CzechMaps!
                    string neededParams = SelectGeoSphereParamsForParameter(paramInfo.Parameter);
                    const int batchSize = 20;
                    for (int offset = 0; offset < samples.Count; offset += batchSize)
                    {
                        ct.ThrowIfCancellationRequested();
                        int count = Math.Min(batchSize, samples.Count - offset);
                        var chunk = samples.GetRange(offset, count);
                        var urlSb = new System.Text.StringBuilder(GeoSphereAromeBaseUrl);
                        urlSb.Append("?parameters=").Append(neededParams);
                        foreach (var sp in chunk)
                        {
                            urlSb.Append(string.Format(
                                CultureInfo.InvariantCulture,
                                "&lat_lon={0:0.0000},{1:0.0000}",
                                sp.Latitude, sp.Longitude));
                        }
                        string batchUrl = urlSb.ToString();

                        string json = DiskCache.TryGet(batchUrl);
                        if (!string.IsNullOrEmpty(json))
                        {
                            cacheHits += count;
                        }
                        else if (!IsGeoSphereTemporarilyUnavailable)
                        {
                            json = await FetchGeoSphereFailFastAsync(batchUrl, ct).ConfigureAwait(false);
                            if (!string.IsNullOrEmpty(json))
                            {
                                DiskCache.Put(batchUrl, json);
                                netCalls++;
                            }
                            else
                            {
                                string staleJson = DiskCache.TryGetStale(batchUrl, out DateTime staleAt);
                                if (!string.IsNullOrEmpty(staleJson))
                                {
                                    json = staleJson;
                                    offlineHits += count;
                                    if (staleAt < oldestOffline) oldestOffline = staleAt;
                                }
                            }
                        }
                        else
                        {
                            string staleJson = DiskCache.TryGetStale(batchUrl, out DateTime staleAt);
                            if (!string.IsNullOrEmpty(staleJson))
                            {
                                json = staleJson;
                                offlineHits += count;
                                if (staleAt < oldestOffline) oldestOffline = staleAt;
                            }
                        }

                        if (!string.IsNullOrEmpty(json))
                        {
                            var parsedList = ParseGeoSphereAromeBatchJson(json, out string extractedRun, out DateTime? extractedUtc);
                            if (runTimeStr == null && !string.IsNullOrEmpty(extractedRun))
                            {
                                runTimeStr = extractedRun;
                                runTimeUtc = extractedUtc;
                            }
                            for (int bi = 0; bi < chunk.Count && bi < parsedList.Count; bi++)
                            {
                                chunk[bi].RecordsByModel[model.Id] = parsedList[bi];
                            }
                        }

                        completedPts += count;
                        progress?.Invoke(completedPts, totalPts, "Stahuji " + model.DisplayName + ": " + completedPts + " / " + totalPts + " bodů...");
                    }
                }
                else
                {
                    foreach (var sp in samples)
                    {
                        var sample = sp;
                        tasks.Add(Task.Run(async () =>
                        {
                            await sem.WaitAsync(ct).ConfigureAwait(false);
                            try
                            {
                                string url;
                                if (model.Id == MetNoId)
                                {
                                    url = string.Format(
                                        CultureInfo.InvariantCulture,
                                        "https://api.met.no/weatherapi/locationforecast/2.0/complete?lat={0:0.0000}&lon={1:0.0000}",
                                        sample.Latitude, sample.Longitude);
                                }
                                else
                                {
                                    url = string.Format(
                                        CultureInfo.InvariantCulture,
                                        "https://api.brightsky.dev/weather?lat={0:0.0000}&lon={1:0.0000}&date={2}&last_date={3}",
                                        sample.Latitude, sample.Longitude, bsStartDate, bsLastDate);
                                }

                                string json = DiskCache.TryGet(url);
                                if (!string.IsNullOrEmpty(json))
                                {
                                    Interlocked.Increment(ref cacheHits);
                                }
                                else
                                {
                                    json = await FetchStringSafeAsync(url, ct).ConfigureAwait(false);
                                    if (!string.IsNullOrEmpty(json))
                                    {
                                        DiskCache.Put(url, json);
                                        Interlocked.Increment(ref netCalls);
                                    }
                                    else
                                    {
                                        string staleJson = DiskCache.TryGetStale(url, out DateTime staleAt);
                                        if (!string.IsNullOrEmpty(staleJson))
                                        {
                                            json = staleJson;
                                            Interlocked.Increment(ref offlineHits);
                                            lock (runLock)
                                            {
                                                if (staleAt < oldestOffline)
                                                    oldestOffline = staleAt;
                                            }
                                        }
                                    }
                                }

                                if (!string.IsNullOrEmpty(json))
                                {
                                    string extractedRun;
                                    DateTime? extractedUtc;
                                    List<HourlyRecord> recs = model.Id == MetNoId
                                        ? ParseMetNoJson(json, sample.Latitude, sample.Longitude, out extractedRun, out extractedUtc)
                                        : ParseBrightSkyJson(json, sample.Latitude, sample.Longitude, out extractedRun, out extractedUtc);

                                    lock (runLock)
                                    {
                                        sample.RecordsByModel[model.Id] = recs;
                                        if (runTimeStr == null && !string.IsNullOrEmpty(extractedRun))
                                        {
                                            runTimeStr = extractedRun;
                                            runTimeUtc = extractedUtc;
                                        }
                                    }
                                }
                            }
                            finally
                            {
                                int done = Interlocked.Increment(ref completedPts);
                                if (progress != null && (done % 4 == 0 || done == totalPts))
                                    progress(done, totalPts, "Stahuji " + model.DisplayName + ": " + done + " / " + totalPts + " bodů...");
                                sem.Release();
                            }
                        }, ct));
                    }

                    await Task.WhenAll(tasks).ConfigureAwait(false);
                }

                int validSamples = 0;
                bool isWindParam = (paramInfo.Parameter == CzechWeatherParameter.WindSpeed10m ||
                                    paramInfo.Parameter == CzechWeatherParameter.WindGusts10m);
                foreach (var sp in samples)
                {
                    if (!sp.RecordsByModel.TryGetValue(model.Id, out List<HourlyRecord> recs) || recs == null || recs.Count == 0)
                        continue;

                    double? aggVal = EvaluateWindowAggregate(recs, windowStart, windowEnd, paramInfo, sp.Latitude, sp.Longitude);
                    double?[] series = EvaluateTimelineSeries(recs, result.TimeSteps, paramInfo, sp.Latitude, sp.Longitude);

                    if (isWindParam && result.WindInMs)
                    {
                        if (aggVal.HasValue) aggVal = Math.Round(aggVal.Value / 3.6, 2);
                        if (series != null)
                        {
                            for (int si = 0; si < series.Length; si++)
                                if (series[si].HasValue) series[si] = Math.Round(series[si].Value / 3.6, 2);
                        }
                    }

                    sp.AggValueByModel[model.Id] = aggVal;
                    sp.SeriesByModel[model.Id] = series;
                    if (isWindParam)
                    {
                        sp.WindDirByModel[model.Id] = EvaluatePeakWindDirection(recs, windowStart, windowEnd, paramInfo.Parameter);
                        sp.WindDirSeriesByModel[model.Id] = EvaluateWindDirectionSeries(recs, result.TimeSteps);
                    }
                    if (aggVal.HasValue)
                        validSamples++;
                }

                if (validSamples == 0)
                {
                    if (model.Id == GeoSphereAromeId && IsGeoSphereTemporarilyUnavailable)
                    {
                        log?.Invoke("GeoSphere AROME (1 km): dočasně pozastaveno (ochrana proti výpadku serveru).");
                    }
                    else
                    {
                        log?.Invoke("Upozornění: " + model.DisplayName + " nevrátil žádná platná data.");
                        AppLogger.Warn(model.DisplayName + " nevrátil žádná platná data.");
                    }
                    continue;
                }

                EnsureModelAdded(result, model);
                if (!string.IsNullOrEmpty(runTimeStr))
                    result.ModelRunTimes[model.Id] = runTimeStr;
                if (runTimeUtc.HasValue)
                    result.ModelRunUtcTimes[model.Id] = runTimeUtc.Value;

                string derivedNote = GetDerivedParameterNote(model.Id, paramInfo.Parameter);
                if (!string.IsNullOrEmpty(derivedNote))
                    result.ModelNotes[model.Id] = derivedNote;

                if (offlineHits > 0 && netCalls == 0)
                {
                    result.IsOfflineFallback = true;
                    if (oldestOffline < DateTime.MaxValue)
                        result.OfflineCachedAt = oldestOffline;
                    log?.Invoke("⚠ " + model.DisplayName + ": síť nedostupná — načtena OFFLINE záloha z mezipaměti (" + offlineHits + " bodů).");
                }

                for (int i = 0; i < CzechData.Regions.Count && i < samples.Count; i++)
                {
                    string rCode = CzechData.Regions[i].Code;
                    samples[i].AggValueByModel.TryGetValue(model.Id, out double? val);
                    result.RegionModelSums[rCode][model.Id] = val;

                    if (samples[i].SeriesByModel.TryGetValue(model.Id, out double?[] regSer))
                    {
                        if (!result.RegionModelSeries.ContainsKey(rCode))
                            result.RegionModelSeries[rCode] = new Dictionary<string, double?[]>();
                        result.RegionModelSeries[rCode][model.Id] = regSer;
                    }
                }

                if (standaloneGrid)
                {
                    EnsureStandaloneGridCreated(result, samples);
                    for (int i = 0; i < samples.Count && i < result.GridPoints.Count; i++)
                    {
                        samples[i].AggValueByModel.TryGetValue(model.Id, out double? val);
                        result.GridPoints[i].ModelValues[model.Id] = val;

                        samples[i].SeriesByModel.TryGetValue(model.Id, out double?[] ser);
                        result.GridPoints[i].ModelSeries[model.Id] = ser;

                        if (isWindParam)
                        {
                            samples[i].WindDirByModel.TryGetValue(model.Id, out double? wd);
                            result.GridPoints[i].WindDirectionValues[model.Id] = wd;

                            samples[i].WindDirSeriesByModel.TryGetValue(model.Id, out double?[] wds);
                            result.GridPoints[i].WindDirectionSeries[model.Id] = wds;
                        }
                    }
                }
                else
                {
                    InterpolateOntoGrid(result.GridPoints, samples, model.Id, result.TimeSteps.Count);
                }

                log?.Invoke(string.Format(
                    CultureInfo.InvariantCulture,
                    "{0} načteno ({1} z cache, {2} síťových dotazů).",
                    model.DisplayName, cacheHits, netCalls));
            }
        }

        private static void EnsureModelAdded(ForecastResult result, WeatherModelInfo model)
        {
            foreach (var existing in result.Models)
            {
                if (existing.Id == model.Id)
                    return;
            }
            result.Models.Add(model);
        }

        private static void EnsureStandaloneGridCreated(ForecastResult result, List<SamplePoint> samples)
        {
            if (result.GridPoints != null && result.GridPoints.Count > 0)
                return;

            result.GridPoints = new List<GeoGridPoint>(samples.Count);
            foreach (var sp in samples)
            {
                result.GridPoints.Add(new GeoGridPoint
                {
                    Latitude = sp.Latitude,
                    Longitude = sp.Longitude,
                    RegionCode = sp.RegionCode
                });
            }
        }

        private static void InterpolateOntoGrid(List<GeoGridPoint> targetGrid, List<SamplePoint> samples, string modelId, int stepCount)
        {
            foreach (var gp in targetGrid)
            {
                double d0 = double.MaxValue, d1 = double.MaxValue, d2 = double.MaxValue, d3 = double.MaxValue;
                SamplePoint s0 = null, s1 = null, s2 = null, s3 = null;

                foreach (var sp in samples)
                {
                    if (!sp.AggValueByModel.TryGetValue(modelId, out double? sv) || !sv.HasValue)
                        continue;

                    double dLat = gp.Latitude - sp.Latitude;
                    double dLon = (gp.Longitude - sp.Longitude) * 0.643;
                    double dist2 = dLat * dLat + dLon * dLon;

                    if (dist2 < d0)
                    {
                        d3 = d2; s3 = s2;
                        d2 = d1; s2 = s1;
                        d1 = d0; s1 = s0;
                        d0 = dist2; s0 = sp;
                    }
                    else if (dist2 < d1)
                    {
                        d3 = d2; s3 = s2;
                        d2 = d1; s2 = s1;
                        d1 = dist2; s1 = sp;
                    }
                    else if (dist2 < d2)
                    {
                        d3 = d2; s3 = s2;
                        d2 = dist2; s2 = sp;
                    }
                    else if (dist2 < d3)
                    {
                        d3 = dist2; s3 = sp;
                    }
                }

                if (s0 == null)
                {
                    gp.ModelValues[modelId] = null;
                    gp.ModelSeries[modelId] = null;
                    continue;
                }

                if (d0 < 1e-5 || s1 == null)
                {
                    gp.ModelValues[modelId] = s0.AggValueByModel[modelId];
                    s0.SeriesByModel.TryGetValue(modelId, out double?[] exactSer);
                    gp.ModelSeries[modelId] = exactSer;
                    continue;
                }

                var nearPts = new SamplePoint[] { s0, s1, s2, s3 };
                var nearD2 = new double[] { d0, d1, d2, d3 };

                double wSum = 0;
                double vSum = 0;
                for (int k = 0; k < 4; k++)
                {
                    if (nearPts[k] == null) continue;
                    double w = 1.0 / Math.Max(1e-5, nearD2[k]);
                    wSum += w;
                    vSum += w * nearPts[k].AggValueByModel[modelId].Value;
                }
                gp.ModelValues[modelId] = Math.Round(vSum / wSum, 2);

                if (stepCount > 0)
                {
                    var outSer = new double?[stepCount];
                    for (int t = 0; t < stepCount; t++)
                    {
                        double sw = 0, sv = 0;
                        for (int k = 0; k < 4; k++)
                        {
                            if (nearPts[k] == null) continue;
                            if (!nearPts[k].SeriesByModel.TryGetValue(modelId, out double?[] ser) || ser == null || t >= ser.Length || !ser[t].HasValue)
                                continue;
                            double w = 1.0 / Math.Max(1e-5, nearD2[k]);
                            sw += w;
                            sv += w * ser[t].Value;
                        }
                        if (sw > 0)
                            outSer[t] = Math.Round(sv / sw, 2);
                    }
                    gp.ModelSeries[modelId] = outSer;
                }
            }
        }

        private static async Task<string> FetchStringSafeAsync(string url, CancellationToken ct)
        {
            for (int attempt = 0; attempt < 2; attempt++)
            {
                bool shouldRetry = false;
                try
                {
                    using (var resp = await _http.GetAsync(url, ct).ConfigureAwait(false))
                    {
                        if ((int)resp.StatusCode == 429 || (int)resp.StatusCode == 503)
                        {
                            if (attempt == 0)
                            {
                                await Task.Delay(1500, ct).ConfigureAwait(false);
                                continue;
                            }
                            return null;
                        }
                        if (!resp.IsSuccessStatusCode)
                            return null;
                        return await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                    }
                }
                catch (OperationCanceledException)
                {
                    if (ct.IsCancellationRequested)
                        throw;
                    shouldRetry = (attempt == 0);
                }
                catch
                {
                    if (attempt == 0)
                        shouldRetry = true;
                }

                if (shouldRetry)
                    await Task.Delay(600, ct).ConfigureAwait(false);
            }
            return null;
        }

        private static double? GetRecordParameterValue(HourlyRecord r, CzechWeatherParameter param)
        {
            switch (param)
            {
                case CzechWeatherParameter.TotalPrecipitation: return r.PrecipMm;
                case CzechWeatherParameter.Snowfall: return r.SnowCm;
                case CzechWeatherParameter.Temperature2mMax:
                case CzechWeatherParameter.Temperature2mMin: return r.TempC;
                case CzechWeatherParameter.DewPoint2m: return r.DewPointC;
                case CzechWeatherParameter.CloudCover: return r.CloudPct;
                case CzechWeatherParameter.SunshineDuration: return r.SunshinePctOfHour;
                case CzechWeatherParameter.WindGusts10m: return r.GustKmh ?? r.WindKmh;
                case CzechWeatherParameter.WindSpeed10m: return r.WindKmh;
                case CzechWeatherParameter.Cape: return r.CapeJkg;
                case CzechWeatherParameter.FreezingLevelHeight: return r.FreezingLevelMeters;
                case CzechWeatherParameter.SignificantWeather: return r.WmoCode;
                case CzechWeatherParameter.UtciMax:
                case CzechWeatherParameter.UtciMin:
                    if (r.TempC.HasValue && r.RhPct.HasValue && r.WindKmh.HasValue)
                        return Math.Round(UtciCalculator.Compute(r.TempC.Value, r.RhPct.Value, r.WindKmh.Value, r.SolarWm2 ?? 0.0), 2);
                    return null;
                default:
                    return null;
            }
        }

        private static double? EvaluateWindowAggregate(List<HourlyRecord> recs, DateTime startLocal, DateTime endLocal, WeatherParameterInfo paramInfo, double latDeg, double lonDeg)
        {
            if (paramInfo.Parameter == CzechWeatherParameter.SunshineDuration)
            {
                double sunHours = 0.0;
                double dayHours = 0.0;
                int sCnt = 0;
                foreach (var r in recs)
                {
                    if (r.LocalHour < startLocal || r.LocalHour > endLocal || !r.SunshinePctOfHour.HasValue)
                        continue;
                    sCnt++;
                    sunHours += Math.Max(0.0, Math.Min(1.0, r.SunshinePctOfHour.Value / 100.0));
                    dayHours += SunshineCalculator.GetPrecedingHourDaylightFraction(r.LocalHour, latDeg, lonDeg);
                }
                if (sCnt == 0) return null;
                if (dayHours < 0.05) return 0.0;
                return Math.Round(Math.Max(0.0, Math.Min(100.0, (sunHours / dayHours) * 100.0)), 1);
            }

            if (paramInfo.Parameter == CzechWeatherParameter.WinterRoadIndex)
            {
                int maxHazard = -1;
                int wetMem = 0;
                foreach (var r in recs)
                {
                    bool hasP = (r.PrecipMm.HasValue && r.PrecipMm.Value >= 0.1) || (r.SnowCm.HasValue && r.SnowCm.Value >= 0.08);
                    int cat = WinterRoadCalculator.ClassifyHour(r.TempC, r.DewPointC, r.PrecipMm, r.SnowCm, null, null, r.WmoCode, wetMem > 0);
                    if (r.LocalHour >= startLocal && r.LocalHour <= endLocal && r.TempC.HasValue)
                    {
                        if (cat > maxHazard) maxHazard = cat;
                    }
                    if (hasP) wetMem = 4;
                    else if (wetMem > 0) wetMem = (r.TempC.HasValue && r.TempC.Value > 4.0) ? Math.Max(0, wetMem - 2) : (wetMem - 1);
                }
                return maxHazard >= 0 ? (double?)maxHazard : null;
            }

            double sum = 0;
            double max = double.MinValue;
            double min = double.MaxValue;
            int cnt = 0;

            foreach (var r in recs)
            {
                if (r.LocalHour < startLocal || r.LocalHour > endLocal)
                    continue;

                double? v = GetRecordParameterValue(r, paramInfo.Parameter);
                if (v.HasValue)
                {
                    sum += v.Value;
                    if (v.Value > max) max = v.Value;
                    if (v.Value < min) min = v.Value;
                    cnt++;
                }
            }

            if (cnt == 0) return null;
            switch (paramInfo.Aggregation)
            {
                case TimeAggregation.Max: return Math.Round(max, 2);
                case TimeAggregation.Min: return Math.Round(min, 2);
                case TimeAggregation.Mean: return Math.Round(sum / cnt, 2);
                default: return Math.Round(sum, 2);
            }
        }

        private static double?[] EvaluateTimelineSeries(List<HourlyRecord> recs, List<string> timeSteps, WeatherParameterInfo paramInfo, double latDeg, double lonDeg)
        {
            if (timeSteps == null || timeSteps.Count == 0)
                return null;

            bool isDaily = timeSteps[0].Length <= 10;
            var series = new double?[timeSteps.Count];

            if (isDaily)
            {
                for (int i = 0; i < timeSteps.Count; i++)
                {
                    if (DateTime.TryParseExact(timeSteps[i].Substring(0, Math.Min(10, timeSteps[i].Length)), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime dayStart))
                    {
                        series[i] = EvaluateWindowAggregate(recs, dayStart, dayStart.AddHours(23), paramInfo, latDeg, lonDeg);
                    }
                }
            }
            else
            {
                if (paramInfo.Parameter == CzechWeatherParameter.WinterRoadIndex)
                {
                    var catByHour = new Dictionary<string, double?>();
                    int wetMem = 0;
                    foreach (var r in recs)
                    {
                        string key = r.LocalHour.ToString("yyyy-MM-ddTHH:00", CultureInfo.InvariantCulture);
                        bool hasP = (r.PrecipMm.HasValue && r.PrecipMm.Value >= 0.1) || (r.SnowCm.HasValue && r.SnowCm.Value >= 0.08);
                        if (r.TempC.HasValue && !catByHour.ContainsKey(key))
                            catByHour[key] = WinterRoadCalculator.ClassifyHour(r.TempC, r.DewPointC, r.PrecipMm, r.SnowCm, null, null, r.WmoCode, wetMem > 0);
                        if (hasP) wetMem = 4;
                        else if (wetMem > 0) wetMem = (r.TempC.HasValue && r.TempC.Value > 4.0) ? Math.Max(0, wetMem - 2) : (wetMem - 1);
                    }
                    for (int i = 0; i < timeSteps.Count; i++)
                    {
                        if (catByHour.TryGetValue(timeSteps[i], out double? cv))
                            series[i] = cv;
                    }
                    return series;
                }

                var byHour = new Dictionary<string, HourlyRecord>();
                foreach (var r in recs)
                {
                    string key = r.LocalHour.ToString("yyyy-MM-ddTHH:00", CultureInfo.InvariantCulture);
                    if (!byHour.ContainsKey(key))
                        byHour[key] = r;
                }

                for (int i = 0; i < timeSteps.Count; i++)
                {
                    if (byHour.TryGetValue(timeSteps[i], out HourlyRecord hr))
                        series[i] = GetRecordParameterValue(hr, paramInfo.Parameter);
                }
            }
            return series;
        }

        private static double? EvaluatePeakWindDirection(List<HourlyRecord> recs, DateTime startLocal, DateTime endLocal, CzechWeatherParameter param)
        {
            double maxSpd = double.MinValue;
            double? bestDir = null;
            foreach (var r in recs)
            {
                if (r.LocalHour < startLocal || r.LocalHour > endLocal || !r.WindDirDeg.HasValue)
                    continue;
                double? v = GetRecordParameterValue(r, param);
                if (v.HasValue && v.Value >= maxSpd)
                {
                    maxSpd = v.Value;
                    bestDir = Math.Round(r.WindDirDeg.Value, 1);
                }
            }
            return bestDir;
        }

        private static double?[] EvaluateWindDirectionSeries(List<HourlyRecord> recs, List<string> timeSteps)
        {
            if (timeSteps == null || timeSteps.Count == 0) return null;
            var byHour = new Dictionary<string, HourlyRecord>();
            foreach (var r in recs)
            {
                string key = r.LocalHour.ToString("yyyy-MM-ddTHH:00", CultureInfo.InvariantCulture);
                if (!byHour.ContainsKey(key))
                    byHour[key] = r;
            }
            var series = new double?[timeSteps.Count];
            for (int i = 0; i < timeSteps.Count; i++)
            {
                if (byHour.TryGetValue(timeSteps[i], out HourlyRecord hr) && hr.WindDirDeg.HasValue)
                    series[i] = Math.Round(hr.WindDirDeg.Value, 1);
            }
            return series;
        }

        private static double? ComputeDewPointC(double? tempC, double? rhPct)
        {
            if (!tempC.HasValue || !rhPct.HasValue) return null;
            return Math.Round(ZeroIsothermPhysics.ComputeDewPointC(tempC.Value, rhPct.Value), 2);
        }

        private static List<HourlyRecord> ParseMetNoJson(string json, double latDeg, double lonDeg, out string runTimeFormatted, out DateTime? runUtc)
        {
            runTimeFormatted = null;
            runUtc = null;
            var list = new List<HourlyRecord>();
            using var doc = JsonDocument.Parse(json);
            if (!HttpNetworkHelper.TryGetProperty(doc.RootElement, "properties", out JsonElement props))
                return list;

            if (HttpNetworkHelper.TryGetProperty(props, "meta", out JsonElement meta))
            {
                string updStr = HttpNetworkHelper.GetString(meta, "updated_at");
                if (!string.IsNullOrEmpty(updStr) &&
                    DateTime.TryParse(updStr, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out DateTime utcUpd))
                {
                    runUtc = utcUpd;
                    runTimeFormatted = string.Format(CultureInfo.InvariantCulture, "{0:dd.MM.yyyy HH:mm} ({1:HH}Z)", utcUpd.ToLocalTime(), utcUpd);
                }
            }

            if (!HttpNetworkHelper.TryGetProperty(props, "timeseries", out JsonElement tsArr) || tsArr.ValueKind != JsonValueKind.Array)
                return list;

            foreach (JsonElement item in tsArr.EnumerateArray())
            {
                string timeStr = HttpNetworkHelper.GetString(item, "time");
                if (string.IsNullOrEmpty(timeStr) ||
                    !DateTime.TryParse(timeStr, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out DateTime utcTime))
                    continue;

                DateTime localTime = utcTime.ToLocalTime();
                localTime = new DateTime(localTime.Year, localTime.Month, localTime.Day, localTime.Hour, 0, 0);

                if (!HttpNetworkHelper.TryGetProperty(item, "data", out JsonElement data))
                    continue;
                if (!HttpNetworkHelper.TryGetProperty(data, "instant", out JsonElement instant) ||
                    !HttpNetworkHelper.TryGetProperty(instant, "details", out JsonElement details))
                    continue;

                double? tempC = HttpNetworkHelper.GetNullableDouble(details, "air_temperature");
                double? rhPct = HttpNetworkHelper.GetNullableDouble(details, "relative_humidity");
                double? dewC = HttpNetworkHelper.GetNullableDouble(details, "dew_point_temperature") ?? ComputeDewPointC(tempC, rhPct);
                double? cloudPct = HttpNetworkHelper.GetNullableDouble(details, "cloud_area_fraction");
                double? wsMs = HttpNetworkHelper.GetNullableDouble(details, "wind_speed");
                double? wgMs = HttpNetworkHelper.GetNullableDouble(details, "wind_speed_of_gust");
                double? windDir = HttpNetworkHelper.GetNullableDouble(details, "wind_from_direction");
                double? windKmh = wsMs.HasValue ? (double?)Math.Round(wsMs.Value * 3.6, 2) : null;
                double? gustKmh = wgMs.HasValue ? (double?)Math.Round(wgMs.Value * 3.6, 2) : null;

                int spanHours = 1;
                double? totalPrecip = null;
                string symbolCode = null;

                if (HttpNetworkHelper.TryGetProperty(data, "next_1_hours", out JsonElement n1) && n1.ValueKind == JsonValueKind.Object)
                {
                    if (HttpNetworkHelper.TryGetProperty(n1, "details", out JsonElement n1d))
                        totalPrecip = HttpNetworkHelper.GetNullableDouble(n1d, "precipitation_amount");
                    if (HttpNetworkHelper.TryGetProperty(n1, "summary", out JsonElement n1s))
                        symbolCode = HttpNetworkHelper.GetString(n1s, "symbol_code");
                    spanHours = 1;
                }
                else if (HttpNetworkHelper.TryGetProperty(data, "next_6_hours", out JsonElement n6) && n6.ValueKind == JsonValueKind.Object)
                {
                    if (HttpNetworkHelper.TryGetProperty(n6, "details", out JsonElement n6d))
                        totalPrecip = HttpNetworkHelper.GetNullableDouble(n6d, "precipitation_amount");
                    if (HttpNetworkHelper.TryGetProperty(n6, "summary", out JsonElement n6s))
                        symbolCode = HttpNetworkHelper.GetString(n6s, "symbol_code");
                    spanHours = 6;
                }

                double? wmo = MapMetNoSymbolToWmo(symbolCode, cloudPct);

                for (int h = 0; h < spanHours; h++)
                {
                    DateTime slotHour = localTime.AddHours(h);
                    double? slotPrecip = totalPrecip.HasValue ? (double?)Math.Round(totalPrecip.Value / spanHours, 3) : null;
                    double? slotSnow = ComputeSnowCm(slotPrecip, tempC, symbolCode);
                    double? estSolar = EstimateSolarRadiation(slotHour, cloudPct);
                    double dayFrac = SunshineCalculator.GetPrecedingHourDaylightFraction(slotHour, latDeg, lonDeg);
                    double? estSunPct = null;
                    if (cloudPct.HasValue)
                    {
                        estSunPct = dayFrac <= 0.01
                            ? 0.0
                            : Math.Round(dayFrac * Math.Max(0.0, Math.Min(100.0, 100.0 - cloudPct.Value)), 2);
                    }

                    list.Add(new HourlyRecord
                    {
                        LocalHour = slotHour,
                        TempC = tempC,
                        RhPct = rhPct,
                        DewPointC = dewC,
                        WindKmh = windKmh,
                        GustKmh = gustKmh,
                        WindDirDeg = windDir,
                        CloudPct = cloudPct,
                        SunshinePctOfHour = estSunPct,
                        PrecipMm = slotPrecip,
                        SnowCm = slotSnow,
                        SolarWm2 = estSolar,
                        WmoCode = wmo
                    });
                }
            }

            return list;
        }

        private static List<HourlyRecord> ParseBrightSkyJson(string json, double latDeg, double lonDeg, out string runTimeFormatted, out DateTime? runUtc)
        {
            runTimeFormatted = null;
            runUtc = null;
            var list = new List<HourlyRecord>();
            using var doc = JsonDocument.Parse(json);
            JsonElement root = doc.RootElement;

            if (!HttpNetworkHelper.TryGetProperty(root, "weather", out JsonElement wArr) || wArr.ValueKind != JsonValueKind.Array)
                return list;

            if (HttpNetworkHelper.TryGetProperty(root, "sources", out JsonElement srcArr) &&
                srcArr.ValueKind == JsonValueKind.Array && srcArr.GetArrayLength() > 0)
            {
                string firstRec = HttpNetworkHelper.GetString(srcArr[0], "first_record");
                if (!string.IsNullOrEmpty(firstRec) &&
                    DateTimeOffset.TryParse(firstRec, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTimeOffset dto))
                {
                    DateTime utc = dto.UtcDateTime;
                    runUtc = utc;
                    runTimeFormatted = string.Format(CultureInfo.InvariantCulture, "{0:dd.MM.yyyy HH:mm} ({1:HH}Z)", utc.ToLocalTime(), utc);
                }
            }

            foreach (JsonElement w in wArr.EnumerateArray())
            {
                string ts = HttpNetworkHelper.GetString(w, "timestamp");
                if (string.IsNullOrEmpty(ts) ||
                    !DateTimeOffset.TryParse(ts, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTimeOffset dto))
                    continue;

                DateTime localHour = dto.LocalDateTime;
                localHour = new DateTime(localHour.Year, localHour.Month, localHour.Day, localHour.Hour, 0, 0);

                double? tempC = HttpNetworkHelper.GetNullableDouble(w, "temperature");
                double? rhPct = HttpNetworkHelper.GetNullableDouble(w, "relative_humidity");
                double? dewC = HttpNetworkHelper.GetNullableDouble(w, "dew_point") ?? ComputeDewPointC(tempC, rhPct);
                double? windKmh = HttpNetworkHelper.GetNullableDouble(w, "wind_speed");
                double? gustKmh = HttpNetworkHelper.GetNullableDouble(w, "wind_gust_speed");
                double? windDir = HttpNetworkHelper.GetNullableDouble(w, "wind_direction");
                double? cloudPct = HttpNetworkHelper.GetNullableDouble(w, "cloud_cover");
                double? sunMin = HttpNetworkHelper.GetNullableDouble(w, "sunshine");
                double? precipMm = HttpNetworkHelper.GetNullableDouble(w, "precipitation");
                double? solarKwh = HttpNetworkHelper.GetNullableDouble(w, "solar");
                double? solarWm2 = solarKwh.HasValue ? (double?)Math.Max(0.0, solarKwh.Value * 1000.0) : EstimateSolarRadiation(localHour, cloudPct);
                double dayFrac = SunshineCalculator.GetPrecedingHourDaylightFraction(localHour, latDeg, lonDeg);
                double? sunPct = null;
                if (sunMin.HasValue)
                {
                    sunPct = Math.Round(Math.Max(0.0, Math.Min(100.0, (sunMin.Value / 60.0) * 100.0)), 2);
                }
                else if (cloudPct.HasValue)
                {
                    sunPct = dayFrac <= 0.01
                        ? 0.0
                        : Math.Round(dayFrac * Math.Max(0.0, Math.Min(100.0, 100.0 - cloudPct.Value)), 2);
                }
                string cond = HttpNetworkHelper.GetString(w, "condition");

                double? snowCm = ComputeSnowCm(precipMm, tempC, cond);
                double? wmo = MapBrightSkyConditionToWmo(cond, cloudPct, precipMm);

                list.Add(new HourlyRecord
                {
                    LocalHour = localHour,
                    TempC = tempC,
                    RhPct = rhPct,
                    DewPointC = dewC,
                    WindKmh = windKmh,
                    GustKmh = gustKmh,
                    WindDirDeg = windDir,
                    CloudPct = cloudPct,
                    SunshinePctOfHour = sunPct,
                    PrecipMm = precipMm,
                    SnowCm = snowCm,
                    SolarWm2 = solarWm2,
                    WmoCode = wmo
                });
            }

            return list;
        }

        private static double? ComputeSnowCm(double? precipMm, double? tempC, string conditionOrSymbol)
        {
            if (!precipMm.HasValue) return null;
            if (precipMm.Value <= 0.0) return 0.0;

            bool symbolSnow = !string.IsNullOrEmpty(conditionOrSymbol) &&
                              conditionOrSymbol.IndexOf("snow", StringComparison.OrdinalIgnoreCase) >= 0;

            if (symbolSnow || (tempC.HasValue && tempC.Value <= 0.4))
                return Math.Round(precipMm.Value * 1.0, 2);
            if (tempC.HasValue && tempC.Value <= 1.5)
                return Math.Round(precipMm.Value * 0.4, 2);
            return 0.0;
        }

        private static double EstimateSolarRadiation(DateTime localHour, double? cloudPct)
        {
            int h = localHour.Hour;
            if (h < 7 || h > 18) return 0.0;
            double elevFactor = Math.Sin(Math.PI * (h - 6) / 13.0);
            if (elevFactor <= 0) return 0.0;
            double clearSky = 550.0 * elevFactor;
            double cf = cloudPct.HasValue ? Math.Max(0.0, Math.Min(100.0, cloudPct.Value)) / 100.0 : 0.5;
            return Math.Round(clearSky * (1.0 - 0.75 * cf), 1);
        }

        private static double? MapMetNoSymbolToWmo(string symbol, double? cloudPct)
        {
            if (string.IsNullOrEmpty(symbol))
            {
                if (!cloudPct.HasValue) return null;
                if (cloudPct.Value < 15) return 0;
                if (cloudPct.Value < 55) return 1;
                if (cloudPct.Value < 85) return 2;
                return 3;
            }
            string s = symbol.ToLowerInvariant();
            if (s.Contains("thunder")) return 95;
            if (s.Contains("snowshowers")) return 85;
            if (s.Contains("heavysnow")) return 75;
            if (s.Contains("lightsnow")) return 71;
            if (s.Contains("snow")) return 73;
            if (s.Contains("sleet")) return 67;
            if (s.Contains("rainshowers")) return 80;
            if (s.Contains("heavyrain")) return 65;
            if (s.Contains("lightrain")) return 61;
            if (s.Contains("rain")) return 63;
            if (s.Contains("fog")) return 45;
            if (s.Contains("cloudy") && !s.Contains("partly")) return 3;
            if (s.Contains("partlycloudy")) return 2;
            if (s.Contains("fair")) return 1;
            return 0;
        }

        private static double? MapBrightSkyConditionToWmo(string cond, double? cloudPct, double? precipMm)
        {
            if (!string.IsNullOrEmpty(cond))
            {
                string c = cond.ToLowerInvariant();
                if (c == "thunderstorm") return 95;
                if (c == "hail") return 96;
                if (c == "sleet") return 67;
                if (c == "snow") return 73;
                if (c == "fog") return 45;
                if (c == "rain")
                {
                    if (precipMm.HasValue && precipMm.Value >= 4.0) return 65;
                    if (precipMm.HasValue && precipMm.Value < 0.5) return 61;
                    return 63;
                }
            }

            if (!cloudPct.HasValue) return 1;
            if (cloudPct.Value < 15) return 0;
            if (cloudPct.Value < 55) return 1;
            if (cloudPct.Value < 85) return 2;
            return 3;
        }

        /// <summary>
        /// Fetches a single-point hourly series directly from GeoSphere Austria AROME 1 km OpenData
        /// (zero load on Open-Meteo; used both as direct provider and as 429 fallback for Zero Isotherm).
        /// </summary>
        private static async Task<string> FetchGeoSphereFailFastAsync(string url, CancellationToken ct)
        {
            if (IsGeoSphereTemporarilyUnavailable)
                return null;
            try
            {
                using var resp = await _geoSphereHttp.GetAsync(url, ct).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                {
                    TripGeoSphereBreaker("HTTP " + (int)resp.StatusCode);
                    return null;
                }
                return await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                TripGeoSphereBreaker(ex.Message);
                return null;
            }
        }

        public static async Task<GeoSpherePointSeries> FetchGeoSphereAromePointAsync(
            double lat,
            double lon,
            CancellationToken ct = default)
        {
            string url = string.Format(
                CultureInfo.InvariantCulture,
                "{0}?parameters=2t,2r,snowlmt,msl,cape&lat_lon={1:0.0000},{2:0.0000}",
                GeoSphereAromeBaseUrl, lat, lon);

            string json = DiskCache.TryGet(url);
            if (string.IsNullOrEmpty(json))
            {
                if (!IsGeoSphereTemporarilyUnavailable)
                    json = await FetchGeoSphereFailFastAsync(url, ct).ConfigureAwait(false);
                if (!string.IsNullOrEmpty(json))
                    DiskCache.Put(url, json);
                else
                    json = DiskCache.TryGetStale(url, out _);
            }
            if (string.IsNullOrEmpty(json))
                return null;

            var batch = ParseGeoSphereAromeBatchJson(json, out string runLbl, out DateTime? runUtc);
            if (batch == null || batch.Count == 0 || batch[0].Count == 0)
                return null;

            var recs = batch[0];
            int n = recs.Count;
            var res = new GeoSpherePointSeries
            {
                RunLabel = runLbl,
                RunUtc = runUtc,
                TempC = new double?[n],
                RhPct = new double?[n],
                DewPointC = new double?[n],
                PressureHpa = new double?[n],
                SnowLimitMeters = new double?[n],
                CapeJkg = new double?[n]
            };
            for (int i = 0; i < n; i++)
            {
                res.LocalHours.Add(recs[i].LocalHour);
                res.TempC[i] = recs[i].TempC;
                res.RhPct[i] = recs[i].RhPct;
                res.DewPointC[i] = recs[i].DewPointC;
                res.PressureHpa[i] = recs[i].PressureHpa;
                res.SnowLimitMeters[i] = recs[i].FreezingLevelMeters;
                res.CapeJkg[i] = recs[i].CapeJkg;
            }
            return res;
        }

        private static List<List<HourlyRecord>> ParseGeoSphereAromeBatchJson(
            string json,
            out string runTimeFormatted,
            out DateTime? runUtc)
        {
            runTimeFormatted = null;
            runUtc = null;
            var results = new List<List<HourlyRecord>>();
            if (string.IsNullOrEmpty(json)) return results;

            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            string refTimeStr = HttpNetworkHelper.GetString(root, "reference_time");
            if (!string.IsNullOrEmpty(refTimeStr) &&
                DateTime.TryParse(refTimeStr, CultureInfo.InvariantCulture,
                    DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out DateTime parsedRunUtc))
            {
                runUtc = parsedRunUtc;
                runTimeFormatted = string.Format(
                    CultureInfo.InvariantCulture,
                    "{0:dd.MM.yyyy HH:mm} ({1:HH}Z)",
                    parsedRunUtc.ToLocalTime(), parsedRunUtc);
            }

            if (!HttpNetworkHelper.TryGetProperty(root, "timestamps", out JsonElement tsArr) ||
                tsArr.ValueKind != JsonValueKind.Array)
                return results;

            var localHours = new List<DateTime>(tsArr.GetArrayLength());
            foreach (JsonElement tsEl in tsArr.EnumerateArray())
            {
                string ts = tsEl.GetString();
                if (!string.IsNullOrEmpty(ts) &&
                    DateTime.TryParse(ts, CultureInfo.InvariantCulture,
                        DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out DateTime utcDt))
                {
                    DateTime loc = utcDt.ToLocalTime();
                    localHours.Add(new DateTime(loc.Year, loc.Month, loc.Day, loc.Hour, 0, 0));
                }
                else
                {
                    localHours.Add(DateTime.MinValue);
                }
            }

            if (!HttpNetworkHelper.TryGetProperty(root, "features", out JsonElement featArr) ||
                featArr.ValueKind != JsonValueKind.Array)
                return results;

            foreach (JsonElement feat in featArr.EnumerateArray())
            {
                var recs = new List<HourlyRecord>(localHours.Count);
                if (!HttpNetworkHelper.TryGetProperty(feat, "properties", out JsonElement props) ||
                    !HttpNetworkHelper.TryGetProperty(props, "parameters", out JsonElement pObj))
                {
                    results.Add(recs);
                    continue;
                }

                double?[] t2m = ReadGeoSphereParamArray(pObj, "2t");
                double?[] rh2m = ReadGeoSphereParamArray(pObj, "2r");
                double?[] tp = ReadGeoSphereParamArray(pObj, "tp");
                double?[] sf = ReadGeoSphereParamArray(pObj, "sf");
                double?[] u10 = ReadGeoSphereParamArray(pObj, "10u");
                double?[] v10 = ReadGeoSphereParamArray(pObj, "10v");
                double?[] fg10 = ReadGeoSphereParamArray(pObj, "10fg");
                double?[] tcc = ReadGeoSphereParamArray(pObj, "tcc");
                double?[] cape = ReadGeoSphereParamArray(pObj, "cape");
                double?[] snowlmt = ReadGeoSphereParamArray(pObj, "snowlmt");
                double?[] sund = ReadGeoSphereParamArray(pObj, "sund");
                double?[] ssrd = ReadGeoSphereParamArray(pObj, "ssrd");
                double?[] sy = ReadGeoSphereParamArray(pObj, "sy");
                double?[] msl = ReadGeoSphereParamArray(pObj, "msl");

                for (int i = 0; i < localHours.Count; i++)
                {
                    if (localHours[i] == DateTime.MinValue) continue;
                    double? t = SafeAt(t2m, i);
                    double? rh = SafeAt(rh2m, i);
                    double? td = ComputeDewPointC(t, rh);

                    double? u = SafeAt(u10, i);
                    double? v = SafeAt(v10, i);
                    double? windKmh = null;
                    double? windDir = null;
                    if (u.HasValue && v.HasValue)
                    {
                        windKmh = Math.Round(Math.Sqrt(u.Value * u.Value + v.Value * v.Value) * 3.6, 2);
                        windDir = Math.Round((Math.Atan2(-u.Value, -v.Value) * 180.0 / Math.PI + 360.0) % 360.0, 0);
                    }
                    double? gustMs = SafeAt(fg10, i);
                    double? gustKmh = gustMs.HasValue ? (double?)Math.Round(gustMs.Value * 3.6, 2) : windKmh;

                    double? precip = SafeAt(tp, i);
                    if (precip.HasValue && precip.Value < 0) precip = 0.0;
                    double? snowKg = SafeAt(sf, i);
                    double? snowCm = snowKg.HasValue
                        ? (double?)Math.Round(Math.Max(0.0, snowKg.Value), 2)
                        : ComputeSnowCm(precip, t, null);

                    double? sunSec = SafeAt(sund, i);
                    double? sunPct = sunSec.HasValue
                        ? (double?)SunshineCalculator.SecondsToHourPct(sunSec.Value)
                        : null;

                    double? cloud = SafeAt(tcc, i);
                    double? wmo = MapGeoSphereSymbolToWmo(SafeAt(sy, i), cloud, precip, snowCm);
                    double? mslPa = SafeAt(msl, i);

                    recs.Add(new HourlyRecord
                    {
                        LocalHour = localHours[i],
                        TempC = t.HasValue ? (double?)Math.Round(t.Value, 2) : null,
                        RhPct = rh.HasValue ? (double?)Math.Round(rh.Value, 1) : null,
                        DewPointC = td.HasValue ? (double?)Math.Round(td.Value, 2) : null,
                        WindKmh = windKmh,
                        GustKmh = gustKmh,
                        WindDirDeg = windDir,
                        CloudPct = cloud.HasValue ? (double?)Math.Round(cloud.Value, 1) : null,
                        SunshinePctOfHour = sunPct,
                        PrecipMm = precip.HasValue ? (double?)Math.Round(precip.Value, 2) : null,
                        SnowCm = snowCm,
                        SolarWm2 = SafeAt(ssrd, i),
                        WmoCode = wmo,
                        CapeJkg = SafeAt(cape, i) is double cVal ? (double?)Math.Round(Math.Max(0.0, cVal), 1) : null,
                        FreezingLevelMeters = SafeAt(snowlmt, i) is double slVal ? (double?)Math.Round(Math.Max(0.0, slVal), 0) : null,
                        PressureHpa = mslPa.HasValue ? (double?)Math.Round(mslPa.Value / 100.0, 1) : null
                    });
                }

                results.Add(recs);
            }

            return results;
        }

        private static double?[] ReadGeoSphereParamArray(JsonElement pObj, string key)
        {
            if (!HttpNetworkHelper.TryGetProperty(pObj, key, out JsonElement entry) ||
                !HttpNetworkHelper.TryGetProperty(entry, "data", out JsonElement arr) ||
                arr.ValueKind != JsonValueKind.Array)
                return null;

            var res = new double?[arr.GetArrayLength()];
            int i = 0;
            foreach (JsonElement el in arr.EnumerateArray())
                res[i++] = HttpNetworkHelper.GetNullableDouble(el);
            return res;
        }

        private static double? SafeAt(double?[] arr, int idx)
            => arr != null && idx >= 0 && idx < arr.Length ? arr[idx] : null;

        private static double? MapGeoSphereSymbolToWmo(double? sy, double? cloudPct, double? precipMm, double? snowCm)
        {
            if (sy.HasValue)
            {
                int code = (int)Math.Round(sy.Value);
                if (code >= 20) return 95; // thunderstorm
                if (snowCm.HasValue && snowCm.Value >= 0.1) return 73;
                if (precipMm.HasValue && precipMm.Value >= 0.2)
                    return precipMm.Value >= 4.0 ? 65 : precipMm.Value >= 0.8 ? 63 : 61;
                if (code == 1) return 0;
                if (code == 2) return 1;
                if (code == 3) return 2;
                if (code == 4 || code == 5) return 3;
                if (code == 6 || code == 7) return 45;
            }
            if (snowCm.HasValue && snowCm.Value >= 0.1) return 73;
            if (precipMm.HasValue && precipMm.Value >= 0.2) return 61;
            if (!cloudPct.HasValue) return 1;
            if (cloudPct.Value < 15) return 0;
            if (cloudPct.Value < 55) return 1;
            if (cloudPct.Value < 85) return 2;
            return 3;
        }
    }
}

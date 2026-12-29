using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MeteoBarbucha.Core.Geo;
using MeteoBarbucha.Core.Infrastructure;
using MeteoBarbucha.Core.Models;
using MeteoBarbucha.Core.Physics;

namespace MeteoBarbucha.Core.Services
{
    public class WeatherService
    {
        private static readonly HttpClient _httpClient = HttpNetworkHelper.CreateHttpClient(TimeSpan.FromSeconds(30));
        private static readonly ConcurrentDictionary<string, bool> _meteologixForbiddenCache = new(StringComparer.Ordinal);
        private const string MeteologixForbiddenSentinel = "__HTTP_403_FORBIDDEN__";

        private static string ComputeShortKeyTag(string secret)
        {
            if (string.IsNullOrEmpty(secret)) return "nokey";
            byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(secret));
            return Convert.ToHexString(hash, 0, 4).ToLowerInvariant();
        }

        private sealed class HttpRateLimitException : Exception
        {
            public bool IsCooldownSkip { get; }
            public HttpRateLimitException(string message, bool isCooldownSkip = false) : base(message)
            {
                IsCooldownSkip = isCooldownSkip;
            }
        }

        public static string BuildOpenMeteoForecastUrl(string queryParams, string customKeyOrUrl)
        {
            if (string.IsNullOrWhiteSpace(customKeyOrUrl))
                return "https://api.open-meteo.com/v1/forecast?" + queryParams;

            string trimmed = customKeyOrUrl.Trim();
            if (trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                trimmed = trimmed.TrimEnd('/', '?');
                if (trimmed.IndexOf("/forecast", StringComparison.OrdinalIgnoreCase) < 0)
                    trimmed = trimmed + "/v1/forecast";
                return trimmed + "?" + queryParams;
            }

            return "https://customer-api.open-meteo.com/v1/forecast?" + queryParams + "&apikey=" + Uri.EscapeDataString(trimmed);
        }

        public static async Task<Tuple<bool, string>> VerifyMeteologixApiKeyAsync(string apiKey, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(apiKey))
                return Tuple.Create(false, "Zadejte nejprve API klíč.");

            string key = apiKey.Trim();
            try
            {
                string authUrl = "https://api.kachelmannwetter.com/v02/tools/astronomy/50.0755/14.4378";
                using (var req = new HttpRequestMessage(HttpMethod.Get, authUrl))
                {
                    req.Headers.Add("X-API-Key", key);
                    using (var resp = await _httpClient.SendAsync(req, ct).ConfigureAwait(false))
                    {
                        if ((int)resp.StatusCode == 401 || (int)resp.StatusCode == 403)
                            return Tuple.Create(false, "✗ Neplatný nebo neautorizovaný klíč (" + (int)resp.StatusCode + ")");
                        if (!resp.IsSuccessStatusCode)
                            return Tuple.Create(false, "✗ Chyba API: HTTP " + (int)resp.StatusCode + " " + resp.ReasonPhrase);
                    }
                }

                string forecastUrl = "https://api.kachelmannwetter.com/v02/forecast/50.0755/14.4378/3day";
                using (var req2 = new HttpRequestMessage(HttpMethod.Get, forecastUrl))
                {
                    req2.Headers.Add("X-API-Key", key);
                    using (var resp2 = await _httpClient.SendAsync(req2, ct).ConfigureAwait(false))
                    {
                        if (resp2.IsSuccessStatusCode)
                            return Tuple.Create(true, "✓ Klíč je platný a předpověď je aktivní (200 OK)");
                        if ((int)resp2.StatusCode == 403)
                        {
                            // Free/starter Meteologix keys often whitelist specific Czech locations (e.g. Brno/JHM)
                            string brnoUrl = "https://api.kachelmannwetter.com/v02/forecast/49.1951/16.6068/3day";
                            using var reqBrno = new HttpRequestMessage(HttpMethod.Get, brnoUrl);
                            reqBrno.Headers.Add("X-API-Key", key);
                            using var respBrno = await _httpClient.SendAsync(reqBrno, ct).ConfigureAwait(false);
                            if (respBrno.IsSuccessStatusCode)
                                return Tuple.Create(true, "✓ Klíč platný (Brno/JHM 200 OK; Praha omezena tarifem 403 — načtou se povolené kraje)");
                            return Tuple.Create(true, "✓ Klíč platný, ale vybrané lokality nejsou povoleny (403 — povolte lokality v accounts.meteologix.com)");
                        }
                        return Tuple.Create(true, "✓ Klíč platný (předpověď: HTTP " + (int)resp2.StatusCode + ")");
                    }
                }
            }
            catch (Exception ex)
            {
                return Tuple.Create(false, "✗ Chyba připojení: " + HttpNetworkHelper.FormatDetailedError(ex));
            }
        }

        /// <summary>
        /// Fast standalone 1-point forecast fetch (for Mode 5 Meteogram when full Czech grid hasn't been fetched yet).
        /// Uses half-open interval [startLocal, endLocal) -> cleanEnd = exclusiveEnd.AddHours(-1).
        /// </summary>
        public async Task<ForecastResult> FetchSinglePointAsync(
            double lat,
            double lon,
            CzechWeatherParameter parameter,
            List<string> modelIds,
            DateTime startLocal,
            DateTime endLocal,
            CancellationToken ct = default,
            bool windInMs = true,
            string openMeteoCustomKeyOrUrl = null,
            Action<string> log = null)
        {
            DateTime cleanStart = new DateTime(startLocal.Year, startLocal.Month, startLocal.Day, startLocal.Hour, 0, 0);
            DateTime exclusiveEnd = new DateTime(endLocal.Year, endLocal.Month, endLocal.Day, endLocal.Hour, 0, 0);
            if (exclusiveEnd <= cleanStart)
                exclusiveEnd = cleanStart.AddHours(24);
            DateTime cleanEnd = exclusiveEnd.AddHours(-1);

            var omModels = new List<WeatherModelInfo>();
            if (modelIds != null)
            {
                foreach (string mid in modelIds)
                {
                    if (!CzechData.IsOpenMeteoModel(mid)) continue;
                    var info = CzechData.AvailableModels.FirstOrDefault(m => string.Equals(m.Id, mid, StringComparison.OrdinalIgnoreCase))
                               ?? new WeatherModelInfo { Id = mid, DisplayName = mid, Provider = "Open-Meteo" };
                    omModels.Add(info);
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

            var paramInfo = CzechData.GetParameterInfo(parameter);
            bool isWindParam = (parameter == CzechWeatherParameter.WindSpeed10m || parameter == CzechWeatherParameter.WindGusts10m);
            string varPrefix = paramInfo.HourlyVar;
            string hourlyQueryVars = isWindParam ? (varPrefix + ",wind_direction_10m") : varPrefix;

            var (canonicalDays, pastDays, todayLocal) = ResolveCanonicalOpenMeteoHorizon(cleanStart, cleanEnd);
            string baseQuery = string.Format(
                CultureInfo.InvariantCulture,
                "latitude={0:0.0000}&longitude={1:0.0000}&hourly={2}&models={3}&timezone=Europe%2FPrague",
                lat, lon, hourlyQueryVars, string.Join(",", omModels.Select(m => m.Id)));

            string json = TryGetCanonicalOpenMeteoCache(
                baseQuery, canonicalDays, pastDays, todayLocal, openMeteoCustomKeyOrUrl,
                out string url, out string cacheKey);
            bool isOffline = false;
            DateTime offlineAt = DateTime.MinValue;

            if (string.IsNullOrEmpty(json))
            {
                try
                {
                    json = await GetStringWithRetryAsync(url, ct, log).ConfigureAwait(false);
                    DiskCache.Put(cacheKey, json);
                }
                catch (Exception ex) when (!ct.IsCancellationRequested)
                {
                    string stale = DiskCache.TryGetStale(cacheKey, out DateTime staleAt);
                    if (!string.IsNullOrEmpty(stale))
                    {
                        json = stale;
                        isOffline = true;
                        offlineAt = staleAt;
                    }
                    else
                    {
                        var fallbackResult = new ForecastResult
                        {
                            FetchedAt = DateTime.Now,
                            ForecastDays = Math.Max(1, (int)Math.Ceiling((exclusiveEnd - cleanStart).TotalDays)),
                            Parameter = parameter,
                            WindInMs = windInMs,
                            Unit = isWindParam ? (windInMs ? "m/s" : "km/h") : paramInfo.Unit,
                            DataSourceLabel = "Záloha: Bright Sky (DWD) + MET Norway (1 bod)",
                            Models = new List<WeatherModelInfo>(),
                            PeriodDescription = string.Format(
                                CultureInfo.InvariantCulture,
                                "{0:dd.MM.yyyy HH:00} – {1:dd.MM.yyyy HH:00} ({2:0} h)",
                                cleanStart, exclusiveEnd, (exclusiveEnd - cleanStart).TotalHours)
                        };
                        int added = await AlternativeWeatherProviders.PopulateSinglePointAlternativeModelsAsync(
                            lat, lon, fallbackResult, cleanStart, cleanEnd, paramInfo, log, ct).ConfigureAwait(false);
                        if (added > 0)
                        {
                            EnsembleStats.SnapshotBaseValues(fallbackResult);
                            return fallbackResult;
                        }

                        throw new Exception("Bodový dotaz Open-Meteo selhal: " + HttpNetworkHelper.FormatDetailedError(ex), ex);
                    }
                }
            }

            var result = new ForecastResult
            {
                FetchedAt = DateTime.Now,
                ForecastDays = Math.Max(1, (int)Math.Ceiling((exclusiveEnd - cleanStart).TotalDays)),
                Parameter = parameter,
                WindInMs = windInMs,
                Unit = isWindParam ? (windInMs ? "m/s" : "km/h") : paramInfo.Unit,
                DataSourceLabel = "Open-Meteo (1 bod)",
                IsOfflineFallback = isOffline,
                OfflineCachedAt = offlineAt,
                Models = new List<WeatherModelInfo>(omModels),
                PeriodDescription = string.Format(
                    CultureInfo.InvariantCulture,
                    "{0:dd.MM.yyyy HH:00} – {1:dd.MM.yyyy HH:00} ({2:0} h)",
                    cleanStart, exclusiveEnd, (exclusiveEnd - cleanStart).TotalHours)
            };

            string regCode = CzechData.FindRegionCode(lat, lon) ?? "PH";
            var gp = new GeoGridPoint
            {
                Latitude = lat,
                Longitude = lon,
                RegionCode = regCode
            };

            using (var doc = JsonDocument.Parse(json))
            {
                JsonElement item = doc.RootElement.ValueKind == JsonValueKind.Array && doc.RootElement.GetArrayLength() > 0
                    ? doc.RootElement[0]
                    : doc.RootElement;

                if (HttpNetworkHelper.TryGetProperty(item, "hourly", out JsonElement section))
                {
                    var fullTimes = new List<string>();
                    if (HttpNetworkHelper.TryGetProperty(section, "time", out JsonElement tArr) && tArr.ValueKind == JsonValueKind.Array)
                    {
                        foreach (JsonElement t in tArr.EnumerateArray())
                            fullTimes.Add(t.GetString());
                    }

                    List<int> sliceIndices = ComputeTimeSliceIndices(fullTimes, cleanStart, cleanEnd);
                    foreach (int idx in sliceIndices)
                    {
                        string ts = fullTimes[idx];
                        result.Dates.Add(ts);
                        result.TimeSteps.Add(ts);
                    }

                    bool singleModel = omModels.Count == 1;
                    foreach (var model in omModels)
                    {
                        double?[] fullSer = ExtractModelSeries(section, model.Id, singleModel, paramInfo, varPrefix);
                        double?[] ser = fullSer != null ? SliceSeriesArray(fullSer, sliceIndices) : null;
                        double? val = AggregateModelSlicedSeries(ser, result.TimeSteps, paramInfo, lat, lon);

                        if (isWindParam && windInMs)
                        {
                            if (val.HasValue) val = Math.Round(val.Value / 3.6, 2);
                            if (ser != null)
                            {
                                for (int i = 0; i < ser.Length; i++)
                                    if (ser[i].HasValue) ser[i] = Math.Round(ser[i].Value / 3.6, 2);
                            }
                        }

                        gp.ModelValues[model.Id] = val;
                        gp.ModelSeries[model.Id] = ser;
                        if (isWindParam)
                        {
                            double?[] fullDirSer = HttpNetworkHelper.ReadDoubleArray(section, "wind_direction_10m", model.Id, singleModel, 1.0, 1);
                            double?[] dirSer = fullDirSer != null ? SliceSeriesArray(fullDirSer, sliceIndices) : null;
                            gp.WindDirectionSeries[model.Id] = dirSer;
                            gp.WindDirectionValues[model.Id] = ExtractDominantWindDirection(ser, dirSer);
                        }
                    }
                }
            }

            result.GridPoints.Add(gp);
            await FetchModelRunTimesAsync(omModels, result, log, ct).ConfigureAwait(false);
            EnsembleStats.SnapshotBaseValues(result);
            return result;
        }

        public Task<ForecastResult> FetchForecastAsync(
            List<WeatherModelInfo> selectedModels,
            int forecastDays,
            DateTime? startHour,
            DateTime? endHour,
            CzechWeatherParameter parameter,
            string meteologixApiKey,
            Action<string> log,
            CancellationToken ct = default,
            DataSourcePreference dataSource = DataSourcePreference.AutoMultiSource,
            string openMeteoCustomKeyOrUrl = null,
            Action<int, int, string> progress = null,
            bool windInMs = true,
            bool imgwSparse6hStep = true,
            bool forceRefresh = false)
        {
            return FetchPrecipitationAsync(
                selectedModels, forecastDays, startHour, endHour, parameter, meteologixApiKey,
                log, ct, dataSource, openMeteoCustomKeyOrUrl, progress, windInMs, imgwSparse6hStep, forceRefresh);
        }

        public async Task<ForecastResult> FetchPrecipitationAsync(
            List<WeatherModelInfo> selectedModels,
            int forecastDays,
            DateTime? startHour,
            DateTime? endHour,
            CzechWeatherParameter parameter,
            string meteologixApiKey,
            Action<string> log,
            CancellationToken ct = default,
            DataSourcePreference dataSource = DataSourcePreference.AutoMultiSource,
            string openMeteoCustomKeyOrUrl = null,
            Action<int, int, string> progress = null,
            bool windInMs = true,
            bool imgwSparse6hStep = true,
            bool forceRefresh = false)
        {
            if (selectedModels == null || selectedModels.Count == 0)
            {
                if (dataSource != DataSourcePreference.AlternativeOpenOnly && dataSource != DataSourcePreference.MeteologixOnly)
                    throw new ArgumentException("Vyberte alespoň jeden meteorologický model.");
            }

            if (dataSource == DataSourcePreference.MeteologixOnly && string.IsNullOrWhiteSpace(meteologixApiKey))
                throw new ArgumentException("Pro režim 'Pouze Meteologix API' musíte v Nastavení zadat platný X-API-Key klíč.");

            bool useCustomHours = startHour.HasValue && endHour.HasValue;
            DateTime nowLocal = DateTime.Now;
            DateTime nowHour = new DateTime(nowLocal.Year, nowLocal.Month, nowLocal.Day, nowLocal.Hour, 0, 0);

            DateTime cleanStart;
            DateTime cleanEnd;

            if (useCustomHours)
            {
                cleanStart = new DateTime(startHour.Value.Year, startHour.Value.Month, startHour.Value.Day, startHour.Value.Hour, 0, 0);
                DateTime exclusiveEnd = new DateTime(endHour.Value.Year, endHour.Value.Month, endHour.Value.Day, endHour.Value.Hour, 0, 0);
                if (exclusiveEnd <= cleanStart)
                    throw new ArgumentException("Konec časového úseku musí být později než začátek.");
                cleanEnd = exclusiveEnd.AddHours(-1);
            }
            else
            {
                cleanStart = nowHour;
                cleanEnd = nowHour.AddHours(forecastDays * 24 - 1);
            }

            var paramInfo = CzechData.GetParameterInfo(parameter);
            bool isWindParam = (parameter == CzechWeatherParameter.WindSpeed10m || parameter == CzechWeatherParameter.WindGusts10m);
            var result = new ForecastResult
            {
                FetchedAt = DateTime.Now,
                ForecastDays = useCustomHours ? Math.Max(1, (int)Math.Ceiling((cleanEnd.AddHours(1) - cleanStart).TotalDays)) : forecastDays,
                Parameter = parameter,
                WindInMs = windInMs,
                Unit = isWindParam ? (windInMs ? "m/s" : "km/h") : paramInfo.Unit,
                Models = new List<WeatherModelInfo>(),
                DataSourceLabel = "",
                PeriodDescription = string.Format(
                    CultureInfo.InvariantCulture,
                    "{0:dd.MM.yyyy HH:00} – {1:dd.MM.yyyy HH:00} ({2:0} h)",
                    cleanStart, cleanEnd.AddHours(1), (cleanEnd - cleanStart).TotalHours + 1)
            };

            foreach (var r in CzechData.Regions)
                result.RegionModelSums[r.Code] = new Dictionary<string, double?>();

            if (dataSource == DataSourcePreference.MeteologixOnly)
            {
                await TryFetchMeteologixApiAsync(meteologixApiKey.Trim(), result, paramInfo, cleanStart, cleanEnd, log, progress, ct).ConfigureAwait(false);
                if (result.Models.Count == 0)
                    throw new Exception("Meteologix API nevrátilo žádná data pro žádný z krajů ČR. Ověřte platnost API klíče a povolené lokality na accounts.meteologix.com.");
                result.DataSourceLabel = "Meteologix API (14 bodů)";
                EnsembleStats.SnapshotBaseValues(result);
                RunHistoryStore.UpdateAndAttachPreviousRuns(result);
                return result;
            }

            var openMeteoModels = new List<WeatherModelInfo>();
            var altModels = new List<WeatherModelInfo>();
            WeatherModelInfo imgwModel = null;
            if (selectedModels != null)
            {
                foreach (var m in selectedModels)
                {
                    if (m.Id == ImgwCosmoService.ModelId)
                        imgwModel = m;
                    else if (CzechData.IsOpenMeteoModel(m.Id))
                        openMeteoModels.Add(m);
                    else if (m.Id == AlternativeWeatherProviders.GeoSphereAromeId ||
                             m.Id == AlternativeWeatherProviders.MetNoId ||
                             m.Id == AlternativeWeatherProviders.BrightSkyId)
                        altModels.Add(m);
                }
            }

            if (dataSource == DataSourcePreference.AlternativeOpenOnly)
            {
                if (altModels.Count == 0)
                    altModels = AlternativeWeatherProviders.GetDefaultAlternativeModels();

                await AlternativeWeatherProviders.PopulateAlternativeModelsAsync(
                    altModels, result, cleanStart, cleanEnd, paramInfo, log, progress, ct).ConfigureAwait(false);

                var srcParts = new List<string> { "GeoSphere AROME 1 km + MET Norway + Bright Sky" };
                if (!string.IsNullOrWhiteSpace(meteologixApiKey))
                {
                    int before = result.Models.Count;
                    await TryFetchMeteologixApiAsync(meteologixApiKey.Trim(), result, paramInfo, cleanStart, cleanEnd, log, progress, ct).ConfigureAwait(false);
                    if (result.Models.Count > before)
                        srcParts.Add("Meteologix API");
                }

                if (result.Models.Count == 0)
                    throw new Exception("Alternativní zdroje (GeoSphere AROME / MET Norway / Bright Sky) nevrátily žádná data.");

                result.DataSourceLabel = string.Join(" + ", srcParts);
                EnsembleStats.SnapshotBaseValues(result);
                RunHistoryStore.UpdateAndAttachPreviousRuns(result);
                return result;
            }

            if (dataSource == DataSourcePreference.OpenMeteoOnly && openMeteoModels.Count == 0)
                throw new ArgumentException("Pro režim 'Pouze Open-Meteo API' zaškrtněte alespoň jeden model Open-Meteo.");

            var activeSources = new List<string>();
            bool openMeteoRateLimited = false;

            if (openMeteoModels.Count > 0)
            {
                try
                {
                    progress?.Invoke(10, 100, "Stahuji dávku Open-Meteo (" + openMeteoModels.Count + " modelů)...");

                    await FetchOpenMeteoBatchAsync(
                        openMeteoModels, result, cleanStart, cleanEnd,
                        paramInfo, openMeteoCustomKeyOrUrl, log, ct).ConfigureAwait(false);
                    activeSources.Add(string.IsNullOrWhiteSpace(openMeteoCustomKeyOrUrl) ? "Open-Meteo" : "Open-Meteo (vlastní)");

                    progress?.Invoke(60, 100, "Zpracována dávka Open-Meteo.");
                }
                catch (HttpRateLimitException ex429)
                {
                    if (!ex429.IsCooldownSkip)
                        AppLogger.Warn("Open-Meteo HTTP 429: " + ex429.Message);
                    if (dataSource == DataSourcePreference.OpenMeteoOnly)
                        throw new Exception(ex429.Message);

                    openMeteoRateLimited = true;
                    log?.Invoke(ex429.IsCooldownSkip
                        ? "Open-Meteo v ochranné pauze (HTTP 429) — používám otevřené záložní zdroje (Bright Sky + MET Norway)..."
                        : "⚠ Open-Meteo vrátilo limit 429 — automaticky přepínám na otevřené záložní zdroje (Bright Sky + MET Norway + GeoSphere)!");
                    altModels = AlternativeWeatherProviders.MergeFallbackAlternativeModels(altModels);
                }
            }

            if (dataSource != DataSourcePreference.OpenMeteoOnly && altModels.Count > 0)
            {
                int beforeAlt = result.Models.Count;
                await AlternativeWeatherProviders.PopulateAlternativeModelsAsync(
                    altModels, result, cleanStart, cleanEnd, paramInfo, log, progress, ct).ConfigureAwait(false);
                if (result.Models.Count > beforeAlt)
                    activeSources.Add(openMeteoRateLimited ? "Záloha: GeoSphere AROME + MET Norway + Bright Sky" : "GeoSphere AROME / MET Norway / Bright Sky");
            }

            if (imgwModel != null && dataSource != DataSourcePreference.OpenMeteoOnly)
            {
                await ImgwCosmoService.PopulateImgwCosmoAsync(
                    imgwModel, result, cleanStart, cleanEnd, paramInfo,
                    imgwSparse6hStep, forceRefresh, log, progress, ct).ConfigureAwait(false);
                activeSources.Add("IMGW-PIB GRIB1");
            }

            if (dataSource != DataSourcePreference.OpenMeteoOnly && !string.IsNullOrWhiteSpace(meteologixApiKey))
            {
                int beforeMlx = result.Models.Count;
                await TryFetchMeteologixApiAsync(meteologixApiKey.Trim(), result, paramInfo, cleanStart, cleanEnd, log, progress, ct).ConfigureAwait(false);
                if (result.Models.Count > beforeMlx)
                    activeSources.Add("Meteologix API");
            }

            if (result.Models.Count == 0)
                throw new Exception("Žádný ze zvolených zdrojů dat nevrátil platná data.");

            result.DataSourceLabel = activeSources.Count > 0 ? string.Join(" + ", activeSources) : "Open-Meteo API";
            EnsembleStats.SnapshotBaseValues(result);
            RunHistoryStore.UpdateAndAttachPreviousRuns(result);
            return result;
        }

        private async Task FetchOpenMeteoBatchAsync(
            List<WeatherModelInfo> openMeteoModels,
            ForecastResult result,
            DateTime cleanStart,
            DateTime cleanEnd,
            WeatherParameterInfo paramInfo,
            string openMeteoCustomKeyOrUrl,
            Action<string> log,
            CancellationToken ct)
        {
            var latList = new List<string>();
            var lonList = new List<string>();
            foreach (var r in CzechData.Regions)
            {
                latList.Add(r.Latitude.ToString("0.0000", CultureInfo.InvariantCulture));
                lonList.Add(r.Longitude.ToString("0.0000", CultureInfo.InvariantCulture));
            }

            bool hasIconD2Domain = openMeteoModels.Any(m => m.Id == ModelIds.IconD2 || m.Id == ModelIds.IconD2Ruc);
            double maxGridLon = hasIconD2Domain ? 18.50 : 18.85;

            // Quota-friendly uniform Czechia grid (~35 total points incl. 14 regional capitals):
            // keeps IDW interpolation smooth across all 14 regions while fitting even 8 models safely under Open-Meteo's 600/min quota.
            var extraGridPts = new List<GeoGridPoint>();
            for (double lat = 48.62; lat <= 51.02; lat += 0.58)
            {
                for (double lon = 12.18; lon <= maxGridLon; lon += 0.80)
                {
                    double rLat = Math.Round(lat, 2);
                    double rLon = Math.Round(lon, 2);
                    if (!CzechData.IsNearOrInsideCzechia(rLat, rLon, 0.24))
                        continue;

                    // Skip grid points very close to an already-included regional capital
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
                    extraGridPts.Add(new GeoGridPoint
                    {
                        Latitude = rLat,
                        Longitude = rLon,
                        RegionCode = CzechData.FindRegionCode(rLat, rLon)
                    });
                }
            }

            var modelIds = openMeteoModels.Select(m => m.Id).ToList();
            string varPrefix = paramInfo.HourlyVar;
            bool isWindParam = (paramInfo.Parameter == CzechWeatherParameter.WindSpeed10m ||
                                paramInfo.Parameter == CzechWeatherParameter.WindGusts10m);
            string hourlyQueryVars = isWindParam ? (varPrefix + ",wind_direction_10m") : varPrefix;

            // Canonical forecast_days URL (no arbitrary start_hour/end_hour):
            // 1) Eliminates HTTP 400 from out-of-range start_hour/end_hour
            // 2) Switching Ranní / Odpolední / Večerní / Noční / Silnice / 1–3 dny shares 1 DiskCache entry (0 extra HTTP calls!)
            var (canonicalDays, pastDays, todayLocal) = ResolveCanonicalOpenMeteoHorizon(cleanStart, cleanEnd);
            string baseQuery = string.Format(
                CultureInfo.InvariantCulture,
                "latitude={0}&longitude={1}&hourly={2}&models={3}&timezone=Europe%2FPrague",
                string.Join(",", latList),
                string.Join(",", lonList),
                hourlyQueryVars,
                string.Join(",", modelIds));

            string json = TryGetCanonicalOpenMeteoCache(
                baseQuery, canonicalDays, pastDays, todayLocal, openMeteoCustomKeyOrUrl,
                out string url, out string cacheKey);
            if (!string.IsNullOrEmpty(json))
            {
                log?.Invoke("Open-Meteo načteno z 12h diskové mezipaměti (0 síťových dotazů): " + paramInfo.DisplayName);
            }
            else
            {
                log?.Invoke("Stahuji Open-Meteo — " + paramInfo.DisplayName + " (" + latList.Count + " bodů ČR × " + openMeteoModels.Count + " modelů, " + canonicalDays + "d kanonická dávka)...");
                try
                {
                    json = await GetStringWithRetryAsync(url, ct, log).ConfigureAwait(false);
                    DiskCache.Put(cacheKey, json);
                }
                catch (Exception netEx)
                {
                    if (ct.IsCancellationRequested)
                        throw;

                    string staleJson = DiskCache.TryGetStale(cacheKey, out DateTime staleAt);
                    if (!string.IsNullOrEmpty(staleJson))
                    {
                        json = staleJson;
                        result.IsOfflineFallback = true;
                        result.OfflineCachedAt = staleAt;
                        string warnMsg = netEx is HttpRateLimitException
                            ? "⚠ Open-Meteo limit 429 — načtena nedávná záloha z mezipaměti ze dne " + staleAt.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture) + "."
                            : "⚠ Síť nedostupná (" + HttpNetworkHelper.FormatDetailedError(netEx) + ") — zobrazena OFFLINE záloha z mezipaměti ze dne " + staleAt.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture) + ".";
                        log?.Invoke(warnMsg);
                        AppLogger.Warn(warnMsg);
                    }
                    else if (netEx is HttpRateLimitException)
                    {
                        throw;
                    }
                    else
                    {
                        string detail = HttpNetworkHelper.FormatDetailedError(netEx);
                        AppLogger.Error("Chyba Open-Meteo: " + detail);
                        throw new Exception("Chyba komunikace s Open-Meteo: " + detail, netEx);
                    }
                }
            }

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
            bool singleModel = openMeteoModels.Count == 1;

            foreach (var m in openMeteoModels)
                result.Models.Add(m);

            var fullTimes = new List<string>();
            if (items.Count > 0 &&
                HttpNetworkHelper.TryGetProperty(items[0], "hourly", out JsonElement firstHourly) &&
                HttpNetworkHelper.TryGetProperty(firstHourly, "time", out JsonElement timeArr) &&
                timeArr.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement t in timeArr.EnumerateArray())
                    fullTimes.Add(t.GetString());
            }

            List<int> sliceIndices = ComputeTimeSliceIndices(fullTimes, cleanStart, cleanEnd);
            result.Dates.Clear();
            result.TimeSteps.Clear();
            foreach (int idx in sliceIndices)
            {
                string ts = fullTimes[idx];
                result.Dates.Add(ts);
                result.TimeSteps.Add(ts);
            }

            var allGridPts = new List<GeoGridPoint>(regionCount + extraGridPts.Count);

            for (int i = 0; i < Math.Min(items.Count, regionCount); i++)
            {
                var region = CzechData.Regions[i];
                if (!HttpNetworkHelper.TryGetProperty(items[i], "hourly", out JsonElement section))
                    continue;

                var regGp = new GeoGridPoint
                {
                    Latitude = region.Latitude,
                    Longitude = region.Longitude,
                    RegionCode = region.Code
                };

                foreach (var model in openMeteoModels)
                {
                    double?[] fullSer = ExtractModelSeries(section, model.Id, singleModel, paramInfo, varPrefix);
                    double?[] regSer = fullSer != null ? SliceSeriesArray(fullSer, sliceIndices) : null;
                    double? regVal = AggregateModelSlicedSeries(regSer, result.TimeSteps, paramInfo, region.Latitude, region.Longitude);

                    if (isWindParam && result.WindInMs)
                    {
                        if (regVal.HasValue) regVal = Math.Round(regVal.Value / 3.6, 2);
                        if (regSer != null)
                        {
                            for (int si = 0; si < regSer.Length; si++)
                                if (regSer[si].HasValue) regSer[si] = Math.Round(regSer[si].Value / 3.6, 2);
                        }
                    }

                    result.RegionModelSums[region.Code][model.Id] = regVal;
                    if (!result.RegionModelSeries.ContainsKey(region.Code))
                        result.RegionModelSeries[region.Code] = new Dictionary<string, double?[]>();
                    result.RegionModelSeries[region.Code][model.Id] = regSer;

                    regGp.ModelValues[model.Id] = regVal;
                    regGp.ModelSeries[model.Id] = regSer;
                    if (isWindParam)
                    {
                        double?[] fullDirSer = HttpNetworkHelper.ReadDoubleArray(section, "wind_direction_10m", model.Id, singleModel, 1.0, 1);
                        double?[] dirSer = fullDirSer != null ? SliceSeriesArray(fullDirSer, sliceIndices) : null;
                        regGp.WindDirectionSeries[model.Id] = dirSer;
                        regGp.WindDirectionValues[model.Id] = ExtractDominantWindDirection(regSer, dirSer);
                    }
                }

                allGridPts.Add(regGp);
            }

            for (int gi = 0; gi < extraGridPts.Count && (regionCount + gi) < items.Count; gi++)
            {
                if (!HttpNetworkHelper.TryGetProperty(items[regionCount + gi], "hourly", out JsonElement section))
                    continue;

                var gp = extraGridPts[gi];
                foreach (var model in openMeteoModels)
                {
                    double?[] fullSer = ExtractModelSeries(section, model.Id, singleModel, paramInfo, varPrefix);
                    double?[] ser = fullSer != null ? SliceSeriesArray(fullSer, sliceIndices) : null;
                    double? val = AggregateModelSlicedSeries(ser, result.TimeSteps, paramInfo, gp.Latitude, gp.Longitude);

                    if (isWindParam && result.WindInMs)
                    {
                        if (val.HasValue) val = Math.Round(val.Value / 3.6, 2);
                        if (ser != null)
                        {
                            for (int si = 0; si < ser.Length; si++)
                                if (ser[si].HasValue) ser[si] = Math.Round(ser[si].Value / 3.6, 2);
                        }
                    }
                    gp.ModelValues[model.Id] = val;
                    gp.ModelSeries[model.Id] = ser;

                    if (isWindParam)
                    {
                        double?[] fullDirSer = HttpNetworkHelper.ReadDoubleArray(section, "wind_direction_10m", model.Id, singleModel, 1.0, 1);
                        double?[] dirSer = fullDirSer != null ? SliceSeriesArray(fullDirSer, sliceIndices) : null;
                        gp.WindDirectionSeries[model.Id] = dirSer;
                        gp.WindDirectionValues[model.Id] = ExtractDominantWindDirection(ser, dirSer);
                    }
                }

                allGridPts.Add(gp);
            }
            result.GridPoints = allGridPts;

            await FetchModelRunTimesAsync(openMeteoModels, result, log, ct).ConfigureAwait(false);
            log?.Invoke("Open-Meteo data zpracována (" + allGridPts.Count + " bodů sítě ČR + příhraničí, " + result.TimeSteps.Count + " kroků).");
        }

        public static double? GetGridPointValue(GeoGridPoint gp, string modelId, int timeStepIndex)
            => EnsembleStats.GetGridPointValue(gp, modelId, timeStepIndex);

        public static double? GetEffectiveGridPointValue(ForecastResult result, GeoGridPoint gp, string modelId, int timeStepIndex)
            => EnsembleStats.GetEffectiveGridPointValue(result, gp, modelId, timeStepIndex);

        public static Dictionary<string, Dictionary<string, double?>> ComputeRegionalTable(ForecastResult result, RegionAggregationMode mode)
            => EnsembleStats.ComputeRegionalTable(result, mode);

        public static void ConvertWindUnits(ForecastResult result, bool toMs)
            => EnsembleStats.ConvertWindUnits(result, toMs);

        public static double? GetGridPointWindDirection(GeoGridPoint gp, string modelId, int timeStepIndex)
        {
            if (gp == null || string.IsNullOrEmpty(modelId)) return null;
            if (timeStepIndex >= 0)
            {
                if (gp.WindDirectionSeries != null && gp.WindDirectionSeries.TryGetValue(modelId, out double?[] series) && series != null && timeStepIndex < series.Length)
                    return series[timeStepIndex];
                return null;
            }
            return gp.WindDirectionValues != null && gp.WindDirectionValues.TryGetValue(modelId, out double? v) ? v : null;
        }

        private static double? ExtractDominantWindDirection(double?[] speedSeries, double?[] dirSeries)
        {
            if (speedSeries == null || dirSeries == null) return null;
            int len = Math.Min(speedSeries.Length, dirSeries.Length);
            double maxSpd = double.MinValue;
            double? bestDir = null;
            for (int i = 0; i < len; i++)
            {
                if (speedSeries[i].HasValue && dirSeries[i].HasValue && speedSeries[i].Value >= maxSpd)
                {
                    maxSpd = speedSeries[i].Value;
                    bestDir = dirSeries[i].Value;
                }
            }
            return bestDir;
        }

        private static double?[] ExtractModelSeries(
            JsonElement section,
            string modelId,
            bool isSingleModel,
            WeatherParameterInfo paramInfo,
            string varPrefix)
        {
            if (paramInfo.Parameter == CzechWeatherParameter.UtciMax || paramInfo.Parameter == CzechWeatherParameter.UtciMin)
            {
                double?[] taArr = HttpNetworkHelper.ReadDoubleArray(section, "temperature_2m", modelId, isSingleModel);
                double?[] rhArr = HttpNetworkHelper.ReadDoubleArray(section, "relative_humidity_2m", modelId, isSingleModel);
                double?[] wsArr = HttpNetworkHelper.ReadDoubleArray(section, "wind_speed_10m", modelId, isSingleModel);
                double?[] swArr = HttpNetworkHelper.ReadDoubleArray(section, "shortwave_radiation", modelId, isSingleModel);
                if (taArr == null || rhArr == null || wsArr == null) return null;

                int len = Math.Min(taArr.Length, Math.Min(rhArr.Length, wsArr.Length));
                if (swArr != null) len = Math.Min(len, swArr.Length);
                var arr = new double?[len];
                for (int i = 0; i < len; i++)
                {
                    if (!taArr[i].HasValue || !rhArr[i].HasValue || !wsArr[i].HasValue) continue;
                    double sw = (swArr != null && swArr[i].HasValue) ? swArr[i].Value : 0.0;
                    arr[i] = Math.Round(UtciCalculator.Compute(taArr[i].Value, rhArr[i].Value, wsArr[i].Value, sw), 2);
                }
                return arr;
            }

            if (paramInfo.Parameter == CzechWeatherParameter.WinterRoadIndex)
                return ComputeWinterRoadSeriesForModel(section, modelId, isSingleModel);

            if (!HttpNetworkHelper.TryGetVarArray(section, varPrefix, modelId, isSingleModel, out JsonElement raw))
                return null;

            var outArr = new double?[raw.GetArrayLength()];
            int idx = 0;
            foreach (JsonElement el in raw.EnumerateArray())
            {
                double? rawVal = HttpNetworkHelper.GetNullableDouble(el);
                if (rawVal.HasValue)
                {
                    outArr[idx] = paramInfo.Parameter == CzechWeatherParameter.SunshineDuration
                        ? SunshineCalculator.SecondsToHourPct(rawVal.Value)
                        : Math.Round(rawVal.Value, 2);
                }
                idx++;
            }
            return outArr;
        }

        private static double?[] ComputeWinterRoadSeriesForModel(JsonElement section, string modelId, bool isSingleModel)
        {
            double?[] t2m = HttpNetworkHelper.ReadDoubleArray(section, "temperature_2m", modelId, isSingleModel, 1.0, 1);
            if (t2m == null) return null;
            double?[] td = HttpNetworkHelper.ReadDoubleArray(section, "dew_point_2m", modelId, isSingleModel, 1.0, 1);
            double?[] pr = HttpNetworkHelper.ReadDoubleArray(section, "precipitation", modelId, isSingleModel, 1.0, 1);
            double?[] sn = HttpNetworkHelper.ReadDoubleArray(section, "snowfall", modelId, isSingleModel, 1.0, 1);
            double?[] frz = HttpNetworkHelper.ReadDoubleArray(section, "freezing_level_height", modelId, isSingleModel, 1.0, 1);
            double?[] t850 = HttpNetworkHelper.ReadDoubleArray(section, "temperature_850hPa", modelId, isSingleModel, 1.0, 1);
            double?[] wmo = HttpNetworkHelper.ReadDoubleArray(section, "weather_code", modelId, isSingleModel, 1.0, 1);
            return WinterRoadCalculator.ComputeSeries(t2m, td, pr, sn, frz, t850, wmo);
        }

        public static ForecastResult SliceResultForTimeWindow(ForecastResult master, DateTime startHour, DateTime endHour)
        {
            if (master == null || master.TimeSteps == null || master.TimeSteps.Count == 0)
                return null;

            DateTime cleanStart = new DateTime(startHour.Year, startHour.Month, startHour.Day, startHour.Hour, 0, 0);
            DateTime exclusiveEnd = new DateTime(endHour.Year, endHour.Month, endHour.Day, endHour.Hour, 0, 0);
            if (exclusiveEnd <= cleanStart)
                return null;
            DateTime cleanEnd = exclusiveEnd.AddHours(-1);

            var indices = new List<int>();
            for (int i = 0; i < master.TimeSteps.Count; i++)
            {
                if (DateTime.TryParse(master.TimeSteps[i], CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime dt))
                {
                    if (dt >= cleanStart && dt <= cleanEnd)
                        indices.Add(i);
                }
            }
            if (indices.Count == 0)
                return null;

            var paramInfo = CzechData.GetParameterInfo(master.Parameter);
            TimeAggregation agg = paramInfo.Parameter == CzechWeatherParameter.WinterRoadIndex ? TimeAggregation.Max : paramInfo.Aggregation;
            bool isWindParam = (master.Parameter == CzechWeatherParameter.WindSpeed10m ||
                                master.Parameter == CzechWeatherParameter.WindGusts10m);

            var sliced = new ForecastResult
            {
                FetchedAt = master.FetchedAt,
                ForecastDays = Math.Max(1, (int)Math.Ceiling((exclusiveEnd - cleanStart).TotalDays)),
                RollingWindowHours = 0,
                Parameter = master.Parameter,
                Unit = master.Unit,
                WindInMs = master.WindInMs,
                DataSourceLabel = master.DataSourceLabel,
                IsOfflineFallback = master.IsOfflineFallback,
                OfflineCachedAt = master.OfflineCachedAt,
                WarningThreshold = master.WarningThreshold,
                EffectiveAgreementThreshold = master.EffectiveAgreementThreshold,
                SelectedTimeStepIndex = -1,
                Models = new List<WeatherModelInfo>(master.Models),
                ModelRunTimes = new Dictionary<string, string>(master.ModelRunTimes),
                ModelRunUtcTimes = new Dictionary<string, DateTime>(master.ModelRunUtcTimes),
                ModelNotes = new Dictionary<string, string>(master.ModelNotes),
                PreviousModelRunLabels = master.PreviousModelRunLabels != null
                    ? new Dictionary<string, string>(master.PreviousModelRunLabels)
                    : new Dictionary<string, string>(),
                ActiveComparisonMode = master.ActiveComparisonMode,
                ReferenceModelId = master.ReferenceModelId,
                ShowChmiStations = master.ShowChmiStations,
                ChmiStations = master.ChmiStations,
                PeriodDescription = string.Format(
                    CultureInfo.InvariantCulture,
                    "{0:dd.MM.yyyy HH:00} – {1:dd.MM.yyyy HH:00} ({2:0} h)",
                    cleanStart, exclusiveEnd, (exclusiveEnd - cleanStart).TotalHours)
            };

            foreach (int idx in indices)
            {
                string ts = master.TimeSteps[idx];
                sliced.Dates.Add(ts);
                sliced.TimeSteps.Add(ts);
            }

            if (master.GridPoints != null)
            {
                foreach (var srcGp in master.GridPoints)
                {
                    var gp = new GeoGridPoint
                    {
                        Latitude = srcGp.Latitude,
                        Longitude = srcGp.Longitude,
                        RegionCode = srcGp.RegionCode
                    };

                    foreach (var m in master.Models)
                    {
                        if (srcGp.ModelSeries != null && srcGp.ModelSeries.TryGetValue(m.Id, out double?[] srcSer) && srcSer != null)
                        {
                            double?[] sub = SliceSeriesArray(srcSer, indices);
                            gp.ModelSeries[m.Id] = sub;
                            gp.ModelValues[m.Id] = master.Parameter == CzechWeatherParameter.SunshineDuration
                                ? SunshineCalculator.AggregateWindowSunshinePct(sub, sliced.TimeSteps, 0, sub.Length, gp.Latitude, gp.Longitude, out _, out _)
                                : AggregateSeriesArray(sub, agg);
                        }
                        else if (srcGp.ModelValues != null && srcGp.ModelValues.ContainsKey(m.Id))
                        {
                            gp.ModelValues[m.Id] = srcGp.ModelValues[m.Id];
                        }

                        if (isWindParam && srcGp.WindDirectionSeries != null && srcGp.WindDirectionSeries.TryGetValue(m.Id, out double?[] srcDir) && srcDir != null)
                        {
                            double?[] subDir = SliceSeriesArray(srcDir, indices);
                            gp.WindDirectionSeries[m.Id] = subDir;
                            gp.ModelSeries.TryGetValue(m.Id, out double?[] subSpd);
                            gp.WindDirectionValues[m.Id] = ExtractDominantWindDirection(subSpd, subDir);
                        }

                        if (srcGp.PrevRunSeries != null && srcGp.PrevRunSeries.TryGetValue(m.Id, out double?[] srcPrevSer) && srcPrevSer != null)
                        {
                            double?[] subPrev = SliceSeriesArray(srcPrevSer, indices);
                            gp.PrevRunSeries[m.Id] = subPrev;
                            gp.PrevRunValues[m.Id] = master.Parameter == CzechWeatherParameter.SunshineDuration
                                ? SunshineCalculator.AggregateWindowSunshinePct(subPrev, sliced.TimeSteps, 0, subPrev.Length, gp.Latitude, gp.Longitude, out _, out _)
                                : AggregateSeriesArray(subPrev, agg);
                        }
                    }

                    sliced.GridPoints.Add(gp);
                }
            }

            foreach (var r in CzechData.Regions)
            {
                sliced.RegionModelSums[r.Code] = new Dictionary<string, double?>();
                sliced.RegionModelSeries[r.Code] = new Dictionary<string, double?[]>();
                sliced.PrevRunRegionSums[r.Code] = new Dictionary<string, double?>();

                foreach (var m in master.Models)
                {
                    double?[] regSer = null;
                    if (master.RegionModelSeries != null && master.RegionModelSeries.ContainsKey(r.Code))
                        master.RegionModelSeries[r.Code].TryGetValue(m.Id, out regSer);

                    if (regSer != null)
                    {
                        double?[] subReg = SliceSeriesArray(regSer, indices);
                        sliced.RegionModelSeries[r.Code][m.Id] = subReg;
                        sliced.RegionModelSums[r.Code][m.Id] = master.Parameter == CzechWeatherParameter.SunshineDuration
                            ? SunshineCalculator.AggregateWindowSunshinePct(subReg, sliced.TimeSteps, 0, subReg.Length, r.Latitude, r.Longitude, out _, out _)
                            : AggregateSeriesArray(subReg, agg);
                    }
                    else if (master.RegionModelSums != null && master.RegionModelSums.ContainsKey(r.Code) && master.RegionModelSums[r.Code].ContainsKey(m.Id))
                    {
                        sliced.RegionModelSums[r.Code][m.Id] = master.RegionModelSums[r.Code][m.Id];
                    }

                    double pSum = 0;
                    int pCnt = 0;
                    foreach (var gp in sliced.GridPoints)
                    {
                        if (gp.RegionCode == r.Code && gp.PrevRunValues.TryGetValue(m.Id, out double? pv) && pv.HasValue)
                        {
                            pSum += pv.Value;
                            pCnt++;
                        }
                    }
                    if (pCnt > 0)
                        sliced.PrevRunRegionSums[r.Code][m.Id] = Math.Round(pSum / pCnt, 2);
                    else if (master.PrevRunRegionSums != null && master.PrevRunRegionSums.ContainsKey(r.Code) && master.PrevRunRegionSums[r.Code].ContainsKey(m.Id))
                        sliced.PrevRunRegionSums[r.Code][m.Id] = master.PrevRunRegionSums[r.Code][m.Id];
                }
            }

            EnsembleStats.SnapshotBaseValues(sliced);
            return sliced;
        }

        public static (int CanonicalDays, int PastDays, DateTime TodayLocal) ResolveCanonicalOpenMeteoHorizon(
            DateTime cleanStart, DateTime cleanEnd, DateTime? referenceNowLocal = null)
        {
            DateTime todayLocal = (referenceNowLocal ?? DateTime.Now).Date;
            int neededDays = Math.Max(1, (int)(cleanEnd.Date - todayLocal).TotalDays + 1);
            int canonicalDays = neededDays <= 3 ? 3
                : neededDays <= 5 ? 5
                : neededDays <= 7 ? 7
                : Math.Min(14, neededDays);
            int pastDays = cleanStart.Date < todayLocal
                ? Math.Clamp((int)(todayLocal - cleanStart.Date).TotalDays, 1, 2)
                : 0;
            return (canonicalDays, pastDays, todayLocal);
        }

        internal static string TryGetCanonicalOpenMeteoCache(
            string baseQueryWithoutDays,
            int canonicalDays,
            int pastDays,
            DateTime todayLocal,
            string customKeyOrUrl,
            out string targetUrl,
            out string targetCacheKey)
        {
            string dayTag = "|day=" + todayLocal.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            string pastSuffix = pastDays > 0 ? ("&past_days=" + pastDays.ToString(CultureInfo.InvariantCulture)) : "";

            targetUrl = BuildOpenMeteoForecastUrl(
                baseQueryWithoutDays + "&forecast_days=" + canonicalDays.ToString(CultureInfo.InvariantCulture) + pastSuffix,
                customKeyOrUrl);
            targetCacheKey = targetUrl + dayTag;

            string hit = DiskCache.TryGet(targetCacheKey);
            if (!string.IsNullOrEmpty(hit))
                return hit;

            // Reuse an already-cached longer canonical horizon for today (e.g. 5d or 7d already covers 3d!)
            int[] supersets = { 5, 7 };
            foreach (int superDays in supersets)
            {
                if (superDays <= canonicalDays) continue;
                string superUrl = BuildOpenMeteoForecastUrl(
                    baseQueryWithoutDays + "&forecast_days=" + superDays.ToString(CultureInfo.InvariantCulture) + pastSuffix,
                    customKeyOrUrl);
                string superHit = DiskCache.TryGet(superUrl + dayTag);
                if (!string.IsNullOrEmpty(superHit))
                    return superHit;
            }

            return null;
        }

        public static List<int> ComputeTimeSliceIndices(IReadOnlyList<string> fullTimes, DateTime cleanStart, DateTime cleanEnd)
        {
            var indices = new List<int>();
            if (fullTimes == null || fullTimes.Count == 0)
                return indices;

            for (int i = 0; i < fullTimes.Count; i++)
            {
                if (DateTime.TryParse(fullTimes[i], CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime dt))
                {
                    if (dt >= cleanStart && dt <= cleanEnd)
                        indices.Add(i);
                }
            }

            if (indices.Count == 0)
            {
                for (int i = 0; i < fullTimes.Count; i++)
                    indices.Add(i);
            }
            return indices;
        }

        internal static double? AggregateModelSlicedSeries(
            double?[] slicedSeries,
            IList<string> slicedTimeSteps,
            WeatherParameterInfo paramInfo,
            double lat,
            double lon)
        {
            if (slicedSeries == null || slicedSeries.Length == 0)
                return null;

            if (paramInfo.Parameter == CzechWeatherParameter.SunshineDuration)
                return SunshineCalculator.AggregateWindowSunshinePct(slicedSeries, slicedTimeSteps, 0, slicedSeries.Length, lat, lon, out _, out _);

            if (paramInfo.Parameter == CzechWeatherParameter.SignificantWeather)
                return ForecastOverviewService.ComputePrevailingWeatherCode(slicedSeries);

            TimeAggregation agg = paramInfo.Parameter == CzechWeatherParameter.WinterRoadIndex
                ? TimeAggregation.Max
                : paramInfo.Aggregation;
            return AggregateSeriesArray(slicedSeries, agg);
        }

        internal static double?[] SliceSeriesArray(double?[] src, List<int> indices)
        {
            var dst = new double?[indices.Count];
            for (int k = 0; k < indices.Count; k++)
            {
                int idx = indices[k];
                if (idx >= 0 && idx < src.Length)
                    dst[k] = src[idx];
            }
            return dst;
        }

        private static double? AggregateSeriesArray(double?[] arr, TimeAggregation agg)
        {
            if (arr == null || arr.Length == 0) return null;
            double sum = 0, max = double.MinValue, min = double.MaxValue;
            int cnt = 0;
            for (int i = 0; i < arr.Length; i++)
            {
                if (arr[i].HasValue)
                {
                    double d = arr[i].Value;
                    sum += d;
                    if (d > max) max = d;
                    if (d < min) min = d;
                    cnt++;
                }
            }
            if (cnt == 0) return null;
            return agg switch
            {
                TimeAggregation.Max => Math.Round(max, 2),
                TimeAggregation.Min => Math.Round(min, 2),
                TimeAggregation.Mean => Math.Round(sum / cnt, 2),
                _ => Math.Round(sum, 2)
            };
        }

        private static async Task<string> GetStringWithRetryAsync(string url, CancellationToken ct, Action<string> log)
        {
            try
            {
                return await OpenMeteoRateLimiter.GetStringWithBackoffAsync(_httpClient, url, ct, log, maxAttempts: 2).ConfigureAwait(false);
            }
            catch (OpenMeteoRateLimitException ex)
            {
                throw new HttpRateLimitException(ex.Message, ex.IsCooldownSkip);
            }
        }

        private static async Task FetchModelRunTimesAsync(List<WeatherModelInfo> models, ForecastResult result, Action<string> log, CancellationToken ct)
        {
            var tasks = new List<Task>();
            var lockObj = new object();
            TimeSpan metaTtl = TimeSpan.FromMinutes(60);
            var staleWarnings = new List<string>();

            foreach (var m in models)
            {
                var model = m;
                tasks.Add(Task.Run(async () =>
                {
                    try
                    {
                        string metaUrl = "https://api.open-meteo.com/data/" + model.Id + "/static/meta.json";
                        string metaJson = DiskCache.TryGet(metaUrl, metaTtl);
                        if (string.IsNullOrEmpty(metaJson))
                        {
                            using (var resp = await _httpClient.GetAsync(metaUrl, ct).ConfigureAwait(false))
                            {
                                if (resp.IsSuccessStatusCode)
                                {
                                    metaJson = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                                    if (!string.IsNullOrEmpty(metaJson))
                                        DiskCache.Put(metaUrl, metaJson);
                                }
                            }
                        }

                        if (string.IsNullOrEmpty(metaJson)) return;
                        using var doc = JsonDocument.Parse(metaJson);
                        long? unixSec = HttpNetworkHelper.GetNullableInt64(doc.RootElement, "last_run_initialisation_time");
                        if (unixSec.HasValue)
                        {
                            DateTime utcRun = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(unixSec.Value);
                            DateTime localRun = utcRun.ToLocalTime();
                            string formatted = string.Format(CultureInfo.InvariantCulture, "{0:dd.MM.yyyy HH:mm} ({1:HH}Z)", localRun, utcRun);
                            double ageH = (DateTime.UtcNow - utcRun).TotalHours;

                            lock (lockObj)
                            {
                                result.ModelRunTimes[model.Id] = formatted;
                                result.ModelRunUtcTimes[model.Id] = utcRun;
                                if (ageH > 12.0)
                                    staleWarnings.Add(model.DisplayName + " (" + Math.Round(ageH, 1).ToString("0.0", CultureInfo.GetCultureInfo("cs-CZ")) + " h starý běh)");
                            }
                        }
                    }
                    catch { }
                }, ct));
            }

            try
            {
                await Task.WhenAll(tasks).ConfigureAwait(false);
            }
            catch { }

            if (staleWarnings.Count > 0)
            {
                string msg = "⚠ Upozornění na starší běh modelu (>12 h): " + string.Join(", ", staleWarnings);
                log?.Invoke(msg);
                AppLogger.Warn(msg);
            }
        }

        private async Task TryFetchMeteologixApiAsync(
            string apiKey,
            ForecastResult result,
            WeatherParameterInfo paramInfo,
            DateTime startHour,
            DateTime endHour,
            Action<string> log,
            Action<int, int, string> progress,
            CancellationToken ct)
        {
            string keyTag = ComputeShortKeyTag(apiKey);
            var kachelmannModels = new[]
            {
                new { EndpointPath = "advanced/1h", IsHourly = true, Info = new WeatherModelInfo { Id = "meteologix_advanced", DisplayName = "Meteologix Advanced (API)", Provider = "Kachelmannwetter" } },
                new { EndpointPath = "3day", IsHourly = false, Info = new WeatherModelInfo { Id = "meteologix_3day", DisplayName = "Meteologix 3-Day (API)", Provider = "Kachelmannwetter" } }
            };

            try
            {
                foreach (var km in kachelmannModels)
                {
                    ct.ThrowIfCancellationRequested();
                    var sumsByRegion = new ConcurrentDictionary<string, double?>(StringComparer.Ordinal);
                    int successCount = 0;
                    int forbiddenCount = 0;
                    int netCalls = 0;
                    int unauthorized = 0;
                    int completed = 0;
                    string runFormatted = null;
                    DateTime? runUtc = null;
                    var runLock = new object();
                    using var sem = new SemaphoreSlim(4, 4);

                    var tasks = CzechData.Regions.Select(region => Task.Run(async () =>
                    {
                        await sem.WaitAsync(ct).ConfigureAwait(false);
                        try
                        {
                            if (Volatile.Read(ref unauthorized) != 0)
                                return;

                            string endpoint = string.Format(
                                CultureInfo.InvariantCulture,
                                "https://api.kachelmannwetter.com/v02/forecast/{0:0.0000}/{1:0.0000}/{2}",
                                region.Latitude, region.Longitude, km.EndpointPath);

                            string cacheKey = "mlx|" + keyTag + "|" + endpoint;
                            if (_meteologixForbiddenCache.ContainsKey(cacheKey))
                            {
                                Interlocked.Increment(ref forbiddenCount);
                                sumsByRegion[region.Code] = null;
                                return;
                            }

                            string body = DiskCache.TryGet(cacheKey);
                            if (body == MeteologixForbiddenSentinel)
                            {
                                _meteologixForbiddenCache[cacheKey] = true;
                                Interlocked.Increment(ref forbiddenCount);
                                sumsByRegion[region.Code] = null;
                                return;
                            }

                            if (string.IsNullOrEmpty(body))
                            {
                                // Fallback to legacy un-tagged cache key if already downloaded earlier today
                                body = DiskCache.TryGet("mlx|" + endpoint);
                            }

                            if (string.IsNullOrEmpty(body))
                            {
                                Interlocked.Increment(ref netCalls);
                                using var req = new HttpRequestMessage(HttpMethod.Get, endpoint);
                                req.Headers.Add("X-API-Key", apiKey);
                                using var resp = await _httpClient.SendAsync(req, ct).ConfigureAwait(false);
                                if (!resp.IsSuccessStatusCode)
                                {
                                    if ((int)resp.StatusCode == 401)
                                    {
                                        if (Interlocked.Exchange(ref unauthorized, 1) == 0)
                                        {
                                            log?.Invoke("Meteologix API vrátilo 401 Unauthorized. Zkontrolujte platnost X-API-Key klíče.");
                                            AppLogger.Warn("Meteologix API 401 Unauthorized.");
                                        }
                                        return;
                                    }
                                    if ((int)resp.StatusCode == 403)
                                    {
                                        _meteologixForbiddenCache[cacheKey] = true;
                                        DiskCache.Put(cacheKey, MeteologixForbiddenSentinel);
                                        Interlocked.Increment(ref forbiddenCount);
                                        sumsByRegion[region.Code] = null;
                                        return;
                                    }
                                    sumsByRegion[region.Code] = null;
                                    return;
                                }

                                body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                                if (!string.IsNullOrEmpty(body))
                                    DiskCache.Put(cacheKey, body);
                            }

                            double? val = ParseKachelmannParameterValue(body, paramInfo, startHour, endHour, result.WindInMs, out string parsedRunFmt, out DateTime? parsedRunUtc);
                            if (!string.IsNullOrEmpty(parsedRunFmt))
                            {
                                lock (runLock)
                                {
                                    if (runFormatted == null)
                                    {
                                        runFormatted = parsedRunFmt;
                                        runUtc = parsedRunUtc;
                                    }
                                }
                            }
                            sumsByRegion[region.Code] = val;
                            if (val.HasValue) Interlocked.Increment(ref successCount);
                        }
                        finally
                        {
                            int done = Interlocked.Increment(ref completed);
                            progress?.Invoke(done, CzechData.Regions.Count, "Meteologix " + km.Info.DisplayName + ": " + done + " / 14 krajů...");
                            sem.Release();
                        }
                    }, ct)).ToList();

                    await Task.WhenAll(tasks).ConfigureAwait(false);
                    if (unauthorized != 0)
                        return;

                    if (forbiddenCount > 0 && successCount == 0 && netCalls > 0)
                    {
                        log?.Invoke(km.Info.DisplayName + ": " + forbiddenCount + "/14 krajů není povoleno v tarifu klíče (HTTP 403). Povolte lokality v accounts.meteologix.com.");
                    }

                    if (successCount > 0)
                    {
                        result.Models.Add(km.Info);
                        if (!string.IsNullOrEmpty(runFormatted))
                            result.ModelRunTimes[km.Info.Id] = runFormatted;
                        if (runUtc.HasValue)
                            result.ModelRunUtcTimes[km.Info.Id] = runUtc.Value;

                        result.ModelNotes[km.Info.Id] = successCount < 14
                            ? "pouze " + successCount + "/14 povolených krajských bodů"
                            : "pouze 14 krajských bodů (bez sítě)";

                        foreach (var region in CzechData.Regions)
                        {
                            sumsByRegion.TryGetValue(region.Code, out double? val);
                            result.RegionModelSums[region.Code][km.Info.Id] = val;
                            if (val.HasValue)
                            {
                                var existingGp = result.GridPoints.FirstOrDefault(g =>
                                    Math.Abs(g.Latitude - region.Latitude) < 0.02 && Math.Abs(g.Longitude - region.Longitude) < 0.02);
                                if (existingGp != null)
                                {
                                    existingGp.ModelValues[km.Info.Id] = val;
                                }
                                else
                                {
                                    var gp = new GeoGridPoint
                                    {
                                        Latitude = region.Latitude,
                                        Longitude = region.Longitude,
                                        RegionCode = region.Code
                                    };
                                    gp.ModelValues[km.Info.Id] = val;
                                    result.GridPoints.Add(gp);
                                }
                            }
                        }
                        string srcNote = netCalls == 0 ? " [z cache]" : "";
                        string note = forbiddenCount > 0 ? " (vynecháno " + forbiddenCount + " nepovolených krajů 403)" : "";
                        log?.Invoke(km.Info.DisplayName + " připojeno (" + successCount + "/14 krajů)" + note + srcNote + ".");
                    }
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                string detail = HttpNetworkHelper.FormatDetailedError(ex);
                log?.Invoke("Chyba při komunikaci s Meteologix API: " + detail);
                AppLogger.Warn("Chyba Meteologix API: " + detail);
            }
        }

        public static double? ParseKachelmannParameterValue(
            string json,
            WeatherParameterInfo paramInfo,
            DateTime startHour,
            DateTime endHour,
            bool windInMs,
            out string runFormatted,
            out DateTime? runUtc)
        {
            runFormatted = null;
            runUtc = null;
            if (string.IsNullOrEmpty(json)) return null;
            using var doc = JsonDocument.Parse(json);

            string runStr = HttpNetworkHelper.GetString(doc.RootElement, "run");
            if (!string.IsNullOrEmpty(runStr) && DateTimeOffset.TryParse(runStr, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTimeOffset runDto))
            {
                DateTime utc = runDto.UtcDateTime;
                DateTime loc = utc.ToLocalTime();
                runUtc = utc;
                runFormatted = string.Format(CultureInfo.InvariantCulture, "{0:dd.MM.yyyy HH:mm} ({1:HH}Z)", loc, utc);
            }

            if (!HttpNetworkHelper.TryGetProperty(doc.RootElement, "data", out JsonElement dataArr) || dataArr.ValueKind != JsonValueKind.Array)
                return null;

            double sum = 0, max = double.MinValue, min = double.MaxValue;
            int cnt = 0;
            var wmoList = paramInfo.Parameter == CzechWeatherParameter.SignificantWeather ? new List<double?>() : null;

            foreach (JsonElement entry in dataArr.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Object) continue;
                string dtStr = HttpNetworkHelper.GetString(entry, "dateTime");
                bool isDailyEntry = !string.IsNullOrEmpty(dtStr) && dtStr.Length <= 10;
                if (!string.IsNullOrEmpty(dtStr))
                {
                    if (isDailyEntry && DateTime.TryParseExact(dtStr, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime dayDt))
                    {
                        if (dayDt.Date < startHour.Date || dayDt.Date > endHour.Date)
                            continue;
                    }
                    else if (DateTimeOffset.TryParse(dtStr, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTimeOffset dto))
                    {
                        DateTime localDt = dto.ToLocalTime().DateTime;
                        if (localDt < startHour || localDt > endHour)
                            continue;
                    }
                }

                double? val = ExtractKachelmannEntryField(entry, paramInfo.Parameter, windInMs, isDailyEntry);
                if (val.HasValue)
                {
                    sum += val.Value;
                    if (val.Value > max) max = val.Value;
                    if (val.Value < min) min = val.Value;
                    wmoList?.Add(val.Value);
                    cnt++;
                }
            }

            if (cnt == 0) return null;
            if (wmoList != null)
                return ForecastOverviewService.ComputePrevailingWeatherCode(wmoList.ToArray());

            return paramInfo.Aggregation switch
            {
                TimeAggregation.Max => Math.Round(max, 2),
                TimeAggregation.Min => Math.Round(min, 2),
                TimeAggregation.Mean => Math.Round(sum / cnt, 2),
                _ => Math.Round(sum, 2)
            };
        }

        private static double? ExtractKachelmannEntryField(JsonElement entry, CzechWeatherParameter param, bool windInMs, bool isDailyEntry)
        {
            double windFactor = windInMs ? 1.0 : 3.6; // Kachelmannwetter metric API returns m/s
            switch (param)
            {
                case CzechWeatherParameter.TotalPrecipitation:
                    return TryReadAny(entry, "precCurrent", "prec", "precipitation", "precip");
                case CzechWeatherParameter.Snowfall:
                    return TryReadAny(entry, "snowAmount", "snow", "snowfall");
                case CzechWeatherParameter.Temperature2mMax:
                    return TryReadAny(entry, "tempMax", "temp", "temperature");
                case CzechWeatherParameter.Temperature2mMin:
                    return TryReadAny(entry, "tempMin", "temp", "temperature");
                case CzechWeatherParameter.DewPoint2m:
                    return TryReadAny(entry, "dewpoint", "dewPoint");
                case CzechWeatherParameter.CloudCover:
                    return TryReadAny(entry, "cloudCoverage", "cloudCover", "clouds", "cloudiness");
                case CzechWeatherParameter.SunshineDuration:
                    double? sunHours = TryReadAny(entry, "sunHours");
                    if (sunHours.HasValue)
                    {
                        double denom = isDailyEntry ? 12.0 : 1.0;
                        return Math.Round(Math.Clamp((sunHours.Value / denom) * 100.0, 0.0, 100.0), 1);
                    }
                    double? sunMin = TryReadAny(entry, "sunshine", "sunshineMinutes", "sun");
                    if (sunMin.HasValue)
                        return Math.Round(Math.Clamp((sunMin.Value / 60.0) * 100.0, 0.0, 100.0), 1);
                    return null;
                case CzechWeatherParameter.UtciMax:
                case CzechWeatherParameter.UtciMin:
                    double? ta = TryReadAny(entry, "temp", "temperature");
                    double? rh = TryReadAny(entry, "humidityRelative", "humidity");
                    double? wMs = TryReadAny(entry, "windSpeed", "wind");
                    if (ta.HasValue && rh.HasValue && wMs.HasValue)
                    {
                        double sw = TryReadAny(entry, "globalRadiation", "radiation") ?? 0.0;
                        return Math.Round(UtciCalculator.Compute(ta.Value, rh.Value, wMs.Value * 3.6, sw), 2);
                    }
                    return null;
                case CzechWeatherParameter.WindSpeed10m:
                    double? ws = TryReadAny(entry, "windSpeed", "wind");
                    return ws.HasValue ? Math.Round(ws.Value * windFactor, 2) : null;
                case CzechWeatherParameter.WindGusts10m:
                    double? wg = TryReadAny(entry, "windGust", "windGusts", "gust");
                    return wg.HasValue ? Math.Round(wg.Value * windFactor, 2) : null;
                case CzechWeatherParameter.SignificantWeather:
                    return TryReadAny(entry, "wmoCode");
                default:
                    return null;
            }
        }

        private static double? TryReadAny(JsonElement obj, params string[] keys)
        {
            foreach (string k in keys)
            {
                double? v = HttpNetworkHelper.GetNullableDouble(obj, k);
                if (v.HasValue) return v;
            }
            return null;
        }
    }
}

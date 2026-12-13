using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace MeteoSrazky
{
    public class WeatherService
    {
        private static readonly HttpClient _httpClient = CreateHttpClient();

        private class HttpRateLimitException : Exception
        {
            public HttpRateLimitException(string message) : base(message) { }
        }

        private static HttpClient CreateHttpClient()
        {
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
            var client = new HttpClient();
            client.Timeout = TimeSpan.FromSeconds(30);
            client.DefaultRequestHeaders.UserAgent.ParseAdd("MeteoBarbuchaCZ/" + UpdateService.CurrentVersion);
            return client;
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

        public async Task<ForecastResult> FetchPrecipitationAsync(
            List<WeatherModelInfo> selectedModels,
            int forecastDays,
            string meteologixApiKey,
            Action<string> log)
        {
            return await FetchPrecipitationAsync(selectedModels, forecastDays, null, null, WeatherParameter.TotalPrecipitation, meteologixApiKey, log);
        }

        public static async Task<Tuple<bool, string>> VerifyMeteologixApiKeyAsync(string apiKey)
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
                    using (var resp = await _httpClient.SendAsync(req))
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
                    using (var resp2 = await _httpClient.SendAsync(req2))
                    {
                        if (resp2.IsSuccessStatusCode)
                            return Tuple.Create(true, "✓ Klíč je platný a předpověď je aktivní (200 OK)");
                        if ((int)resp2.StatusCode == 403)
                            return Tuple.Create(true, "✓ Klíč platný, ale Praha není povolena (403 — načtou se povolené lokality)");
                        return Tuple.Create(true, "✓ Klíč platný (předpověď: HTTP " + (int)resp2.StatusCode + ")");
                    }
                }
            }
            catch (Exception ex)
            {
                return Tuple.Create(false, "✗ Chyba připojení: " + ex.Message);
            }
        }

        public async Task<ForecastResult> FetchPrecipitationAsync(
            List<WeatherModelInfo> selectedModels,
            int forecastDays,
            DateTime? startHour,
            DateTime? endHour,
            WeatherParameter parameter,
            string meteologixApiKey,
            Action<string> log,
            CancellationToken ct = default(CancellationToken),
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
                // Unified future forecast window [nowHour .. nowHour + forecastDays*24 - 1] so all providers compare identical hours!
                cleanStart = nowHour;
                cleanEnd = nowHour.AddHours(forecastDays * 24 - 1);
            }

            var paramInfo = CzechData.GetParameterInfo(parameter);
            bool isWindParam = (parameter == WeatherParameter.WindSpeed10m || parameter == WeatherParameter.WindGusts10m);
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

            // 1) Meteologix-only mode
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
                    else if (m.Id == AlternativeWeatherProviders.MetNoId || m.Id == AlternativeWeatherProviders.BrightSkyId)
                        altModels.Add(m);
                }
            }

            // 2) Alternative open sources only (MET Norway + Bright Sky — 0 Open-Meteo requests)
            if (dataSource == DataSourcePreference.AlternativeOpenOnly)
            {
                if (altModels.Count == 0)
                    altModels = AlternativeWeatherProviders.GetDefaultAlternativeModels();

                await AlternativeWeatherProviders.PopulateAlternativeModelsAsync(
                    altModels, result, cleanStart, cleanEnd, paramInfo, log, progress, ct).ConfigureAwait(false);

                var srcParts = new List<string> { "MET Norway + Bright Sky" };
                if (!string.IsNullOrWhiteSpace(meteologixApiKey))
                {
                    int before = result.Models.Count;
                    await TryFetchMeteologixApiAsync(meteologixApiKey.Trim(), result, paramInfo, cleanStart, cleanEnd, log, progress, ct).ConfigureAwait(false);
                    if (result.Models.Count > before)
                        srcParts.Add("Meteologix API");
                }

                if (result.Models.Count == 0)
                    throw new Exception("Alternativní zdroje (MET Norway / Bright Sky) nevrátily žádná data.");

                result.DataSourceLabel = string.Join(" + ", srcParts);
                EnsembleStats.SnapshotBaseValues(result);
                RunHistoryStore.UpdateAndAttachPreviousRuns(result);
                return result;
            }

            if (dataSource == DataSourcePreference.OpenMeteoOnly && openMeteoModels.Count == 0)
                throw new ArgumentException("Pro režim 'Pouze Open-Meteo API' zaškrtněte alespoň jeden model Open-Meteo.");

            var activeSources = new List<string>();
            bool openMeteoRateLimited = false;

            // 3) Open-Meteo batch fetch (182 points: 14 regional capitals + 168 Czechia & border points, ~22% fewer points than 234!)
            if (openMeteoModels.Count > 0)
            {
                try
                {
                    if (progress != null)
                        progress(10, 100, "Stahuji dávku Open-Meteo (" + openMeteoModels.Count + " modelů)...");

                    await FetchOpenMeteoBatchAsync(
                        openMeteoModels, result, cleanStart, cleanEnd,
                        paramInfo, openMeteoCustomKeyOrUrl, log, ct).ConfigureAwait(false);
                    activeSources.Add(string.IsNullOrWhiteSpace(openMeteoCustomKeyOrUrl) ? "Open-Meteo" : "Open-Meteo (vlastní)");

                    if (progress != null)
                        progress(60, 100, "Zpracována dávka Open-Meteo.");
                }
                catch (HttpRateLimitException ex429)
                {
                    AppLogger.Warn("Open-Meteo HTTP 429: " + ex429.Message);
                    if (dataSource == DataSourcePreference.OpenMeteoOnly)
                        throw new Exception(ex429.Message);

                    openMeteoRateLimited = true;
                    log("⚠ Open-Meteo vrátilo limit 429 — automaticky přepínám na otevřené záložní zdroje (MET Norway + Bright Sky)!");
                    if (altModels.Count == 0)
                        altModels = AlternativeWeatherProviders.GetDefaultAlternativeModels();
                }
            }

            // 4) Alternative open providers (MET Norway + Bright Sky) when checked or triggered as 429 fallback
            if (dataSource != DataSourcePreference.OpenMeteoOnly && altModels.Count > 0)
            {
                int beforeAlt = result.Models.Count;
                await AlternativeWeatherProviders.PopulateAlternativeModelsAsync(
                    altModels, result, cleanStart, cleanEnd, paramInfo, log, progress, ct).ConfigureAwait(false);
                if (result.Models.Count > beforeAlt)
                    activeSources.Add(openMeteoRateLimited ? "Záloha: MET Norway + Bright Sky" : "MET Norway / Bright Sky");
            }

            // 4.5) Polish IMGW COSMO 2k8 (GRIB1 direct download + decode + immediate raw deletion)
            if (imgwModel != null && dataSource != DataSourcePreference.OpenMeteoOnly)
            {
                await ImgwCosmoService.PopulateImgwCosmoAsync(
                    imgwModel, result, cleanStart, cleanEnd, paramInfo,
                    imgwSparse6hStep, forceRefresh, log, progress, ct).ConfigureAwait(false);
                activeSources.Add("IMGW-PIB GRIB1");
            }

            // 5) Optional Meteologix / Kachelmannwetter API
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

            bool hasIconD2Domain = false;
            foreach (var m in openMeteoModels)
            {
                if (m.Id == "icon_d2" || m.Id == "dwd_icon_d2_ruc_native")
                {
                    hasIconD2Domain = true;
                    break;
                }
            }
            double maxGridLon = hasIconD2Domain ? 18.50 : 18.85;

            var gridPts = new List<GeoGridPoint>();
            for (double lat = 48.55; lat <= 51.06; lat += 0.25)
            {
                for (double lon = 12.10; lon <= maxGridLon; lon += 0.35)
                {
                    double rLat = Math.Round(lat, 2);
                    double rLon = Math.Round(lon, 2);
                    if (!CzechData.IsNearOrInsideCzechia(rLat, rLon, 0.26))
                        continue;

                    latList.Add(rLat.ToString("0.00", CultureInfo.InvariantCulture));
                    lonList.Add(rLon.ToString("0.00", CultureInfo.InvariantCulture));
                    gridPts.Add(new GeoGridPoint
                    {
                        Latitude = rLat,
                        Longitude = rLon,
                        RegionCode = CzechData.FindRegionCode(rLat, rLon)
                    });
                }
            }

            var modelIds = new List<string>();
            foreach (var m in openMeteoModels)
                modelIds.Add(m.Id);

            string sParam = cleanStart.ToString("yyyy-MM-ddTHH:00", CultureInfo.InvariantCulture);
            string eParam = cleanEnd.ToString("yyyy-MM-ddTHH:00", CultureInfo.InvariantCulture);
            string varPrefix = paramInfo.HourlyVar;
            bool isWindParam = (paramInfo.Parameter == WeatherParameter.WindSpeed10m || paramInfo.Parameter == WeatherParameter.WindGusts10m);
            bool isUpperAir = CzechData.IsUpperAirAnalysis(paramInfo.Parameter);
            int upperHpa = CzechData.GetUpperAirLevelHpa(paramInfo.Parameter);
            string upperGphVar = isUpperAir ? ("geopotential_height_" + upperHpa + "hPa") : null;
            string upperWsVar = isUpperAir ? ("wind_speed_" + upperHpa + "hPa") : null;
            string upperWdVar = isUpperAir ? ("wind_direction_" + upperHpa + "hPa") : null;

            string hourlyQueryVars;
            if (isUpperAir)
                hourlyQueryVars = varPrefix + "," + upperGphVar + "," + upperWsVar + "," + upperWdVar;
            else if (isWindParam)
                hourlyQueryVars = varPrefix + ",wind_direction_10m";
            else
                hourlyQueryVars = varPrefix;
            string sectionKey = "hourly";

            string queryParams = string.Format(
                CultureInfo.InvariantCulture,
                "latitude={0}&longitude={1}&hourly={2}&models={3}&timezone=Europe%2FPrague&start_hour={4}&end_hour={5}",
                string.Join(",", latList),
                string.Join(",", lonList),
                hourlyQueryVars,
                string.Join(",", modelIds),
                Uri.EscapeDataString(sParam),
                Uri.EscapeDataString(eParam)
            );

            string url = BuildOpenMeteoForecastUrl(queryParams, openMeteoCustomKeyOrUrl);

            string json = DiskCache.TryGet(url);
            if (!string.IsNullOrEmpty(json))
            {
                log("Open-Meteo načteno z 12h diskové mezipaměti (0 síťových dotazů): " + paramInfo.DisplayName);
            }
            else
            {
                log("Stahuji Open-Meteo — " + paramInfo.DisplayName + " (" + latList.Count + " bodů ČR × " + openMeteoModels.Count + " modelů v 1 požadavku)...");
                try
                {
                    json = await GetStringWithRetryAsync(url, ct, log).ConfigureAwait(false);
                    DiskCache.Put(url, json);
                }
                catch (Exception netEx)
                {
                    if (ct.IsCancellationRequested || netEx is HttpRateLimitException)
                        throw;

                    // Offline fallback from expired disk cache if available
                    DateTime staleAt;
                    string staleJson = DiskCache.TryGetStale(url, out staleAt);
                    if (!string.IsNullOrEmpty(staleJson))
                    {
                        json = staleJson;
                        result.IsOfflineFallback = true;
                        result.OfflineCachedAt = staleAt;
                        string warnMsg = "⚠ Síť nedostupná (" + netEx.Message + ") — zobrazena OFFLINE záloha z mezipaměti ze dne " + staleAt.ToString("dd.MM.yyyy HH:mm") + ".";
                        log(warnMsg);
                        AppLogger.Warn(warnMsg);
                    }
                    else
                    {
                        AppLogger.Error("Chyba Open-Meteo: " + netEx.Message);
                        throw;
                    }
                }
            }

            var serializer = new JavaScriptSerializer();
            serializer.MaxJsonLength = int.MaxValue;
            object parsed = serializer.DeserializeObject(json);

            object[] items = parsed as object[];
            if (items == null)
                items = new object[] { parsed };

            int regionCount = CzechData.Regions.Count;
            bool singleModel = openMeteoModels.Count == 1;

            foreach (var m in openMeteoModels)
                result.Models.Add(m);

            for (int i = 0; i < Math.Min(items.Length, regionCount); i++)
            {
                var region = CzechData.Regions[i];
                var itemDict = items[i] as Dictionary<string, object>;
                if (itemDict == null || !itemDict.ContainsKey(sectionKey))
                    continue;

                var section = itemDict[sectionKey] as Dictionary<string, object>;
                if (section == null)
                    continue;

                if (i == 0 && section.ContainsKey("time"))
                {
                    var timeArr = section["time"] as object[];
                    if (timeArr != null)
                    {
                        result.Dates.Clear();
                        result.TimeSteps.Clear();
                        foreach (var t in timeArr)
                        {
                            string ts = Convert.ToString(t, CultureInfo.InvariantCulture);
                            result.Dates.Add(ts);
                            result.TimeSteps.Add(ts);
                        }
                    }
                }

                foreach (var model in openMeteoModels)
                {
                    double?[] regSer = ExtractModelSeries(section, model.Id, singleModel, paramInfo, varPrefix);
                    double? regVal;
                    if (paramInfo.Parameter == WeatherParameter.SunshineDuration)
                    {
                        double sH, dH;
                        regVal = SunshineCalculator.AggregateWindowSunshinePct(
                            regSer, result.TimeSteps, 0, regSer != null ? regSer.Length : 0,
                            region.Latitude, region.Longitude, out sH, out dH);
                    }
                    else
                    {
                        regVal = ExtractModelValue(section, model.Id, singleModel, paramInfo, varPrefix);
                    }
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
                }
            }

            for (int gi = 0; gi < gridPts.Count && (regionCount + gi) < items.Length; gi++)
            {
                var itemDict = items[regionCount + gi] as Dictionary<string, object>;
                if (itemDict == null || !itemDict.ContainsKey(sectionKey))
                    continue;

                var section = itemDict[sectionKey] as Dictionary<string, object>;
                if (section == null)
                    continue;

                foreach (var model in openMeteoModels)
                {
                    double?[] ser = ExtractModelSeries(section, model.Id, singleModel, paramInfo, varPrefix);
                    double? val;
                    if (paramInfo.Parameter == WeatherParameter.SunshineDuration)
                    {
                        double sH, dH;
                        val = SunshineCalculator.AggregateWindowSunshinePct(
                            ser, result.TimeSteps, 0, ser != null ? ser.Length : 0,
                            gridPts[gi].Latitude, gridPts[gi].Longitude, out sH, out dH);
                    }
                    else
                    {
                        val = ExtractModelValue(section, model.Id, singleModel, paramInfo, varPrefix);
                    }
                    if (isWindParam && result.WindInMs)
                    {
                        if (val.HasValue) val = Math.Round(val.Value / 3.6, 2);
                        if (ser != null)
                        {
                            for (int si = 0; si < ser.Length; si++)
                                if (ser[si].HasValue) ser[si] = Math.Round(ser[si].Value / 3.6, 2);
                        }
                    }
                    gridPts[gi].ModelValues[model.Id] = val;
                    gridPts[gi].ModelSeries[model.Id] = ser;

                    if (isWindParam)
                    {
                        double?[] dirSer = ExtractRawSeries(section, "wind_direction_10m", model.Id, singleModel);
                        gridPts[gi].WindDirectionSeries[model.Id] = dirSer;
                        gridPts[gi].WindDirectionValues[model.Id] = ExtractDominantWindDirection(ser, dirSer);
                    }
                    else if (isUpperAir)
                    {
                        double?[] gphSer = ExtractRawSeries(section, upperGphVar, model.Id, singleModel);
                        double?[] wsKmhSer = ExtractRawSeries(section, upperWsVar, model.Id, singleModel);
                        double?[] wdSer = ExtractRawSeries(section, upperWdVar, model.Id, singleModel);

                        gridPts[gi].GeopotentialSeries[model.Id] = gphSer;
                        gridPts[gi].GeopotentialValues[model.Id] = AggregateSeriesArray(gphSer, TimeAggregation.Mean);

                        double?[] wsMsSer = null;
                        if (wsKmhSer != null)
                        {
                            wsMsSer = new double?[wsKmhSer.Length];
                            for (int si = 0; si < wsKmhSer.Length; si++)
                                if (wsKmhSer[si].HasValue)
                                    wsMsSer[si] = Math.Round(wsKmhSer[si].Value / 3.6, 2);
                        }
                        gridPts[gi].UpperWindSpeedSeries[model.Id] = wsMsSer;
                        gridPts[gi].UpperWindSpeedValues[model.Id] = AggregateSeriesArray(wsMsSer, TimeAggregation.Mean);
                        gridPts[gi].WindDirectionSeries[model.Id] = wdSer;
                        gridPts[gi].WindDirectionValues[model.Id] = ExtractDominantWindDirection(wsMsSer, wdSer);
                    }
                }
            }
            result.GridPoints = gridPts;

            if (isUpperAir)
            {
                foreach (var model in openMeteoModels)
                {
                    bool anyValid = false;
                    for (int gi = 0; gi < gridPts.Count; gi++)
                    {
                        double? v;
                        if (gridPts[gi].ModelValues.TryGetValue(model.Id, out v) && v.HasValue)
                        {
                            anyValid = true;
                            break;
                        }
                    }
                    if (!anyValid && !result.ModelNotes.ContainsKey(model.Id))
                        result.ModelNotes[model.Id] = "Model neposkytuje tlakovou hladinu " + upperHpa + " hPa";
                }
            }

            await FetchModelRunTimesAsync(openMeteoModels, result, log, ct).ConfigureAwait(false);
            log("Open-Meteo data zpracována (" + gridPts.Count + " bodů sítě ČR + příhraničí).");
        }

        public static double? GetGridPointValue(GeoGridPoint gp, string modelId, int timeStepIndex)
        {
            if (gp == null || string.IsNullOrEmpty(modelId)) return null;
            if (timeStepIndex >= 0)
            {
                double?[] series;
                if (gp.ModelSeries != null && gp.ModelSeries.TryGetValue(modelId, out series) && series != null && timeStepIndex < series.Length)
                    return series[timeStepIndex];
                return null;
            }
            double? v;
            return gp.ModelValues.TryGetValue(modelId, out v) ? v : null;
        }

        public static double? GetPrevRunGridPointValue(GeoGridPoint gp, string modelId, int timeStepIndex)
        {
            if (gp == null || string.IsNullOrEmpty(modelId)) return null;
            if (timeStepIndex >= 0)
            {
                double?[] series;
                if (gp.PrevRunSeries != null && gp.PrevRunSeries.TryGetValue(modelId, out series) && series != null && timeStepIndex < series.Length)
                    return series[timeStepIndex];
                return null;
            }
            double? v;
            return (gp.PrevRunValues != null && gp.PrevRunValues.TryGetValue(modelId, out v)) ? v : null;
        }

        private static double? NormalizeSunshineStepIfNeeded(ForecastResult result, GeoGridPoint gp, double? rawVal, int timeStepIndex)
        {
            if (result == null || gp == null || !rawVal.HasValue ||
                result.Parameter != WeatherParameter.SunshineDuration ||
                timeStepIndex < 0 || result.TimeSteps == null || timeStepIndex >= result.TimeSteps.Count)
            {
                return rawVal;
            }

            DateTime dt;
            if (!DateTime.TryParse(result.TimeSteps[timeStepIndex], CultureInfo.InvariantCulture, DateTimeStyles.None, out dt))
                return rawVal;

            double dayFrac = SunshineCalculator.GetPrecedingHourDaylightFraction(dt, gp.Latitude, gp.Longitude);
            if (dayFrac < 0.05)
                return 0.0;

            double sunH = Math.Max(0.0, Math.Min(1.0, rawVal.Value / 100.0));
            return Math.Round(Math.Max(0.0, Math.Min(100.0, (sunH / dayFrac) * 100.0)), 1);
        }

        public static double? GetEffectiveGridPointValue(ForecastResult result, GeoGridPoint gp, string modelId, int timeStepIndex)
        {
            double? raw = NormalizeSunshineStepIfNeeded(result, gp, GetGridPointValue(gp, modelId, timeStepIndex), timeStepIndex);
            if (result == null || result.ActiveComparisonMode == ComparisonMode.StandardValues)
                return raw;
            if (!raw.HasValue)
                return null;

            if (result.ActiveComparisonMode == ComparisonMode.DiffFromReferenceModel)
            {
                if (string.IsNullOrEmpty(result.ReferenceModelId))
                    return raw;
                double? refVal = NormalizeSunshineStepIfNeeded(result, gp, GetGridPointValue(gp, result.ReferenceModelId, timeStepIndex), timeStepIndex);
                if (!refVal.HasValue)
                    return null;
                return Math.Round(raw.Value - refVal.Value, 2);
            }

            if (result.ActiveComparisonMode == ComparisonMode.RunToRunTrend)
            {
                double? prevVal = NormalizeSunshineStepIfNeeded(result, gp, GetPrevRunGridPointValue(gp, modelId, timeStepIndex), timeStepIndex);
                if (!prevVal.HasValue)
                    return null;
                return Math.Round(raw.Value - prevVal.Value, 2);
            }

            return raw;
        }

        public static double? GetGridPointWindDirection(GeoGridPoint gp, string modelId, int timeStepIndex)
        {
            if (gp == null || string.IsNullOrEmpty(modelId)) return null;
            if (timeStepIndex >= 0)
            {
                double?[] series;
                if (gp.WindDirectionSeries != null && gp.WindDirectionSeries.TryGetValue(modelId, out series) && series != null && timeStepIndex < series.Length)
                    return series[timeStepIndex];
                return null;
            }
            double? v;
            return gp.WindDirectionValues != null && gp.WindDirectionValues.TryGetValue(modelId, out v) ? v : null;
        }

        public static double? GetGridPointGeopotential(GeoGridPoint gp, string modelId, int timeStepIndex)
        {
            if (gp == null || string.IsNullOrEmpty(modelId)) return null;
            if (timeStepIndex >= 0)
            {
                double?[] ser;
                if (gp.GeopotentialSeries != null && gp.GeopotentialSeries.TryGetValue(modelId, out ser) && ser != null && timeStepIndex < ser.Length)
                    return ser[timeStepIndex];
                return null;
            }
            double? v;
            return (gp.GeopotentialValues != null && gp.GeopotentialValues.TryGetValue(modelId, out v)) ? v : null;
        }

        public static double? GetGridPointUpperWindMs(GeoGridPoint gp, string modelId, int timeStepIndex)
        {
            if (gp == null || string.IsNullOrEmpty(modelId)) return null;
            if (timeStepIndex >= 0)
            {
                double?[] ser;
                if (gp.UpperWindSpeedSeries != null && gp.UpperWindSpeedSeries.TryGetValue(modelId, out ser) && ser != null && timeStepIndex < ser.Length)
                    return ser[timeStepIndex];
                return null;
            }
            double? v;
            return (gp.UpperWindSpeedValues != null && gp.UpperWindSpeedValues.TryGetValue(modelId, out v)) ? v : null;
        }

        public static void ConvertWindUnits(ForecastResult result, bool toMs)
        {
            if (result == null) return;
            if (result.Parameter != WeatherParameter.WindSpeed10m && result.Parameter != WeatherParameter.WindGusts10m)
                return;
            if (result.WindInMs == toMs)
                return;

            double factor = toMs ? (1.0 / 3.6) : 3.6;
            ScaleRegionDict(result.RegionModelSums, factor);
            ScaleRegionDict(result.BaseRegionModelSums, factor);
            ScaleRegionDict(result.PrevRunRegionSums, factor);

            if (result.GridPoints != null)
            {
                foreach (var gp in result.GridPoints)
                {
                    ScaleModelDict(gp.ModelValues, factor);
                    ScaleModelDict(gp.BaseModelValues, factor);
                    ScaleModelDict(gp.PrevRunValues, factor);
                    if (gp.ModelSeries != null)
                    {
                        foreach (var kv in gp.ModelSeries)
                        {
                            if (kv.Value == null) continue;
                            for (int i = 0; i < kv.Value.Length; i++)
                                if (kv.Value[i].HasValue)
                                    kv.Value[i] = Math.Round(kv.Value[i].Value * factor, 2);
                        }
                    }
                    if (gp.PrevRunSeries != null)
                    {
                        foreach (var kv in gp.PrevRunSeries)
                        {
                            if (kv.Value == null) continue;
                            for (int i = 0; i < kv.Value.Length; i++)
                                if (kv.Value[i].HasValue)
                                    kv.Value[i] = Math.Round(kv.Value[i].Value * factor, 2);
                        }
                    }
                }
            }

            result.WindInMs = toMs;
            result.Unit = toMs ? "m/s" : "km/h";
        }

        private static void ScaleRegionDict(Dictionary<string, Dictionary<string, double?>> dict, double factor)
        {
            if (dict == null) return;
            foreach (var kv in dict)
                ScaleModelDict(kv.Value, factor);
        }

        private static void ScaleModelDict(Dictionary<string, double?> dict, double factor)
        {
            if (dict == null) return;
            var keys = new List<string>(dict.Keys);
            foreach (var k in keys)
            {
                if (dict[k].HasValue)
                    dict[k] = Math.Round(dict[k].Value * factor, 2);
            }
        }

        private static double?[] ExtractRawSeries(Dictionary<string, object> section, string baseVar, string modelId, bool isSingleModel)
        {
            object[] raw = GetVarArray(section, baseVar, modelId, isSingleModel);
            if (raw == null) return null;
            var outArr = new double?[raw.Length];
            for (int i = 0; i < raw.Length; i++)
            {
                if (raw[i] != null)
                    outArr[i] = Math.Round(Convert.ToDouble(raw[i], CultureInfo.InvariantCulture), 1);
            }
            return outArr;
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

        public static Dictionary<string, Dictionary<string, double?>> ComputeRegionalTable(ForecastResult result, RegionAggregationMode mode)
        {
            bool isStandard = (result == null || result.ActiveComparisonMode == ComparisonMode.StandardValues);
            if (isStandard && ((mode == RegionAggregationMode.PointValue && result.SelectedTimeStepIndex < 0) || result.GridPoints == null || result.GridPoints.Count == 0))
                return result.RegionModelSums;

            var table = new Dictionary<string, Dictionary<string, double?>>();
            bool belowWarn = isStandard && EnsembleStats.IsBelowThresholdWarning(result.Parameter);

            foreach (var r in CzechData.Regions)
            {
                table[r.Code] = new Dictionary<string, double?>();
                foreach (var m in result.Models)
                {
                    double sum = 0;
                    double max = double.MinValue;
                    double min = double.MaxValue;
                    int cnt = 0;

                    if (result.GridPoints != null)
                    {
                        foreach (var gp in result.GridPoints)
                        {
                            if (gp.RegionCode != r.Code) continue;
                            double? v = GetEffectiveGridPointValue(result, gp, m.Id, result.SelectedTimeStepIndex);
                            if (v.HasValue)
                            {
                                sum += v.Value;
                                if (v.Value > max) max = v.Value;
                                if (v.Value < min) min = v.Value;
                                cnt++;
                            }
                        }
                    }

                    if (cnt > 0)
                    {
                        double valOut;
                        if (mode == RegionAggregationMode.RegionMax)
                            valOut = belowWarn ? min : max;
                        else if (mode == RegionAggregationMode.RegionMin)
                            valOut = min;
                        else
                            valOut = sum / cnt;
                        table[r.Code][m.Id] = Math.Round(valOut, 2);
                    }
                    else if (result.SelectedTimeStepIndex < 0)
                    {
                        double? fallback;
                        result.RegionModelSums[r.Code].TryGetValue(m.Id, out fallback);
                        if (!isStandard && fallback.HasValue)
                        {
                            if (result.ActiveComparisonMode == ComparisonMode.DiffFromReferenceModel && !string.IsNullOrEmpty(result.ReferenceModelId))
                            {
                                double? refReg;
                                if (result.RegionModelSums[r.Code].TryGetValue(result.ReferenceModelId, out refReg) && refReg.HasValue)
                                    fallback = Math.Round(fallback.Value - refReg.Value, 2);
                                else
                                    fallback = null;
                            }
                            else if (result.ActiveComparisonMode == ComparisonMode.RunToRunTrend)
                            {
                                double? prevReg = null;
                                if (result.PrevRunRegionSums != null && result.PrevRunRegionSums.ContainsKey(r.Code))
                                    result.PrevRunRegionSums[r.Code].TryGetValue(m.Id, out prevReg);
                                fallback = prevReg.HasValue ? (double?)Math.Round(fallback.Value - prevReg.Value, 2) : null;
                            }
                        }
                        table[r.Code][m.Id] = fallback;
                    }
                    else
                    {
                        table[r.Code][m.Id] = null;
                    }
                }
            }
            return table;
        }

        private static double? ExtractModelValue(
            Dictionary<string, object> section,
            string modelId,
            bool isSingleModel,
            WeatherParameterInfo paramInfo,
            string varPrefix)
        {
            if (paramInfo.Parameter == WeatherParameter.UtciMax)
                return ComputeUtciForModel(section, modelId, isSingleModel, false);
            if (paramInfo.Parameter == WeatherParameter.UtciMin)
                return ComputeUtciForModel(section, modelId, isSingleModel, true);

            if (paramInfo.Parameter == WeatherParameter.WinterRoadIndex)
            {
                double?[] ser = ComputeWinterRoadSeriesForModel(section, modelId, isSingleModel);
                if (ser == null) return null;
                double maxCat = -1;
                foreach (var v in ser)
                {
                    if (v.HasValue && v.Value > maxCat)
                        maxCat = v.Value;
                }
                return maxCat >= 0 ? (double?)maxCat : null;
            }

            string key = varPrefix + "_" + modelId;
            if (!section.ContainsKey(key) && isSingleModel && section.ContainsKey(varPrefix))
                key = varPrefix;

            return section.ContainsKey(key)
                ? AggregateNumericArray(section[key] as object[], paramInfo.Aggregation)
                : null;
        }

        private static double? ComputeUtciForModel(Dictionary<string, object> section, string modelId, bool isSingleModel, bool findMin)
        {
            object[] taArr = GetVarArray(section, "temperature_2m", modelId, isSingleModel);
            object[] rhArr = GetVarArray(section, "relative_humidity_2m", modelId, isSingleModel);
            object[] wsArr = GetVarArray(section, "wind_speed_10m", modelId, isSingleModel);
            object[] swArr = GetVarArray(section, "shortwave_radiation", modelId, isSingleModel);

            if (taArr == null || rhArr == null || wsArr == null)
                return null;

            int len = Math.Min(taArr.Length, Math.Min(rhArr.Length, wsArr.Length));
            if (swArr != null)
                len = Math.Min(len, swArr.Length);

            double extUtci = findMin ? double.MaxValue : double.MinValue;
            bool found = false;

            for (int i = 0; i < len; i++)
            {
                if (taArr[i] == null || rhArr[i] == null || wsArr[i] == null)
                    continue;

                double ta = Convert.ToDouble(taArr[i], CultureInfo.InvariantCulture);
                double rh = Convert.ToDouble(rhArr[i], CultureInfo.InvariantCulture);
                double ws = Convert.ToDouble(wsArr[i], CultureInfo.InvariantCulture);
                double sw = (swArr != null && swArr[i] != null) ? Convert.ToDouble(swArr[i], CultureInfo.InvariantCulture) : 0.0;

                double utci = UtciCalculator.Compute(ta, rh, ws, sw);
                if (findMin)
                {
                    if (utci < extUtci) extUtci = utci;
                }
                else
                {
                    if (utci > extUtci) extUtci = utci;
                }
                found = true;
            }

            return found ? (double?)Math.Round(extUtci, 2) : null;
        }

        private static object[] GetVarArray(Dictionary<string, object> section, string baseVar, string modelId, bool isSingleModel)
        {
            string key = baseVar + "_" + modelId;
            if (!section.ContainsKey(key) && isSingleModel && section.ContainsKey(baseVar))
                key = baseVar;
            return section.ContainsKey(key) ? section[key] as object[] : null;
        }

        private static double? AggregateNumericArray(object[] values, TimeAggregation agg)
        {
            if (values == null)
                return null;

            double sum = 0;
            double max = double.MinValue;
            double min = double.MaxValue;
            int cnt = 0;

            foreach (var v in values)
            {
                if (v != null)
                {
                    double d = Convert.ToDouble(v, CultureInfo.InvariantCulture);
                    sum += d;
                    if (d > max) max = d;
                    if (d < min) min = d;
                    cnt++;
                }
            }

            if (cnt == 0) return null;
            double res;
            switch (agg)
            {
                case TimeAggregation.Max: res = max; break;
                case TimeAggregation.Min: res = min; break;
                case TimeAggregation.Mean: res = sum / cnt; break;
                default: res = sum; break;
            }
            return Math.Round(res, 2);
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
                DateTime dt;
                if (DateTime.TryParse(master.TimeSteps[i], CultureInfo.InvariantCulture, DateTimeStyles.None, out dt))
                {
                    if (dt >= cleanStart && dt <= cleanEnd)
                        indices.Add(i);
                }
            }
            if (indices.Count == 0)
                return null;

            var paramInfo = CzechData.GetParameterInfo(master.Parameter);
            TimeAggregation agg = paramInfo.Parameter == WeatherParameter.WinterRoadIndex ? TimeAggregation.Max : paramInfo.Aggregation;
            bool isWindParam = (master.Parameter == WeatherParameter.WindSpeed10m || master.Parameter == WeatherParameter.WindGusts10m);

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
                    cleanStart, cleanEnd.AddHours(1), (cleanEnd - cleanStart).TotalHours + 1)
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
                        double?[] srcSer;
                        if (srcGp.ModelSeries != null && srcGp.ModelSeries.TryGetValue(m.Id, out srcSer) && srcSer != null)
                        {
                            double?[] sub = SliceSeriesArray(srcSer, indices);
                            gp.ModelSeries[m.Id] = sub;
                            if (master.Parameter == WeatherParameter.SunshineDuration)
                            {
                                double sH, dH;
                                gp.ModelValues[m.Id] = SunshineCalculator.AggregateWindowSunshinePct(sub, sliced.TimeSteps, 0, sub.Length, gp.Latitude, gp.Longitude, out sH, out dH);
                            }
                            else
                            {
                                gp.ModelValues[m.Id] = AggregateSeriesArray(sub, agg);
                            }
                        }
                        else if (srcGp.ModelValues != null && srcGp.ModelValues.ContainsKey(m.Id))
                        {
                            gp.ModelValues[m.Id] = srcGp.ModelValues[m.Id];
                        }

                        if (isWindParam)
                        {
                            double?[] srcDir;
                            if (srcGp.WindDirectionSeries != null && srcGp.WindDirectionSeries.TryGetValue(m.Id, out srcDir) && srcDir != null)
                            {
                                double?[] subDir = SliceSeriesArray(srcDir, indices);
                                gp.WindDirectionSeries[m.Id] = subDir;
                                double?[] subSpd;
                                gp.ModelSeries.TryGetValue(m.Id, out subSpd);
                                gp.WindDirectionValues[m.Id] = ExtractDominantWindDirection(subSpd, subDir);
                            }
                        }
                        else if (CzechData.IsUpperAirAnalysis(master.Parameter))
                        {
                            double?[] srcGph;
                            if (srcGp.GeopotentialSeries != null && srcGp.GeopotentialSeries.TryGetValue(m.Id, out srcGph) && srcGph != null)
                            {
                                double?[] subGph = SliceSeriesArray(srcGph, indices);
                                gp.GeopotentialSeries[m.Id] = subGph;
                                gp.GeopotentialValues[m.Id] = AggregateSeriesArray(subGph, TimeAggregation.Mean);
                            }
                            double?[] srcUws;
                            if (srcGp.UpperWindSpeedSeries != null && srcGp.UpperWindSpeedSeries.TryGetValue(m.Id, out srcUws) && srcUws != null)
                            {
                                double?[] subUws = SliceSeriesArray(srcUws, indices);
                                gp.UpperWindSpeedSeries[m.Id] = subUws;
                                gp.UpperWindSpeedValues[m.Id] = AggregateSeriesArray(subUws, TimeAggregation.Mean);
                            }
                            double?[] srcDir;
                            if (srcGp.WindDirectionSeries != null && srcGp.WindDirectionSeries.TryGetValue(m.Id, out srcDir) && srcDir != null)
                            {
                                double?[] subDir = SliceSeriesArray(srcDir, indices);
                                gp.WindDirectionSeries[m.Id] = subDir;
                                double?[] subUws;
                                gp.UpperWindSpeedSeries.TryGetValue(m.Id, out subUws);
                                gp.WindDirectionValues[m.Id] = ExtractDominantWindDirection(subUws, subDir);
                            }
                        }

                        double?[] srcPrevSer;
                        if (srcGp.PrevRunSeries != null && srcGp.PrevRunSeries.TryGetValue(m.Id, out srcPrevSer) && srcPrevSer != null)
                        {
                            double?[] subPrev = SliceSeriesArray(srcPrevSer, indices);
                            gp.PrevRunSeries[m.Id] = subPrev;
                            if (master.Parameter == WeatherParameter.SunshineDuration)
                            {
                                double sH, dH;
                                gp.PrevRunValues[m.Id] = SunshineCalculator.AggregateWindowSunshinePct(subPrev, sliced.TimeSteps, 0, subPrev.Length, gp.Latitude, gp.Longitude, out sH, out dH);
                            }
                            else
                            {
                                gp.PrevRunValues[m.Id] = AggregateSeriesArray(subPrev, agg);
                            }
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
                        if (master.Parameter == WeatherParameter.SunshineDuration)
                        {
                            double sH, dH;
                            sliced.RegionModelSums[r.Code][m.Id] = SunshineCalculator.AggregateWindowSunshinePct(subReg, sliced.TimeSteps, 0, subReg.Length, r.Latitude, r.Longitude, out sH, out dH);
                        }
                        else
                        {
                            sliced.RegionModelSums[r.Code][m.Id] = AggregateSeriesArray(subReg, agg);
                        }
                    }
                    else if (master.RegionModelSums != null && master.RegionModelSums.ContainsKey(r.Code) && master.RegionModelSums[r.Code].ContainsKey(m.Id))
                    {
                        sliced.RegionModelSums[r.Code][m.Id] = master.RegionModelSums[r.Code][m.Id];
                    }

                    // Recompute previous-run regional aggregate from sliced grid points if available
                    double pSum = 0;
                    int pCnt = 0;
                    foreach (var gp in sliced.GridPoints)
                    {
                        double? pv;
                        if (gp.RegionCode == r.Code && gp.PrevRunValues.TryGetValue(m.Id, out pv) && pv.HasValue)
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

        private static double?[] SliceSeriesArray(double?[] src, List<int> indices)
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
            switch (agg)
            {
                case TimeAggregation.Max: return Math.Round(max, 2);
                case TimeAggregation.Min: return Math.Round(min, 2);
                case TimeAggregation.Mean: return Math.Round(sum / cnt, 2);
                default: return Math.Round(sum, 2);
            }
        }

        private static double?[] ExtractModelSeries(
            Dictionary<string, object> section,
            string modelId,
            bool isSingleModel,
            WeatherParameterInfo paramInfo,
            string varPrefix)
        {
            if (paramInfo.Parameter == WeatherParameter.UtciMax || paramInfo.Parameter == WeatherParameter.UtciMin)
            {
                object[] taArr = GetVarArray(section, "temperature_2m", modelId, isSingleModel);
                object[] rhArr = GetVarArray(section, "relative_humidity_2m", modelId, isSingleModel);
                object[] wsArr = GetVarArray(section, "wind_speed_10m", modelId, isSingleModel);
                object[] swArr = GetVarArray(section, "shortwave_radiation", modelId, isSingleModel);
                if (taArr == null || rhArr == null || wsArr == null) return null;

                int len = Math.Min(taArr.Length, Math.Min(rhArr.Length, wsArr.Length));
                if (swArr != null) len = Math.Min(len, swArr.Length);
                var arr = new double?[len];
                for (int i = 0; i < len; i++)
                {
                    if (taArr[i] == null || rhArr[i] == null || wsArr[i] == null) continue;
                    double ta = Convert.ToDouble(taArr[i], CultureInfo.InvariantCulture);
                    double rh = Convert.ToDouble(rhArr[i], CultureInfo.InvariantCulture);
                    double ws = Convert.ToDouble(wsArr[i], CultureInfo.InvariantCulture);
                    double sw = (swArr != null && swArr[i] != null) ? Convert.ToDouble(swArr[i], CultureInfo.InvariantCulture) : 0.0;
                    arr[i] = Math.Round(UtciCalculator.Compute(ta, rh, ws, sw), 2);
                }
                return arr;
            }

            if (paramInfo.Parameter == WeatherParameter.WinterRoadIndex)
                return ComputeWinterRoadSeriesForModel(section, modelId, isSingleModel);

            object[] raw = GetVarArray(section, varPrefix, modelId, isSingleModel);
            if (raw == null) return null;
            var outArr = new double?[raw.Length];
            for (int i = 0; i < raw.Length; i++)
            {
                if (raw[i] != null)
                {
                    double rawVal = Convert.ToDouble(raw[i], CultureInfo.InvariantCulture);
                    outArr[i] = paramInfo.Parameter == WeatherParameter.SunshineDuration
                        ? SunshineCalculator.SecondsToHourPct(rawVal)
                        : Math.Round(rawVal, 2);
                }
            }
            return outArr;
        }

        private static double?[] ComputeWinterRoadSeriesForModel(Dictionary<string, object> section, string modelId, bool isSingleModel)
        {
            double?[] t2m = ExtractRawSeries(section, "temperature_2m", modelId, isSingleModel);
            if (t2m == null) return null;
            double?[] td = ExtractRawSeries(section, "dew_point_2m", modelId, isSingleModel);
            double?[] pr = ExtractRawSeries(section, "precipitation", modelId, isSingleModel);
            double?[] sn = ExtractRawSeries(section, "snowfall", modelId, isSingleModel);
            double?[] frz = ExtractRawSeries(section, "freezing_level_height", modelId, isSingleModel);
            double?[] t850 = ExtractRawSeries(section, "temperature_850hPa", modelId, isSingleModel);
            double?[] wmo = ExtractRawSeries(section, "weather_code", modelId, isSingleModel);
            return WinterRoadCalculator.ComputeSeries(t2m, td, pr, sn, frz, t850, wmo);
        }

        private static async Task<string> GetStringWithRetryAsync(string url, CancellationToken ct, Action<string> log)
        {
            for (int attempt = 0; attempt < 2; attempt++)
            {
                using (var resp = await _httpClient.GetAsync(url, ct).ConfigureAwait(false))
                {
                    if ((int)resp.StatusCode == 429)
                    {
                        if (attempt == 0)
                        {
                            int waitSec = 3;
                            if (resp.Headers.RetryAfter != null && resp.Headers.RetryAfter.Delta.HasValue)
                                waitSec = Math.Max(1, Math.Min(12, (int)resp.Headers.RetryAfter.Delta.Value.TotalSeconds));
                            log("Open-Meteo API vrátilo 429 (Too Many Requests). Čekám " + waitSec + " s a opakuji pokus...");
                            await Task.Delay(waitSec * 1000, ct).ConfigureAwait(false);
                            continue;
                        }
                        throw new HttpRateLimitException("Překročen limit bezplatného Open-Meteo API (429 Too Many Requests). Zkuste v Nastavení režim 'Alternativní zdroje (MET Norway + Bright Sky)' nebo vlastní klíč.");
                    }
                    resp.EnsureSuccessStatusCode();
                    return await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                }
            }
            throw new HttpRateLimitException("Překročen limit bezplatného Open-Meteo API (429).");
        }

        private static async Task FetchModelRunTimesAsync(List<WeatherModelInfo> models, ForecastResult result, Action<string> log, CancellationToken ct)
        {
            var tasks = new List<Task>();
            var lockObj = new object();
            TimeSpan metaTtl = TimeSpan.FromMinutes(30);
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
                            metaJson = await _httpClient.GetStringAsync(metaUrl).ConfigureAwait(false);
                            if (!string.IsNullOrEmpty(metaJson))
                                DiskCache.Put(metaUrl, metaJson);
                        }

                        var ser = new JavaScriptSerializer();
                        var dict = ser.DeserializeObject(metaJson) as Dictionary<string, object>;
                        if (dict != null && dict.ContainsKey("last_run_initialisation_time") && dict["last_run_initialisation_time"] != null)
                        {
                            long unixSec = Convert.ToInt64(dict["last_run_initialisation_time"], CultureInfo.InvariantCulture);
                            DateTime utcRun = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(unixSec);
                            DateTime localRun = utcRun.ToLocalTime();
                            string formatted = string.Format(CultureInfo.InvariantCulture, "{0:dd.MM.yyyy HH:mm} ({1:HH}Z)", localRun, utcRun);
                            double ageH = (DateTime.UtcNow - utcRun).TotalHours;

                            lock (lockObj)
                            {
                                result.ModelRunTimes[model.Id] = formatted;
                                result.ModelRunUtcTimes[model.Id] = utcRun;
                                if (ageH > 12.0)
                                    staleWarnings.Add(model.DisplayName + " (" + Math.Round(ageH, 1).ToString(CultureInfo.InvariantCulture) + " h starý běh)");
                            }
                        }
                    }
                    catch
                    {
                    }
                }, ct));
            }

            try
            {
                await Task.WhenAll(tasks).ConfigureAwait(false);
            }
            catch
            {
            }

            if (staleWarnings.Count > 0)
            {
                string msg = "⚠ Upozornění na starší běh modelu (>12 h): " + string.Join(", ", staleWarnings);
                log(msg);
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
            log("Dotazuji Meteologix / Kachelmannwetter API v02 (14 krajských bodů)...");
            var kachelmannModels = new[]
            {
                new { EndpointPath = "advanced/1h", Info = new WeatherModelInfo { Id = "meteologix_advanced", DisplayName = "Meteologix Advanced (API)", Provider = "Kachelmannwetter" } },
                new { EndpointPath = "3day", Info = new WeatherModelInfo { Id = "meteologix_3day", DisplayName = "Meteologix 3-Day (API)", Provider = "Kachelmannwetter" } }
            };

            try
            {
                foreach (var km in kachelmannModels)
                {
                    ct.ThrowIfCancellationRequested();
                    var sumsByRegion = new Dictionary<string, double?>();
                    int successCount = 0;
                    int forbiddenCount = 0;
                    int idx = 0;

                    foreach (var region in CzechData.Regions)
                    {
                        ct.ThrowIfCancellationRequested();
                        idx++;
                        if (progress != null)
                            progress(idx, CzechData.Regions.Count, "Stahuji " + km.Info.DisplayName + ": " + idx + " / 14 krajů...");

                        string endpoint = string.Format(
                            CultureInfo.InvariantCulture,
                            "https://api.kachelmannwetter.com/v02/forecast/{0:0.0000}/{1:0.0000}/{2}",
                            region.Latitude,
                            region.Longitude,
                            km.EndpointPath
                        );

                        string cacheKey = "mlx|" + endpoint;
                        string body = DiskCache.TryGet(cacheKey);

                        if (string.IsNullOrEmpty(body))
                        {
                            using (var req = new HttpRequestMessage(HttpMethod.Get, endpoint))
                            {
                                req.Headers.Add("X-API-Key", apiKey);
                                using (var resp = await _httpClient.SendAsync(req, ct).ConfigureAwait(false))
                                {
                                    if (!resp.IsSuccessStatusCode)
                                    {
                                        if ((int)resp.StatusCode == 401)
                                        {
                                            log("Meteologix API vrátilo 401 Unauthorized. Zkontrolujte platnost X-API-Key klíče.");
                                            AppLogger.Warn("Meteologix API 401 Unauthorized.");
                                            return;
                                        }
                                        if ((int)resp.StatusCode == 403)
                                        {
                                            forbiddenCount++;
                                            sumsByRegion[region.Code] = null;
                                            continue;
                                        }
                                        sumsByRegion[region.Code] = null;
                                        continue;
                                    }

                                    body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                                    if (!string.IsNullOrEmpty(body))
                                        DiskCache.Put(cacheKey, body);
                                }
                            }
                        }

                        double? val = ParseKachelmannParameterValue(body, paramInfo, startHour, endHour);
                        sumsByRegion[region.Code] = val;
                        if (val.HasValue)
                            successCount++;
                    }

                    if (forbiddenCount > 0 && successCount == 0)
                    {
                        log(km.Info.DisplayName + ": " + forbiddenCount + "/14 krajů není povoleno v tarifu klíče (HTTP 403). Povolte lokality v accounts.meteologix.com.");
                    }

                    if (successCount > 0)
                    {
                        result.Models.Add(km.Info);
                        result.ModelNotes[km.Info.Id] = successCount < 14
                            ? "pouze " + successCount + "/14 povolených krajských bodů"
                            : "pouze 14 krajských bodů (bez sítě)";

                        foreach (var region in CzechData.Regions)
                        {
                            double? val;
                            sumsByRegion.TryGetValue(region.Code, out val);
                            result.RegionModelSums[region.Code][km.Info.Id] = val;
                        }
                        string note = forbiddenCount > 0 ? " (vynecháno " + forbiddenCount + " nepovolených krajů 403)" : "";
                        log(km.Info.DisplayName + " připojeno (" + successCount + "/14 krajů)" + note + ".");
                    }
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                log("Chyba při komunikaci s Meteologix API: " + ex.Message);
                AppLogger.Warn("Chyba Meteologix API: " + ex.Message);
            }
        }

        private double? ParseKachelmannParameterValue(string json, WeatherParameterInfo paramInfo, DateTime startHour, DateTime endHour)
        {
            if (string.IsNullOrEmpty(json))
                return null;

            var serializer = new JavaScriptSerializer();
            var root = serializer.DeserializeObject(json) as Dictionary<string, object>;
            if (root == null || !root.ContainsKey("data"))
                return null;

            var dataArr = root["data"] as object[];
            if (dataArr == null)
                return null;

            double sum = 0;
            double max = double.MinValue;
            double min = double.MaxValue;
            int cnt = 0;

            foreach (var item in dataArr)
            {
                var entry = item as Dictionary<string, object>;
                if (entry == null)
                    continue;

                if (entry.ContainsKey("dateTime"))
                {
                    DateTime dt;
                    if (DateTime.TryParse(Convert.ToString(entry["dateTime"], CultureInfo.InvariantCulture), out dt))
                    {
                        DateTime localDt = dt.ToLocalTime();
                        if (localDt < startHour || localDt > endHour)
                            continue;
                    }
                }

                double? val = ExtractKachelmannEntryField(entry, paramInfo.Parameter);
                if (val.HasValue)
                {
                    sum += val.Value;
                    if (val.Value > max) max = val.Value;
                    if (val.Value < min) min = val.Value;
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

        private static double? ExtractKachelmannEntryField(Dictionary<string, object> entry, WeatherParameter param)
        {
            switch (param)
            {
                case WeatherParameter.TotalPrecipitation:
                    return TryReadAny(entry, "prec", "precipitation", "precip");
                case WeatherParameter.Snowfall:
                    return TryReadAny(entry, "snow", "snowfall");
                case WeatherParameter.Temperature2mMax:
                case WeatherParameter.Temperature2mMin:
                    return TryReadAny(entry, "temp", "temperature", "tempMax", "tempMin");
                case WeatherParameter.DewPoint2m:
                    return TryReadAny(entry, "dewPoint", "dewpoint");
                case WeatherParameter.CloudCover:
                    return TryReadAny(entry, "cloudCover", "clouds", "cloudiness");
                case WeatherParameter.SunshineDuration:
                    double? sunMin = TryReadAny(entry, "sunshine", "sunshineMinutes", "sun");
                    if (sunMin.HasValue)
                        return Math.Max(0.0, Math.Min(100.0, (sunMin.Value / 60.0) * 100.0));
                    return null;
                case WeatherParameter.WindSpeed10m:
                    return TryReadAny(entry, "windSpeed", "wind");
                case WeatherParameter.WindGusts10m:
                    return TryReadAny(entry, "windGust", "windGusts", "gust");
                default:
                    return null;
            }
        }

        private static double? TryReadAny(Dictionary<string, object> dict, params string[] keys)
        {
            foreach (string k in keys)
            {
                if (dict.ContainsKey(k) && dict[k] != null)
                    return Convert.ToDouble(dict[k], CultureInfo.InvariantCulture);
            }
            return null;
        }
    }
}

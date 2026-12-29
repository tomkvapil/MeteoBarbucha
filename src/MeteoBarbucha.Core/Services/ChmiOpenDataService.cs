using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using MeteoBarbucha.Core.Geo;
using MeteoBarbucha.Core.Infrastructure;
using MeteoBarbucha.Core.Models;
using MeteoBarbucha.Core.Physics;

namespace MeteoBarbucha.Core.Services
{
    /// <summary>
    /// Downloads and parses real-time 10-minute observations from ČHMÚ OpenData:
    /// https://opendata.chmi.cz/meteorology/climate/now/
    /// Preserves 3-tier corporate proxy fallback, probe station #0, HTTP 404 date fallback,
    /// GEOGR1/GEOGR2 auto-swap, SYNOP station prioritization, and TMA/TMI extremes.
    /// </summary>
    public static class ChmiOpenDataService
    {
        private const string BaseNowUrl = "https://opendata.chmi.cz/meteorology/climate/now/";
        private const string ExternalProxyProbeUrl = "https://api.open-meteo.com/";

        private static readonly object _transportLock = new object();
        private static readonly object _obsMemCacheLock = new object();
        private static readonly Dictionary<CzechWeatherParameter, (DateTime SavedUtc, List<ChmiStationObservation> Data)> _obsMemoryCache = new();
        private static readonly TimeSpan ObsMemoryCacheTtl = TimeSpan.FromMinutes(10);
        private const string MissingStationSentinel = "__CHMI_404_MISSING__";
        private static List<HttpTransportChannel> _transports;
        private static HttpTransportChannel _activeTransport;

        public static string LastErrorSummary { get; private set; }
        public static string LastTransportUsed { get; private set; }

        private class StationMeta
        {
            public string Wsi;
            public string Name;
            public double Latitude;
            public double Longitude;
            public double Elevation;
            public string RegionCode;
            public bool IsSynop;
        }

        private class HourBucket
        {
            public double TempSum;
            public int TempCnt;
            public double TempMax = double.MinValue;
            public double TempMin = double.MaxValue;
            public double RhSum;
            public int RhCnt;
            public double WindSum;
            public int WindCnt;
            public double GustMax = double.MinValue;
            public double PrecipSum;
            public int PrecipCnt;
            public double? SnowVal;
            public double RadSum;
            public int RadCnt;
        }

        private static List<HttpTransportChannel> GetTransports()
        {
            lock (_transportLock)
            {
                if (_transports != null)
                    return _transports;

                _transports = HttpNetworkHelper.BuildCorporateProxyTransports(
                    BaseNowUrl,
                    ExternalProxyProbeUrl,
                    TimeSpan.FromSeconds(30),
                    "application/json, text/html;q=0.9, */*;q=0.8");
                _activeTransport = _transports[0];
                return _transports;
            }
        }

        private static List<HttpTransportChannel> GetOrderedTransports()
        {
            var all = GetTransports();
            var active = _activeTransport;
            var ordered = new List<HttpTransportChannel>(all.Count);
            if (active != null)
                ordered.Add(active);
            for (int i = 0; i < all.Count; i++)
            {
                if (all[i] != active)
                    ordered.Add(all[i]);
            }
            return ordered;
        }

        private static async Task<string> GetStringWithFallbackAsync(
            string url,
            bool allowTransportFallback,
            CancellationToken ct,
            List<string> errorNotes)
        {
            var candidates = allowTransportFallback
                ? GetOrderedTransports()
                : new List<HttpTransportChannel> { GetOrderedTransports()[0] };

            for (int i = 0; i < candidates.Count; i++)
            {
                var ch = candidates[i];
                int maxAttempts = allowTransportFallback ? 1 : 2;
                for (int attempt = 1; attempt <= maxAttempts; attempt++)
                {
                    try
                    {
                        using (var resp = await ch.Client.GetAsync(url, ct).ConfigureAwait(false))
                        {
                            if (resp.IsSuccessStatusCode)
                            {
                                string body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                                if (!string.IsNullOrEmpty(body))
                                {
                                    _activeTransport = ch;
                                    LastTransportUsed = ch.Name;
                                    return body;
                                }
                                errorNotes?.Add(ch.Name + " -> prázdná odpověď");
                            }
                            else
                            {
                                int code = (int)resp.StatusCode;
                                errorNotes?.Add(ch.Name + " -> HTTP " + code + " " + resp.StatusCode);

                                // 404 on a specific date file is not a transport error
                                if (code == 404)
                                {
                                    _activeTransport = ch;
                                    LastTransportUsed = ch.Name;
                                    return null;
                                }
                            }
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        if (ct.IsCancellationRequested)
                            throw;
                        errorNotes?.Add(ch.Name + " -> timeout (30 s)");
                    }
                    catch (Exception ex)
                    {
                        errorNotes?.Add(ch.Name + " -> " + HttpNetworkHelper.FormatDetailedError(ex));
                    }

                    if (attempt < maxAttempts)
                        await Task.Delay(350, ct).ConfigureAwait(false);
                }
            }
            return null;
        }

        public static bool IsParameterSupported(CzechWeatherParameter param)
        {
            return CzechData.IsChmiStationSupported(param);
        }

        public static ChmiStationObservation FindNearestStation(List<ChmiStationObservation> stations, double lat, double lon, double maxKm, out double distKm)
        {
            distKm = double.MaxValue;
            if (stations == null || stations.Count == 0) return null;

            ChmiStationObservation best = null;
            foreach (var st in stations)
            {
                double dLatKm = (st.Latitude - lat) * 111.1;
                double dLonKm = (st.Longitude - lon) * 111.1 * Math.Cos(lat * Math.PI / 180.0);
                double km = Math.Sqrt(dLatKm * dLatKm + dLonKm * dLonKm);
                if (km < distKm && km <= maxKm)
                {
                    distKm = km;
                    best = st;
                }
            }
            return best;
        }

        public static async Task<List<ChmiStationObservation>> FetchObservationsAsync(
            CzechWeatherParameter parameter,
            Action<string> log = null,
            CancellationToken ct = default,
            bool forceRefresh = false)
        {
            var results = new List<ChmiStationObservation>();
            if (!IsParameterSupported(parameter))
            {
                log?.Invoke("Stanice ČHMÚ: zvolený parametr není přímo měřen přízemní sítí stanic.");
                return results;
            }

            if (!forceRefresh)
            {
                lock (_obsMemCacheLock)
                {
                    if (_obsMemoryCache.TryGetValue(parameter, out var memHit) &&
                        (DateTime.UtcNow - memHit.SavedUtc) <= ObsMemoryCacheTtl)
                    {
                        if (string.IsNullOrWhiteSpace(LastTransportUsed))
                            LastTransportUsed = "cache";
                        return new List<ChmiStationObservation>(memHit.Data);
                    }
                }
            }

            LastErrorSummary = null;
            var metaErrors = new List<string>();
            List<StationMeta> stations = await LoadRepresentativeStationsAsync(ct, metaErrors).ConfigureAwait(false);
            if (stations == null || stations.Count == 0)
            {
                string detail = metaErrors.Count > 0 ? string.Join(" | ", metaErrors.Take(4).ToArray()) : "neznámá chyba sítě";
                LastErrorSummary = detail;
                string msg = "Stanice ČHMÚ: nepodařilo se načíst metadata z opendata.chmi.cz (" + detail + ").";
                AppLogger.Warn(msg);
                log?.Invoke(msg);
                return results;
            }

            string utcToday = DateTime.UtcNow.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
            string utcYesterday = DateTime.UtcNow.AddDays(-1).ToString("yyyyMMdd", CultureInfo.InvariantCulture);
            TimeSpan obsTtl = TimeSpan.FromMinutes(10);

            var stationErrors = new List<string>();
            var lockObj = new object();
            int downloadedStations = 0;

            // Probe station #0 with full transport fallback even if metadata came from 24h DiskCache
            if (stations.Count > 0)
            {
                var firstMeta = stations[0];
                try
                {
                    string firstJson = await FetchStationJsonAsync(firstMeta.Wsi, utcToday, obsTtl, forceRefresh, true, ct, stationErrors).ConfigureAwait(false);
                    if (string.IsNullOrEmpty(firstJson))
                        firstJson = await FetchStationJsonAsync(firstMeta.Wsi, utcYesterday, obsTtl, forceRefresh, true, ct, stationErrors).ConfigureAwait(false);
                    if (!string.IsNullOrEmpty(firstJson))
                    {
                        Interlocked.Increment(ref downloadedStations);
                        var firstObs = ParseStationObservation(firstMeta, firstJson, parameter);
                        if (firstObs != null && (firstObs.CurrentValue.HasValue || firstObs.HourlyValues.Count > 0))
                            results.Add(firstObs);
                    }
                }
                catch (Exception ex)
                {
                    stationErrors.Add(firstMeta.Wsi + ": " + HttpNetworkHelper.FormatDetailedError(ex));
                }
            }

            var sem = new SemaphoreSlim(6);
            var tasks = new List<Task>();

            for (int idx = 1; idx < stations.Count; idx++)
            {
                var meta = stations[idx];
                tasks.Add(Task.Run(async () =>
                {
                    await sem.WaitAsync(ct).ConfigureAwait(false);
                    try
                    {
                        var localErrs = new List<string>();
                        string json = await FetchStationJsonAsync(meta.Wsi, utcToday, obsTtl, forceRefresh, false, ct, localErrs).ConfigureAwait(false);
                        if (string.IsNullOrEmpty(json))
                            json = await FetchStationJsonAsync(meta.Wsi, utcYesterday, obsTtl, forceRefresh, false, ct, localErrs).ConfigureAwait(false);
                        if (string.IsNullOrEmpty(json))
                        {
                            if (localErrs.Count > 0)
                            {
                                lock (lockObj)
                                {
                                    if (stationErrors.Count < 4)
                                        stationErrors.Add(meta.Name + ": " + localErrs[0]);
                                }
                            }
                            return;
                        }

                        Interlocked.Increment(ref downloadedStations);
                        var obs = ParseStationObservation(meta, json, parameter);
                        if (obs != null && (obs.CurrentValue.HasValue || obs.HourlyValues.Count > 0))
                        {
                            lock (lockObj)
                            {
                                results.Add(obs);
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        lock (lockObj)
                        {
                            if (stationErrors.Count < 4)
                                stationErrors.Add(meta.Name + ": " + HttpNetworkHelper.FormatDetailedError(ex));
                        }
                    }
                    finally
                    {
                        sem.Release();
                    }
                }, ct));
            }

            await Task.WhenAll(tasks).ConfigureAwait(false);
            results.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));

            if (results.Count == 0 && downloadedStations > 0)
            {
                // Stations downloaded cleanly, just no sensor values reported for this metric (e.g. Snowfall when ground is snow-free)
                lock (_obsMemCacheLock)
                {
                    _obsMemoryCache[parameter] = (DateTime.UtcNow, new List<ChmiStationObservation>());
                }
                log?.Invoke("ČHMÚ OpenData: pro parametr '" + CzechData.GetParameterInfo(parameter).DisplayName + "' nejsou v aktuálních 10min datech aktivní měření (0/" + downloadedStations + " stanic).");
            }
            else if (results.Count == 0 && stationErrors.Count > 0)
            {
                LastErrorSummary = string.Join(" | ", stationErrors.ToArray());
                string errMsg = "ČHMÚ OpenData: 0 stanic — chyba připojení (" + LastErrorSummary + ").";
                AppLogger.Warn(errMsg);
                log?.Invoke(errMsg);
            }
            else
            {
                if (string.IsNullOrWhiteSpace(LastTransportUsed))
                    LastTransportUsed = "cache";
                lock (_obsMemCacheLock)
                {
                    _obsMemoryCache[parameter] = (DateTime.UtcNow, new List<ChmiStationObservation>(results));
                }
                if (log != null)
                {
                    string via = string.IsNullOrEmpty(LastTransportUsed) ? "" : (" [" + LastTransportUsed + "]");
                    log("ČHMÚ OpenData: načtena aktuální měření z " + results.Count + " stanic ČR" + via + ".");
                }
            }
            return results;
        }

        private static async Task<string> FetchStationJsonAsync(
            string wsi,
            string yyyymmdd,
            TimeSpan ttl,
            bool forceRefresh,
            bool allowTransportFallback,
            CancellationToken ct,
            List<string> errorNotes)
        {
            string url = BaseNowUrl + "data/10m-" + wsi + "-" + yyyymmdd + ".json";
            if (!forceRefresh)
            {
                string cached = DiskCache.TryGet(url, ttl);
                if (cached == MissingStationSentinel)
                    return null;
                if (!string.IsNullOrEmpty(cached))
                    return cached;
            }

            int errCountBefore = errorNotes?.Count ?? 0;
            string json = await GetStringWithFallbackAsync(url, allowTransportFallback, ct, errorNotes).ConfigureAwait(false);
            if (!string.IsNullOrEmpty(json))
            {
                DiskCache.Put(url, json);
                return json;
            }

            // Cache HTTP 404 station misses for 10 min so missing non-SYNOP files aren't re-fetched on every switch
            if (errorNotes != null && errorNotes.Count > errCountBefore &&
                errorNotes[errorNotes.Count - 1].Contains("HTTP 404", StringComparison.Ordinal))
            {
                DiskCache.Put(url, MissingStationSentinel);
                return null;
            }

            string stale = DiskCache.TryGetStale(url, out _);
            return stale == MissingStationSentinel ? null : stale;
        }

        private static async Task<List<StationMeta>> LoadRepresentativeStationsAsync(CancellationToken ct, List<string> errorNotes)
        {
            string metaUrl = BaseNowUrl + "metadata/";
            string metaCacheKey = metaUrl + "meta1_resolved_v1";
            string metaJson = DiskCache.TryGet(metaCacheKey, TimeSpan.FromHours(24));

            if (string.IsNullOrEmpty(metaJson))
            {
                string fileName = null;
                string indexHtml = await GetStringWithFallbackAsync(metaUrl, true, ct, errorNotes).ConfigureAwait(false);
                if (!string.IsNullOrEmpty(indexHtml))
                {
                    var matches = Regex.Matches(indexHtml, @"meta1-[0-9]{8}\.json", RegexOptions.IgnoreCase);
                    if (matches.Count > 0)
                    {
                        string newest = null;
                        foreach (Match m in matches)
                        {
                            if (newest == null || string.CompareOrdinal(m.Value, newest) > 0)
                                newest = m.Value;
                        }
                        fileName = newest;
                    }
                }

                var candidates = new List<string>();
                if (!string.IsNullOrEmpty(fileName))
                    candidates.Add(metaUrl + fileName);
                candidates.Add(metaUrl + "meta1-" + DateTime.UtcNow.ToString("yyyyMMdd", CultureInfo.InvariantCulture) + ".json");
                candidates.Add(metaUrl + "meta1-" + DateTime.UtcNow.AddDays(-1).ToString("yyyyMMdd", CultureInfo.InvariantCulture) + ".json");

                foreach (string cu in candidates)
                {
                    string body = await GetStringWithFallbackAsync(cu, true, ct, errorNotes).ConfigureAwait(false);
                    if (!string.IsNullOrEmpty(body))
                    {
                        metaJson = body;
                        DiskCache.Put(metaCacheKey, metaJson);
                        break;
                    }
                }

                if (string.IsNullOrEmpty(metaJson))
                {
                    metaJson = DiskCache.TryGetStale(metaCacheKey, out _);
                }
            }

            if (string.IsNullOrEmpty(metaJson))
                return null;

            return ParseAndSelectStations(metaJson);
        }

        public static List<ChmiStationObservation> ParseStationsForTest(string metaJson, string sampleObsJson, CzechWeatherParameter param)
        {
            var metas = ParseAndSelectStations(metaJson);
            var list = new List<ChmiStationObservation>();
            if (metas == null) return list;
            foreach (var m in metas)
            {
                var obs = ParseStationObservation(m, sampleObsJson, param);
                if (obs != null) list.Add(obs);
            }
            return list;
        }

        private static List<StationMeta> ParseAndSelectStations(string metaJson)
        {
            using var doc = JsonDocument.Parse(metaJson);
            if (!TryExtractHeaderAndValues(doc.RootElement, out string headerStr, out JsonElement rows))
                return null;

            string[] cols = headerStr.Split(',');
            int idxWsi = FindCol(cols, "WSI");
            int idxName = FindCol(cols, "FULL_NAME", "NAME", "STATION_NAME");
            int idxG1 = FindCol(cols, "GEOGR1");
            int idxG2 = FindCol(cols, "GEOGR2");
            int idxElev = FindCol(cols, "ELEVATION", "ALTI");

            if (idxWsi < 0 || idxG1 < 0 || idxG2 < 0)
                return null;

            int minRequired = Math.Max(idxWsi, Math.Max(idxG1, idxG2));
            var byWsi = new Dictionary<string, StationMeta>(StringComparer.OrdinalIgnoreCase);

            foreach (JsonElement r in rows.EnumerateArray())
            {
                if (r.ValueKind != JsonValueKind.Array || r.GetArrayLength() <= minRequired)
                    continue;

                string wsi = GetElemString(r[idxWsi]);
                if (string.IsNullOrWhiteSpace(wsi)) continue;

                double? g1Opt = HttpNetworkHelper.GetNullableDouble(r[idxG1]);
                double? g2Opt = HttpNetworkHelper.GetNullableDouble(r[idxG2]);
                if (!g1Opt.HasValue || !g2Opt.HasValue)
                    continue;

                double g1 = g1Opt.Value;
                double g2 = g2Opt.Value;

                // Auto-detect Czechia latitude (48.0..51.5) vs longitude (11.5..19.5)
                double lat, lon;
                if (g1 >= 48.0 && g1 <= 51.5 && g2 >= 11.5 && g2 <= 19.5)
                {
                    lat = g1; lon = g2;
                }
                else if (g2 >= 48.0 && g2 <= 51.5 && g1 >= 11.5 && g1 <= 19.5)
                {
                    lat = g2; lon = g1;
                }
                else
                {
                    continue;
                }

                string name = (idxName >= 0 && idxName < r.GetArrayLength())
                    ? (GetElemString(r[idxName]) ?? wsi)
                    : wsi;
                double elev = 0;
                if (idxElev >= 0 && idxElev < r.GetArrayLength())
                    elev = HttpNetworkHelper.GetNullableDouble(r[idxElev]) ?? 0.0;

                string reg = CzechData.FindRegionCode(lat, lon);
                if (string.IsNullOrEmpty(reg)) continue;

                byWsi[wsi.Trim()] = new StationMeta
                {
                    Wsi = wsi.Trim(),
                    Name = name.Trim(),
                    Latitude = lat,
                    Longitude = lon,
                    Elevation = elev,
                    RegionCode = reg,
                    IsSynop = wsi.StartsWith("0-20000-0-11", StringComparison.OrdinalIgnoreCase)
                };
            }

            // Prioritize WMO SYNOP stations (0-20000-0-11xxx), then fill regional gaps with >= 0.22 deg spacing (up to 34 stations)
            var all = new List<StationMeta>(byWsi.Values);
            all.Sort((a, b) =>
            {
                if (a.IsSynop != b.IsSynop) return a.IsSynop ? -1 : 1;
                return string.Compare(a.Wsi, b.Wsi, StringComparison.OrdinalIgnoreCase);
            });

            var selected = new List<StationMeta>();
            foreach (var cand in all)
            {
                if (selected.Count >= 34) break;
                bool tooClose = false;
                foreach (var ex in selected)
                {
                    double dLat = cand.Latitude - ex.Latitude;
                    double dLon = (cand.Longitude - ex.Longitude) * 0.65;
                    if (dLat * dLat + dLon * dLon < 0.22 * 0.22)
                    {
                        tooClose = true;
                        break;
                    }
                }
                if (!tooClose)
                    selected.Add(cand);
            }

            return selected;
        }

        private static ChmiStationObservation ParseStationObservation(StationMeta meta, string json, CzechWeatherParameter param)
        {
            using var doc = JsonDocument.Parse(json);
            if (!TryExtractHeaderAndValues(doc.RootElement, out string headerStr, out JsonElement rows))
                return null;

            string[] cols = headerStr.Split(',');
            int idxElem = FindCol(cols, "ELEMENT");
            int idxDt = FindCol(cols, "DT");
            int idxVal = FindCol(cols, "VAL");
            if (idxElem < 0 || idxDt < 0 || idxVal < 0)
                return null;

            int minRequired = Math.Max(idxElem, Math.Max(idxDt, idxVal));
            var buckets = new SortedDictionary<string, HourBucket>(StringComparer.Ordinal);
            DateTime latestLocal = DateTime.MinValue;
            DateTime latestTempDt = DateTime.MinValue, latestRhDt = DateTime.MinValue, latestWindDt = DateTime.MinValue, latestGustDt = DateTime.MinValue, latestSceDt = DateTime.MinValue, latestRadDt = DateTime.MinValue;
            double? lastT = null, lastH = null, lastF = null, lastFmax = null, lastSce = null, lastRad = null;
            var recentPrecipByDt = new SortedDictionary<DateTime, double>();
            var t10m = new SortedDictionary<DateTime, double>();
            var h10m = new SortedDictionary<DateTime, double>();
            var f10m = new SortedDictionary<DateTime, double>();
            var fmax10m = new SortedDictionary<DateTime, double>();
            var sce10m = new SortedDictionary<DateTime, double>();
            var rglb10m = new SortedDictionary<DateTime, double>();
            double? tmaMax = null; DateTime? tmaAt = null;
            double? tmiMin = null; DateTime? tmiAt = null;

            foreach (JsonElement r in rows.EnumerateArray())
            {
                if (r.ValueKind != JsonValueKind.Array || r.GetArrayLength() <= minRequired)
                    continue;
                if (r[idxVal].ValueKind == JsonValueKind.Null) continue;

                string elem = GetElemString(r[idxElem]);
                string dtStr = GetElemString(r[idxDt]);
                double? valOpt = HttpNetworkHelper.GetNullableDouble(r[idxVal]);
                if (string.IsNullOrEmpty(elem) || string.IsNullOrEmpty(dtStr) || !valOpt.HasValue)
                    continue;

                double val = valOpt.Value;
                DateTime dtParsed;
                if (!DateTime.TryParse(dtStr, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out dtParsed))
                    continue;
                DateTime localDt = dtParsed.ToLocalTime();

                string hourKey = new DateTime(localDt.Year, localDt.Month, localDt.Day, localDt.Hour, 0, 0)
                    .ToString("yyyy-MM-ddTHH:00", CultureInfo.InvariantCulture);
                if (!buckets.TryGetValue(hourKey, out HourBucket hb))
                {
                    hb = new HourBucket();
                    buckets[hourKey] = hb;
                }

                switch (elem.Trim().ToUpperInvariant())
                {
                    case "T":
                        hb.TempSum += val; hb.TempCnt++;
                        if (val > hb.TempMax) hb.TempMax = val;
                        if (val < hb.TempMin) hb.TempMin = val;
                        t10m[localDt] = val;
                        if (localDt >= latestTempDt) { latestTempDt = localDt; lastT = val; }
                        if (localDt > latestLocal) latestLocal = localDt;
                        break;
                    case "TMA":
                        if (val > hb.TempMax) hb.TempMax = val;
                        if (!tmaMax.HasValue || val > tmaMax.Value) { tmaMax = val; tmaAt = localDt; }
                        break;
                    case "TMI":
                        if (val < hb.TempMin) hb.TempMin = val;
                        if (!tmiMin.HasValue || val < tmiMin.Value) { tmiMin = val; tmiAt = localDt; }
                        break;
                    case "H":
                        hb.RhSum += val; hb.RhCnt++;
                        h10m[localDt] = val;
                        if (localDt >= latestRhDt) { latestRhDt = localDt; lastH = val; }
                        break;
                    case "F":
                    case "FPRUM":
                        hb.WindSum += val; hb.WindCnt++;
                        f10m[localDt] = val;
                        if (localDt >= latestWindDt) { latestWindDt = localDt; lastF = val; }
                        if (localDt > latestLocal) latestLocal = localDt;
                        break;
                    case "FMAX":
                        if (val > hb.GustMax) hb.GustMax = val;
                        fmax10m[localDt] = val;
                        if (localDt >= latestGustDt) { latestGustDt = localDt; lastFmax = val; }
                        break;
                    case "SRA10M":
                        hb.PrecipSum += val; hb.PrecipCnt++;
                        recentPrecipByDt[localDt] = val;
                        if (localDt > latestLocal) latestLocal = localDt;
                        break;
                    case "SCE":
                    case "SVH":
                        hb.SnowVal = val;
                        sce10m[localDt] = val;
                        if (localDt >= latestSceDt) { latestSceDt = localDt; lastSce = val; }
                        break;
                    case "RGLB10":
                        hb.RadSum += val; hb.RadCnt++;
                        rglb10m[localDt] = val;
                        if (localDt >= latestRadDt) { latestRadDt = localDt; lastRad = val; }
                        break;
                }
            }

            if (latestLocal == DateTime.MinValue)
                return null;

            DateTime displayObsDt = latestTempDt != DateTime.MinValue ? latestTempDt : latestLocal;

            var obs = new ChmiStationObservation
            {
                Wsi = meta.Wsi,
                Name = meta.Name,
                RegionCode = meta.RegionCode,
                Latitude = meta.Latitude,
                Longitude = meta.Longitude,
                Elevation = meta.Elevation,
                ObservedAtLocal = displayObsDt,
                CurrentTempC = lastT.HasValue ? (double?)Math.Round(lastT.Value, 1) : null
            };

            bool prevWet = false;
            foreach (var kv in buckets)
            {
                double? hVal = EvaluateHourBucket(kv.Value, param, ref prevWet);
                if (hVal.HasValue)
                    obs.HourlyValues[kv.Key] = Math.Round(hVal.Value, 2);
            }

            switch (param)
            {
                case CzechWeatherParameter.Temperature2mMax:
                case CzechWeatherParameter.Temperature2mMin:
                    foreach (var kv in t10m)
                        obs.RecentSeries.Add(new KeyValuePair<DateTime, double>(kv.Key, Math.Round(kv.Value, 1)));
                    break;
                case CzechWeatherParameter.DewPoint2m:
                    foreach (var kv in t10m)
                    {
                        if (h10m.TryGetValue(kv.Key, out double rhVal))
                            obs.RecentSeries.Add(new KeyValuePair<DateTime, double>(kv.Key, Math.Round(ZeroIsothermPhysics.ComputeDewPointC(kv.Value, rhVal), 1)));
                    }
                    break;
                case CzechWeatherParameter.WindSpeed10m:
                    foreach (var kv in f10m)
                        obs.RecentSeries.Add(new KeyValuePair<DateTime, double>(kv.Key, Math.Round(kv.Value, 1)));
                    break;
                case CzechWeatherParameter.WindGusts10m:
                    foreach (var kv in (fmax10m.Count > 0 ? fmax10m : f10m))
                        obs.RecentSeries.Add(new KeyValuePair<DateTime, double>(kv.Key, Math.Round(kv.Value, 1)));
                    break;
                case CzechWeatherParameter.TotalPrecipitation:
                    foreach (var kv in recentPrecipByDt)
                        obs.RecentSeries.Add(new KeyValuePair<DateTime, double>(kv.Key, Math.Round(kv.Value, 1)));
                    break;
                case CzechWeatherParameter.Snowfall:
                    foreach (var kv in sce10m)
                        obs.RecentSeries.Add(new KeyValuePair<DateTime, double>(kv.Key, Math.Round(kv.Value, 1)));
                    break;
                case CzechWeatherParameter.UtciMax:
                case CzechWeatherParameter.UtciMin:
                    foreach (var kv in t10m)
                    {
                        if (h10m.TryGetValue(kv.Key, out double rhVal) && f10m.TryGetValue(kv.Key, out double wVal))
                        {
                            rglb10m.TryGetValue(kv.Key, out double radVal);
                            obs.RecentSeries.Add(new KeyValuePair<DateTime, double>(
                                kv.Key, Math.Round(UtciCalculator.Compute(kv.Value, rhVal, wVal * 3.6, radVal), 1)));
                        }
                    }
                    break;
                case CzechWeatherParameter.WinterRoadIndex:
                    int wet10m = 0;
                    foreach (var kv in t10m)
                    {
                        double? tdVal = h10m.TryGetValue(kv.Key, out double rhVal)
                            ? (double?)ZeroIsothermPhysics.ComputeDewPointC(kv.Value, rhVal)
                            : null;
                        recentPrecipByDt.TryGetValue(kv.Key, out double p10);
                        int cat = WinterRoadCalculator.ClassifyHour(kv.Value, tdVal, p10, null, null, null, null, wet10m > 0);
                        obs.RecentSeries.Add(new KeyValuePair<DateTime, double>(kv.Key, cat));
                        if (p10 >= 0.05) wet10m = 18;
                        else if (wet10m > 0) wet10m--;
                    }
                    break;
            }

            if (obs.RecentSeries.Count > 0)
            {
                double minV = double.MaxValue, maxV = double.MinValue;
                DateTime minAt = DateTime.MinValue, maxAt = DateTime.MinValue;
                foreach (var pt in obs.RecentSeries)
                {
                    if (pt.Value < minV) { minV = pt.Value; minAt = pt.Key; }
                    if (pt.Value > maxV) { maxV = pt.Value; maxAt = pt.Key; }
                }
                obs.ObservedMin = minV;
                obs.ObservedMinAtLocal = minAt;
                obs.ObservedMax = maxV;
                obs.ObservedMaxAtLocal = maxAt;
            }

            if (param == CzechWeatherParameter.Temperature2mMax || param == CzechWeatherParameter.Temperature2mMin)
            {
                if (tmaMax.HasValue && (!obs.ObservedMax.HasValue || tmaMax.Value >= obs.ObservedMax.Value))
                {
                    obs.ObservedMax = Math.Round(tmaMax.Value, 1);
                    obs.ObservedMaxAtLocal = tmaAt;
                }
                if (tmiMin.HasValue && (!obs.ObservedMin.HasValue || tmiMin.Value <= obs.ObservedMin.Value))
                {
                    obs.ObservedMin = Math.Round(tmiMin.Value, 1);
                    obs.ObservedMinAtLocal = tmiAt;
                }
            }

            double precipLast1h = 0.0;
            bool anyPrecip1h = false;
            foreach (var pk in recentPrecipByDt)
            {
                if ((displayObsDt - pk.Key).TotalMinutes <= 60.0 && (displayObsDt - pk.Key).TotalMinutes >= -5.0)
                {
                    precipLast1h += pk.Value;
                    anyPrecip1h = true;
                }
            }

            switch (param)
            {
                case CzechWeatherParameter.Temperature2mMax:
                case CzechWeatherParameter.Temperature2mMin:
                    obs.CurrentValue = lastT;
                    break;
                case CzechWeatherParameter.DewPoint2m:
                    if (lastT.HasValue && lastH.HasValue)
                        obs.CurrentValue = Math.Round(ZeroIsothermPhysics.ComputeDewPointC(lastT.Value, lastH.Value), 1);
                    break;
                case CzechWeatherParameter.WindSpeed10m:
                    obs.CurrentValue = lastF; // m/s
                    break;
                case CzechWeatherParameter.WindGusts10m:
                    obs.CurrentValue = lastFmax ?? lastF; // m/s
                    break;
                case CzechWeatherParameter.TotalPrecipitation:
                    obs.CurrentValue = anyPrecip1h ? (double?)Math.Round(precipLast1h, 1) : null;
                    break;
                case CzechWeatherParameter.Snowfall:
                    obs.CurrentValue = lastSce;
                    break;
                case CzechWeatherParameter.UtciMax:
                case CzechWeatherParameter.UtciMin:
                    if (lastT.HasValue && lastH.HasValue && lastF.HasValue)
                        obs.CurrentValue = Math.Round(UtciCalculator.Compute(lastT.Value, lastH.Value, lastF.Value * 3.6, lastRad ?? 0.0), 1);
                    break;
                case CzechWeatherParameter.WinterRoadIndex:
                    if (lastT.HasValue)
                    {
                        double? td = lastH.HasValue ? (double?)ZeroIsothermPhysics.ComputeDewPointC(lastT.Value, lastH.Value) : null;
                        obs.CurrentValue = WinterRoadCalculator.ClassifyHour(lastT, td, precipLast1h, null, null, null, null, precipLast1h > 0.05 || prevWet);
                    }
                    break;
            }

            return obs;
        }

        private static double? EvaluateHourBucket(HourBucket b, CzechWeatherParameter param, ref bool prevWet)
        {
            double? tMean = b.TempCnt > 0 ? (double?)(b.TempSum / b.TempCnt) : null;
            double? rhMean = b.RhCnt > 0 ? (double?)(b.RhSum / b.RhCnt) : null;
            double? fMean = b.WindCnt > 0 ? (double?)(b.WindSum / b.WindCnt) : null;
            double? prSum = b.PrecipCnt > 0 ? (double?)b.PrecipSum : null;

            if (prSum.HasValue && prSum.Value >= 0.1)
                prevWet = true;

            switch (param)
            {
                case CzechWeatherParameter.Temperature2mMax:
                    return b.TempMax > double.MinValue / 2 ? (double?)b.TempMax : tMean;
                case CzechWeatherParameter.Temperature2mMin:
                    return b.TempMin < double.MaxValue / 2 ? (double?)b.TempMin : tMean;
                case CzechWeatherParameter.DewPoint2m:
                    if (tMean.HasValue && rhMean.HasValue)
                        return ZeroIsothermPhysics.ComputeDewPointC(tMean.Value, rhMean.Value);
                    return null;
                case CzechWeatherParameter.WindSpeed10m:
                    return fMean;
                case CzechWeatherParameter.WindGusts10m:
                    return b.GustMax > double.MinValue / 2 ? (double?)b.GustMax : fMean;
                case CzechWeatherParameter.TotalPrecipitation:
                    return prSum;
                case CzechWeatherParameter.Snowfall:
                    return b.SnowVal;
                case CzechWeatherParameter.UtciMax:
                case CzechWeatherParameter.UtciMin:
                    if (tMean.HasValue && rhMean.HasValue && fMean.HasValue)
                    {
                        double rad = b.RadCnt > 0 ? (b.RadSum / b.RadCnt) : 0.0;
                        return UtciCalculator.Compute(tMean.Value, rhMean.Value, fMean.Value * 3.6, rad);
                    }
                    return null;
                case CzechWeatherParameter.WinterRoadIndex:
                    if (tMean.HasValue)
                    {
                        double? td = rhMean.HasValue ? (double?)ZeroIsothermPhysics.ComputeDewPointC(tMean.Value, rhMean.Value) : null;
                        int cat = WinterRoadCalculator.ClassifyHour(tMean, td, prSum, null, null, null, null, prevWet);
                        if (!(prSum.HasValue && prSum.Value >= 0.1) && tMean.Value > 3.0)
                            prevWet = false;
                        return cat;
                    }
                    return null;
                default:
                    return null;
            }
        }

        private static bool TryExtractHeaderAndValues(JsonElement root, out string headerStr, out JsonElement rows)
        {
            headerStr = null;
            rows = default;
            if (!HttpNetworkHelper.TryGetProperty(root, "data", out JsonElement d1) || d1.ValueKind != JsonValueKind.Object)
                return false;

            JsonElement d2 = (HttpNetworkHelper.TryGetProperty(d1, "data", out JsonElement nested) && nested.ValueKind == JsonValueKind.Object)
                ? nested
                : d1;

            headerStr = HttpNetworkHelper.GetString(d2, "header");
            if (string.IsNullOrEmpty(headerStr))
                return false;
            if (!HttpNetworkHelper.TryGetProperty(d2, "values", out rows) || rows.ValueKind != JsonValueKind.Array)
                return false;

            return true;
        }

        private static string GetElemString(JsonElement el)
        {
            if (el.ValueKind == JsonValueKind.Null || el.ValueKind == JsonValueKind.Undefined)
                return null;
            return el.ValueKind == JsonValueKind.String ? el.GetString() : el.ToString();
        }

        private static int FindCol(string[] cols, params string[] names)
        {
            for (int i = 0; i < cols.Length; i++)
            {
                string c = cols[i].Trim();
                foreach (string n in names)
                {
                    if (string.Equals(c, n, StringComparison.OrdinalIgnoreCase))
                        return i;
                }
            }
            return -1;
        }
    }
}

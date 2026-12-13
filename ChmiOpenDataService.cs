using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace MeteoSrazky
{
    /// <summary>
    /// Downloads and parses real-time 10-minute observations from ČHMÚ OpenData:
    /// https://opendata.chmi.cz/meteorology/climate/now/
    /// </summary>
    public static class ChmiOpenDataService
    {
        private const string BaseNowUrl = "https://opendata.chmi.cz/meteorology/climate/now/";
        private const string ExternalProxyProbeUrl = "https://api.open-meteo.com/";

        private sealed class TransportChannel
        {
            public string Name;
            public HttpClient Client;
        }

        private static readonly object _transportLock = new object();
        private static List<TransportChannel> _transports;
        private static TransportChannel _activeTransport;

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

        private static HttpClient BuildHttpClient(bool useProxy, IWebProxy explicitProxy)
        {
            try
            {
                ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
                if (ServicePointManager.DefaultConnectionLimit < 16)
                    ServicePointManager.DefaultConnectionLimit = 16;
                ServicePointManager.Expect100Continue = false;
            }
            catch { }

            var handler = new HttpClientHandler
            {
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
                UseProxy = useProxy
            };

            if (useProxy)
            {
                try { handler.UseDefaultCredentials = true; } catch { }
                if (explicitProxy != null)
                {
                    handler.Proxy = explicitProxy;
                }
                else
                {
                    try
                    {
                        IWebProxy sysProxy = WebRequest.GetSystemWebProxy();
                        if (sysProxy != null)
                        {
                            sysProxy.Credentials = CredentialCache.DefaultNetworkCredentials;
                            handler.Proxy = sysProxy;
                        }
                    }
                    catch { }
                }
            }

            var c = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30) };
            c.DefaultRequestHeaders.UserAgent.ParseAdd("MeteoBarbuchaCZ/" + UpdateService.CurrentVersion);
            c.DefaultRequestHeaders.Accept.ParseAdd("application/json, text/html;q=0.9, */*;q=0.8");
            return c;
        }

        private static List<TransportChannel> GetTransports()
        {
            lock (_transportLock)
            {
                if (_transports != null)
                    return _transports;

                var list = new List<TransportChannel>();

                // 1) Standard system proxy with Windows NTLM/Kerberos DefaultNetworkCredentials
                string sysProxyDesc = "systémová proxy";
                Uri chmiProxyUri = null;
                Uri externalProxyUri = null;
                try
                {
                    IWebProxy sysProxy = WebRequest.GetSystemWebProxy();
                    if (sysProxy != null)
                    {
                        Uri chmiUri = new Uri(BaseNowUrl);
                        Uri extUri = new Uri(ExternalProxyProbeUrl);
                        if (!sysProxy.IsBypassed(chmiUri))
                            chmiProxyUri = sysProxy.GetProxy(chmiUri);
                        if (!sysProxy.IsBypassed(extUri))
                            externalProxyUri = sysProxy.GetProxy(extUri);

                        if (chmiProxyUri != null && !string.Equals(chmiProxyUri.Host, chmiUri.Host, StringComparison.OrdinalIgnoreCase))
                            sysProxyDesc = "systémová proxy (" + chmiProxyUri.Host + ":" + chmiProxyUri.Port + ")";
                        else
                            sysProxyDesc = "systémové nastavení (přímé)";
                    }
                }
                catch { }

                list.Add(new TransportChannel
                {
                    Name = sysProxyDesc,
                    Client = BuildHttpClient(true, null)
                });

                // 2) If corporate PAC/exceptions bypass *.chmi.cz while external URLs (Open-Meteo) go through a corporate proxy,
                //    route opendata.chmi.cz through that same working corporate proxy.
                if (externalProxyUri != null)
                {
                    Uri extUri = new Uri(ExternalProxyProbeUrl);
                    bool extUsesRealProxy = !string.Equals(externalProxyUri.Host, extUri.Host, StringComparison.OrdinalIgnoreCase);
                    bool sameAsChmi = (chmiProxyUri != null &&
                                       string.Equals(chmiProxyUri.AbsoluteUri, externalProxyUri.AbsoluteUri, StringComparison.OrdinalIgnoreCase));
                    if (extUsesRealProxy && !sameAsChmi)
                    {
                        var forcedProxy = new WebProxy(externalProxyUri, false);
                        forcedProxy.Credentials = CredentialCache.DefaultNetworkCredentials;
                        list.Add(new TransportChannel
                        {
                            Name = "firemní proxy přes externí bránu (" + externalProxyUri.Host + ":" + externalProxyUri.Port + ")",
                            Client = BuildHttpClient(true, forcedProxy)
                        });
                    }
                }

                // 3) Direct connection without proxy (solves corporate proxies that block/hairpin internal opendata.chmi.cz)
                list.Add(new TransportChannel
                {
                    Name = "přímé spojení bez proxy",
                    Client = BuildHttpClient(false, null)
                });

                _transports = list;
                _activeTransport = list[0];
                return _transports;
            }
        }

        private static List<TransportChannel> GetOrderedTransports()
        {
            var all = GetTransports();
            var active = _activeTransport;
            var ordered = new List<TransportChannel>(all.Count);
            if (active != null)
                ordered.Add(active);
            for (int i = 0; i < all.Count; i++)
            {
                if (all[i] != active)
                    ordered.Add(all[i]);
            }
            return ordered;
        }

        private static string FormatExceptionReason(Exception ex)
        {
            if (ex == null) return "neznámá chyba";
            Exception cur = ex;
            while (cur is AggregateException && cur.InnerException != null)
                cur = cur.InnerException;
            if (cur is TaskCanceledException)
                return "vypršel časový limit (timeout)";

            string msg = cur.GetType().Name + ": " + cur.Message;
            if (cur.InnerException != null && !string.IsNullOrWhiteSpace(cur.InnerException.Message))
                msg += " [" + cur.InnerException.GetType().Name + ": " + cur.InnerException.Message + "]";
            return msg;
        }

        private static async Task<string> GetStringWithFallbackAsync(
            string url,
            bool allowTransportFallback,
            CancellationToken ct,
            List<string> errorNotes)
        {
            var candidates = allowTransportFallback
                ? GetOrderedTransports()
                : new List<TransportChannel> { GetOrderedTransports()[0] };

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
                                string body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                                if (!string.IsNullOrEmpty(body))
                                {
                                    _activeTransport = ch;
                                    LastTransportUsed = ch.Name;
                                    return body;
                                }
                                if (errorNotes != null)
                                    errorNotes.Add(ch.Name + " -> prázdná odpověď");
                            }
                            else
                            {
                                int code = (int)resp.StatusCode;
                                if (errorNotes != null)
                                    errorNotes.Add(ch.Name + " -> HTTP " + code + " " + resp.StatusCode);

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
                        if (errorNotes != null)
                            errorNotes.Add(ch.Name + " -> timeout (30 s)");
                    }
                    catch (Exception ex)
                    {
                        if (errorNotes != null)
                            errorNotes.Add(ch.Name + " -> " + FormatExceptionReason(ex));
                    }

                    if (attempt < maxAttempts)
                        await Task.Delay(350, ct).ConfigureAwait(false);
                }
            }
            return null;
        }

        public static bool IsParameterSupported(WeatherParameter param)
        {
            switch (param)
            {
                case WeatherParameter.TotalPrecipitation:
                case WeatherParameter.Snowfall:
                case WeatherParameter.Temperature2mMax:
                case WeatherParameter.Temperature2mMin:
                case WeatherParameter.DewPoint2m:
                case WeatherParameter.WindSpeed10m:
                case WeatherParameter.WindGusts10m:
                case WeatherParameter.UtciMax:
                case WeatherParameter.UtciMin:
                case WeatherParameter.WinterRoadIndex:
                    return true;
                default:
                    return false;
            }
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
            WeatherParameter parameter,
            Action<string> log,
            CancellationToken ct = default(CancellationToken),
            bool forceRefresh = false)
        {
            var results = new List<ChmiStationObservation>();
            if (!IsParameterSupported(parameter))
            {
                if (log != null)
                    log("Stanice ČHMÚ: zvolený parametr není přímo měřen přízemní sítí stanic.");
                return results;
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
                if (log != null)
                    log(msg);
                return results;
            }

            string utcToday = DateTime.UtcNow.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
            string utcYesterday = DateTime.UtcNow.AddDays(-1).ToString("yyyyMMdd", CultureInfo.InvariantCulture);
            TimeSpan obsTtl = TimeSpan.FromMinutes(10);

            var stationErrors = new List<string>();
            var lockObj = new object();

            // Probe the first station with full transport fallback in case metadata came from 24h DiskCache
            // while the network environment changed (e.g. switched to corporate ČHMÚ intranet / proxy).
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
                        var firstObs = ParseStationObservation(firstMeta, firstJson, parameter);
                        if (firstObs != null && (firstObs.CurrentValue.HasValue || firstObs.HourlyValues.Count > 0))
                            results.Add(firstObs);
                    }
                }
                catch (Exception ex)
                {
                    stationErrors.Add(firstMeta.Wsi + ": " + FormatExceptionReason(ex));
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
                                stationErrors.Add(meta.Name + ": " + FormatExceptionReason(ex));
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

            if (results.Count == 0 && stationErrors.Count > 0)
            {
                LastErrorSummary = string.Join(" | ", stationErrors.ToArray());
                string errMsg = "ČHMÚ OpenData: 0 stanic — chyba připojení (" + LastErrorSummary + ").";
                AppLogger.Warn(errMsg);
                if (log != null)
                    log(errMsg);
            }
            else if (log != null)
            {
                string via = string.IsNullOrEmpty(LastTransportUsed) ? "" : (" [" + LastTransportUsed + "]");
                log("ČHMÚ OpenData: načtena aktuální měření z " + results.Count + " stanic ČR" + via + ".");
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
                if (!string.IsNullOrEmpty(cached))
                    return cached;
            }

            string json = await GetStringWithFallbackAsync(url, allowTransportFallback, ct, errorNotes).ConfigureAwait(false);
            if (!string.IsNullOrEmpty(json))
            {
                DiskCache.Put(url, json);
                return json;
            }

            DateTime staleAt;
            return DiskCache.TryGetStale(url, out staleAt);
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
                    var m = Regex.Match(indexHtml, @"meta1-[0-9]{8}\.json", RegexOptions.IgnoreCase);
                    if (m.Success)
                        fileName = m.Value;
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
                    DateTime staleAt;
                    metaJson = DiskCache.TryGetStale(metaCacheKey, out staleAt);
                }
            }

            if (string.IsNullOrEmpty(metaJson))
                return null;

            return ParseAndSelectStations(metaJson);
        }

        public static List<ChmiStationObservation> ParseStationsForTest(string metaJson, string sampleObsJson, WeatherParameter param)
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
            var ser = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
            var root = ser.DeserializeObject(metaJson) as Dictionary<string, object>;
            string headerStr;
            IList rows;
            if (!TryExtractHeaderAndValues(root, out headerStr, out rows))
                return null;

            string[] cols = headerStr.Split(',');
            int idxWsi = FindCol(cols, "WSI");
            int idxName = FindCol(cols, "FULL_NAME", "NAME", "STATION_NAME");
            int idxG1 = FindCol(cols, "GEOGR1");
            int idxG2 = FindCol(cols, "GEOGR2");
            int idxElev = FindCol(cols, "ELEVATION", "ALTI");

            if (idxWsi < 0 || idxG1 < 0 || idxG2 < 0)
                return null;

            var byWsi = new Dictionary<string, StationMeta>(StringComparer.OrdinalIgnoreCase);
            foreach (var rowObj in rows)
            {
                var r = rowObj as IList;
                if (r == null || r.Count <= Math.Max(idxWsi, Math.Max(idxG1, idxG2)))
                    continue;

                string wsi = Convert.ToString(r[idxWsi], CultureInfo.InvariantCulture);
                if (string.IsNullOrWhiteSpace(wsi)) continue;

                double g1, g2;
                if (!TryDouble(r[idxG1], out g1) || !TryDouble(r[idxG2], out g2))
                    continue;

                // Auto-detect Czechia latitude (48.4..51.2) vs longitude (12.0..19.0)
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

                string name = (idxName >= 0 && idxName < r.Count && r[idxName] != null)
                    ? Convert.ToString(r[idxName], CultureInfo.InvariantCulture)
                    : wsi;
                double elev = 0;
                if (idxElev >= 0 && idxElev < r.Count)
                    TryDouble(r[idxElev], out elev);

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

            // Prioritize WMO SYNOP stations (0-20000-0-11xxx), then fill regional gaps with >= 0.24 deg spacing (up to 34 stations)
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

        private static ChmiStationObservation ParseStationObservation(StationMeta meta, string json, WeatherParameter param)
        {
            var ser = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
            var root = ser.DeserializeObject(json) as Dictionary<string, object>;
            string headerStr;
            IList rows;
            if (!TryExtractHeaderAndValues(root, out headerStr, out rows))
                return null;

            string[] cols = headerStr.Split(',');
            int idxElem = FindCol(cols, "ELEMENT");
            int idxDt = FindCol(cols, "DT");
            int idxVal = FindCol(cols, "VAL");
            if (idxElem < 0 || idxDt < 0 || idxVal < 0)
                return null;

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

            foreach (var rowObj in rows)
            {
                var r = rowObj as IList;
                if (r == null || r.Count <= Math.Max(idxElem, Math.Max(idxDt, idxVal)))
                    continue;
                if (r[idxVal] == null) continue;

                string elem = Convert.ToString(r[idxElem], CultureInfo.InvariantCulture);
                string dtStr = Convert.ToString(r[idxDt], CultureInfo.InvariantCulture);
                double val;
                if (string.IsNullOrEmpty(elem) || string.IsNullOrEmpty(dtStr) || !TryDouble(r[idxVal], out val))
                    continue;

                DateTime dtParsed;
                if (!DateTime.TryParse(dtStr, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out dtParsed))
                    continue;
                DateTime localDt = dtParsed.ToLocalTime();

                string hourKey = new DateTime(localDt.Year, localDt.Month, localDt.Day, localDt.Hour, 0, 0)
                    .ToString("yyyy-MM-ddTHH:00", CultureInfo.InvariantCulture);
                HourBucket hb;
                if (!buckets.TryGetValue(hourKey, out hb))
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

            // Anchor ObservedAtLocal to exact latest temperature/wind measurement timestamp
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
                var b = kv.Value;
                double? hVal = EvaluateHourBucket(b, param, ref prevWet);
                if (hVal.HasValue)
                    obs.HourlyValues[kv.Key] = Math.Round(hVal.Value, 2);
            }

            // Build exact chronological 10-minute series for chart + compute day Min/Max
            switch (param)
            {
                case WeatherParameter.Temperature2mMax:
                case WeatherParameter.Temperature2mMin:
                    foreach (var kv in t10m)
                        obs.RecentSeries.Add(new KeyValuePair<DateTime, double>(kv.Key, Math.Round(kv.Value, 1)));
                    break;
                case WeatherParameter.DewPoint2m:
                    foreach (var kv in t10m)
                    {
                        double rhVal;
                        if (h10m.TryGetValue(kv.Key, out rhVal))
                            obs.RecentSeries.Add(new KeyValuePair<DateTime, double>(kv.Key, Math.Round(ThermodiagramDialog.ComputeDewPoint(kv.Value, rhVal), 1)));
                    }
                    break;
                case WeatherParameter.WindSpeed10m:
                    foreach (var kv in f10m)
                        obs.RecentSeries.Add(new KeyValuePair<DateTime, double>(kv.Key, Math.Round(kv.Value, 1)));
                    break;
                case WeatherParameter.WindGusts10m:
                    foreach (var kv in (fmax10m.Count > 0 ? fmax10m : f10m))
                        obs.RecentSeries.Add(new KeyValuePair<DateTime, double>(kv.Key, Math.Round(kv.Value, 1)));
                    break;
                case WeatherParameter.TotalPrecipitation:
                    foreach (var kv in recentPrecipByDt)
                        obs.RecentSeries.Add(new KeyValuePair<DateTime, double>(kv.Key, Math.Round(kv.Value, 1)));
                    break;
                case WeatherParameter.Snowfall:
                    foreach (var kv in sce10m)
                        obs.RecentSeries.Add(new KeyValuePair<DateTime, double>(kv.Key, Math.Round(kv.Value, 1)));
                    break;
                case WeatherParameter.UtciMax:
                case WeatherParameter.UtciMin:
                    foreach (var kv in t10m)
                    {
                        double rhVal, wVal;
                        if (h10m.TryGetValue(kv.Key, out rhVal) && f10m.TryGetValue(kv.Key, out wVal))
                        {
                            double radVal = 0.0;
                            rglb10m.TryGetValue(kv.Key, out radVal);
                            obs.RecentSeries.Add(new KeyValuePair<DateTime, double>(
                                kv.Key, Math.Round(UtciCalculator.Compute(kv.Value, rhVal, wVal * 3.6, radVal), 1)));
                        }
                    }
                    break;
                case WeatherParameter.WinterRoadIndex:
                    int wet10m = 0;
                    foreach (var kv in t10m)
                    {
                        double rhVal;
                        double? tdVal = h10m.TryGetValue(kv.Key, out rhVal)
                            ? (double?)ThermodiagramDialog.ComputeDewPoint(kv.Value, rhVal)
                            : null;
                        double p10;
                        recentPrecipByDt.TryGetValue(kv.Key, out p10);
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

            if (param == WeatherParameter.Temperature2mMax || param == WeatherParameter.Temperature2mMin)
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

            // Compute latest instantaneous / 1h observation value (canonical m/s for wind)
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
                case WeatherParameter.Temperature2mMax:
                case WeatherParameter.Temperature2mMin:
                    obs.CurrentValue = lastT;
                    break;
                case WeatherParameter.DewPoint2m:
                    if (lastT.HasValue && lastH.HasValue)
                        obs.CurrentValue = Math.Round(ThermodiagramDialog.ComputeDewPoint(lastT.Value, lastH.Value), 1);
                    break;
                case WeatherParameter.WindSpeed10m:
                    obs.CurrentValue = lastF; // m/s
                    break;
                case WeatherParameter.WindGusts10m:
                    obs.CurrentValue = lastFmax ?? lastF; // m/s
                    break;
                case WeatherParameter.TotalPrecipitation:
                    obs.CurrentValue = anyPrecip1h ? (double?)Math.Round(precipLast1h, 1) : null;
                    break;
                case WeatherParameter.Snowfall:
                    obs.CurrentValue = lastSce;
                    break;
                case WeatherParameter.UtciMax:
                case WeatherParameter.UtciMin:
                    if (lastT.HasValue && lastH.HasValue && lastF.HasValue)
                        obs.CurrentValue = Math.Round(UtciCalculator.Compute(lastT.Value, lastH.Value, lastF.Value * 3.6, lastRad ?? 0.0), 1);
                    break;
                case WeatherParameter.WinterRoadIndex:
                    if (lastT.HasValue)
                    {
                        double? td = lastH.HasValue ? (double?)ThermodiagramDialog.ComputeDewPoint(lastT.Value, lastH.Value) : null;
                        obs.CurrentValue = WinterRoadCalculator.ClassifyHour(lastT, td, precipLast1h, null, null, null, null, precipLast1h > 0.05 || prevWet);
                    }
                    break;
            }

            return obs;
        }

        private static double? EvaluateHourBucket(HourBucket b, WeatherParameter param, ref bool prevWet)
        {
            double? tMean = b.TempCnt > 0 ? (double?)(b.TempSum / b.TempCnt) : null;
            double? rhMean = b.RhCnt > 0 ? (double?)(b.RhSum / b.RhCnt) : null;
            double? fMean = b.WindCnt > 0 ? (double?)(b.WindSum / b.WindCnt) : null;
            double? prSum = b.PrecipCnt > 0 ? (double?)b.PrecipSum : null;

            if (prSum.HasValue && prSum.Value >= 0.1)
                prevWet = true;

            switch (param)
            {
                case WeatherParameter.Temperature2mMax:
                    return b.TempMax > double.MinValue / 2 ? (double?)b.TempMax : tMean;
                case WeatherParameter.Temperature2mMin:
                    return b.TempMin < double.MaxValue / 2 ? (double?)b.TempMin : tMean;
                case WeatherParameter.DewPoint2m:
                    if (tMean.HasValue && rhMean.HasValue)
                        return ThermodiagramDialog.ComputeDewPoint(tMean.Value, rhMean.Value);
                    return null;
                case WeatherParameter.WindSpeed10m:
                    return fMean;
                case WeatherParameter.WindGusts10m:
                    return b.GustMax > double.MinValue / 2 ? (double?)b.GustMax : fMean;
                case WeatherParameter.TotalPrecipitation:
                    return prSum;
                case WeatherParameter.Snowfall:
                    return b.SnowVal;
                case WeatherParameter.UtciMax:
                case WeatherParameter.UtciMin:
                    if (tMean.HasValue && rhMean.HasValue && fMean.HasValue)
                    {
                        double rad = b.RadCnt > 0 ? (b.RadSum / b.RadCnt) : 0.0;
                        return UtciCalculator.Compute(tMean.Value, rhMean.Value, fMean.Value * 3.6, rad);
                    }
                    return null;
                case WeatherParameter.WinterRoadIndex:
                    if (tMean.HasValue)
                    {
                        double? td = rhMean.HasValue ? (double?)ThermodiagramDialog.ComputeDewPoint(tMean.Value, rhMean.Value) : null;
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

        private static bool TryExtractHeaderAndValues(Dictionary<string, object> root, out string headerStr, out IList rows)
        {
            headerStr = null;
            rows = null;
            if (root == null || !root.ContainsKey("data")) return false;
            var d1 = root["data"] as Dictionary<string, object>;
            if (d1 == null) return false;
            var d2 = d1.ContainsKey("data") ? (d1["data"] as Dictionary<string, object>) : d1;
            if (d2 == null || !d2.ContainsKey("header") || !d2.ContainsKey("values"))
                return false;

            headerStr = Convert.ToString(d2["header"], CultureInfo.InvariantCulture);
            rows = d2["values"] as IList;
            return !string.IsNullOrEmpty(headerStr) && rows != null;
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

        private static bool TryDouble(object v, out double d)
        {
            d = 0;
            if (v == null) return false;
            if (v is double || v is float || v is decimal || v is int || v is long)
            {
                d = Convert.ToDouble(v, CultureInfo.InvariantCulture);
                return !double.IsNaN(d) && !double.IsInfinity(d);
            }
            string s = Convert.ToString(v, CultureInfo.InvariantCulture);
            if (string.IsNullOrWhiteSpace(s)) return false;
            s = s.Trim().Replace(',', '.');
            return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out d);
        }
    }
}

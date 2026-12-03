using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace MeteoSrazky
{
    /// <summary>
    /// Integrates Netatmo Connect public weather station data (/api/getpublicdata) across Czechia
    /// with OAuth2 token refresh/rotation and 10-minute history tracking per station.
    /// </summary>
    public static class NetatmoService
    {
        private static readonly HttpClient _http = CreateClient();
        private static readonly object _histLock = new object();
        private static readonly Dictionary<string, SortedDictionary<DateTime, double>> _tempHist = new Dictionary<string, SortedDictionary<DateTime, double>>();
        private static readonly Dictionary<string, SortedDictionary<DateTime, double>> _paramHist = new Dictionary<string, SortedDictionary<DateTime, double>>();

        private static HttpClient CreateClient()
        {
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12 | SecurityProtocolType.Tls11 | SecurityProtocolType.Tls;
            var c = new HttpClient { Timeout = TimeSpan.FromSeconds(18) };
            c.DefaultRequestHeaders.UserAgent.ParseAdd("MeteoBarbuchaCZ/1.4.4");
            return c;
        }

        public static bool IsParameterSupported(WeatherParameter param)
        {
            switch (param)
            {
                case WeatherParameter.TotalPrecipitation:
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

        public static bool HasCredentials(string accessToken, string refreshToken, string clientId, string clientSecret)
        {
            if (!string.IsNullOrWhiteSpace(accessToken)) return true;
            return !string.IsNullOrWhiteSpace(refreshToken) &&
                   !string.IsNullOrWhiteSpace(clientId) &&
                   !string.IsNullOrWhiteSpace(clientSecret);
        }

        public static async Task<Tuple<bool, string>> VerifyCredentialsAsync(string accessToken, string refreshToken, string clientId, string clientSecret)
        {
            if (!HasCredentials(accessToken, refreshToken, clientId, clientSecret))
                return Tuple.Create(false, "Zadejte Access Token (nebo Refresh Token + Client ID + Secret z dev.netatmo.com).");

            try
            {
                string tok = accessToken != null ? accessToken.Trim() : "";
                if (string.IsNullOrEmpty(tok) && !string.IsNullOrWhiteSpace(refreshToken))
                {
                    var refreshed = await RefreshOAuthTokenAsync(clientId, clientSecret, refreshToken, CancellationToken.None).ConfigureAwait(false);
                    if (refreshed == null)
                        return Tuple.Create(false, "✗ Obnovení Netatmo OAuth2 tokenu selhalo.");
                    tok = refreshed.Item1;
                }

                string testUrl = "https://api.netatmo.com/api/getpublicdata?lat_ne=50.15&lon_ne=14.60&lat_sw=49.98&lon_sw=14.28&filter=true";
                using (var req = new HttpRequestMessage(HttpMethod.Get, testUrl))
                {
                    req.Headers.Add("Authorization", "Bearer " + tok);
                    using (var resp = await _http.SendAsync(req).ConfigureAwait(false))
                    {
                        if (resp.StatusCode == HttpStatusCode.Unauthorized &&
                            !string.IsNullOrWhiteSpace(refreshToken) &&
                            !string.IsNullOrWhiteSpace(clientId) &&
                            !string.IsNullOrWhiteSpace(clientSecret))
                        {
                            var refreshed = await RefreshOAuthTokenAsync(clientId, clientSecret, refreshToken, CancellationToken.None).ConfigureAwait(false);
                            if (refreshed != null)
                            {
                                using (var req2 = new HttpRequestMessage(HttpMethod.Get, testUrl))
                                {
                                    req2.Headers.Add("Authorization", "Bearer " + refreshed.Item1);
                                    using (var resp2 = await _http.SendAsync(req2).ConfigureAwait(false))
                                    {
                                        if (resp2.IsSuccessStatusCode)
                                            return Tuple.Create(true, "✓ Token obnoven a veřejná data Netatmo jsou aktivní (200 OK)");
                                    }
                                }
                            }
                        }

                        if (!resp.IsSuccessStatusCode)
                            return Tuple.Create(false, "✗ Chyba Netatmo API: HTTP " + (int)resp.StatusCode + " " + resp.ReasonPhrase);

                        string body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                        var parsed = ParsePublicTile(body, WeatherParameter.Temperature2mMax);
                        return Tuple.Create(true, "✓ Připojení k Netatmo funkční (test Praha: " + parsed.Count + " stanic)");
                    }
                }
            }
            catch (Exception ex)
            {
                return Tuple.Create(false, "✗ Chyba připojení Netatmo: " + ex.Message);
            }
        }

        public static async Task<Tuple<string, string>> RefreshOAuthTokenAsync(
            string clientId,
            string clientSecret,
            string refreshToken,
            CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(clientId) || string.IsNullOrWhiteSpace(clientSecret) || string.IsNullOrWhiteSpace(refreshToken))
                return null;

            string form = string.Format(
                CultureInfo.InvariantCulture,
                "grant_type=refresh_token&client_id={0}&client_secret={1}&refresh_token={2}",
                Uri.EscapeDataString(clientId.Trim()),
                Uri.EscapeDataString(clientSecret.Trim()),
                Uri.EscapeDataString(refreshToken.Trim()));

            using (var content = new StringContent(form, Encoding.UTF8, "application/x-www-form-urlencoded"))
            using (var resp = await _http.PostAsync("https://api.netatmo.com/oauth2/token", content, ct).ConfigureAwait(false))
            {
                if (!resp.IsSuccessStatusCode)
                    return null;
                string json = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                var ser = new JavaScriptSerializer();
                var dict = ser.DeserializeObject(json) as Dictionary<string, object>;
                if (dict == null || !dict.ContainsKey("access_token"))
                    return null;
                string newAcc = Convert.ToString(dict["access_token"], CultureInfo.InvariantCulture);
                string newRef = dict.ContainsKey("refresh_token") ? Convert.ToString(dict["refresh_token"], CultureInfo.InvariantCulture) : refreshToken;
                return Tuple.Create(newAcc, newRef);
            }
        }

        public static async Task<Tuple<List<ChmiStationObservation>, string, string>> FetchStationsAsync(
            WeatherParameter parameter,
            string accessToken,
            string refreshToken,
            string clientId,
            string clientSecret,
            Action<string> log,
            CancellationToken ct = default(CancellationToken),
            bool forceRefresh = false)
        {
            string curAccess = accessToken != null ? accessToken.Trim() : "";
            string curRefresh = refreshToken != null ? refreshToken.Trim() : "";

            if (!IsParameterSupported(parameter))
            {
                if (log != null) log("Netatmo: zvolený parametr nemá měření v síti stanic.");
                return Tuple.Create(new List<ChmiStationObservation>(), curAccess, curRefresh);
            }

            if (!HasCredentials(curAccess, curRefresh, clientId, clientSecret))
                throw new InvalidOperationException("Chybí Netatmo OAuth2 token. Zadejte jej v ⚙ Nastavení → Netatmo Weathermap.");

            if (string.IsNullOrEmpty(curAccess) && !string.IsNullOrWhiteSpace(curRefresh))
            {
                var refRes = await RefreshOAuthTokenAsync(clientId, clientSecret, curRefresh, ct).ConfigureAwait(false);
                if (refRes == null)
                    throw new Exception("Obnovení Netatmo OAuth2 tokenu selhalo. Ověřte údaje v Nastavení.");
                curAccess = refRes.Item1;
                curRefresh = refRes.Item2;
            }

            // Tile Czechia into 6 compact bounding boxes (3 lon × 2 lat) so Netatmo returns dense coverage without 503 truncation
            var tiles = new[]
            {
                Tuple.Create(48.55, 12.10, 49.82, 14.35),
                Tuple.Create(48.55, 14.35, 49.82, 16.60),
                Tuple.Create(48.55, 16.60, 49.82, 18.86),
                Tuple.Create(49.82, 12.10, 51.06, 14.35),
                Tuple.Create(49.82, 14.35, 51.06, 16.60),
                Tuple.Create(49.82, 16.60, 51.06, 18.86)
            };

            var byId = new Dictionary<string, ChmiStationObservation>(StringComparer.OrdinalIgnoreCase);
            TimeSpan ttl = TimeSpan.FromMinutes(10);
            bool refreshedOnce = false;

            foreach (var tile in tiles)
            {
                ct.ThrowIfCancellationRequested();
                string url = string.Format(
                    CultureInfo.InvariantCulture,
                    "https://api.netatmo.com/api/getpublicdata?lat_sw={0:0.00}&lon_sw={1:0.00}&lat_ne={2:0.00}&lon_ne={3:0.00}&filter=true",
                    tile.Item1, tile.Item2, tile.Item3, tile.Item4);

                string json = !forceRefresh ? DiskCache.TryGet(url, ttl) : null;
                if (string.IsNullOrEmpty(json))
                {
                    using (var req = new HttpRequestMessage(HttpMethod.Get, url))
                    {
                        req.Headers.Add("Authorization", "Bearer " + curAccess);
                        using (var resp = await _http.SendAsync(req, ct).ConfigureAwait(false))
                        {
                            if (resp.StatusCode == HttpStatusCode.Unauthorized && !refreshedOnce &&
                                !string.IsNullOrWhiteSpace(curRefresh) && !string.IsNullOrWhiteSpace(clientId) && !string.IsNullOrWhiteSpace(clientSecret))
                            {
                                refreshedOnce = true;
                                var refRes = await RefreshOAuthTokenAsync(clientId, clientSecret, curRefresh, ct).ConfigureAwait(false);
                                if (refRes != null)
                                {
                                    curAccess = refRes.Item1;
                                    curRefresh = refRes.Item2;
                                    using (var req2 = new HttpRequestMessage(HttpMethod.Get, url))
                                    {
                                        req2.Headers.Add("Authorization", "Bearer " + curAccess);
                                        using (var resp2 = await _http.SendAsync(req2, ct).ConfigureAwait(false))
                                        {
                                            if (resp2.IsSuccessStatusCode)
                                                json = await resp2.Content.ReadAsStringAsync().ConfigureAwait(false);
                                        }
                                    }
                                }
                            }
                            else if (resp.StatusCode == HttpStatusCode.Unauthorized)
                            {
                                throw new Exception("Neplatný nebo expirovaný Netatmo Access Token (HTTP 401).");
                            }
                            else if (resp.IsSuccessStatusCode)
                            {
                                json = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                            }
                        }
                    }

                    if (!string.IsNullOrEmpty(json))
                        DiskCache.Put(url, json);
                }

                if (string.IsNullOrEmpty(json)) continue;

                var list = ParsePublicTile(json, parameter);
                foreach (var st in list)
                {
                    if (!byId.ContainsKey(st.Wsi))
                        byId[st.Wsi] = st;
                }
            }

            // Pick up to 42 well-spaced stations across Czechia so map badges stay readable
            var all = new List<ChmiStationObservation>(byId.Values);
            all.Sort((a, b) => b.ObservedAtLocal.CompareTo(a.ObservedAtLocal));

            var selected = new List<ChmiStationObservation>();
            foreach (var cand in all)
            {
                if (selected.Count >= 42) break;
                bool tooClose = false;
                foreach (var ex in selected)
                {
                    double dLat = cand.Latitude - ex.Latitude;
                    double dLon = (cand.Longitude - ex.Longitude) * 0.65;
                    if (dLat * dLat + dLon * dLon < 0.19 * 0.19)
                    {
                        tooClose = true;
                        break;
                    }
                }
                if (!tooClose)
                    selected.Add(cand);
            }

            RecordHistoryAndEnrich(selected, parameter);

            if (log != null)
                log("Netatmo Weathermap: načteno " + selected.Count + " reprezentativních stanic v ČR (z " + byId.Count + " dostupných).");

            return Tuple.Create(selected, curAccess, curRefresh);
        }

        private static void RecordHistoryAndEnrich(List<ChmiStationObservation> list, WeatherParameter param)
        {
            string pKey = param.ToString();
            DateTime cutoff = DateTime.Now.AddHours(-24);
            lock (_histLock)
            {
                foreach (var st in list)
                {
                    string hKey = st.Wsi + "|" + pKey;
                    SortedDictionary<DateTime, double> ser;
                    if (!_paramHist.TryGetValue(hKey, out ser))
                    {
                        ser = new SortedDictionary<DateTime, double>();
                        _paramHist[hKey] = ser;
                    }
                    if (st.CurrentValue.HasValue && st.ObservedAtLocal != DateTime.MinValue)
                        ser[st.ObservedAtLocal] = st.CurrentValue.Value;

                    // Prune > 24h old points
                    var rm = new List<DateTime>();
                    foreach (var k in ser.Keys)
                        if (k < cutoff) rm.Add(k);
                    foreach (var k in rm) ser.Remove(k);

                    st.RecentSeries.Clear();
                    double minV = double.MaxValue, maxV = double.MinValue;
                    DateTime minAt = DateTime.MinValue, maxAt = DateTime.MinValue;
                    foreach (var kv in ser)
                    {
                        st.RecentSeries.Add(kv);
                        if (kv.Value < minV) { minV = kv.Value; minAt = kv.Key; }
                        if (kv.Value > maxV) { maxV = kv.Value; maxAt = kv.Key; }
                    }
                    if (st.RecentSeries.Count > 0)
                    {
                        st.ObservedMin = minV;
                        st.ObservedMinAtLocal = minAt;
                        st.ObservedMax = maxV;
                        st.ObservedMaxAtLocal = maxAt;
                    }
                }
            }
        }

        public static List<ChmiStationObservation> ParsePublicTile(string json, WeatherParameter param)
        {
            var list = new List<ChmiStationObservation>();
            if (string.IsNullOrEmpty(json)) return list;

            var ser = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
            var root = ser.DeserializeObject(json) as Dictionary<string, object>;
            if (root == null || !root.ContainsKey("body")) return list;
            var body = root["body"] as IList;
            if (body == null) return list;

            DateTime epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);

            foreach (var itemObj in body)
            {
                var stDict = itemObj as Dictionary<string, object>;
                if (stDict == null || !stDict.ContainsKey("place") || !stDict.ContainsKey("measures"))
                    continue;

                var place = stDict["place"] as Dictionary<string, object>;
                var measures = stDict["measures"] as Dictionary<string, object>;
                if (place == null || measures == null || !place.ContainsKey("location"))
                    continue;

                var locArr = place["location"] as IList;
                if (locArr == null || locArr.Count < 2) continue;
                double lon, lat;
                if (!TryDouble(locArr[0], out lon) || !TryDouble(locArr[1], out lat)) continue;

                string reg = CzechData.FindRegionCode(lat, lon);
                if (string.IsNullOrEmpty(reg)) continue;

                double elev = 0;
                if (place.ContainsKey("altitude")) TryDouble(place["altitude"], out elev);
                string city = place.ContainsKey("city") && place["city"] != null
                    ? Convert.ToString(place["city"], CultureInfo.InvariantCulture)
                    : "Netatmo stanice";
                string id = stDict.ContainsKey("_id") ? Convert.ToString(stDict["_id"], CultureInfo.InvariantCulture) : (lat + "," + lon);

                double? tempC = null, rhPct = null, precip1h = null, windKmh = null, gustKmh = null;
                DateTime obsLocal = DateTime.MinValue;

                foreach (var modKv in measures)
                {
                    var mod = modKv.Value as Dictionary<string, object>;
                    if (mod == null) continue;

                    if (mod.ContainsKey("rain_60min") && mod["rain_60min"] != null)
                    {
                        double rVal;
                        if (TryDouble(mod["rain_60min"], out rVal)) precip1h = rVal;
                    }
                    else if (!precip1h.HasValue && mod.ContainsKey("rain_live") && mod["rain_live"] != null)
                    {
                        double rLive;
                        if (TryDouble(mod["rain_live"], out rLive)) precip1h = rLive;
                    }
                    if (mod.ContainsKey("rain_timeutc") && mod["rain_timeutc"] != null)
                    {
                        long uts;
                        if (long.TryParse(Convert.ToString(mod["rain_timeutc"], CultureInfo.InvariantCulture), out uts))
                        {
                            DateTime dt = epoch.AddSeconds(uts).ToLocalTime();
                            if (dt > obsLocal) obsLocal = dt;
                        }
                    }

                    if (mod.ContainsKey("wind_strength") && mod["wind_strength"] != null)
                    {
                        double ws;
                        if (TryDouble(mod["wind_strength"], out ws)) windKmh = ws;
                    }
                    if (mod.ContainsKey("gust_strength") && mod["gust_strength"] != null)
                    {
                        double gs;
                        if (TryDouble(mod["gust_strength"], out gs)) gustKmh = gs;
                    }
                    if (mod.ContainsKey("wind_timeutc") && mod["wind_timeutc"] != null)
                    {
                        long uts;
                        if (long.TryParse(Convert.ToString(mod["wind_timeutc"], CultureInfo.InvariantCulture), out uts))
                        {
                            DateTime dt = epoch.AddSeconds(uts).ToLocalTime();
                            if (dt > obsLocal) obsLocal = dt;
                        }
                    }

                    if (mod.ContainsKey("type") && mod.ContainsKey("res"))
                    {
                        var types = mod["type"] as IList;
                        var resMap = mod["res"] as Dictionary<string, object>;
                        if (types != null && resMap != null)
                        {
                            long latestTs = -1;
                            IList latestVals = null;
                            foreach (var rk in resMap)
                            {
                                long ts;
                                if (long.TryParse(rk.Key, out ts) && ts > latestTs)
                                {
                                    latestTs = ts;
                                    latestVals = rk.Value as IList;
                                }
                            }
                            if (latestTs > 0 && latestVals != null)
                            {
                                DateTime dt = epoch.AddSeconds(latestTs).ToLocalTime();
                                if (dt > obsLocal) obsLocal = dt;
                                for (int ti = 0; ti < types.Count && ti < latestVals.Count; ti++)
                                {
                                    string tName = Convert.ToString(types[ti], CultureInfo.InvariantCulture);
                                    double v;
                                    if (!TryDouble(latestVals[ti], out v)) continue;
                                    if (string.Equals(tName, "temperature", StringComparison.OrdinalIgnoreCase)) tempC = v;
                                    else if (string.Equals(tName, "humidity", StringComparison.OrdinalIgnoreCase)) rhPct = v;
                                }
                            }
                        }
                    }
                }

                if (obsLocal == DateTime.MinValue || (DateTime.Now - obsLocal).TotalHours > 3.0)
                    continue;

                // Basic quality control for backyard Netatmo sensors (skip unphysical spikes)
                if (tempC.HasValue && (tempC.Value < -40.0 || tempC.Value > 48.0)) tempC = null;

                double? valOut = null;
                switch (param)
                {
                    case WeatherParameter.Temperature2mMax:
                    case WeatherParameter.Temperature2mMin:
                        valOut = tempC;
                        break;
                    case WeatherParameter.DewPoint2m:
                        if (tempC.HasValue && rhPct.HasValue)
                            valOut = Math.Round(ThermodiagramDialog.ComputeDewPoint(tempC.Value, rhPct.Value), 1);
                        break;
                    case WeatherParameter.TotalPrecipitation:
                        valOut = precip1h;
                        break;
                    case WeatherParameter.WindSpeed10m:
                        valOut = windKmh.HasValue ? (double?)Math.Round(windKmh.Value / 3.6, 1) : null;
                        break;
                    case WeatherParameter.WindGusts10m:
                        valOut = (gustKmh ?? windKmh).HasValue ? (double?)Math.Round((gustKmh ?? windKmh).Value / 3.6, 1) : null;
                        break;
                    case WeatherParameter.UtciMax:
                    case WeatherParameter.UtciMin:
                        if (tempC.HasValue && rhPct.HasValue)
                            valOut = Math.Round(UtciCalculator.Compute(tempC.Value, rhPct.Value, windKmh ?? 5.0, 0.0), 1);
                        break;
                    case WeatherParameter.WinterRoadIndex:
                        if (tempC.HasValue)
                        {
                            double? td = rhPct.HasValue ? (double?)ThermodiagramDialog.ComputeDewPoint(tempC.Value, rhPct.Value) : null;
                            valOut = WinterRoadCalculator.ClassifyHour(tempC, td, precip1h, null, null, null, null, (precip1h ?? 0.0) > 0.1);
                        }
                        break;
                }

                if (!valOut.HasValue) continue;

                var obs = new ChmiStationObservation
                {
                    Wsi = "netatmo_" + id,
                    Name = city.Trim() + " (Netatmo)",
                    RegionCode = reg,
                    Latitude = lat,
                    Longitude = lon,
                    Elevation = elev,
                    IsNetatmo = true,
                    ObservedAtLocal = obsLocal,
                    CurrentValue = valOut,
                    CurrentTempC = tempC.HasValue ? (double?)Math.Round(tempC.Value, 1) : null
                };
                string hourKey = new DateTime(obsLocal.Year, obsLocal.Month, obsLocal.Day, obsLocal.Hour, 0, 0)
                    .ToString("yyyy-MM-ddTHH:00", CultureInfo.InvariantCulture);
                obs.HourlyValues[hourKey] = Math.Round(valOut.Value, 2);
                list.Add(obs);
            }

            return list;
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
            return double.TryParse(s.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out d);
        }
    }
}

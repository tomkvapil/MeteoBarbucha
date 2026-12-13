using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Authentication;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using MeteoBarbucha.Core.Infrastructure;

namespace MeteoBarbucha.Core.Services
{
    public enum CuzkBasemapLayer
    {
        ZtmWm,
        OrtofotoWm
    }

    /// <summary>
    /// Internal HTTP client factory and 3-tier corporate proxy fallback shared by the
    /// Task 4 operational services (ČÚZK, Radar, Satellite, Alerts/Hydro, Radiosondes).
    /// Enforces TLS 1.2+, DefaultNetworkCredentials proxy auth, and User-Agent: MeteoBarbucha/2.0.
    /// </summary>
    internal static class OperationalHttp
    {
        public const string UserAgentValue = "MeteoBarbucha/2.0";
        private const string ChmiBaseHostProbeUrl = "https://opendata.chmi.cz/";
        private const string ExternalProxyProbeUrl = "https://api.open-meteo.com/";

        internal sealed class TransportChannel
        {
            public string Name;
            public HttpClient Client;
        }

        private static readonly object _clientLock = new object();
        private static HttpClient _sharedClient;
        private static List<TransportChannel> _chmiTransports;
        private static TransportChannel _activeChmiTransport;

        public static string LastChmiTransportUsed { get; private set; }

        public static HttpClient GetSharedClient()
        {
            lock (_clientLock)
            {
                if (_sharedClient == null)
                    _sharedClient = BuildClient(useProxy: true, explicitProxy: null, timeoutSeconds: 25);
                return _sharedClient;
            }
        }

        public static HttpClient BuildClient(bool useProxy, IWebProxy explicitProxy, int timeoutSeconds)
        {
            var handler = new HttpClientHandler
            {
                SslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli,
                UseProxy = useProxy
            };

            if (useProxy)
            {
                try { handler.UseDefaultCredentials = true; } catch { }
                try { handler.DefaultProxyCredentials = CredentialCache.DefaultNetworkCredentials; } catch { }

                if (explicitProxy != null)
                {
                    handler.Proxy = explicitProxy;
                }
                else
                {
                    try
                    {
                        IWebProxy defaultProxy = HttpClient.DefaultProxy;
                        if (defaultProxy != null)
                        {
                            defaultProxy.Credentials = CredentialCache.DefaultNetworkCredentials;
                            handler.Proxy = defaultProxy;
                        }
                    }
                    catch { }
                }
            }

            var client = new HttpClient(handler)
            {
                Timeout = TimeSpan.FromSeconds(timeoutSeconds)
            };
            client.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgentValue);
            return client;
        }

        private static List<TransportChannel> GetChmiTransports()
        {
            lock (_clientLock)
            {
                if (_chmiTransports != null)
                    return _chmiTransports;

                var list = new List<TransportChannel>();
                string sysProxyDesc = "systémová proxy";
                Uri chmiProxyUri = null;
                Uri externalProxyUri = null;

                try
                {
                    IWebProxy defaultProxy = HttpClient.DefaultProxy;
                    if (defaultProxy != null)
                    {
                        Uri chmiUri = new Uri(ChmiBaseHostProbeUrl);
                        Uri extUri = new Uri(ExternalProxyProbeUrl);

                        if (!defaultProxy.IsBypassed(chmiUri))
                        {
                            Uri p = defaultProxy.GetProxy(chmiUri);
                            if (p != null && !string.Equals(p.Host, chmiUri.Host, StringComparison.OrdinalIgnoreCase))
                            {
                                chmiProxyUri = p;
                                sysProxyDesc = "systémová proxy (" + p.Host + ":" + p.Port.ToString(CultureInfo.InvariantCulture) + ")";
                            }
                        }

                        if (!defaultProxy.IsBypassed(extUri))
                        {
                            Uri p = defaultProxy.GetProxy(extUri);
                            if (p != null && !string.Equals(p.Host, extUri.Host, StringComparison.OrdinalIgnoreCase))
                                externalProxyUri = p;
                        }
                    }
                }
                catch { }

                // Tier 1: System proxy + DefaultNetworkCredentials
                list.Add(new TransportChannel
                {
                    Name = sysProxyDesc,
                    Client = BuildClient(useProxy: true, explicitProxy: null, timeoutSeconds: 30)
                });

                // Tier 2: Corporate proxy probed from api.open-meteo.com (handles PAC rules that bypass *.chmi.cz)
                if (externalProxyUri != null &&
                    (chmiProxyUri == null || !string.Equals(externalProxyUri.AbsoluteUri, chmiProxyUri.AbsoluteUri, StringComparison.OrdinalIgnoreCase)))
                {
                    var corpProxy = new WebProxy(externalProxyUri, false)
                    {
                        Credentials = CredentialCache.DefaultNetworkCredentials
                    };
                    list.Add(new TransportChannel
                    {
                        Name = "firemní proxy (" + externalProxyUri.Host + ":" + externalProxyUri.Port.ToString(CultureInfo.InvariantCulture) + ")",
                        Client = BuildClient(useProxy: true, explicitProxy: corpProxy, timeoutSeconds: 30)
                    });
                }

                // Tier 3: Direct connection without proxy
                list.Add(new TransportChannel
                {
                    Name = "přímé spojení (bez proxy)",
                    Client = BuildClient(useProxy: false, explicitProxy: null, timeoutSeconds: 25)
                });

                _chmiTransports = list;
                return _chmiTransports;
            }
        }

        private static List<TransportChannel> GetOrderedChmiTransports()
        {
            var all = GetChmiTransports();
            lock (_clientLock)
            {
                if (_activeChmiTransport == null)
                    return new List<TransportChannel>(all);

                var ordered = new List<TransportChannel>(all.Count) { _activeChmiTransport };
                for (int i = 0; i < all.Count; i++)
                {
                    if (!ReferenceEquals(all[i], _activeChmiTransport))
                        ordered.Add(all[i]);
                }
                return ordered;
            }
        }

        public static async Task<(string Content, HttpStatusCode? StatusCode, string Error)> GetChmiStringAsync(
            string url, CancellationToken ct, HttpClient clientOverride = null)
        {
            if (clientOverride != null)
            {
                return await SendStringCoreAsync(clientOverride, url, ct).ConfigureAwait(false);
            }

            var transports = GetOrderedChmiTransports();
            var errors = new List<string>();

            for (int i = 0; i < transports.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var tr = transports[i];
                var res = await SendStringCoreAsync(tr.Client, url, ct).ConfigureAwait(false);
                if (res.Content != null)
                {
                    lock (_clientLock)
                    {
                        _activeChmiTransport = tr;
                        LastChmiTransportUsed = tr.Name;
                    }
                    return res;
                }

                // HTTP 404 is an authoritative server response, not a proxy/transport failure.
                if (res.StatusCode == HttpStatusCode.NotFound)
                {
                    lock (_clientLock)
                    {
                        _activeChmiTransport = tr;
                        LastChmiTransportUsed = tr.Name;
                    }
                    return res;
                }

                errors.Add(tr.Name + ": " + res.Error);
            }

            return (null, null, string.Join(" | ", errors));
        }

        public static async Task<(byte[] Bytes, HttpStatusCode? StatusCode, string ContentType, string Error)> GetChmiBytesAsync(
            string url, CancellationToken ct, HttpClient clientOverride = null)
        {
            if (clientOverride != null)
            {
                return await SendBytesCoreAsync(clientOverride, url, ct).ConfigureAwait(false);
            }

            var transports = GetOrderedChmiTransports();
            var errors = new List<string>();

            for (int i = 0; i < transports.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var tr = transports[i];
                var res = await SendBytesCoreAsync(tr.Client, url, ct).ConfigureAwait(false);
                if (res.Bytes != null)
                {
                    lock (_clientLock)
                    {
                        _activeChmiTransport = tr;
                        LastChmiTransportUsed = tr.Name;
                    }
                    return res;
                }

                if (res.StatusCode == HttpStatusCode.NotFound)
                {
                    lock (_clientLock)
                    {
                        _activeChmiTransport = tr;
                        LastChmiTransportUsed = tr.Name;
                    }
                    return res;
                }

                errors.Add(tr.Name + ": " + res.Error);
            }

            return (null, null, null, string.Join(" | ", errors));
        }

        public static async Task<(string Content, HttpStatusCode? StatusCode, string Error)> SendStringCoreAsync(
            HttpClient client, string url, CancellationToken ct)
        {
            try
            {
                using (var req = new HttpRequestMessage(HttpMethod.Get, url))
                using (var resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
                {
                    if (!resp.IsSuccessStatusCode)
                    {
                        return (null, resp.StatusCode, "HTTP " + (int)resp.StatusCode + " " + resp.ReasonPhrase);
                    }

                    string text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                    return (text, resp.StatusCode, null);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                return (null, null, FormatDetailedError(ex));
            }
        }

        public static async Task<(byte[] Bytes, HttpStatusCode? StatusCode, string ContentType, string Error)> SendBytesCoreAsync(
            HttpClient client, string url, CancellationToken ct)
        {
            try
            {
                using (var req = new HttpRequestMessage(HttpMethod.Get, url))
                using (var resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
                {
                    string contentType = resp.Content.Headers.ContentType != null
                        ? resp.Content.Headers.ContentType.MediaType
                        : null;

                    if (!resp.IsSuccessStatusCode)
                    {
                        return (null, resp.StatusCode, contentType, "HTTP " + (int)resp.StatusCode + " " + resp.ReasonPhrase);
                    }

                    byte[] data = await resp.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
                    return (data, resp.StatusCode, contentType, null);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                return (null, null, null, FormatDetailedError(ex));
            }
        }

        public static bool IsValidPng(byte[] data)
        {
            return data != null && data.Length >= 8 &&
                   data[0] == 0x89 && data[1] == 0x50 && data[2] == 0x4E && data[3] == 0x47 &&
                   data[4] == 0x0D && data[5] == 0x0A && data[6] == 0x1A && data[7] == 0x0A;
        }

        public static bool IsValidJpeg(byte[] data)
        {
            return data != null && data.Length >= 4 &&
                   data[0] == 0xFF && data[1] == 0xD8 && data[2] == 0xFF;
        }

        public static bool IsValidImage(byte[] data)
        {
            return IsValidPng(data) || IsValidJpeg(data);
        }

        public static string FormatDetailedError(Exception ex)
        {
            if (ex == null)
                return string.Empty;

            var sb = new StringBuilder();
            Exception cur = ex;
            int depth = 0;
            while (cur != null && depth < 5)
            {
                if (sb.Length > 0)
                    sb.Append(" -> ");
                sb.Append(cur.GetType().Name);
                sb.Append(": ");
                sb.Append(cur.Message);
                cur = cur.InnerException;
                depth++;
            }
            return sb.ToString();
        }

        public static DateTime UtcToPragueLocal(DateTime utc)
        {
            DateTime utcNorm = DateTime.SpecifyKind(utc, DateTimeKind.Utc);
            try
            {
                TimeZoneInfo tz;
                try { tz = TimeZoneInfo.FindSystemTimeZoneById("Europe/Prague"); }
                catch { tz = TimeZoneInfo.FindSystemTimeZoneById("Central Europe Standard Time"); }
                return TimeZoneInfo.ConvertTimeFromUtc(utcNorm, tz);
            }
            catch
            {
                return utcNorm.ToLocalTime();
            }
        }
    }

    /// <summary>
    /// Downloads and caches official ČÚZK Web Mercator basemap tiles (ZTM_WM and ORTOFOTO_WM)
    /// with a 30-day local disk cache in tiles_cuzk and graceful offline null fallback.
    /// </summary>
    public static class CuzkTileService
    {
        private const string ZtmTileUrlTemplate = "https://ags.cuzk.gov.cz/arcgis1/rest/services/ZTM_WM/MapServer/tile/{0}/{1}/{2}";
        private const string OrtofotoTileUrlTemplate = "https://ags.cuzk.gov.cz/arcgis1/rest/services/ORTOFOTO_WM/MapServer/tile/{0}/{1}/{2}";

        public static readonly TimeSpan TileCacheTtl = TimeSpan.FromDays(30);
        public static string LastErrorSummary { get; private set; }

        public static string GetTileCacheDirectory(string cacheDirOverride = null)
        {
            if (!string.IsNullOrEmpty(cacheDirOverride))
                return cacheDirOverride;

            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            return Path.Combine(appData, "MeteoBarbucha", "tiles_cuzk");
        }

        public static string BuildTileUrl(CuzkBasemapLayer layer, int z, int x, int y)
        {
            string template = layer == CuzkBasemapLayer.OrtofotoWm ? OrtofotoTileUrlTemplate : ZtmTileUrlTemplate;
            // ArcGIS REST MapServer tile path order is {z}/{y}/{x}.
            return string.Format(CultureInfo.InvariantCulture, template, z, y, x);
        }

        public static string GetLayerDisplayNameCs(CuzkBasemapLayer layer)
        {
            return layer == CuzkBasemapLayer.OrtofotoWm
                ? "ČÚZK Ortofoto (WM)"
                : "ČÚZK Základní topografická mapa (ZTM)";
        }

        public static (int X, int Y) LatLonToTile(double latDeg, double lonDeg, int z)
        {
            double clampedLat = Math.Max(-85.05112878, Math.Min(85.05112878, latDeg));
            double latRad = clampedLat * Math.PI / 180.0;
            int n = 1 << z;
            int x = (int)Math.Floor((lonDeg + 180.0) / 360.0 * n);
            int y = (int)Math.Floor((1.0 - Math.Log(Math.Tan(latRad) + 1.0 / Math.Cos(latRad)) / Math.PI) / 2.0 * n);
            x = Math.Max(0, Math.Min(n - 1, x));
            y = Math.Max(0, Math.Min(n - 1, y));
            return (x, y);
        }

        public static (double MinLon, double MinLat, double MaxLon, double MaxLat) TileToBounds(int z, int x, int y)
        {
            double n = 1 << z;
            double minLon = x / n * 360.0 - 180.0;
            double maxLon = (x + 1) / n * 360.0 - 180.0;
            double maxLat = Math.Atan(Math.Sinh(Math.PI * (1.0 - 2.0 * y / n))) * 180.0 / Math.PI;
            double minLat = Math.Atan(Math.Sinh(Math.PI * (1.0 - 2.0 * (y + 1) / n))) * 180.0 / Math.PI;
            return (minLon, minLat, maxLon, maxLat);
        }

        public static Task<byte[]> GetTilePngAsync(
            CuzkBasemapLayer layer, int z, int x, int y, CancellationToken ct = default)
        {
            return GetTilePngAsync(layer, z, x, y, ct, null, null);
        }

        public static async Task<byte[]> GetTilePngAsync(
            CuzkBasemapLayer layer,
            int z,
            int x,
            int y,
            CancellationToken ct,
            string cacheDirOverride,
            HttpClient httpClientOverride = null)
        {
            if (z < 0 || z > 20)
                return null;

            int maxTile = 1 << z;
            if (x < 0 || y < 0 || x >= maxTile || y >= maxTile)
                return null;

            string cachePath = GetTileCacheFilePath(layer, z, x, y, cacheDirOverride);
            byte[] staleBytes = null;

            try
            {
                if (File.Exists(cachePath))
                {
                    var fi = new FileInfo(cachePath);
                    byte[] cached = await File.ReadAllBytesAsync(cachePath, ct).ConfigureAwait(false);
                    if (OperationalHttp.IsValidImage(cached))
                    {
                        if (DateTime.UtcNow - fi.LastWriteTimeUtc <= TileCacheTtl)
                            return cached;
                        staleBytes = cached;
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                // Ignore corrupted/locked disk cache entry and refetch.
            }

            string url = BuildTileUrl(layer, z, x, y);
            HttpClient client = httpClientOverride ?? OperationalHttp.GetSharedClient();
            var resp = await OperationalHttp.SendBytesCoreAsync(client, url, ct).ConfigureAwait(false);

            if (resp.Bytes != null && OperationalHttp.IsValidImage(resp.Bytes))
            {
                LastErrorSummary = null;
                TryWriteAtomic(cachePath, resp.Bytes);
                return resp.Bytes;
            }

            string reason = resp.Error ?? "Neplatná odpověď dlaždice ČÚZK (není obrázek PNG/JPEG)";
            LastErrorSummary = string.Format(CultureInfo.InvariantCulture, "ČÚZK tile {0}/{1}/{2}/{3}: {4}", layer, z, y, x, reason);
            AppLogger.Warn("CuzkTileService: " + LastErrorSummary);

            // Offline fallback: return stale cached tile if available, otherwise null so renderer falls back to CzechGeoData.
            return staleBytes;
        }

        private static string GetTileCacheFilePath(CuzkBasemapLayer layer, int z, int x, int y, string cacheDirOverride)
        {
            string layerDir = layer == CuzkBasemapLayer.OrtofotoWm ? "ORTOFOTO_WM" : "ZTM_WM";
            string fileName = string.Format(CultureInfo.InvariantCulture, "{0}_{1}_{2}.png", z, x, y);
            return Path.Combine(GetTileCacheDirectory(cacheDirOverride), layerDir, fileName);
        }

        private static void TryWriteAtomic(string path, byte[] bytes)
        {
            try
            {
                string dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir))
                    Directory.CreateDirectory(dir);

                string tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                File.WriteAllBytes(tmp, bytes);
                File.Move(tmp, path, true);
            }
            catch
            {
                // Disk cache write is best-effort.
            }
        }
    }
}

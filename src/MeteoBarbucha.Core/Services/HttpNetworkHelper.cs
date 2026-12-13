using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Security.Authentication;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using MeteoBarbucha.Core.Models;

namespace MeteoBarbucha.Core.Services
{
    public sealed class HttpTransportChannel
    {
        public string Name { get; set; }
        public HttpClient Client { get; set; }
    }

    /// <summary>
    /// Centralized TLS 1.2+ HTTP client factory, 3-tier corporate proxy helper (ČHMÚ intranet compatible),
    /// nested InnerException diagnostics formatter, and System.Text.Json reading helpers.
    /// </summary>
    public static class HttpNetworkHelper
    {
        public static readonly string DefaultUserAgent = "MeteoBarbuchaCZ/" + AppVersionInfo.CurrentVersion;
        public static readonly string ContactUserAgent =
            "MeteoBarbuchaCZ/" + AppVersionInfo.CurrentVersion +
            " (https://github.com/tomkvapil/MeteoBarbucha; tom.kvapil89@gmail.com)";

        public static HttpClientHandler CreateHandler(bool useProxy = true, IWebProxy explicitProxy = null)
        {
            var handler = new HttpClientHandler
            {
                SslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
                MaxConnectionsPerServer = 16,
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

            return handler;
        }

        public static HttpClient CreateHttpClient(
            TimeSpan timeout,
            string userAgent = null,
            bool useProxy = true,
            IWebProxy explicitProxy = null,
            string acceptHeader = null)
        {
            var handler = CreateHandler(useProxy, explicitProxy);
            var client = new HttpClient(handler) { Timeout = timeout };
            client.DefaultRequestHeaders.UserAgent.ParseAdd(string.IsNullOrWhiteSpace(userAgent) ? DefaultUserAgent : userAgent);
            if (!string.IsNullOrWhiteSpace(acceptHeader))
                client.DefaultRequestHeaders.Accept.ParseAdd(acceptHeader);
            return client;
        }

        /// <summary>
        /// Builds the 3-tier corporate proxy fallback transport chain:
        /// (1) System proxy with DefaultNetworkCredentials,
        /// (2) Corporate proxy probed from an external URL (e.g. api.open-meteo.com) if PAC bypasses target host,
        /// (3) Direct connection without proxy.
        /// </summary>
        public static List<HttpTransportChannel> BuildCorporateProxyTransports(
            string targetBaseUrl,
            string externalProbeUrl,
            TimeSpan timeout,
            string acceptHeader = null)
        {
            var list = new List<HttpTransportChannel>();

            string sysProxyDesc = "systémová proxy";
            Uri targetProxyUri = null;
            Uri externalProxyUri = null;
            try
            {
                IWebProxy sysProxy = WebRequest.GetSystemWebProxy();
                if (sysProxy != null)
                {
                    Uri targetUri = new Uri(targetBaseUrl);
                    Uri extUri = new Uri(externalProbeUrl);
                    if (!sysProxy.IsBypassed(targetUri))
                        targetProxyUri = sysProxy.GetProxy(targetUri);
                    if (!sysProxy.IsBypassed(extUri))
                        externalProxyUri = sysProxy.GetProxy(extUri);

                    if (targetProxyUri != null && !string.Equals(targetProxyUri.Host, targetUri.Host, StringComparison.OrdinalIgnoreCase))
                        sysProxyDesc = "systémová proxy (" + targetProxyUri.Host + ":" + targetProxyUri.Port + ")";
                    else
                        sysProxyDesc = "systémové nastavení (přímé)";
                }
            }
            catch { }

            list.Add(new HttpTransportChannel
            {
                Name = sysProxyDesc,
                Client = CreateHttpClient(timeout, DefaultUserAgent, true, null, acceptHeader)
            });

            if (externalProxyUri != null)
            {
                Uri extUri = new Uri(externalProbeUrl);
                bool extUsesRealProxy = !string.Equals(externalProxyUri.Host, extUri.Host, StringComparison.OrdinalIgnoreCase);
                bool sameAsTarget = (targetProxyUri != null &&
                                     string.Equals(targetProxyUri.AbsoluteUri, externalProxyUri.AbsoluteUri, StringComparison.OrdinalIgnoreCase));
                if (extUsesRealProxy && !sameAsTarget)
                {
                    var forcedProxy = new WebProxy(externalProxyUri, false)
                    {
                        Credentials = CredentialCache.DefaultNetworkCredentials
                    };
                    list.Add(new HttpTransportChannel
                    {
                        Name = "firemní proxy přes externí bránu (" + externalProxyUri.Host + ":" + externalProxyUri.Port + ")",
                        Client = CreateHttpClient(timeout, DefaultUserAgent, true, forcedProxy, acceptHeader)
                    });
                }
            }

            list.Add(new HttpTransportChannel
            {
                Name = "přímé spojení bez proxy",
                Client = CreateHttpClient(timeout, DefaultUserAgent, false, null, acceptHeader)
            });

            return list;
        }

        /// <summary>
        /// Formats an exception including its full nested InnerException chain so corporate firewall/proxy/DNS/TLS
        /// failures are immediately diagnosable.
        /// </summary>
        public static string FormatDetailedError(Exception ex)
        {
            if (ex == null)
                return "neznámá chyba";

            Exception cur = ex;
            while (cur is AggregateException agg && agg.InnerException != null)
                cur = agg.InnerException;

            if (cur is TaskCanceledException && cur.InnerException == null)
                return "vypršel časový limit (timeout)";

            var sb = new StringBuilder();
            int depth = 0;
            while (cur != null && depth < 6)
            {
                if (depth > 0)
                    sb.Append(" -> ");
                sb.Append(cur.GetType().Name).Append(": ").Append(cur.Message);
                cur = cur.InnerException;
                depth++;
            }
            return sb.ToString();
        }

        // --- Shared System.Text.Json extraction helpers ---

        public static bool TryGetProperty(JsonElement obj, string key, out JsonElement value)
        {
            if (obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(key, out value))
                return true;
            value = default;
            return false;
        }

        public static string GetString(JsonElement obj, string key, string fallback = null)
        {
            if (!TryGetProperty(obj, key, out JsonElement el) || el.ValueKind == JsonValueKind.Null || el.ValueKind == JsonValueKind.Undefined)
                return fallback;
            if (el.ValueKind == JsonValueKind.String)
                return el.GetString();
            return el.ToString();
        }

        public static double? GetNullableDouble(JsonElement el)
        {
            if (el.ValueKind == JsonValueKind.Null || el.ValueKind == JsonValueKind.Undefined)
                return null;
            if (el.ValueKind == JsonValueKind.Number && el.TryGetDouble(out double d))
                return (!double.IsNaN(d) && !double.IsInfinity(d)) ? (double?)d : null;
            if (el.ValueKind == JsonValueKind.String)
            {
                string s = el.GetString();
                if (!string.IsNullOrWhiteSpace(s) &&
                    double.TryParse(s.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed))
                    return (!double.IsNaN(parsed) && !double.IsInfinity(parsed)) ? (double?)parsed : null;
            }
            return null;
        }

        public static double? GetNullableDouble(JsonElement obj, string key)
        {
            if (!TryGetProperty(obj, key, out JsonElement el))
                return null;
            return GetNullableDouble(el);
        }

        public static long? GetNullableInt64(JsonElement obj, string key)
        {
            if (!TryGetProperty(obj, key, out JsonElement el))
                return null;
            if (el.ValueKind == JsonValueKind.Number && el.TryGetInt64(out long v))
                return v;
            if (el.ValueKind == JsonValueKind.String &&
                long.TryParse(el.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long ps))
                return ps;
            return null;
        }

        public static bool TryGetVarArray(JsonElement section, string baseVar, string modelId, bool isSingleModel, out JsonElement arr)
        {
            string key = baseVar + "_" + modelId;
            if (TryGetProperty(section, key, out arr) && arr.ValueKind == JsonValueKind.Array)
                return true;
            if (isSingleModel && TryGetProperty(section, baseVar, out arr) && arr.ValueKind == JsonValueKind.Array)
                return true;
            arr = default;
            return false;
        }

        public static double?[] ReadDoubleArray(JsonElement section, string baseVar, string modelId, bool isSingleModel, double scale = 1.0, int decimals = 2)
        {
            if (!TryGetVarArray(section, baseVar, modelId, isSingleModel, out JsonElement raw))
                return null;
            int len = raw.GetArrayLength();
            var arr = new double?[len];
            int i = 0;
            foreach (JsonElement item in raw.EnumerateArray())
            {
                double? v = GetNullableDouble(item);
                if (v.HasValue)
                    arr[i] = Math.Round(v.Value * scale, decimals);
                i++;
            }
            return arr;
        }
    }
}

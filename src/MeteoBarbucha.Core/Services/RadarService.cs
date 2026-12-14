using System;
using System.Collections.Generic;
using System.Formats.Tar;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using MeteoBarbucha.Core.Infrastructure;

namespace MeteoBarbucha.Core.Services
{
    public enum ChmiRadarProduct
    {
        MaxZ,
        PseudoCappi2km,
        EchoTop,
        Merge1h,
        ForecastMaxZ,
        ForecastPseudoCappi2km
    }

    public class RainViewerFrame
    {
        public long UnixTime { get; set; }
        public DateTime TimeUtc { get; set; }
        public DateTime TimeLocal { get; set; }
        public string Path { get; set; }
        public bool IsNowcast { get; set; }
        public string TileUrlTemplate { get; set; }

        public string DisplayTimeCs
        {
            get
            {
                var cz = CultureInfo.GetCultureInfo("cs-CZ");
                string time = TimeLocal.ToString("dd.MM. HH:mm", cz);
                return IsNowcast ? time + " (předp.)" : time;
            }
        }

        public string GetTileUrl(int z, int x, int y)
        {
            if (string.IsNullOrEmpty(TileUrlTemplate))
                return null;
            return TileUrlTemplate
                .Replace("{z}", z.ToString(CultureInfo.InvariantCulture))
                .Replace("{x}", x.ToString(CultureInfo.InvariantCulture))
                .Replace("{y}", y.ToString(CultureInfo.InvariantCulture));
        }
    }

    public class RainViewerCatalog
    {
        public string Host { get; set; }
        public DateTime GeneratedUtc { get; set; }
        public List<RainViewerFrame> PastFrames { get; set; }
        public List<RainViewerFrame> NowcastFrames { get; set; }

        public RainViewerCatalog()
        {
            PastFrames = new List<RainViewerFrame>();
            NowcastFrames = new List<RainViewerFrame>();
        }

        public List<RainViewerFrame> AllFrames
        {
            get
            {
                var all = new List<RainViewerFrame>(PastFrames.Count + NowcastFrames.Count);
                all.AddRange(PastFrames);
                all.AddRange(NowcastFrames);
                return all;
            }
        }
    }

    public class ChmiRadarFrame
    {
        public ChmiRadarProduct Product { get; set; }
        public string FileName { get; set; }
        public string Url { get; set; }
        public string TarEntryName { get; set; }
        public DateTime ObservedAtUtc { get; set; }
        public DateTime ObservedAtLocal { get; set; }
        public DateTime? IssueTimeUtc { get; set; }
        public int LeadMinutes { get; set; }
        public bool IsForecast { get; set; }

        public string DisplayLabelCs
        {
            get
            {
                var cz = CultureInfo.GetCultureInfo("cs-CZ");
                string baseTime = ObservedAtLocal.ToString("dd.MM. HH:mm", cz);
                if (IsForecast && LeadMinutes > 0)
                    return string.Format(cz, "{0} (+{1} min)", baseTime, LeadMinutes);
                return baseTime;
            }
        }
    }

    /// <summary>
    /// Fetches live Central Europe radar composites via RainViewer API and Czech Republic
    /// CZRAD detail / nowcasting frames via ČHMÚ OpenData (including .tar nowcast bundles).
    /// </summary>
    public static class RadarService
    {
        public const string RainViewerMapsUrl = "https://api.rainviewer.com/public/weather-maps.json";
        public const string ChmiRadarBaseUrl = "https://opendata.chmi.cz/meteorology/weather/radar/composite/";

        // Official ČHMÚ CZRAD pacz2gmaps3 Mercator composite geographic coverage (lat/lon).
        public const double ChmiRadarMinLon = 11.2673442;
        public const double ChmiRadarMaxLon = 20.7703153;
        public const double ChmiRadarMinLat = 48.0474022;
        public const double ChmiRadarMaxLat = 52.1670717;

        private const int MaxPastRainViewerFrames = 13;
        private static readonly TimeSpan RadarImageCacheTtl = TimeSpan.FromHours(6);

        private static readonly Regex HrefRegex = new Regex(
            @"href\s*=\s*""([^""/?][^""]*)""",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex ChmiRadarFileTimestampRegex = new Regex(
            @"\.(?<date>\d{8})\.(?<time>\d{4})\.(?<lead>\d+|ft\d+s\d+)\.(?<ext>png|tar)$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        public static string LastErrorSummary { get; private set; }

        public static string GetChmiProductPath(ChmiRadarProduct product)
        {
            switch (product)
            {
                case ChmiRadarProduct.MaxZ: return "maxz/png/";
                case ChmiRadarProduct.PseudoCappi2km: return "pseudocappi2km/png/";
                case ChmiRadarProduct.EchoTop: return "echotop/png/";
                case ChmiRadarProduct.Merge1h: return "merge1h/png/";
                case ChmiRadarProduct.ForecastMaxZ: return "fct_maxz/png/";
                case ChmiRadarProduct.ForecastPseudoCappi2km: return "fct_pseudocappi2km/png/";
                default: return "maxz/png/";
            }
        }

        public static string GetChmiProductDisplayNameCs(ChmiRadarProduct product)
        {
            switch (product)
            {
                case ChmiRadarProduct.MaxZ: return "MaxZ (maximální odrazivost)";
                case ChmiRadarProduct.PseudoCappi2km: return "PseudoCAPPI 2 km";
                case ChmiRadarProduct.EchoTop: return "EchoTop (výška horní hranice)";
                case ChmiRadarProduct.Merge1h: return "MERGE 1h (srážkový úhrn za 1 h)";
                case ChmiRadarProduct.ForecastMaxZ: return "Nowcasting MaxZ (+10 až +60 min)";
                case ChmiRadarProduct.ForecastPseudoCappi2km: return "Nowcasting PseudoCAPPI 2 km";
                default: return "MaxZ";
            }
        }

        public static string GetRadarCacheDirectory(string cacheDirOverride = null)
        {
            if (!string.IsNullOrEmpty(cacheDirOverride))
                return cacheDirOverride;
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            return Path.Combine(appData, "MeteoBarbucha", "cache_radar");
        }

        public static Task<RainViewerCatalog> FetchCentralEuropeCatalogAsync(CancellationToken ct = default)
        {
            return FetchCentralEuropeCatalogAsync(ct, null);
        }

        public static async Task<RainViewerCatalog> FetchCentralEuropeCatalogAsync(
            CancellationToken ct, HttpClient httpClientOverride)
        {
            HttpClient client = httpClientOverride ?? OperationalHttp.GetSharedClient();
            var resp = await OperationalHttp.SendStringCoreAsync(client, RainViewerMapsUrl, ct).ConfigureAwait(false);
            if (string.IsNullOrEmpty(resp.Content))
            {
                LastErrorSummary = "RainViewer katalog: " + (resp.Error ?? "prázdná odpověď");
                AppLogger.Warn("RadarService: " + LastErrorSummary);
                return null;
            }

            try
            {
                var catalog = ParseRainViewerCatalog(resp.Content);
                if (catalog == null)
                {
                    LastErrorSummary = "RainViewer katalog: neplatný JSON";
                    return null;
                }
                LastErrorSummary = null;
                return catalog;
            }
            catch (Exception ex)
            {
                LastErrorSummary = "RainViewer katalog: " + OperationalHttp.FormatDetailedError(ex);
                AppLogger.Warn("RadarService: " + LastErrorSummary);
                return null;
            }
        }

        public static RainViewerCatalog ParseRainViewerCatalog(string json)
        {
            if (string.IsNullOrWhiteSpace(json))
                return null;

            using (var doc = JsonDocument.Parse(json))
            {
                JsonElement root = doc.RootElement;
                string host = root.TryGetProperty("host", out JsonElement hostEl) && hostEl.ValueKind == JsonValueKind.String
                    ? hostEl.GetString().TrimEnd('/')
                    : "https://tilecache.rainviewer.com";

                long generated = root.TryGetProperty("generated", out JsonElement genEl) && genEl.TryGetInt64(out long g)
                    ? g
                    : 0;

                var catalog = new RainViewerCatalog
                {
                    Host = host,
                    GeneratedUtc = generated > 0
                        ? DateTimeOffset.FromUnixTimeSeconds(generated).UtcDateTime
                        : DateTime.UtcNow
                };

                if (root.TryGetProperty("radar", out JsonElement radarEl) && radarEl.ValueKind == JsonValueKind.Object)
                {
                    if (radarEl.TryGetProperty("past", out JsonElement pastEl) && pastEl.ValueKind == JsonValueKind.Array)
                    {
                        var parsedPast = ParseRainViewerArray(pastEl, host, isNowcast: false);
                        if (parsedPast.Count > MaxPastRainViewerFrames)
                            parsedPast = parsedPast.GetRange(parsedPast.Count - MaxPastRainViewerFrames, MaxPastRainViewerFrames);
                        catalog.PastFrames.AddRange(parsedPast);
                    }

                    if (radarEl.TryGetProperty("nowcast", out JsonElement nowcastEl) && nowcastEl.ValueKind == JsonValueKind.Array)
                    {
                        catalog.NowcastFrames.AddRange(ParseRainViewerArray(nowcastEl, host, isNowcast: true));
                    }
                }

                return catalog;
            }
        }

        private static List<RainViewerFrame> ParseRainViewerArray(JsonElement arr, string host, bool isNowcast)
        {
            var list = new List<RainViewerFrame>();
            foreach (JsonElement item in arr.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                    continue;
                if (!item.TryGetProperty("time", out JsonElement timeEl) || !timeEl.TryGetInt64(out long unixTime))
                    continue;
                if (!item.TryGetProperty("path", out JsonElement pathEl) || pathEl.ValueKind != JsonValueKind.String)
                    continue;

                string path = pathEl.GetString();
                if (string.IsNullOrWhiteSpace(path))
                    continue;

                DateTime utc = DateTimeOffset.FromUnixTimeSeconds(unixTime).UtcDateTime;
                list.Add(new RainViewerFrame
                {
                    UnixTime = unixTime,
                    TimeUtc = utc,
                    TimeLocal = OperationalHttp.UtcToPragueLocal(utc),
                    Path = path,
                    IsNowcast = isNowcast,
                    TileUrlTemplate = host + path + "/256/{z}/{x}/{y}/2/1_1.png"
                });
            }
            list.Sort((a, b) => a.UnixTime.CompareTo(b.UnixTime));
            return list;
        }

        public static async Task<byte[]> FetchCentralEuropeBasemapTileAsync(
            int z,
            int x,
            int y,
            CancellationToken ct = default,
            string cacheDirOverride = null,
            HttpClient httpClientOverride = null)
        {
            string cacheDir = Path.Combine(GetRadarCacheDirectory(cacheDirOverride), "basemap_ce");
            string filePath = Path.Combine(cacheDir, string.Format(CultureInfo.InvariantCulture, "topo_{0}_{1}_{2}.img", z, x, y));

            try
            {
                if (File.Exists(filePath))
                {
                    var fi = new FileInfo(filePath);
                    if (fi.Length > 400 && (DateTime.UtcNow - fi.LastWriteTimeUtc) < TimeSpan.FromDays(30))
                        return File.ReadAllBytes(filePath);
                }
            }
            catch { }

            string[] candidateUrls =
            {
                string.Format(CultureInfo.InvariantCulture, "https://server.arcgisonline.com/ArcGIS/rest/services/World_Topo_Map/MapServer/tile/{0}/{1}/{2}", z, y, x),
                string.Format(CultureInfo.InvariantCulture, "https://server.arcgisonline.com/ArcGIS/rest/services/Canvas/World_Light_Gray_Base/MapServer/tile/{0}/{1}/{2}", z, y, x),
                string.Format(CultureInfo.InvariantCulture, "https://tile.openstreetmap.org/{0}/{1}/{2}.png", z, x, y)
            };

            HttpClient client = httpClientOverride ?? OperationalHttp.GetSharedClient();
            foreach (string url in candidateUrls)
            {
                var resp = await OperationalHttp.SendBytesCoreAsync(client, url, ct).ConfigureAwait(false);
                if (resp.Bytes != null && resp.Bytes.Length > 400)
                {
                    try
                    {
                        Directory.CreateDirectory(cacheDir);
                        File.WriteAllBytes(filePath, resp.Bytes);
                    }
                    catch { }
                    return resp.Bytes;
                }
            }

            return null;
        }

        public static async Task<byte[]> FetchRainViewerTileAsync(
            RainViewerFrame frame,
            int z,
            int x,
            int y,
            CancellationToken ct = default,
            string cacheDirOverride = null,
            HttpClient httpClientOverride = null)
        {
            if (frame == null)
                return null;

            string url = frame.GetTileUrl(z, x, y);
            if (string.IsNullOrEmpty(url))
                return null;

            string cacheFile = Path.Combine(
                GetRadarCacheDirectory(cacheDirOverride),
                "rainviewer",
                string.Format(CultureInfo.InvariantCulture, "{0}_{1}_{2}_{3}.png", frame.UnixTime, z, x, y));

            byte[] cached = await TryReadValidCachedPngAsync(cacheFile, ct).ConfigureAwait(false);
            if (cached != null)
                return cached;

            HttpClient client = httpClientOverride ?? OperationalHttp.GetSharedClient();
            var resp = await OperationalHttp.SendBytesCoreAsync(client, url, ct).ConfigureAwait(false);
            if (resp.Bytes != null && OperationalHttp.IsValidPng(resp.Bytes))
            {
                TryWriteCacheFile(cacheFile, resp.Bytes);
                return resp.Bytes;
            }

            LastErrorSummary = "RainViewer dlaždice: " + (resp.Error ?? "neplatný PNG");
            return null;
        }

        public static Task<List<ChmiRadarFrame>> FetchChmiRadarFramesAsync(
            ChmiRadarProduct product, int maxFrames = 12, CancellationToken ct = default)
        {
            return FetchChmiRadarFramesAsync(product, maxFrames, ct, null, null);
        }

        public static async Task<List<ChmiRadarFrame>> FetchChmiRadarFramesAsync(
            ChmiRadarProduct product,
            int maxFrames,
            CancellationToken ct,
            HttpClient httpClientOverride,
            string cacheDirOverride = null)
        {
            string baseUrl = ChmiRadarBaseUrl + GetChmiProductPath(product);
            var listingResp = await OperationalHttp.GetChmiStringAsync(baseUrl, ct, httpClientOverride).ConfigureAwait(false);
            if (string.IsNullOrEmpty(listingResp.Content))
            {
                LastErrorSummary = string.Format(
                    CultureInfo.InvariantCulture,
                    "ČHMÚ radar ({0}): {1}",
                    product,
                    listingResp.Error ?? "prázdný výpis");
                AppLogger.Warn("RadarService: " + LastErrorSummary);
                return new List<ChmiRadarFrame>();
            }

            var directPngs = ParseChmiRadarDirectoryListing(listingResp.Content, product, baseUrl);
            if (directPngs.Count > 0)
            {
                LastErrorSummary = null;
                if (maxFrames > 0 && directPngs.Count > maxFrames)
                    return directPngs.GetRange(directPngs.Count - maxFrames, maxFrames);
                return directPngs;
            }

            // For nowcast products (fct_maxz / fct_pseudocappi2km), ČHMÚ OpenData publishes .tar bundles
            // containing 6 PNG frames (+10 .. +60 min).
            var tarArchives = ParseChmiRadarTarListing(listingResp.Content, baseUrl);
            if (tarArchives.Count > 0)
            {
                var latestTar = tarArchives[tarArchives.Count - 1];
                var tarFrames = await ExtractNowcastFramesFromTarAsync(
                    product, latestTar.FileName, latestTar.Url, latestTar.IssueTimeUtc, ct, httpClientOverride, cacheDirOverride).ConfigureAwait(false);

                if (maxFrames > 0 && tarFrames.Count > maxFrames)
                    return tarFrames.GetRange(0, maxFrames);
                return tarFrames;
            }

            return new List<ChmiRadarFrame>();
        }

        public static List<ChmiRadarFrame> ParseChmiRadarDirectoryListing(
            string html, ChmiRadarProduct product, string baseUrl)
        {
            var frames = new List<ChmiRadarFrame>();
            if (string.IsNullOrEmpty(html))
                return frames;

            string normalizedBase = (baseUrl ?? string.Empty).TrimEnd('/') + "/";
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool isForecast = product == ChmiRadarProduct.ForecastMaxZ || product == ChmiRadarProduct.ForecastPseudoCappi2km;

            foreach (Match m in HrefRegex.Matches(html))
            {
                string href = m.Groups[1].Value;
                if (!href.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (!seen.Add(href))
                    continue;

                DateTime obsUtc;
                int leadMinutes;
                if (!TryParseChmiRadarFileName(href, out obsUtc, out leadMinutes))
                    continue;

                frames.Add(new ChmiRadarFrame
                {
                    Product = product,
                    FileName = href,
                    Url = normalizedBase + href,
                    ObservedAtUtc = obsUtc,
                    ObservedAtLocal = OperationalHttp.UtcToPragueLocal(obsUtc),
                    LeadMinutes = leadMinutes,
                    IsForecast = isForecast || leadMinutes > 0
                });
            }

            frames.Sort((a, b) => a.ObservedAtUtc.CompareTo(b.ObservedAtUtc));
            return frames;
        }

        private static List<(string FileName, string Url, DateTime IssueTimeUtc)> ParseChmiRadarTarListing(
            string html, string baseUrl)
        {
            var list = new List<(string FileName, string Url, DateTime IssueTimeUtc)>();
            string normalizedBase = (baseUrl ?? string.Empty).TrimEnd('/') + "/";
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (Match m in HrefRegex.Matches(html))
            {
                string href = m.Groups[1].Value;
                if (!href.EndsWith(".tar", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (!seen.Add(href))
                    continue;

                DateTime issueUtc;
                int dummyLead;
                if (!TryParseChmiRadarFileName(href, out issueUtc, out dummyLead))
                    continue;

                list.Add((href, normalizedBase + href, issueUtc));
            }

            list.Sort((a, b) => a.IssueTimeUtc.CompareTo(b.IssueTimeUtc));
            return list;
        }

        private static async Task<List<ChmiRadarFrame>> ExtractNowcastFramesFromTarAsync(
            ChmiRadarProduct product,
            string tarFileName,
            string tarUrl,
            DateTime issueUtc,
            CancellationToken ct,
            HttpClient httpClientOverride,
            string cacheDirOverride)
        {
            var frames = new List<ChmiRadarFrame>();
            var tarResp = await OperationalHttp.GetChmiBytesAsync(tarUrl, ct, httpClientOverride).ConfigureAwait(false);
            if (tarResp.Bytes == null || tarResp.Bytes.Length == 0)
            {
                LastErrorSummary = "ČHMÚ nowcasting TAR: " + (tarResp.Error ?? "prázdný archiv");
                AppLogger.Warn("RadarService: " + LastErrorSummary);
                return frames;
            }

            try
            {
                using (var ms = new MemoryStream(tarResp.Bytes))
                using (var reader = new TarReader(ms))
                {
                    TarEntry entry;
                    while ((entry = await reader.GetNextEntryAsync(false, ct).ConfigureAwait(false)) != null)
                    {
                        if (entry.EntryType != TarEntryType.RegularFile && entry.EntryType != TarEntryType.V7RegularFile)
                            continue;
                        if (string.IsNullOrEmpty(entry.Name) || !entry.Name.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
                            continue;

                        string entryFileName = Path.GetFileName(entry.Name);
                        DateTime validUtc;
                        int leadMin;
                        if (!TryParseChmiRadarFileName(entryFileName, out validUtc, out leadMin))
                            continue;

                        if (entry.DataStream != null)
                        {
                            using (var pngMs = new MemoryStream())
                            {
                                await entry.DataStream.CopyToAsync(pngMs, ct).ConfigureAwait(false);
                                byte[] pngBytes = pngMs.ToArray();
                                if (OperationalHttp.IsValidPng(pngBytes))
                                {
                                    string cachePath = GetChmiFrameCachePath(product, entryFileName, cacheDirOverride);
                                    TryWriteCacheFile(cachePath, pngBytes);
                                }
                            }
                        }

                        frames.Add(new ChmiRadarFrame
                        {
                            Product = product,
                            FileName = entryFileName,
                            Url = tarUrl,
                            TarEntryName = entry.Name,
                            ObservedAtUtc = validUtc,
                            ObservedAtLocal = OperationalHttp.UtcToPragueLocal(validUtc),
                            IssueTimeUtc = issueUtc,
                            LeadMinutes = leadMin,
                            IsForecast = true
                        });
                    }
                }

                frames.Sort((a, b) => a.ObservedAtUtc.CompareTo(b.ObservedAtUtc));
                LastErrorSummary = null;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                LastErrorSummary = "ČHMÚ nowcasting TAR (" + tarFileName + "): " + OperationalHttp.FormatDetailedError(ex);
                AppLogger.Warn("RadarService: " + LastErrorSummary);
            }

            return frames;
        }

        public static async Task<byte[]> FetchChmiRadarImageAsync(
            ChmiRadarFrame frame,
            CancellationToken ct = default,
            string cacheDirOverride = null,
            HttpClient httpClientOverride = null)
        {
            if (frame == null || string.IsNullOrEmpty(frame.FileName))
                return null;

            string cachePath = GetChmiFrameCachePath(frame.Product, frame.FileName, cacheDirOverride);
            byte[] cached = await TryReadValidCachedPngAsync(cachePath, ct).ConfigureAwait(false);
            if (cached != null)
                return cached;

            if (string.IsNullOrEmpty(frame.Url))
                return null;

            // If frame came from a .tar bundle and wasn't already cached (e.g. different cacheDir), re-extract it.
            if (!string.IsNullOrEmpty(frame.TarEntryName))
            {
                var tarResp = await OperationalHttp.GetChmiBytesAsync(frame.Url, ct, httpClientOverride).ConfigureAwait(false);
                if (tarResp.Bytes == null || tarResp.Bytes.Length == 0)
                    return null;

                try
                {
                    using (var ms = new MemoryStream(tarResp.Bytes))
                    using (var reader = new TarReader(ms))
                    {
                        TarEntry entry;
                        while ((entry = await reader.GetNextEntryAsync(false, ct).ConfigureAwait(false)) != null)
                        {
                            if (!string.Equals(entry.Name, frame.TarEntryName, StringComparison.OrdinalIgnoreCase) &&
                                !string.Equals(Path.GetFileName(entry.Name), frame.FileName, StringComparison.OrdinalIgnoreCase))
                                continue;

                            if (entry.DataStream != null)
                            {
                                using (var pngMs = new MemoryStream())
                                {
                                    await entry.DataStream.CopyToAsync(pngMs, ct).ConfigureAwait(false);
                                    byte[] pngBytes = pngMs.ToArray();
                                    if (OperationalHttp.IsValidPng(pngBytes))
                                    {
                                        TryWriteCacheFile(cachePath, pngBytes);
                                        return pngBytes;
                                    }
                                }
                            }
                        }
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    LastErrorSummary = "ČHMÚ TAR extrakce: " + OperationalHttp.FormatDetailedError(ex);
                }
                return null;
            }

            var resp = await OperationalHttp.GetChmiBytesAsync(frame.Url, ct, httpClientOverride).ConfigureAwait(false);
            if (resp.Bytes != null && OperationalHttp.IsValidPng(resp.Bytes))
            {
                TryWriteCacheFile(cachePath, resp.Bytes);
                return resp.Bytes;
            }

            LastErrorSummary = "ČHMÚ radar PNG (" + frame.FileName + "): " + (resp.Error ?? "neplatný PNG");
            AppLogger.Warn("RadarService: " + LastErrorSummary);
            return null;
        }

        public static bool TryParseChmiRadarFileName(string fileName, out DateTime timestampUtc, out int leadMinutes)
        {
            timestampUtc = DateTime.MinValue;
            leadMinutes = 0;
            if (string.IsNullOrEmpty(fileName))
                return false;

            Match m = ChmiRadarFileTimestampRegex.Match(fileName);
            if (!m.Success)
                return false;

            string stamp = m.Groups["date"].Value + m.Groups["time"].Value;
            if (!DateTime.TryParseExact(stamp, "yyyyMMddHHmm", CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out timestampUtc))
            {
                return false;
            }

            string leadStr = m.Groups["lead"].Value;
            if (int.TryParse(leadStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsedLead))
            {
                // Merge1h files end with ".60.png" (60-min accumulation period, not forecast lead).
                if (!fileName.Contains(".merge.", StringComparison.OrdinalIgnoreCase))
                    leadMinutes = parsedLead;
            }

            return true;
        }

        private static string GetChmiFrameCachePath(ChmiRadarProduct product, string fileName, string cacheDirOverride)
        {
            string safeName = Path.GetFileName(fileName);
            return Path.Combine(GetRadarCacheDirectory(cacheDirOverride), "chmi", product.ToString(), safeName);
        }

        private static async Task<byte[]> TryReadValidCachedPngAsync(string path, CancellationToken ct)
        {
            try
            {
                if (!File.Exists(path))
                    return null;
                var fi = new FileInfo(path);
                if (DateTime.UtcNow - fi.LastWriteTimeUtc > RadarImageCacheTtl)
                    return null;
                byte[] bytes = await File.ReadAllBytesAsync(path, ct).ConfigureAwait(false);
                return OperationalHttp.IsValidPng(bytes) ? bytes : null;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                return null;
            }
        }

        private static void TryWriteCacheFile(string path, byte[] bytes)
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
            }
        }
    }
}

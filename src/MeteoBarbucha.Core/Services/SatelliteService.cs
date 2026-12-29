using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using MeteoBarbucha.Core.Infrastructure;

namespace MeteoBarbucha.Core.Services
{
    public enum EumetSatLayer
    {
        MtgGeoColour,
        MsgAirmass,
        MsgMicrophysics,
        MsgIr108,
        MsgNatural
    }

    public enum ChmiSatChannel
    {
        Microphysics24h,
        NightMicrophysics,
        Airmass,
        Ir108Bt,
        Ir108,
        Wv062,
        VisIr
    }

    public class EuropeSatelliteImage
    {
        public EumetSatLayer Layer { get; set; }
        public string LayerDisplayNameCs { get; set; }
        public string SourceLabel { get; set; }
        public bool UsedDwdFallback { get; set; }
        public byte[] ImageBytes { get; set; }
        public string ContentType { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }
        public DateTime FetchedAtUtc { get; set; }
        public double BboxMinX { get; set; }
        public double BboxMinY { get; set; }
        public double BboxMaxX { get; set; }
        public double BboxMaxY { get; set; }
    }

    public class EumetSatelliteFrame
    {
        public EumetSatLayer Layer { get; set; }
        public DateTime ObservedAtUtc { get; set; }
        public DateTime ObservedAtLocal { get; set; }
        public string Url { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }

        public string DisplayLabelCs
        {
            get
            {
                var cz = CultureInfo.GetCultureInfo("cs-CZ");
                return ObservedAtLocal.ToString("dd.MM. HH:mm", cz);
            }
        }
    }

    public class ChmiSatelliteFrame
    {
        public ChmiSatChannel Channel { get; set; }
        public string ChannelFolder { get; set; }
        public string Domain { get; set; }
        public string FileName { get; set; }
        public string Url { get; set; }
        public DateTime ObservedAtUtc { get; set; }
        public DateTime ObservedAtLocal { get; set; }

        public string DisplayLabelCs
        {
            get
            {
                var cz = CultureInfo.GetCultureInfo("cs-CZ");
                return ObservedAtLocal.ToString("dd.MM. HH:mm", cz);
            }
        }
    }

    public class ChmiSatelliteCatalog
    {
        public ChmiSatChannel RequestedChannel { get; set; }
        public ChmiSatChannel EffectiveChannel { get; set; }
        public string Domain { get; set; }
        public List<ChmiSatelliteFrame> Frames { get; set; }
        public bool IsDaytimeChannelStale { get; set; }
        public string NoticeCs { get; set; }

        public ChmiSatelliteCatalog()
        {
            Frames = new List<ChmiSatelliteFrame>();
        }
    }

    /// <summary>
    /// Fetches European geostationary satellite imagery from EUMETSAT EUMETView WMS (with DWD
    /// GeoServer WMS fallback) and all 7 ČHMÚ OpenData GEO satellite channels across cz/ce/eu domains.
    /// Handles daytime-only vis-ir channel gracefully after sunset without throwing.
    /// </summary>
    public static class SatelliteService
    {
        public const double EuropeBboxMinX = -2226389.0;
        public const double EuropeBboxMinY = 4163881.0;
        public const double EuropeBboxMaxX = 4452779.0;
        public const double EuropeBboxMaxY = 8859142.0;

        public const string EumetViewWmsBaseUrl = "https://view.eumetsat.int/geoserver/wms";
        public const string DwdFallbackWmsBaseUrl = "https://maps.dwd.de/geoserver/dwd/wms";
        public const string DwdFallbackLayerName = "dwd:Satellite_meteosat_1km_euat_rgb_day_hrv_and_night_ir108_3h";
        public const string ChmiSatBaseUrl = "https://opendata.chmi.cz/meteorology/weather/satellite/geo/";

        private static readonly TimeSpan SatImageCacheTtl = TimeSpan.FromHours(6);
        private static readonly TimeSpan VisIrDaytimeStaleThreshold = TimeSpan.FromHours(2);

        private static readonly Regex HrefRegex = new Regex(
            @"href\s*=\s*""([^""/?][^""]*)""",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex ChmiSatFileRegex = new Regex(
            @"^(?<stamp>\d{12})_geo_(?<ch>[^_]+)_(?<dom>cz|ce|eu)\.(?:jpg|jpeg|png)$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        public static string LastErrorSummary { get; private set; }

        public static string GetEumetLayerName(EumetSatLayer layer)
        {
            switch (layer)
            {
                case EumetSatLayer.MtgGeoColour: return "mtg_fd:rgb_geocolour";
                case EumetSatLayer.MsgAirmass: return "msg_fes:rgb_airmass";
                case EumetSatLayer.MsgMicrophysics: return "msg_fes:rgb_microphysics";
                case EumetSatLayer.MsgIr108: return "msg_fes:ir108";
                case EumetSatLayer.MsgNatural: return "msg_fes:rgb_natural";
                default: return "mtg_fd:rgb_geocolour";
            }
        }

        public static string GetEumetLayerDisplayNameCs(EumetSatLayer layer)
        {
            switch (layer)
            {
                case EumetSatLayer.MtgGeoColour: return "MTG-I1 GeoColour (den/noc)";
                case EumetSatLayer.MsgAirmass: return "MSG Airmass RGB (vzduchové hmoty)";
                case EumetSatLayer.MsgMicrophysics: return "MSG Microphysics (nízká oblačnost / mlhy)";
                case EumetSatLayer.MsgIr108: return "MSG IR 10,8 µm";
                case EumetSatLayer.MsgNatural: return "MSG Natural Colour RGB (denní)";
                default: return "MTG-I1 GeoColour";
            }
        }

        public static string GetChmiChannelFolder(ChmiSatChannel channel)
        {
            switch (channel)
            {
                case ChmiSatChannel.Microphysics24h: return "24M";
                case ChmiSatChannel.NightMicrophysics: return "night-M";
                case ChmiSatChannel.Airmass: return "airmass";
                case ChmiSatChannel.Ir108Bt: return "ir108BT";
                case ChmiSatChannel.Ir108: return "ir108";
                case ChmiSatChannel.Wv062: return "wv062";
                case ChmiSatChannel.VisIr: return "vis-ir";
                default: return "24M";
            }
        }

        public static string GetChmiChannelDisplayNameCs(ChmiSatChannel channel)
        {
            switch (channel)
            {
                case ChmiSatChannel.Microphysics24h: return "24M (24h Microphysics)";
                case ChmiSatChannel.NightMicrophysics: return "Night-M (noční mlhy / nízká oblačnost)";
                case ChmiSatChannel.Airmass: return "Airmass RGB";
                case ChmiSatChannel.Ir108Bt: return "IR 10,8 µm (teplota vrcholků BT)";
                case ChmiSatChannel.Ir108: return "IR 10,8 µm (šedotónový)";
                case ChmiSatChannel.Wv062: return "WV 6,2 µm (vodní pára)";
                case ChmiSatChannel.VisIr: return "VIS-IR (denní kombinovaný)";
                default: return "24M";
            }
        }

        public static string NormalizeDomain(string domain)
        {
            if (string.IsNullOrWhiteSpace(domain))
                return "cz";
            string d = domain.Trim().ToLowerInvariant();
            if (d == "cz" || d == "ce" || d == "eu")
                return d;
            return "cz";
        }

        public static string BuildEumetViewWmsUrl(EumetSatLayer layer, int width, int height, DateTime? timeUtc = null)
        {
            int w = Math.Max(64, Math.Min(2048, width));
            int h = Math.Max(64, Math.Min(2048, height));
            string timePart = timeUtc.HasValue
                ? "&TIME=" + Uri.EscapeDataString(timeUtc.Value.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:00Z", CultureInfo.InvariantCulture))
                : "";
            return string.Format(
                CultureInfo.InvariantCulture,
                "{0}?SERVICE=WMS&VERSION=1.3.0&REQUEST=GetMap&LAYERS={1}&CRS=EPSG:3857&BBOX={2:0},{3:0},{4:0},{5:0}&WIDTH={6}&HEIGHT={7}&FORMAT=image/jpeg{8}",
                EumetViewWmsBaseUrl,
                Uri.EscapeDataString(GetEumetLayerName(layer)),
                EuropeBboxMinX, EuropeBboxMinY, EuropeBboxMaxX, EuropeBboxMaxY,
                w, h,
                timePart);
        }

        /// <summary>
        /// Builds a chronological time series of EUMETSAT EUMETView WMS frames (oldest -> newest)
        /// using 15-minute intervals over the past ~3 hours so animation playback works smoothly
        /// across all 5 MTG/MSG European layers.
        /// </summary>
        public static List<EumetSatelliteFrame> BuildEumetTimeSeriesCatalog(
            EumetSatLayer layer,
            int frameCount = 12,
            int width = 1080,
            int height = 760,
            DateTime? nowUtcOverride = null)
        {
            int count = Math.Clamp(frameCount, 2, 24);
            DateTime nowUtc = (nowUtcOverride ?? DateTime.UtcNow).ToUniversalTime();
            // Satellite processing latency is ~15-20 min; round down to previous 15-min UTC slot
            DateTime latest = new DateTime(nowUtc.Year, nowUtc.Month, nowUtc.Day, nowUtc.Hour, nowUtc.Minute, 0, DateTimeKind.Utc)
                .AddMinutes(-20);
            latest = latest.AddMinutes(-(latest.Minute % 15));

            var frames = new List<EumetSatelliteFrame>(count);
            for (int i = count - 1; i >= 0; i--)
            {
                DateTime utc = latest.AddMinutes(-15 * i);
                frames.Add(new EumetSatelliteFrame
                {
                    Layer = layer,
                    ObservedAtUtc = utc,
                    ObservedAtLocal = OperationalHttp.UtcToPragueLocal(utc),
                    Width = width,
                    Height = height,
                    Url = BuildEumetViewWmsUrl(layer, width, height, utc)
                });
            }
            return frames;
        }

        public static async Task<byte[]> FetchEumetFrameBytesAsync(
            EumetSatelliteFrame frame,
            CancellationToken ct = default,
            HttpClient httpClientOverride = null)
        {
            if (frame == null || string.IsNullOrWhiteSpace(frame.Url))
                return null;

            string cacheDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "MeteoBarbucha",
                "cache_satellite",
                "eumetsat");
            string fileName = string.Format(
                CultureInfo.InvariantCulture,
                "{0}_{1:yyyyMMddHHmm}_{2}x{3}.jpg",
                frame.Layer, frame.ObservedAtUtc.ToUniversalTime(), frame.Width, frame.Height);
            string cachePath = Path.Combine(cacheDir, fileName);

            try
            {
                if (File.Exists(cachePath))
                {
                    var fi = new FileInfo(cachePath);
                    if (DateTime.UtcNow - fi.LastWriteTimeUtc <= SatImageCacheTtl)
                    {
                        byte[] cached = await File.ReadAllBytesAsync(cachePath, ct).ConfigureAwait(false);
                        if (OperationalHttp.IsValidImage(cached))
                            return cached;
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch { }

            HttpClient client = httpClientOverride ?? OperationalHttp.GetSharedClient();
            var resp = await OperationalHttp.SendBytesCoreAsync(client, frame.Url, ct).ConfigureAwait(false);
            if (resp.Bytes != null && OperationalHttp.IsValidImage(resp.Bytes))
            {
                try
                {
                    Directory.CreateDirectory(cacheDir);
                    string tmp = cachePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
                    File.WriteAllBytes(tmp, resp.Bytes);
                    File.Move(tmp, cachePath, true);
                }
                catch { }
                return resp.Bytes;
            }
            return null;
        }

        public static string BuildDwdFallbackWmsUrl(int width, int height)
        {
            int w = Math.Max(64, Math.Min(2048, width));
            int h = Math.Max(64, Math.Min(2048, height));
            return string.Format(
                CultureInfo.InvariantCulture,
                "{0}?SERVICE=WMS&VERSION=1.3.0&REQUEST=GetMap&LAYERS={1}&CRS=EPSG:3857&BBOX={2:0},{3:0},{4:0},{5:0}&WIDTH={6}&HEIGHT={7}&FORMAT=image/jpeg",
                DwdFallbackWmsBaseUrl,
                Uri.EscapeDataString(DwdFallbackLayerName),
                EuropeBboxMinX, EuropeBboxMinY, EuropeBboxMaxX, EuropeBboxMaxY,
                w, h);
        }

        public static Task<EuropeSatelliteImage> FetchEumetViewEuropeAsync(
            EumetSatLayer layer, int width = 960, int height = 676, CancellationToken ct = default)
        {
            return FetchEumetViewEuropeAsync(layer, width, height, ct, null);
        }

        public static async Task<EuropeSatelliteImage> FetchEumetViewEuropeAsync(
            EumetSatLayer layer,
            int width,
            int height,
            CancellationToken ct,
            HttpClient httpClientOverride)
        {
            int w = Math.Max(64, Math.Min(2048, width));
            int h = Math.Max(64, Math.Min(2048, height));
            HttpClient client = httpClientOverride ?? OperationalHttp.GetSharedClient();

            string primaryUrl = BuildEumetViewWmsUrl(layer, w, h);
            var primaryResp = await OperationalHttp.SendBytesCoreAsync(client, primaryUrl, ct).ConfigureAwait(false);
            if (primaryResp.Bytes != null && OperationalHttp.IsValidImage(primaryResp.Bytes))
            {
                LastErrorSummary = null;
                return new EuropeSatelliteImage
                {
                    Layer = layer,
                    LayerDisplayNameCs = GetEumetLayerDisplayNameCs(layer),
                    SourceLabel = "EUMETSAT EUMETView",
                    UsedDwdFallback = false,
                    ImageBytes = primaryResp.Bytes,
                    ContentType = primaryResp.ContentType ?? "image/jpeg",
                    Width = w,
                    Height = h,
                    FetchedAtUtc = DateTime.UtcNow,
                    BboxMinX = EuropeBboxMinX,
                    BboxMinY = EuropeBboxMinY,
                    BboxMaxX = EuropeBboxMaxX,
                    BboxMaxY = EuropeBboxMaxY
                };
            }

            string primaryErr = primaryResp.Error ?? "neplatný obrázek (WMS výjimka)";
            AppLogger.Warn("SatelliteService: EUMETView (" + layer + ") selhal (" + primaryErr + "), zkouším zálohu DWD WMS.");

            string fallbackUrl = BuildDwdFallbackWmsUrl(w, h);
            var fallbackResp = await OperationalHttp.SendBytesCoreAsync(client, fallbackUrl, ct).ConfigureAwait(false);
            if (fallbackResp.Bytes != null && OperationalHttp.IsValidImage(fallbackResp.Bytes))
            {
                LastErrorSummary = "EUMETView nedostupný (" + primaryErr + "), použita záloha DWD.";
                return new EuropeSatelliteImage
                {
                    Layer = layer,
                    LayerDisplayNameCs = "DWD Meteosat (záloha)",
                    SourceLabel = "DWD GeoServer (záloha)",
                    UsedDwdFallback = true,
                    ImageBytes = fallbackResp.Bytes,
                    ContentType = fallbackResp.ContentType ?? "image/jpeg",
                    Width = w,
                    Height = h,
                    FetchedAtUtc = DateTime.UtcNow,
                    BboxMinX = EuropeBboxMinX,
                    BboxMinY = EuropeBboxMinY,
                    BboxMaxX = EuropeBboxMaxX,
                    BboxMaxY = EuropeBboxMaxY
                };
            }

            LastErrorSummary = "EUMETView (" + primaryErr + ") i DWD záloha (" + (fallbackResp.Error ?? "neplatný obrázek") + ") selhaly.";
            AppLogger.Warn("SatelliteService: " + LastErrorSummary);
            return null;
        }

        public static async Task<List<ChmiSatelliteFrame>> FetchChmiSatelliteFramesAsync(
            ChmiSatChannel channel,
            string domain = "cz",
            int maxFrames = 12,
            CancellationToken ct = default)
        {
            var catalog = await FetchChmiSatelliteCatalogAsync(channel, domain, maxFrames, ct, null, null).ConfigureAwait(false);
            return catalog != null ? catalog.Frames : new List<ChmiSatelliteFrame>();
        }

        public static async Task<ChmiSatelliteCatalog> FetchChmiSatelliteCatalogAsync(
            ChmiSatChannel channel,
            string domain = "cz",
            int maxFrames = 12,
            CancellationToken ct = default,
            HttpClient httpClientOverride = null,
            DateTime? utcNowOverride = null)
        {
            string normDomain = NormalizeDomain(domain);
            string folder = GetChmiChannelFolder(channel);
            string baseUrl = ChmiSatBaseUrl + folder + "/";
            DateTime nowUtc = utcNowOverride ?? DateTime.UtcNow;

            var catalog = new ChmiSatelliteCatalog
            {
                RequestedChannel = channel,
                EffectiveChannel = channel,
                Domain = normDomain
            };

            var listingResp = await OperationalHttp.GetChmiStringAsync(baseUrl, ct, httpClientOverride).ConfigureAwait(false);
            if (string.IsNullOrEmpty(listingResp.Content))
            {
                LastErrorSummary = "ČHMÚ družice (" + folder + "): " + (listingResp.Error ?? "prázdný výpis");
                AppLogger.Warn("SatelliteService: " + LastErrorSummary);

                if (channel == ChmiSatChannel.VisIr)
                {
                    catalog.IsDaytimeChannelStale = true;
                    catalog.NoticeCs = "Denní kanál VIS-IR není aktuálně dostupný (po západu slunce nebo výpadek spojení).";
                }
                return catalog;
            }

            var frames = ParseChmiSatelliteDirectoryListing(listingResp.Content, channel, normDomain, baseUrl);

            // After sunset, vis-ir stops generating _cz frames earlier than _ce/_eu (and eventually stops all domains).
            // Never throw: if requested domain is empty for vis-ir, gracefully check ce -> eu and attach a Czech notice.
            if (channel == ChmiSatChannel.VisIr)
            {
                if (frames.Count == 0 && !string.Equals(normDomain, "ce", StringComparison.OrdinalIgnoreCase))
                {
                    var ceFrames = ParseChmiSatelliteDirectoryListing(listingResp.Content, channel, "ce", baseUrl);
                    if (ceFrames.Count > 0)
                    {
                        frames = ceFrames;
                        catalog.Domain = "ce";
                    }
                    else
                    {
                        var euFrames = ParseChmiSatelliteDirectoryListing(listingResp.Content, channel, "eu", baseUrl);
                        if (euFrames.Count > 0)
                        {
                            frames = euFrames;
                            catalog.Domain = "eu";
                        }
                    }
                }

                if (frames.Count == 0)
                {
                    catalog.IsDaytimeChannelStale = true;
                    catalog.NoticeCs = "Kanál VIS-IR je dostupný pouze za denního světla — po západu slunce přepněte na 24M nebo Night-M.";
                    LastErrorSummary = null;
                    return catalog;
                }

                DateTime latestUtc = frames[frames.Count - 1].ObservedAtUtc;
                if (nowUtc - latestUtc > VisIrDaytimeStaleThreshold)
                {
                    var cz = CultureInfo.GetCultureInfo("cs-CZ");
                    catalog.IsDaytimeChannelStale = true;
                    catalog.NoticeCs = string.Format(
                        cz,
                        "Kanál VIS-IR je pouze denní — zobrazen poslední denní snímek z {0:dd.MM. HH:mm} (pro noc doporučujeme 24M nebo Night-M).",
                        frames[frames.Count - 1].ObservedAtLocal);
                }
            }

            if (maxFrames > 0 && frames.Count > maxFrames)
                frames = frames.GetRange(frames.Count - maxFrames, maxFrames);

            catalog.Frames = frames;
            LastErrorSummary = null;
            return catalog;
        }

        public static List<ChmiSatelliteFrame> ParseChmiSatelliteDirectoryListing(
            string html, ChmiSatChannel channel, string domain, string baseUrl)
        {
            var list = new List<ChmiSatelliteFrame>();
            if (string.IsNullOrEmpty(html))
                return list;

            string normDomain = NormalizeDomain(domain);
            string folder = GetChmiChannelFolder(channel);
            string normalizedBase = (baseUrl ?? string.Empty).TrimEnd('/') + "/";
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (Match m in HrefRegex.Matches(html))
            {
                string href = m.Groups[1].Value;
                if (!seen.Add(href))
                    continue;

                Match fm = ChmiSatFileRegex.Match(href);
                if (!fm.Success)
                    continue;

                if (!string.Equals(fm.Groups["dom"].Value, normDomain, StringComparison.OrdinalIgnoreCase))
                    continue;

                if (!DateTime.TryParseExact(
                    fm.Groups["stamp"].Value,
                    "yyyyMMddHHmm",
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                    out DateTime obsUtc))
                {
                    continue;
                }

                list.Add(new ChmiSatelliteFrame
                {
                    Channel = channel,
                    ChannelFolder = folder,
                    Domain = normDomain,
                    FileName = href,
                    Url = normalizedBase + href,
                    ObservedAtUtc = obsUtc,
                    ObservedAtLocal = OperationalHttp.UtcToPragueLocal(obsUtc)
                });
            }

            list.Sort((a, b) => a.ObservedAtUtc.CompareTo(b.ObservedAtUtc));
            return list;
        }

        public static async Task<byte[]> FetchChmiSatelliteImageAsync(
            ChmiSatelliteFrame frame,
            CancellationToken ct = default,
            string cacheDirOverride = null,
            HttpClient httpClientOverride = null)
        {
            if (frame == null || string.IsNullOrEmpty(frame.Url) || string.IsNullOrEmpty(frame.FileName))
                return null;

            string cacheDir = !string.IsNullOrEmpty(cacheDirOverride)
                ? cacheDirOverride
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MeteoBarbucha", "cache_satellite");
            string cachePath = Path.Combine(cacheDir, frame.ChannelFolder ?? "geo", Path.GetFileName(frame.FileName));

            try
            {
                if (File.Exists(cachePath))
                {
                    var fi = new FileInfo(cachePath);
                    if (DateTime.UtcNow - fi.LastWriteTimeUtc <= SatImageCacheTtl)
                    {
                        byte[] cached = await File.ReadAllBytesAsync(cachePath, ct).ConfigureAwait(false);
                        if (OperationalHttp.IsValidImage(cached))
                            return cached;
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch { }

            var resp = await OperationalHttp.GetChmiBytesAsync(frame.Url, ct, httpClientOverride).ConfigureAwait(false);
            if (resp.Bytes != null && OperationalHttp.IsValidImage(resp.Bytes))
            {
                try
                {
                    string dir = Path.GetDirectoryName(cachePath);
                    if (!string.IsNullOrEmpty(dir))
                        Directory.CreateDirectory(dir);
                    string tmp = cachePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
                    File.WriteAllBytes(tmp, resp.Bytes);
                    File.Move(tmp, cachePath, true);
                }
                catch { }
                return resp.Bytes;
            }

            LastErrorSummary = "ČHMÚ družice obrázek (" + frame.FileName + "): " + (resp.Error ?? "neplatný obrázek");
            AppLogger.Warn("SatelliteService: " + LastErrorSummary);
            return null;
        }
    }
}

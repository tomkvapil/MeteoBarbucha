using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using MeteoBarbucha.Core.Infrastructure;
using MeteoBarbucha.Core.Models;

namespace MeteoBarbucha.Core.Services
{
    public class SynopticServiceInfo
    {
        public string Id { get; set; }
        public string ShortName { get; set; }
        public string DisplayName { get; set; }
        public string Country { get; set; }
        public bool SupportsAnalysis { get; set; }
        public bool SupportsForecast { get; set; }
        public RgbaColor AccentColor { get; set; }
        public string DefaultTextBulletinId { get; set; }
    }

    public class SynopticChartItem
    {
        public string ServiceId { get; set; }
        public string ServiceName { get; set; }
        public bool IsAnalysis { get; set; }
        public DateTime ValidUtc { get; set; }
        public DateTime? RunUtc { get; set; }
        public int? LeadHours { get; set; }
        public string ImageUrl { get; set; }
        public RgbaColor AccentColor { get; set; }

        public string FormatShortTag()
        {
            string utc = ValidUtc.ToString("dd.MM. HH:mm 'UTC'", CultureInfo.InvariantCulture);
            if (IsAnalysis)
                return "Analýza " + utc;
            if (LeadHours.HasValue)
                return string.Format(CultureInfo.InvariantCulture, "+{0} h ({1})", LeadHours.Value, utc);
            return "Předpověď " + utc;
        }
    }

    public class SynopticTextBulletin
    {
        public string Id { get; set; }
        public string ServiceId { get; set; }
        public string SelectorLabel { get; set; }
        public string Title { get; set; }
        public string IssuedLabel { get; set; }
        public string AuthorOrSource { get; set; }
        public string LanguageTag { get; set; }
        public string BodyText { get; set; }
        public string Error { get; set; }
        public RgbaColor AccentColor { get; set; }

        public override string ToString()
        {
            return SelectorLabel ?? Title ?? Id;
        }
    }

    public class SynopticCatalog
    {
        public DateTime FetchedAt { get; set; }
        public List<SynopticChartItem> Analyses { get; set; }
        public List<SynopticChartItem> Forecasts { get; set; }
        public Dictionary<string, string> ServiceErrors { get; set; }

        public SynopticCatalog()
        {
            Analyses = new List<SynopticChartItem>();
            Forecasts = new List<SynopticChartItem>();
            ServiceErrors = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }
    }

    public static class SynopticChartsService
    {
        private static readonly HttpClient _http = HttpNetworkHelper.CreateHttpClient(TimeSpan.FromSeconds(35));
        private static readonly string CacheDir = Path.Combine(Path.GetTempPath(), "MeteoBarbucha_Synoptic");

        public const string ChmiId = "chmi";
        public const string DwdEuropeId = "dwd_na";
        public const string DwdCentralId = "dwd_ce";
        public const string UkmoId = "ukmo";
        public const string KnmiId = "knmi";
        public const string MetEireannId = "metie";

        public const string TextChmiId = "txt_chmi";
        public const string TextDwdShortId = "txt_dwd_short";
        public const string TextDwdMedId = "txt_dwd_med";
        public const string TextKnmiId = "txt_knmi";
        public const string TextUkmoId = "txt_ukmo";
        public const string TextMetEireannId = "txt_metie";

        public static readonly SynopticServiceInfo[] SupportedServices = new SynopticServiceInfo[]
        {
            new SynopticServiceInfo
            {
                Id = ChmiId,
                ShortName = "ČHMÚ (ČR)",
                DisplayName = "ČHMÚ — Synoptická mapa (Česká republika)",
                Country = "CZ",
                SupportsAnalysis = true,
                SupportsForecast = true,
                AccentColor = RgbaColor.FromArgb(220, 38, 38),
                DefaultTextBulletinId = TextChmiId
            },
            new SynopticServiceInfo
            {
                Id = DwdEuropeId,
                ShortName = "DWD (Evropa)",
                DisplayName = "DWD — Evropa & Atlantik (Německo)",
                Country = "DE",
                SupportsAnalysis = true,
                SupportsForecast = true,
                AccentColor = RgbaColor.FromArgb(37, 99, 235),
                DefaultTextBulletinId = TextDwdShortId
            },
            new SynopticServiceInfo
            {
                Id = DwdCentralId,
                ShortName = "DWD (Stř. Evr.)",
                DisplayName = "DWD — Střední Evropa detail (Německo)",
                Country = "DE",
                SupportsAnalysis = true,
                SupportsForecast = false,
                AccentColor = RgbaColor.FromArgb(14, 116, 144),
                DefaultTextBulletinId = TextDwdShortId
            },
            new SynopticServiceInfo
            {
                Id = UkmoId,
                ShortName = "UK Met Office",
                DisplayName = "UK Met Office — Bracknell (Velká Británie)",
                Country = "UK",
                SupportsAnalysis = true,
                SupportsForecast = true,
                AccentColor = RgbaColor.FromArgb(5, 150, 105),
                DefaultTextBulletinId = TextUkmoId
            },
            new SynopticServiceInfo
            {
                Id = KnmiId,
                ShortName = "KNMI (NL)",
                DisplayName = "KNMI — Weerkaarten (Nizozemsko)",
                Country = "NL",
                SupportsAnalysis = true,
                SupportsForecast = true,
                AccentColor = RgbaColor.FromArgb(217, 119, 6),
                DefaultTextBulletinId = TextKnmiId
            },
            new SynopticServiceInfo
            {
                Id = MetEireannId,
                ShortName = "Met Éireann",
                DisplayName = "Met Éireann — North Atlantic (Irsko)",
                Country = "IE",
                SupportsAnalysis = true,
                SupportsForecast = false,
                AccentColor = RgbaColor.FromArgb(124, 58, 237),
                DefaultTextBulletinId = TextMetEireannId
            }
        };

        public static readonly SynopticTextBulletin[] BulletinDescriptors = new SynopticTextBulletin[]
        {
            new SynopticTextBulletin { Id = TextChmiId, ServiceId = ChmiId, SelectorLabel = "ČHMÚ — Vývoj synoptické situace (CZ)", LanguageTag = "CZ", AccentColor = RgbaColor.FromArgb(220, 38, 38) },
            new SynopticTextBulletin { Id = TextDwdShortId, ServiceId = DwdEuropeId, SelectorLabel = "DWD — Synoptische Übersicht Kurzfrist (DE)", LanguageTag = "DE", AccentColor = RgbaColor.FromArgb(37, 99, 235) },
            new SynopticTextBulletin { Id = TextDwdMedId, ServiceId = DwdEuropeId, SelectorLabel = "DWD — Synoptische Übersicht Mittelfrist (DE)", LanguageTag = "DE", AccentColor = RgbaColor.FromArgb(29, 78, 216) },
            new SynopticTextBulletin { Id = TextKnmiId, ServiceId = KnmiId, SelectorLabel = "KNMI — Guidance / Synoptische situatie (NL)", LanguageTag = "NL", AccentColor = RgbaColor.FromArgb(217, 119, 6) },
            new SynopticTextBulletin { Id = TextUkmoId, ServiceId = UkmoId, SelectorLabel = "UK Met Office — UK Synoptic Outlook (EN)", LanguageTag = "EN", AccentColor = RgbaColor.FromArgb(5, 150, 105) },
            new SynopticTextBulletin { Id = TextMetEireannId, ServiceId = MetEireannId, SelectorLabel = "Met Éireann — National Forecast & Outlook (EN)", LanguageTag = "EN", AccentColor = RgbaColor.FromArgb(124, 58, 237) }
        };

        public static SynopticServiceInfo GetServiceInfo(string serviceId)
        {
            foreach (var s in SupportedServices)
                if (string.Equals(s.Id, serviceId, StringComparison.OrdinalIgnoreCase))
                    return s;
            return null;
        }

        public static async Task<SynopticCatalog> FetchCatalogAsync(bool bypassCache = false, Action<string> log = null, CancellationToken ct = default)
        {
            CleanupOldCacheFiles();
            var catalog = new SynopticCatalog { FetchedAt = DateTime.Now };

            log?.Invoke("Načítám katalog synoptických analýz a předpovědí (ČHMÚ, DWD, UK Met Office, KNMI, Met Éireann)...");

            var tChmi = FetchChmiChartsAsync(bypassCache, ct);
            var tDwdAna = FetchDwdAnalysesAsync(bypassCache, ct);
            var tDwdFcst = FetchDwdForecastsAsync(bypassCache, ct);
            var tUkmo = FetchUkmoAsync(bypassCache, ct);
            var tKnmi = FetchKnmiAsync(bypassCache, ct);
            var tMetIe = FetchMetEireannAsync(bypassCache, ct);

            await Task.WhenAll(tChmi, tDwdAna, tDwdFcst, tUkmo, tKnmi, tMetIe).ConfigureAwait(false);

            MergeResult(catalog, ChmiId, tChmi.Result);
            MergeResult(catalog, DwdEuropeId, tDwdAna.Result);
            MergeResult(catalog, DwdEuropeId + "_fcst", tDwdFcst.Result);
            MergeResult(catalog, UkmoId, tUkmo.Result);
            MergeResult(catalog, KnmiId, tKnmi.Result);
            MergeResult(catalog, MetEireannId, tMetIe.Result);

            catalog.Analyses.Sort((a, b) => a.ValidUtc.CompareTo(b.ValidUtc));
            catalog.Forecasts.Sort((a, b) => a.ValidUtc.CompareTo(b.ValidUtc));

            log?.Invoke(string.Format(
                CultureInfo.InvariantCulture,
                "Synoptické mapy připraveny: {0} analýz, {1} předpovědí (ČHMÚ / DWD / UKMO / KNMI / Met Éireann).",
                catalog.Analyses.Count, catalog.Forecasts.Count));

            return catalog;
        }

        private sealed class FeedResult
        {
            public List<SynopticChartItem> Items = new List<SynopticChartItem>();
            public string Error;
        }

        private static void MergeResult(SynopticCatalog cat, string key, FeedResult res)
        {
            if (res == null) return;
            if (!string.IsNullOrEmpty(res.Error))
                cat.ServiceErrors[key] = res.Error;
            for (int i = 0; i < res.Items.Count; i++)
            {
                if (res.Items[i].IsAnalysis) cat.Analyses.Add(res.Items[i]);
                else cat.Forecasts.Add(res.Items[i]);
            }
        }

        private static async Task<string> GetTextWithCacheAsync(string url, TimeSpan ttl, bool bypassCache, CancellationToken ct, Encoding customEncoding = null)
        {
            if (!bypassCache)
            {
                string cached = DiskCache.TryGet(url, ttl);
                if (!string.IsNullOrEmpty(cached)) return cached;
            }
            using (var resp = await _http.GetAsync(url, ct).ConfigureAwait(false))
            {
                resp.EnsureSuccessStatusCode();
                string txt;
                if (customEncoding != null)
                {
                    byte[] raw = await resp.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
                    txt = customEncoding.GetString(raw);
                }
                else
                {
                    txt = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                }
                DiskCache.Put(url, txt);
                return txt;
            }
        }

        // 0) ČHMÚ official synoptic charts (1x Analysis 06 UTC + 3x Daily Forecast 12 UTC via data-provider.chmi.cz)
        private static async Task<FeedResult> FetchChmiChartsAsync(bool bypassCache, CancellationToken ct)
        {
            var res = new FeedResult();
            try
            {
                const string apiUrl = "https://data-provider.chmi.cz/api/playableImages/init/synopticka-mapa";
                const string manifestCacheKey = "synoptic_chmi_manifest_v1";
                var info = GetServiceInfo(ChmiId);

                if (!bypassCache)
                {
                    string cachedManifest = DiskCache.TryGet(manifestCacheKey, TimeSpan.FromMinutes(15));
                    if (!string.IsNullOrEmpty(cachedManifest))
                    {
                        var cachedItems = new List<SynopticChartItem>();
                        DeserializeProbedItems(cachedManifest, ChmiId, info, cachedItems);
                        bool allImagesPresent = cachedItems.Count > 0;
                        for (int ci = 0; ci < cachedItems.Count; ci++)
                        {
                            if (TryReadDiskImage(cachedItems[ci].ImageUrl) == null)
                            {
                                allImagesPresent = false;
                                break;
                            }
                        }
                        if (allImagesPresent)
                        {
                            res.Items.AddRange(cachedItems);
                            return res;
                        }
                    }
                }

                string json;
                using (var resp = await _http.GetAsync(apiUrl, ct).ConfigureAwait(false))
                {
                    resp.EnsureSuccessStatusCode();
                    json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                }

                using var doc = JsonDocument.Parse(json);
                if (!HttpNetworkHelper.TryGetProperty(doc.RootElement, "data", out JsonElement dataArr) ||
                    dataArr.ValueKind != JsonValueKind.Array || dataArr.GetArrayLength() == 0)
                    return res;

                int forecastStartIdx = 1;
                int idxScan = 0;
                foreach (JsonElement d in dataArr.EnumerateArray())
                {
                    if (HttpNetworkHelper.TryGetProperty(d, "isForecastStart", out JsonElement fFlag) &&
                        fFlag.ValueKind == JsonValueKind.True)
                    {
                        forecastStartIdx = idxScan;
                        break;
                    }
                    idxScan++;
                }

                var sb = new StringBuilder();
                DateTime baseAnaUtc = DateTime.UtcNow.Date.AddHours(6);

                int i = 0;
                foreach (JsonElement d in dataArr.EnumerateArray())
                {
                    string imgStr = HttpNetworkHelper.GetString(d, "image");
                    if (string.IsNullOrEmpty(imgStr)) { i++; continue; }
                    string dtStr = HttpNetworkHelper.GetString(d, "dateTime");

                    int comma = imgStr.IndexOf(',');
                    string b64 = comma >= 0 ? imgStr.Substring(comma + 1) : imgStr;
                    byte[] imgBytes = Convert.FromBase64String(b64);
                    if (imgBytes == null || imgBytes.Length < 512) { i++; continue; }

                    DateTime parsedDt;
                    if (!DateTime.TryParse(dtStr, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out parsedDt))
                        parsedDt = DateTime.UtcNow.Date.AddDays(i);

                    bool isAna = (i < forecastStartIdx);
                    DateTime validUtc = isAna
                        ? new DateTime(parsedDt.Year, parsedDt.Month, parsedDt.Day, 6, 0, 0, DateTimeKind.Utc)
                        : new DateTime(parsedDt.Year, parsedDt.Month, parsedDt.Day, 12, 0, 0, DateTimeKind.Utc);
                    if (isAna) baseAnaUtc = validUtc;

                    int? leadH = isAna ? (int?)null : (int?)Math.Max(12, (int)Math.Round((validUtc - baseAnaUtc).TotalHours));
                    string virtualUrl = apiUrl + "#" + (isAna ? "ana_" : "fcst_") + validUtc.ToString("yyyyMMddHHmm", CultureInfo.InvariantCulture);
                    TryWriteDiskImage(virtualUrl, imgBytes);

                    res.Items.Add(new SynopticChartItem
                    {
                        ServiceId = ChmiId,
                        ServiceName = info != null ? info.DisplayName : "ČHMÚ",
                        IsAnalysis = isAna,
                        RunUtc = isAna ? (DateTime?)null : baseAnaUtc,
                        LeadHours = leadH,
                        ValidUtc = validUtc,
                        ImageUrl = virtualUrl,
                        AccentColor = info != null ? info.AccentColor : RgbaColor.FromArgb(220, 38, 38)
                    });

                    sb.AppendLine((isAna ? "A" : "F") + "|" + validUtc.ToString("yyyyMMddHHmm", CultureInfo.InvariantCulture) + "|" + (leadH.HasValue ? leadH.Value.ToString(CultureInfo.InvariantCulture) : "") + "|" + virtualUrl);
                    i++;
                }

                if (sb.Length > 0) DiskCache.Put(manifestCacheKey, sb.ToString());
            }
            catch (Exception ex)
            {
                res.Error = "ČHMÚ synoptická mapa: " + HttpNetworkHelper.FormatDetailedError(ex);
            }
            return res;
        }

        // 1) DWD OpenData manual frontal analyses (Europe & North Atlantic + Central Europe)
        private static async Task<FeedResult> FetchDwdAnalysesAsync(bool bypassCache, CancellationToken ct)
        {
            var res = new FeedResult();
            try
            {
                const string baseUrl = "https://opendata.dwd.de/weather/charts/analysis/";
                string html = await GetTextWithCacheAsync(baseUrl, TimeSpan.FromMinutes(10), bypassCache, ct).ConfigureAwait(false);

                // Accepts both %2C and literal comma in DWD href filenames
                var rx = new Regex(@"href=""(Z__C_EDZW_(\d{14})_tka01(?:%2C|,)ana_bwkman_(dwdna|dwdc)_O_000000_000000_(\d{12})_WV12\.png)""", RegexOptions.IgnoreCase);
                var latestNa = new Dictionary<string, Tuple<string, string, DateTime>>(StringComparer.Ordinal);
                var latestCe = new Dictionary<string, Tuple<string, string, DateTime>>(StringComparer.Ordinal);

                foreach (Match m in rx.Matches(html))
                {
                    string href = m.Groups[1].Value;
                    string pubStr = m.Groups[2].Value;
                    string region = m.Groups[3].Value.ToLowerInvariant();
                    string validStr = m.Groups[4].Value;

                    if (!DateTime.TryParseExact(validStr, "yyyyMMddHHmm", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTime validUtc))
                        continue;

                    var dict = region == "dwdna" ? latestNa : latestCe;
                    if (!dict.TryGetValue(validStr, out Tuple<string, string, DateTime> existing) || string.CompareOrdinal(pubStr, existing.Item1) > 0)
                        dict[validStr] = Tuple.Create(pubStr, baseUrl + href, validUtc);
                }

                AddTopDwdAnalyses(res.Items, latestNa, DwdEuropeId, 6);
                AddTopDwdAnalyses(res.Items, latestCe, DwdCentralId, 4);
            }
            catch (Exception ex)
            {
                res.Error = "DWD analýza: " + HttpNetworkHelper.FormatDetailedError(ex);
            }
            return res;
        }

        private static void AddTopDwdAnalyses(List<SynopticChartItem> dest, Dictionary<string, Tuple<string, string, DateTime>> map, string serviceId, int keepCount)
        {
            var info = GetServiceInfo(serviceId);
            var list = new List<Tuple<string, string, DateTime>>(map.Values);
            list.Sort((a, b) => a.Item3.CompareTo(b.Item3));
            int start = Math.Max(0, list.Count - keepCount);
            for (int i = start; i < list.Count; i++)
            {
                dest.Add(new SynopticChartItem
                {
                    ServiceId = serviceId,
                    ServiceName = info != null ? info.DisplayName : serviceId,
                    IsAnalysis = true,
                    ValidUtc = list[i].Item3,
                    ImageUrl = list[i].Item2,
                    AccentColor = info != null ? info.AccentColor : RgbaColor.FromArgb(37, 99, 235)
                });
            }
        }

        // 2) DWD OpenData ICON surface frontal forecasts (+36 / +60 / +84 / +108 h)
        private static async Task<FeedResult> FetchDwdForecastsAsync(bool bypassCache, CancellationToken ct)
        {
            var res = new FeedResult();
            try
            {
                const string baseUrl = "https://opendata.dwd.de/weather/charts/forecasts/icon/global/na/";
                string html = await GetTextWithCacheAsync(baseUrl, TimeSpan.FromMinutes(10), bypassCache, ct).ConfigureAwait(false);

                var rx = new Regex(@"href=""(Z__C_EDZW_(\d{14})_nwv01(?:%2C|,)ico_tkb_na_N_000(\d{3})_000000_(\d{12})_WV12\.png)""", RegexOptions.IgnoreCase);
                DateTime newestRun = DateTime.MinValue;
                var candidates = new List<Tuple<DateTime, int, string, string>>();

                foreach (Match m in rx.Matches(html))
                {
                    string href = m.Groups[1].Value;
                    string pubStr = m.Groups[2].Value;
                    if (!int.TryParse(m.Groups[3].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int leadH))
                        continue;
                    if (!DateTime.TryParseExact(m.Groups[4].Value, "yyyyMMddHHmm", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTime runUtc))
                        continue;
                    if (runUtc > newestRun) newestRun = runUtc;
                    candidates.Add(Tuple.Create(runUtc, leadH, pubStr, baseUrl + href));
                }

                var byLead = new Dictionary<int, Tuple<string, string>>();
                for (int i = 0; i < candidates.Count; i++)
                {
                    if (candidates[i].Item1 != newestRun) continue;
                    int lh = candidates[i].Item2;
                    if (!byLead.TryGetValue(lh, out Tuple<string, string> prev) || string.CompareOrdinal(candidates[i].Item3, prev.Item1) > 0)
                        byLead[lh] = Tuple.Create(candidates[i].Item3, candidates[i].Item4);
                }

                var info = GetServiceInfo(DwdEuropeId);
                var leads = new List<int>(byLead.Keys);
                leads.Sort();
                for (int i = 0; i < leads.Count; i++)
                {
                    int lh = leads[i];
                    res.Items.Add(new SynopticChartItem
                    {
                        ServiceId = DwdEuropeId,
                        ServiceName = info != null ? info.DisplayName : "DWD",
                        IsAnalysis = false,
                        RunUtc = newestRun,
                        LeadHours = lh,
                        ValidUtc = newestRun.AddHours(lh),
                        ImageUrl = byLead[lh].Item2,
                        AccentColor = info != null ? info.AccentColor : RgbaColor.FromArgb(37, 99, 235)
                    });
                }
            }
            catch (Exception ex)
            {
                res.Error = "DWD předpověď: " + HttpNetworkHelper.FormatDetailedError(ex);
            }
            return res;
        }

        // 3) UK Met Office OpenData JSON manifest (Bracknell colour surface pressure & fronts)
        private static async Task<FeedResult> FetchUkmoAsync(bool bypassCache, CancellationToken ct)
        {
            var res = new FeedResult();
            try
            {
                const string manifestUrl = "https://data.consumer-digital.api.metoffice.gov.uk/v1/surface-pressure/colour";
                string json = await GetTextWithCacheAsync(manifestUrl, TimeSpan.FromMinutes(10), bypassCache, ct).ConfigureAwait(false);

                using var doc = JsonDocument.Parse(json);
                if (!HttpNetworkHelper.TryGetProperty(doc.RootElement, "products", out JsonElement products) ||
                    products.ValueKind != JsonValueKind.Array)
                    return res;

                var parsed = new List<Tuple<DateTime, string>>();
                foreach (JsonElement p in products.EnumerateArray())
                {
                    string ds = HttpNetworkHelper.GetString(p, "data_date");
                    string uri = HttpNetworkHelper.GetString(p, "uri");
                    if (string.IsNullOrEmpty(uri) || !uri.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) continue;
                    if (DateTime.TryParse(ds, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out DateTime dt))
                        parsed.Add(Tuple.Create(dt, uri));
                }

                parsed.Sort((a, b) => a.Item1.CompareTo(b.Item1));
                if (parsed.Count == 0) return res;

                DateTime baseUtc = parsed[0].Item1;
                var info = GetServiceInfo(UkmoId);

                for (int i = 0; i < parsed.Count; i++)
                {
                    DateTime validUtc = parsed[i].Item1;
                    int leadH = (int)Math.Round((validUtc - baseUtc).TotalHours);
                    bool isAna = (leadH <= 0);
                    res.Items.Add(new SynopticChartItem
                    {
                        ServiceId = UkmoId,
                        ServiceName = info != null ? info.DisplayName : "UK Met Office",
                        IsAnalysis = isAna,
                        RunUtc = baseUtc,
                        LeadHours = isAna ? (int?)null : leadH,
                        ValidUtc = validUtc,
                        ImageUrl = parsed[i].Item2,
                        AccentColor = info != null ? info.AccentColor : RgbaColor.FromArgb(5, 150, 105)
                    });
                }
            }
            catch (Exception ex)
            {
                res.Error = "UK Met Office: " + HttpNetworkHelper.FormatDetailedError(ex);
            }
            return res;
        }

        // 4) KNMI Weerkaarten (AL = Analysis 6h, PL = Prognose 12h up to +84h)
        private static async Task<FeedResult> FetchKnmiAsync(bool bypassCache, CancellationToken ct)
        {
            var res = new FeedResult();
            try
            {
                const string cacheKey = "synoptic_knmi_probe_v1";
                var info = GetServiceInfo(KnmiId);
                string cached = bypassCache ? null : DiskCache.TryGet(cacheKey, TimeSpan.FromMinutes(10));
                if (!string.IsNullOrEmpty(cached))
                {
                    DeserializeProbedItems(cached, KnmiId, info, res.Items);
                    return res;
                }

                DateTime nowUtc = DateTime.UtcNow;
                DateTime floor6 = new DateTime(nowUtc.Year, nowUtc.Month, nowUtc.Day, (nowUtc.Hour / 6) * 6, 0, 0, DateTimeKind.Utc);
                DateTime floor12 = new DateTime(nowUtc.Year, nowUtc.Month, nowUtc.Day, (nowUtc.Hour / 12) * 12, 0, 0, DateTimeKind.Utc);

                var probes = new List<Tuple<bool, DateTime, string>>();
                for (int k = 4; k >= 0; k--)
                {
                    DateTime dt = floor6.AddHours(-k * 6);
                    string url = string.Format(CultureInfo.InvariantCulture,
                        "https://cdn.knmi.nl/knmi/map/page/weer/waarschuwingen_verwachtingen/weerkaarten/AL{0:ddHH}_large.gif", dt);
                    probes.Add(Tuple.Create(true, dt, url));
                }
                for (int k = 1; k <= 7; k++)
                {
                    DateTime dt = floor12.AddHours(k * 12);
                    string url = string.Format(CultureInfo.InvariantCulture,
                        "https://cdn.knmi.nl/knmi/map/page/weer/waarschuwingen_verwachtingen/weerkaarten/PL{0:ddHH}_large.gif", dt);
                    probes.Add(Tuple.Create(false, dt, url));
                }

                var tasks = new List<Task<bool>>(probes.Count);
                for (int i = 0; i < probes.Count; i++)
                    tasks.Add(UrlExistsAsync(probes[i].Item3, ct));
                bool[] ok = await Task.WhenAll(tasks).ConfigureAwait(false);

                DateTime latestAna = floor12;
                for (int i = 0; i < probes.Count; i++)
                    if (ok[i] && probes[i].Item1 && probes[i].Item2 > latestAna) latestAna = probes[i].Item2;

                var sb = new StringBuilder();
                for (int i = 0; i < probes.Count; i++)
                {
                    if (!ok[i]) continue;
                    bool isAna = probes[i].Item1;
                    DateTime validUtc = probes[i].Item2;
                    int? leadH = isAna ? (int?)null : (int?)Math.Max(6, (int)Math.Round((validUtc - latestAna).TotalHours));
                    res.Items.Add(new SynopticChartItem
                    {
                        ServiceId = KnmiId,
                        ServiceName = info != null ? info.DisplayName : "KNMI",
                        IsAnalysis = isAna,
                        RunUtc = isAna ? (DateTime?)null : latestAna,
                        LeadHours = leadH,
                        ValidUtc = validUtc,
                        ImageUrl = probes[i].Item3,
                        AccentColor = info != null ? info.AccentColor : RgbaColor.FromArgb(217, 119, 6)
                    });
                    sb.AppendLine((isAna ? "A" : "F") + "|" + validUtc.ToString("yyyyMMddHHmm", CultureInfo.InvariantCulture) + "|" + (leadH.HasValue ? leadH.Value.ToString(CultureInfo.InvariantCulture) : "") + "|" + probes[i].Item3);
                }
                if (sb.Length > 0) DiskCache.Put(cacheKey, sb.ToString());
            }
            catch (Exception ex)
            {
                res.Error = "KNMI: " + HttpNetworkHelper.FormatDetailedError(ex);
            }
            return res;
        }

        // 5) Met Éireann North Atlantic & Europe surface analysis (00Z / 12Z)
        private static async Task<FeedResult> FetchMetEireannAsync(bool bypassCache, CancellationToken ct)
        {
            var res = new FeedResult();
            try
            {
                const string cacheKey = "synoptic_metie_probe_v1";
                var info = GetServiceInfo(MetEireannId);
                string cached = bypassCache ? null : DiskCache.TryGet(cacheKey, TimeSpan.FromMinutes(10));
                if (!string.IsNullOrEmpty(cached))
                {
                    DeserializeProbedItems(cached, MetEireannId, info, res.Items);
                    return res;
                }

                DateTime nowUtc = DateTime.UtcNow;
                DateTime floor12 = new DateTime(nowUtc.Year, nowUtc.Month, nowUtc.Day, (nowUtc.Hour / 12) * 12, 0, 0, DateTimeKind.Utc);
                var probes = new List<Tuple<DateTime, string>>();
                for (int k = 4; k >= 0; k--)
                {
                    DateTime dt = floor12.AddHours(-k * 12);
                    string url = string.Format(CultureInfo.InvariantCulture,
                        "https://www.met.ie/images/surface-analysis/web17_atl_analysis_{0:yyyyMMdd}_{0:HH}.png", dt);
                    probes.Add(Tuple.Create(dt, url));
                }

                var tasks = new List<Task<bool>>(probes.Count);
                for (int i = 0; i < probes.Count; i++)
                    tasks.Add(UrlExistsAsync(probes[i].Item2, ct));
                bool[] ok = await Task.WhenAll(tasks).ConfigureAwait(false);

                var sb = new StringBuilder();
                for (int i = 0; i < probes.Count; i++)
                {
                    if (!ok[i]) continue;
                    res.Items.Add(new SynopticChartItem
                    {
                        ServiceId = MetEireannId,
                        ServiceName = info != null ? info.DisplayName : "Met Éireann",
                        IsAnalysis = true,
                        ValidUtc = probes[i].Item1,
                        ImageUrl = probes[i].Item2,
                        AccentColor = info != null ? info.AccentColor : RgbaColor.FromArgb(124, 58, 237)
                    });
                    sb.AppendLine("A|" + probes[i].Item1.ToString("yyyyMMddHHmm", CultureInfo.InvariantCulture) + "||" + probes[i].Item2);
                }
                if (sb.Length > 0) DiskCache.Put(cacheKey, sb.ToString());
            }
            catch (Exception ex)
            {
                res.Error = "Met Éireann: " + HttpNetworkHelper.FormatDetailedError(ex);
            }
            return res;
        }

        // =========================================================================
        // OFFICIAL TEXT SYNOPTIC SITUATION BULLETINS (ČHMÚ, DWD, KNMI, UKMO, Met Éireann)
        // =========================================================================
        public static async Task<SynopticTextBulletin> FetchTextBulletinAsync(string bulletinId, bool bypassCache = false, CancellationToken ct = default)
        {
            SynopticTextBulletin desc = null;
            for (int i = 0; i < BulletinDescriptors.Length; i++)
            {
                if (string.Equals(BulletinDescriptors[i].Id, bulletinId, StringComparison.OrdinalIgnoreCase))
                {
                    desc = BulletinDescriptors[i];
                    break;
                }
            }
            if (desc == null) desc = BulletinDescriptors[0];

            var result = new SynopticTextBulletin
            {
                Id = desc.Id,
                ServiceId = desc.ServiceId,
                SelectorLabel = desc.SelectorLabel,
                LanguageTag = desc.LanguageTag,
                AccentColor = desc.AccentColor
            };

            try
            {
                if (desc.Id == TextChmiId)
                    await FillChmiBulletinAsync(result, bypassCache, ct).ConfigureAwait(false);
                else if (desc.Id == TextDwdShortId)
                    await FillDwdBulletinAsync(result, "https://opendata.dwd.de/weather/text_forecasts/txt/SXDL31_DWAV_LATEST", "DWD — Synoptische Übersicht Kurzfrist", bypassCache, ct).ConfigureAwait(false);
                else if (desc.Id == TextDwdMedId)
                    await FillDwdBulletinAsync(result, "https://opendata.dwd.de/weather/text_forecasts/txt/SXDL33_DWAV_LATEST", "DWD — Synoptische Übersicht Mittelfrist", bypassCache, ct).ConfigureAwait(false);
                else if (desc.Id == TextKnmiId)
                    await FillKnmiGuidanceAsync(result, bypassCache, ct).ConfigureAwait(false);
                else if (desc.Id == TextUkmoId)
                    await FillUkmoOutlookAsync(result, bypassCache, ct).ConfigureAwait(false);
                else if (desc.Id == TextMetEireannId)
                    await FillMetEireannBulletinAsync(result, bypassCache, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                result.Error = "Nepodařilo se načíst textovou synoptickou situaci: " + HttpNetworkHelper.FormatDetailedError(ex);
            }
            return result;
        }

        private static async Task FillChmiBulletinAsync(SynopticTextBulletin b, bool bypassCache, CancellationToken ct)
        {
            const string url = "https://data-provider.chmi.cz/api/data/txtf/synopt.cr";
            string json = await GetTextWithCacheAsync(url, TimeSpan.FromMinutes(15), bypassCache, ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            JsonElement root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) throw new Exception("Neplatná odpověď ČHMÚ.");

            b.Title = HttpNetworkHelper.GetString(root, "mainHeadline", "Vývoj synoptické situace pro ČR (ČHMÚ)");
            string sender = HttpNetworkHelper.GetString(root, "senderName", "ČHMÚ");
            b.AuthorOrSource = "ČHMÚ — prognostik: " + sender;

            string sentStr = HttpNetworkHelper.GetString(root, "sent");
            if (!string.IsNullOrEmpty(sentStr) &&
                DateTime.TryParse(sentStr, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out DateTime sentDt))
            {
                b.IssuedLabel = "Vydáno: " + sentDt.ToLocalTime().ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture) + " (" + sentDt.ToString("HH:mm 'UTC'", CultureInfo.InvariantCulture) + ")";
            }

            var sb = new StringBuilder();
            if (HttpNetworkHelper.TryGetProperty(root, "data", out JsonElement arr) && arr.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement item in arr.EnumerateArray())
                {
                    string hl = HttpNetworkHelper.GetString(item, "headline", "");
                    string txt = HttpNetworkHelper.GetString(item, "displayText", "");
                    if (!string.IsNullOrEmpty(hl)) sb.AppendLine(hl.Trim());
                    if (!string.IsNullOrEmpty(txt)) sb.AppendLine(txt.Replace('\u00A0', ' ').Trim());
                    sb.AppendLine();
                }
            }
            b.BodyText = sb.ToString().Trim();
        }

        private static async Task FillDwdBulletinAsync(SynopticTextBulletin b, string url, string defaultTitle, bool bypassCache, CancellationToken ct)
        {
            // DWD SXDL31/SXDL33 are ISO-8859-1 (Encoding.Latin1) — UTF-8 corrupts German umlauts!
            string raw = await GetTextWithCacheAsync(url, TimeSpan.FromMinutes(15), bypassCache, ct, Encoding.Latin1).ConfigureAwait(false);
            string normalized = raw.Replace("\r\n", "\n").Replace("\r", "\n");
            string[] lines = normalized.Split('\n');

            b.Title = defaultTitle;
            b.AuthorOrSource = "Deutscher Wetterdienst (DWD OpenData)";
            var body = new StringBuilder();
            for (int i = 0; i < lines.Length; i++)
            {
                string ln = lines[i].TrimEnd();
                if (i == 0 && ln.StartsWith("SX", StringComparison.OrdinalIgnoreCase)) continue;
                if (string.IsNullOrEmpty(b.IssuedLabel) && ln.StartsWith("ausgegeben am", StringComparison.OrdinalIgnoreCase))
                    b.IssuedLabel = ln.Trim();
                body.AppendLine(ln);
            }
            b.BodyText = body.ToString().Trim();
        }

        private static async Task FillKnmiGuidanceAsync(SynopticTextBulletin b, bool bypassCache, CancellationToken ct)
        {
            const string url = "https://www.knmi.nl/nederland-nu/weer/waarschuwingen-en-verwachtingen/extra/guidance-modelbeoordeling";
            string html = await GetTextWithCacheAsync(url, TimeSpan.FromMinutes(20), bypassCache, ct).ConfigureAwait(false);

            b.Title = "KNMI — Guidance & Synoptische situatie";
            b.AuthorOrSource = "KNMI (Koninklijk Nederlands Meteorologisch Instituut)";

            var sb = new StringBuilder();
            var rx = new Regex(@"<(h[234]|p)[^>]*>(.*?)</\1>", RegexOptions.Singleline | RegexOptions.IgnoreCase);
            bool started = false;
            foreach (Match m in rx.Matches(html))
            {
                string tag = m.Groups[1].Value.ToLowerInvariant();
                string txt = CleanHtmlText(m.Groups[2].Value);
                if (string.IsNullOrEmpty(txt) || txt.Length < 15) continue;
                string lower = txt.ToLowerInvariant();
                if (lower.Contains("cookie") || lower.Contains("javascript")) continue;

                if (lower.Contains("modellen algemeen") || lower.Contains("synoptische situatie") || lower.Contains("modelbeoordeling"))
                    started = true;
                if (!started) continue;
                if (lower.StartsWith("bekijk ook") || lower.StartsWith("volg knmi") || lower.StartsWith("over knmi"))
                    break;

                if (string.IsNullOrEmpty(b.IssuedLabel) && (lower.Contains("geldig tot") || lower.Contains("uitgegeven")))
                    b.IssuedLabel = txt;

                if (tag.StartsWith("h", StringComparison.Ordinal))
                    sb.AppendLine("\n=== " + txt + " ===");
                else
                    sb.AppendLine(txt + "\n");
            }
            b.BodyText = sb.ToString().Trim();
            if (string.IsNullOrEmpty(b.BodyText))
                b.Error = "Text KNMI Guidance se nepodařilo vyextrahovat.";
        }

        private static async Task FillUkmoOutlookAsync(SynopticTextBulletin b, bool bypassCache, CancellationToken ct)
        {
            const string url = "https://weather.metoffice.gov.uk/forecast/uk";
            string html = await GetTextWithCacheAsync(url, TimeSpan.FromMinutes(20), bypassCache, ct).ConfigureAwait(false);

            b.Title = "UK Met Office — UK Weather Forecast & Synoptic Outlook";
            b.AuthorOrSource = "UK Met Office";

            var sb = new StringBuilder();
            var rx = new Regex(@"<(h[234]|p)[^>]*>(.*?)</\1>", RegexOptions.Singleline | RegexOptions.IgnoreCase);
            bool inForecast = false;
            foreach (Match m in rx.Matches(html))
            {
                string tag = m.Groups[1].Value.ToLowerInvariant();
                string txt = CleanHtmlText(m.Groups[2].Value);
                if (string.IsNullOrEmpty(txt) || txt.Length < 10) continue;
                string lower = txt.ToLowerInvariant();
                if (lower.Contains("javascript") || lower.Contains("cookie")) continue;

                if (lower.StartsWith("updated:"))
                {
                    b.IssuedLabel = txt;
                    continue;
                }
                if (tag == "h2" && lower.Contains("united kingdom weather map"))
                    break;
                if (tag == "h2" && (lower.Contains("warnings") || lower.Contains("specialist")))
                    continue;

                if (tag == "p" && txt.Length > 45) inForecast = true;
                if (tag == "h3" && lower.Contains("outlook")) inForecast = true;
                if (!inForecast) continue;

                if (tag == "h3" || tag == "h4")
                    sb.AppendLine("\n" + txt);
                else if (tag == "p" && txt.Length > 35)
                    sb.AppendLine(txt + "\n");
            }
            b.BodyText = sb.ToString().Trim();
            if (string.IsNullOrEmpty(b.BodyText))
                b.Error = "Text UK Met Office se nepodařilo vyextrahovat.";
        }

        private static async Task FillMetEireannBulletinAsync(SynopticTextBulletin b, bool bypassCache, CancellationToken ct)
        {
            const string url = "https://www.met.ie/Open_Data/json/National.json";
            string json = await GetTextWithCacheAsync(url, TimeSpan.FromMinutes(15), bypassCache, ct).ConfigureAwait(false);

            b.Title = "Met Éireann — National Forecast & Atlantic Outlook";
            b.AuthorOrSource = "Met Éireann Open Data (Irsko)";

            using var doc = JsonDocument.Parse(json);
            if (!HttpNetworkHelper.TryGetProperty(doc.RootElement, "forecasts", out JsonElement forecasts) ||
                forecasts.ValueKind != JsonValueKind.Array || forecasts.GetArrayLength() == 0 ||
                !HttpNetworkHelper.TryGetProperty(forecasts[0], "regions", out JsonElement regions) ||
                regions.ValueKind != JsonValueKind.Array)
            {
                throw new Exception("Neplatný JSON Met Éireann.");
            }

            var sb = new StringBuilder();
            foreach (JsonElement entry in regions.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Object) continue;
                foreach (JsonProperty prop in entry.EnumerateObject())
                {
                    string val = prop.Value.ValueKind == JsonValueKind.String ? prop.Value.GetString() : prop.Value.ToString();
                    if (string.IsNullOrEmpty(val)) continue;
                    string k = prop.Name.ToLowerInvariant();
                    if (k == "region") continue;
                    if (k == "issued")
                    {
                        if (DateTime.TryParse(val, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out DateTime dt))
                            b.IssuedLabel = "Issued: " + dt.ToString("dd.MM.yyyy HH:mm 'UTC'", CultureInfo.InvariantCulture);
                        else
                            b.IssuedLabel = "Issued: " + val;
                        continue;
                    }
                    string heading = k == "today" ? "TODAY" : (k == "tonight" ? "TONIGHT" : (k == "tomorrow" ? "TOMORROW" : "OUTLOOK"));
                    sb.AppendLine(heading + ":");
                    sb.AppendLine(val.Trim());
                    sb.AppendLine();
                }
            }
            b.BodyText = sb.ToString().Trim();
        }

        private static string CleanHtmlText(string rawHtml)
        {
            if (string.IsNullOrEmpty(rawHtml)) return "";
            string s = Regex.Replace(rawHtml, @"<br\s*/?>", "\n", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"<[^>]+>", " ");
            s = WebUtility.HtmlDecode(s);
            s = s.Replace('\u00A0', ' ');
            s = Regex.Replace(s, @"[ \t]+", " ");
            return s.Trim();
        }

        private static void DeserializeProbedItems(string serialized, string serviceId, SynopticServiceInfo info, List<SynopticChartItem> dest)
        {
            string[] lines = serialized.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < lines.Length; i++)
            {
                string[] parts = lines[i].Split('|');
                if (parts.Length < 4) continue;
                bool isAna = parts[0] == "A";
                if (!DateTime.TryParseExact(parts[1], "yyyyMMddHHmm", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTime validUtc))
                    continue;
                int? leadH = int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int lh) ? (int?)lh : null;
                dest.Add(new SynopticChartItem
                {
                    ServiceId = serviceId,
                    ServiceName = info != null ? info.DisplayName : serviceId,
                    IsAnalysis = isAna,
                    LeadHours = leadH,
                    ValidUtc = validUtc,
                    ImageUrl = parts[3],
                    AccentColor = info != null ? info.AccentColor : RgbaColor.FromArgb(30, 41, 59)
                });
            }
        }

        private static async Task<bool> UrlExistsAsync(string url, CancellationToken ct)
        {
            try
            {
                using (var req = new HttpRequestMessage(HttpMethod.Head, url))
                using (var resp = await _http.SendAsync(req, ct).ConfigureAwait(false))
                {
                    return resp.IsSuccessStatusCode;
                }
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Downloads raw synoptic chart image bytes (PNG/GIF/JPG) with local disk caching.
        /// UI/Rendering decodes bytes via SkiaSharp or Avalonia Bitmap without any System.Drawing dependency in Core.
        /// </summary>
        public static async Task<byte[]> DownloadChartImageBytesAsync(string url, CancellationToken ct = default)
        {
            if (string.IsNullOrEmpty(url) || !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Nepovolená adresa synoptické mapy.");

            byte[] rawBytes = TryReadDiskImage(url);
            if (rawBytes == null || rawBytes.Length < 512)
            {
                if (url.StartsWith("https://data-provider.chmi.cz/api/playableImages/init/synopticka-mapa#", StringComparison.OrdinalIgnoreCase))
                {
                    await FetchChmiChartsAsync(true, ct).ConfigureAwait(false);
                    rawBytes = TryReadDiskImage(url);
                }
                else
                {
                    using (var resp = await _http.GetAsync(url, ct).ConfigureAwait(false))
                    {
                        resp.EnsureSuccessStatusCode();
                        rawBytes = await resp.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
                    }
                    if (rawBytes != null && rawBytes.Length >= 512)
                        TryWriteDiskImage(url, rawBytes);
                }
            }

            if (rawBytes == null || rawBytes.Length < 512)
                throw new Exception("Stažený soubor synoptické mapy je prázdný.");

            return rawBytes;
        }

        private static string GetCacheFilePath(string url)
        {
            byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(url));
            var sb = new StringBuilder(32);
            for (int i = 0; i < 16; i++) sb.Append(hash[i].ToString("x2", CultureInfo.InvariantCulture));
            return Path.Combine(CacheDir, sb.ToString() + ".img");
        }

        private static byte[] TryReadDiskImage(string url)
        {
            try
            {
                string path = GetCacheFilePath(url);
                if (!File.Exists(path)) return null;
                if ((DateTime.UtcNow - File.GetLastWriteTimeUtc(path)) > TimeSpan.FromHours(2))
                    return null;
                return File.ReadAllBytes(path);
            }
            catch { return null; }
        }

        private static void TryWriteDiskImage(string url, byte[] data)
        {
            try
            {
                if (!Directory.Exists(CacheDir)) Directory.CreateDirectory(CacheDir);
                File.WriteAllBytes(GetCacheFilePath(url), data);
            }
            catch { }
        }

        private static void CleanupOldCacheFiles()
        {
            try
            {
                if (!Directory.Exists(CacheDir)) return;
                DateTime cutoff = DateTime.UtcNow.AddHours(-24);
                foreach (string f in Directory.GetFiles(CacheDir, "*.img"))
                {
                    if (File.GetLastWriteTimeUtc(f) < cutoff)
                        try { File.Delete(f); } catch { }
                }
            }
            catch { }
        }
    }
}

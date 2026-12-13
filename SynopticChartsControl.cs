using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace MeteoSrazky
{
    public class SynopticServiceInfo
    {
        public string Id { get; set; }
        public string ShortName { get; set; }
        public string DisplayName { get; set; }
        public string Country { get; set; }
        public bool SupportsAnalysis { get; set; }
        public bool SupportsForecast { get; set; }
        public Color AccentColor { get; set; }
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
        public Color AccentColor { get; set; }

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
        public Color AccentColor { get; set; }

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
        private static readonly HttpClient _http = CreateHttpClient();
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
                AccentColor = Color.FromArgb(220, 38, 38),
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
                AccentColor = Color.FromArgb(37, 99, 235),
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
                AccentColor = Color.FromArgb(14, 116, 144),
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
                AccentColor = Color.FromArgb(5, 150, 105),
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
                AccentColor = Color.FromArgb(217, 119, 6),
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
                AccentColor = Color.FromArgb(124, 58, 237),
                DefaultTextBulletinId = TextMetEireannId
            }
        };

        public static readonly SynopticTextBulletin[] BulletinDescriptors = new SynopticTextBulletin[]
        {
            new SynopticTextBulletin { Id = TextChmiId, ServiceId = ChmiId, SelectorLabel = "ČHMÚ — Vývoj synoptické situace (CZ)", LanguageTag = "CZ", AccentColor = Color.FromArgb(220, 38, 38) },
            new SynopticTextBulletin { Id = TextDwdShortId, ServiceId = DwdEuropeId, SelectorLabel = "DWD — Synoptische Übersicht Kurzfrist (DE)", LanguageTag = "DE", AccentColor = Color.FromArgb(37, 99, 235) },
            new SynopticTextBulletin { Id = TextDwdMedId, ServiceId = DwdEuropeId, SelectorLabel = "DWD — Synoptische Übersicht Mittelfrist (DE)", LanguageTag = "DE", AccentColor = Color.FromArgb(29, 78, 216) },
            new SynopticTextBulletin { Id = TextKnmiId, ServiceId = KnmiId, SelectorLabel = "KNMI — Guidance / Synoptische situatie (NL)", LanguageTag = "NL", AccentColor = Color.FromArgb(217, 119, 6) },
            new SynopticTextBulletin { Id = TextUkmoId, ServiceId = UkmoId, SelectorLabel = "UK Met Office — UK Synoptic Outlook (EN)", LanguageTag = "EN", AccentColor = Color.FromArgb(5, 150, 105) },
            new SynopticTextBulletin { Id = TextMetEireannId, ServiceId = MetEireannId, SelectorLabel = "Met Éireann — National Forecast & Outlook (EN)", LanguageTag = "EN", AccentColor = Color.FromArgb(124, 58, 237) }
        };

        private static HttpClient CreateHttpClient()
        {
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
            var handler = new HttpClientHandler
            {
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
                UseProxy = true,
                UseDefaultCredentials = true
            };
            var c = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(35) };
            c.DefaultRequestHeaders.UserAgent.ParseAdd("MeteoBarbuchaCZ/" + UpdateService.CurrentVersion);
            return c;
        }

        public static SynopticServiceInfo GetServiceInfo(string serviceId)
        {
            foreach (var s in SupportedServices)
                if (string.Equals(s.Id, serviceId, StringComparison.OrdinalIgnoreCase))
                    return s;
            return null;
        }

        public static async Task<SynopticCatalog> FetchCatalogAsync(bool bypassCache, Action<string> log, CancellationToken ct)
        {
            CleanupOldCacheFiles();
            var catalog = new SynopticCatalog { FetchedAt = DateTime.Now };

            if (log != null) log("Načítám katalog synoptických analýz a předpovědí (ČHMÚ, DWD, UK Met Office, KNMI, Met Éireann)...");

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

            if (log != null)
            {
                log(string.Format(
                    CultureInfo.InvariantCulture,
                    "Synoptické mapy připraveny: {0} analýz, {1} předpovědí (ČHMÚ / DWD / UKMO / KNMI / Met Éireann).",
                    catalog.Analyses.Count, catalog.Forecasts.Count));
            }
            return catalog;
        }

        private class FeedResult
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
                    byte[] raw = await resp.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                    txt = customEncoding.GetString(raw);
                }
                else
                {
                    txt = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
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
                        for (int i = 0; i < cachedItems.Count; i++)
                        {
                            if (TryReadDiskImage(cachedItems[i].ImageUrl) == null)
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
                    json = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                }

                var ser = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
                var root = ser.DeserializeObject(json) as Dictionary<string, object>;
                if (root == null || !root.ContainsKey("data")) return res;
                var dataArr = root["data"] as object[];
                if (dataArr == null || dataArr.Length == 0) return res;

                int forecastStartIdx = 1;
                for (int i = 0; i < dataArr.Length; i++)
                {
                    var d = dataArr[i] as Dictionary<string, object>;
                    if (d != null && d.ContainsKey("isForecastStart") && d["isForecastStart"] is bool && (bool)d["isForecastStart"])
                    {
                        forecastStartIdx = i;
                        break;
                    }
                }

                var sb = new StringBuilder();
                DateTime baseAnaUtc = DateTime.UtcNow.Date.AddHours(6);

                for (int i = 0; i < dataArr.Length; i++)
                {
                    var d = dataArr[i] as Dictionary<string, object>;
                    if (d == null || !d.ContainsKey("image")) continue;
                    string dtStr = d.ContainsKey("dateTime") ? Convert.ToString(d["dateTime"], CultureInfo.InvariantCulture) : null;
                    string imgStr = Convert.ToString(d["image"], CultureInfo.InvariantCulture);
                    if (string.IsNullOrEmpty(imgStr)) continue;

                    int comma = imgStr.IndexOf(',');
                    string b64 = comma >= 0 ? imgStr.Substring(comma + 1) : imgStr;
                    byte[] imgBytes = Convert.FromBase64String(b64);
                    if (imgBytes == null || imgBytes.Length < 512) continue;

                    DateTime parsedDt;
                    if (!DateTime.TryParse(dtStr, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out parsedDt))
                        parsedDt = DateTime.UtcNow.Date.AddDays(i);

                    bool isAna = (i < forecastStartIdx);
                    // ČHMÚ stamps 06 UTC on the Analysis chart and 12 UTC on each Forecast chart (aligned with DWD/UKMO/KNMI)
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
                        AccentColor = info != null ? info.AccentColor : Color.FromArgb(220, 38, 38)
                    });

                    sb.AppendLine((isAna ? "A" : "F") + "|" + validUtc.ToString("yyyyMMddHHmm", CultureInfo.InvariantCulture) + "|" + (leadH.HasValue ? leadH.Value.ToString(CultureInfo.InvariantCulture) : "") + "|" + virtualUrl);
                }

                if (sb.Length > 0) DiskCache.Put(manifestCacheKey, sb.ToString());
            }
            catch (Exception ex)
            {
                res.Error = "ČHMÚ synoptická mapa: " + ex.Message;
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

                var rx = new Regex(@"href=""(Z__C_EDZW_(\d{14})_tka01(?:%2C|,)ana_bwkman_(dwdna|dwdc)_O_000000_000000_(\d{12})_WV12\.png)""", RegexOptions.IgnoreCase);
                var latestNa = new Dictionary<string, Tuple<string, string, DateTime>>(StringComparer.Ordinal);
                var latestCe = new Dictionary<string, Tuple<string, string, DateTime>>(StringComparer.Ordinal);

                foreach (Match m in rx.Matches(html))
                {
                    string href = m.Groups[1].Value;
                    string pubStr = m.Groups[2].Value;
                    string region = m.Groups[3].Value.ToLowerInvariant();
                    string validStr = m.Groups[4].Value;

                    DateTime validUtc;
                    if (!DateTime.TryParseExact(validStr, "yyyyMMddHHmm", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out validUtc))
                        continue;

                    var dict = region == "dwdna" ? latestNa : latestCe;
                    Tuple<string, string, DateTime> existing;
                    if (!dict.TryGetValue(validStr, out existing) || string.CompareOrdinal(pubStr, existing.Item1) > 0)
                        dict[validStr] = Tuple.Create(pubStr, baseUrl + href, validUtc);
                }

                AddTopDwdAnalyses(res.Items, latestNa, DwdEuropeId, 6);
                AddTopDwdAnalyses(res.Items, latestCe, DwdCentralId, 4);
            }
            catch (Exception ex)
            {
                res.Error = "DWD analýza: " + ex.Message;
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
                    AccentColor = info != null ? info.AccentColor : Color.FromArgb(37, 99, 235)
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
                    int leadH;
                    DateTime runUtc;
                    if (!int.TryParse(m.Groups[3].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out leadH))
                        continue;
                    if (!DateTime.TryParseExact(m.Groups[4].Value, "yyyyMMddHHmm", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out runUtc))
                        continue;
                    if (runUtc > newestRun) newestRun = runUtc;
                    candidates.Add(Tuple.Create(runUtc, leadH, pubStr, baseUrl + href));
                }

                var byLead = new Dictionary<int, Tuple<string, string>>();
                for (int i = 0; i < candidates.Count; i++)
                {
                    if (candidates[i].Item1 != newestRun) continue;
                    int lh = candidates[i].Item2;
                    Tuple<string, string> prev;
                    if (!byLead.TryGetValue(lh, out prev) || string.CompareOrdinal(candidates[i].Item3, prev.Item1) > 0)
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
                        AccentColor = info != null ? info.AccentColor : Color.FromArgb(37, 99, 235)
                    });
                }
            }
            catch (Exception ex)
            {
                res.Error = "DWD předpověď: " + ex.Message;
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

                var ser = new JavaScriptSerializer();
                var root = ser.DeserializeObject(json) as Dictionary<string, object>;
                if (root == null || !root.ContainsKey("products")) return res;
                var products = root["products"] as object[];
                if (products == null) return res;

                var parsed = new List<Tuple<DateTime, string>>();
                for (int i = 0; i < products.Length; i++)
                {
                    var p = products[i] as Dictionary<string, object>;
                    if (p == null || !p.ContainsKey("data_date") || !p.ContainsKey("uri")) continue;
                    string ds = Convert.ToString(p["data_date"], CultureInfo.InvariantCulture);
                    string uri = Convert.ToString(p["uri"], CultureInfo.InvariantCulture);
                    if (string.IsNullOrEmpty(uri) || !uri.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) continue;
                    DateTime dt;
                    if (DateTime.TryParse(ds, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out dt))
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
                        AccentColor = info != null ? info.AccentColor : Color.FromArgb(5, 150, 105)
                    });
                }
            }
            catch (Exception ex)
            {
                res.Error = "UK Met Office: " + ex.Message;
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
                        AccentColor = info != null ? info.AccentColor : Color.FromArgb(217, 119, 6)
                    });
                    sb.AppendLine((isAna ? "A" : "F") + "|" + validUtc.ToString("yyyyMMddHHmm", CultureInfo.InvariantCulture) + "|" + (leadH.HasValue ? leadH.Value.ToString(CultureInfo.InvariantCulture) : "") + "|" + probes[i].Item3);
                }
                if (sb.Length > 0) DiskCache.Put(cacheKey, sb.ToString());
            }
            catch (Exception ex)
            {
                res.Error = "KNMI: " + ex.Message;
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
                        AccentColor = info != null ? info.AccentColor : Color.FromArgb(124, 58, 237)
                    });
                    sb.AppendLine("A|" + probes[i].Item1.ToString("yyyyMMddHHmm", CultureInfo.InvariantCulture) + "||" + probes[i].Item2);
                }
                if (sb.Length > 0) DiskCache.Put(cacheKey, sb.ToString());
            }
            catch (Exception ex)
            {
                res.Error = "Met Éireann: " + ex.Message;
            }
            return res;
        }

        // =========================================================================
        // OFFICIAL TEXT SYNOPTIC SITUATION BULLETINS (ČHMÚ, DWD, KNMI, UKMO, Met Éireann)
        // =========================================================================
        public static async Task<SynopticTextBulletin> FetchTextBulletinAsync(string bulletinId, bool bypassCache, CancellationToken ct)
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
                result.Error = "Nepodařilo se načíst textovou synoptickou situaci: " + ex.Message;
            }
            return result;
        }

        private static async Task FillChmiBulletinAsync(SynopticTextBulletin b, bool bypassCache, CancellationToken ct)
        {
            const string url = "https://data-provider.chmi.cz/api/data/txtf/synopt.cr";
            string json = await GetTextWithCacheAsync(url, TimeSpan.FromMinutes(15), bypassCache, ct).ConfigureAwait(false);
            var ser = new JavaScriptSerializer();
            var root = ser.DeserializeObject(json) as Dictionary<string, object>;
            if (root == null) throw new Exception("Neplatná odpověď ČHMÚ.");

            b.Title = root.ContainsKey("mainHeadline") ? Convert.ToString(root["mainHeadline"], CultureInfo.InvariantCulture) : "Vývoj synoptické situace pro ČR (ČHMÚ)";
            string sender = root.ContainsKey("senderName") ? Convert.ToString(root["senderName"], CultureInfo.InvariantCulture) : "ČHMÚ";
            b.AuthorOrSource = "ČHMÚ — prognostik: " + sender;

            if (root.ContainsKey("sent") && root["sent"] != null)
            {
                DateTime sentDt;
                if (DateTime.TryParse(Convert.ToString(root["sent"], CultureInfo.InvariantCulture), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out sentDt))
                    b.IssuedLabel = "Vydáno: " + sentDt.ToLocalTime().ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture) + " (" + sentDt.ToString("HH:mm 'UTC'", CultureInfo.InvariantCulture) + ")";
            }

            var sb = new StringBuilder();
            var arr = root.ContainsKey("data") ? (root["data"] as object[]) : null;
            if (arr != null)
            {
                for (int i = 0; i < arr.Length; i++)
                {
                    var item = arr[i] as Dictionary<string, object>;
                    if (item == null) continue;
                    string hl = item.ContainsKey("headline") ? Convert.ToString(item["headline"], CultureInfo.InvariantCulture) : "";
                    string txt = item.ContainsKey("displayText") ? Convert.ToString(item["displayText"], CultureInfo.InvariantCulture) : "";
                    if (!string.IsNullOrEmpty(hl)) sb.AppendLine(hl.Trim());
                    if (!string.IsNullOrEmpty(txt)) sb.AppendLine(txt.Replace('\u00A0', ' ').Trim());
                    sb.AppendLine();
                }
            }
            b.BodyText = sb.ToString().Trim();
        }

        private static async Task FillDwdBulletinAsync(SynopticTextBulletin b, string url, string defaultTitle, bool bypassCache, CancellationToken ct)
        {
            string raw = await GetTextWithCacheAsync(url, TimeSpan.FromMinutes(15), bypassCache, ct, Encoding.GetEncoding("ISO-8859-1")).ConfigureAwait(false);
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

            var ser = new JavaScriptSerializer();
            var root = ser.DeserializeObject(json) as Dictionary<string, object>;
            var forecasts = root != null && root.ContainsKey("forecasts") ? (root["forecasts"] as object[]) : null;
            var first = forecasts != null && forecasts.Length > 0 ? (forecasts[0] as Dictionary<string, object>) : null;
            var regions = first != null && first.ContainsKey("regions") ? (first["regions"] as object[]) : null;
            if (regions == null) throw new Exception("Neplatný JSON Met Éireann.");

            var sb = new StringBuilder();
            for (int i = 0; i < regions.Length; i++)
            {
                var entry = regions[i] as Dictionary<string, object>;
                if (entry == null) continue;
                foreach (var kv in entry)
                {
                    string val = Convert.ToString(kv.Value, CultureInfo.InvariantCulture);
                    if (string.IsNullOrEmpty(val)) continue;
                    string k = kv.Key.ToLowerInvariant();
                    if (k == "region") continue;
                    if (k == "issued")
                    {
                        DateTime dt;
                        if (DateTime.TryParse(val, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out dt))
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
                DateTime validUtc;
                if (!DateTime.TryParseExact(parts[1], "yyyyMMddHHmm", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out validUtc))
                    continue;
                int lh;
                int? leadH = int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out lh) ? (int?)lh : null;
                dest.Add(new SynopticChartItem
                {
                    ServiceId = serviceId,
                    ServiceName = info != null ? info.DisplayName : serviceId,
                    IsAnalysis = isAna,
                    LeadHours = leadH,
                    ValidUtc = validUtc,
                    ImageUrl = parts[3],
                    AccentColor = info != null ? info.AccentColor : Color.FromArgb(30, 41, 59)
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

        public static async Task<Bitmap> DownloadChartBitmapAsync(string url, int maxWidth, CancellationToken ct)
        {
            if (string.IsNullOrEmpty(url) || !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Nepovolená adresa synoptické mapy.");

            byte[] rawBytes = TryReadDiskImage(url);
            if (rawBytes == null || rawBytes.Length < 512)
            {
                // If this is a cached ČHMÚ virtual fragment URL whose disk file expired, refresh ČHMÚ charts first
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
                        rawBytes = await resp.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                    }
                    if (rawBytes != null && rawBytes.Length >= 512)
                        TryWriteDiskImage(url, rawBytes);
                }
            }

            if (rawBytes == null || rawBytes.Length < 512)
                throw new Exception("Stažený soubor synoptické mapy je prázdný.");

            return DecodeAndResizeBitmap(rawBytes, maxWidth);
        }

        private static Bitmap DecodeAndResizeBitmap(byte[] bytes, int maxWidth)
        {
            using (var ms = new MemoryStream(bytes, false))
            using (var src = Image.FromStream(ms))
            {
                int targetW = src.Width;
                int targetH = src.Height;
                if (maxWidth > 0 && targetW > maxWidth)
                {
                    double ratio = (double)maxWidth / targetW;
                    targetW = maxWidth;
                    targetH = Math.Max(1, (int)Math.Round(src.Height * ratio));
                }

                var clone = new Bitmap(targetW, targetH, PixelFormat.Format32bppPArgb);
                using (var g = Graphics.FromImage(clone))
                {
                    g.Clear(Color.White);
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.SmoothingMode = SmoothingMode.HighQuality;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.DrawImage(src, 0, 0, targetW, targetH);
                }
                return clone;
            }
        }

        private static string GetCacheFilePath(string url)
        {
            using (var sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(url));
                var sb = new StringBuilder(hash.Length * 2);
                for (int i = 0; i < 16; i++) sb.Append(hash[i].ToString("x2", CultureInfo.InvariantCulture));
                return Path.Combine(CacheDir, sb.ToString() + ".img");
            }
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

    public class SynopticChartsControl : UserControl
    {
        private readonly RadioButton _rbAnalysis;
        private readonly RadioButton _rbForecast;
        private readonly List<CheckBox> _serviceChecks = new List<CheckBox>();
        private readonly Button _btnRefresh;
        private readonly Button _btnToggleText;
        private readonly Button _btnPrev;
        private readonly Button _btnPlay;
        private readonly Button _btnNext;
        private readonly TrackBar _trkTime;
        private readonly Label _lblStep;
        private readonly Label _lblHint;
        private readonly Panel _contentPanel;
        private readonly Panel _textSidePanel;
        private readonly ComboBox _cmbBulletin;
        private readonly Label _lblBulletinMeta;
        private readonly TextBox _txtBulletin;
        private readonly System.Windows.Forms.Timer _playTimer;

        private readonly Action<string> _log;

        private SynopticCatalog _catalog;
        private readonly Dictionary<string, SynopticTextBulletin> _bulletinCache = new Dictionary<string, SynopticTextBulletin>(StringComparer.OrdinalIgnoreCase);
        private readonly List<DateTime> _masterTimes = new List<DateTime>();
        private readonly List<Bitmap> _activeBitmaps = new List<Bitmap>();
        private CancellationTokenSource _cts;
        private int _renderGen;
        private int _bulletinGen;
        private bool _suppressUi;

        public bool HasData { get { return _catalog != null; } }

        public SynopticChartsControl(Action<string> log)
        {
            _log = log;
            Dock = DockStyle.Fill;
            BackColor = Color.FromArgb(241, 245, 249);

            var topBar = new Panel
            {
                Dock = DockStyle.Top,
                Height = 84,
                BackColor = Color.White,
                Padding = new Padding(8, 5, 8, 4)
            };

            // Row 1: Mode switcher + Multi-service checkboxes + Text panel toggle + Refresh
            _rbAnalysis = new RadioButton
            {
                Text = "Analýza",
                Checked = true,
                Appearance = Appearance.Button,
                Location = new Point(8, 6),
                Size = new Size(76, 28),
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe UI", 8.4f, FontStyle.Bold),
                TextAlign = ContentAlignment.MiddleCenter,
                Cursor = Cursors.Hand
            };
            _rbForecast = new RadioButton
            {
                Text = "Předpověď",
                Checked = false,
                Appearance = Appearance.Button,
                Location = new Point(86, 6),
                Size = new Size(86, 28),
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe UI", 8.4f, FontStyle.Bold),
                TextAlign = ContentAlignment.MiddleCenter,
                Cursor = Cursors.Hand
            };
            UpdateModeButtonStyles();

            EventHandler modeChanged = (s, e) =>
            {
                if (_suppressUi) return;
                var rb = s as RadioButton;
                if (rb == null || !rb.Checked) return;
                UpdateModeButtonStyles();
                SyncServiceCheckAvailability();
                if (_catalog != null)
                {
                    RebuildMasterTimes();
                    RenderActiveStepAsync();
                }
            };
            _rbAnalysis.CheckedChanged += modeChanged;
            _rbForecast.CheckedChanged += modeChanged;

            topBar.Controls.Add(_rbAnalysis);
            topBar.Controls.Add(_rbForecast);

            int cx = 180;
            for (int i = 0; i < SynopticChartsService.SupportedServices.Length; i++)
            {
                var svc = SynopticChartsService.SupportedServices[i];
                bool defaultChecked = (svc.Id == SynopticChartsService.ChmiId || svc.Id == SynopticChartsService.DwdEuropeId);
                var chk = new CheckBox
                {
                    Text = svc.ShortName,
                    Tag = svc,
                    Checked = defaultChecked,
                    Location = new Point(cx, 10),
                    AutoSize = true,
                    Font = new Font("Segoe UI", 8.2f, FontStyle.Bold),
                    ForeColor = svc.AccentColor,
                    Cursor = Cursors.Hand
                };
                chk.CheckedChanged += (s, e) =>
                {
                    if (_suppressUi) return;
                    if (GetSelectedServices().Count == 0)
                    {
                        _suppressUi = true;
                        chk.Checked = true;
                        _suppressUi = false;
                        return;
                    }
                    if (_catalog != null)
                    {
                        RebuildMasterTimes();
                        RenderActiveStepAsync();
                    }
                };
                _serviceChecks.Add(chk);
                topBar.Controls.Add(chk);
                cx += (svc.ShortName.Length >= 13 ? 112 : (svc.ShortName.Length >= 10 ? 96 : 82));
            }

            _btnToggleText = new Button
            {
                Text = "📄 Textová synoptika",
                Location = new Point(cx + 4, 6),
                Size = new Size(134, 28),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(15, 118, 110),
                ForeColor = Color.White,
                Font = new Font("Segoe UI", 8.2f, FontStyle.Bold),
                Cursor = Cursors.Hand
            };
            _btnToggleText.FlatAppearance.BorderSize = 0;
            _btnToggleText.Click += (s, e) => ToggleTextSidePanel();
            topBar.Controls.Add(_btnToggleText);

            _btnRefresh = new Button
            {
                Text = "⟳ Obnovit",
                Location = new Point(cx + 142, 6),
                Size = new Size(80, 28),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(37, 99, 235),
                ForeColor = Color.White,
                Font = new Font("Segoe UI", 8.2f, FontStyle.Bold),
                Cursor = Cursors.Hand
            };
            _btnRefresh.FlatAppearance.BorderSize = 0;
            _btnRefresh.Click += async (s, e) => await LoadCatalogAsync(null, true);
            topBar.Controls.Add(_btnRefresh);

            // Row 2: Master timeline playback + UTC/CET readout + hint
            _btnPrev = new Button
            {
                Text = "◀",
                Location = new Point(8, 45),
                Size = new Size(30, 27),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(226, 232, 240),
                ForeColor = Color.FromArgb(15, 23, 42),
                Font = new Font("Segoe UI", 8.5f, FontStyle.Bold),
                Enabled = false,
                Cursor = Cursors.Hand
            };
            _btnPrev.FlatAppearance.BorderSize = 0;
            _btnPrev.Click += (s, e) => StepBy(-1);

            _btnPlay = new Button
            {
                Text = "▶ Přehrát",
                Location = new Point(42, 45),
                Size = new Size(80, 27),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(15, 23, 42),
                ForeColor = Color.White,
                Font = new Font("Segoe UI", 8.4f, FontStyle.Bold),
                Enabled = false,
                Cursor = Cursors.Hand
            };
            _btnPlay.FlatAppearance.BorderSize = 0;
            _btnPlay.Click += (s, e) => TogglePlay();

            _btnNext = new Button
            {
                Text = "▶",
                Location = new Point(126, 45),
                Size = new Size(30, 27),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(226, 232, 240),
                ForeColor = Color.FromArgb(15, 23, 42),
                Font = new Font("Segoe UI", 8.5f, FontStyle.Bold),
                Enabled = false,
                Cursor = Cursors.Hand
            };
            _btnNext.FlatAppearance.BorderSize = 0;
            _btnNext.Click += (s, e) => StepBy(1);

            _trkTime = new TrackBar
            {
                Location = new Point(162, 43),
                AutoSize = false,
                Size = new Size(220, 28),
                Minimum = 0,
                Maximum = 0,
                TickStyle = TickStyle.None,
                Enabled = false
            };
            _trkTime.ValueChanged += (s, e) =>
            {
                if (!_suppressUi) RenderActiveStepAsync();
            };

            _lblStep = new Label
            {
                Text = "Načítám živé synoptické mapy a texty (ČHMÚ, DWD, UK Met Office, KNMI, Met Éireann)...",
                Location = new Point(390, 50),
                AutoSize = true,
                Font = new Font("Segoe UI", 8.4f, FontStyle.Bold),
                ForeColor = Color.FromArgb(37, 99, 235)
            };

            _lblHint = new Label
            {
                Text = "",
                Location = new Point(770, 50),
                AutoSize = true,
                Font = new Font("Segoe UI", 8.0f),
                ForeColor = Color.FromArgb(100, 116, 139)
            };

            topBar.Controls.AddRange(new Control[]
            {
                _btnPrev, _btnPlay, _btnNext, _trkTime, _lblStep, _lblHint
            });

            _playTimer = new System.Windows.Forms.Timer { Interval = 1350 };
            _playTimer.Tick += (s, e) => AdvanceStep();

            // Right-hand collapsible Text Synoptic Situation panel (ČHMÚ + DWD + KNMI + UKMO + Met Éireann)
            _textSidePanel = new Panel
            {
                Dock = DockStyle.Right,
                Width = 370,
                BackColor = Color.White,
                Padding = new Padding(8, 6, 8, 8),
                Visible = true
            };

            var txtHdr = new Panel { Dock = DockStyle.Top, Height = 64, BackColor = Color.White };
            var lblTxtTitle = new Label
            {
                Text = "Textová synoptická situace:",
                Location = new Point(2, 3),
                AutoSize = true,
                Font = new Font("Segoe UI", 8.8f, FontStyle.Bold),
                ForeColor = Color.FromArgb(15, 23, 42)
            };
            var btnCopy = new Button
            {
                Text = "📋 Kopírovat",
                Location = new Point(216, 0),
                Size = new Size(84, 23),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(226, 232, 240),
                ForeColor = Color.FromArgb(15, 23, 42),
                Font = new Font("Segoe UI", 7.8f, FontStyle.Bold),
                Cursor = Cursors.Hand
            };
            btnCopy.FlatAppearance.BorderSize = 0;
            btnCopy.Click += (s, e) =>
            {
                if (!string.IsNullOrEmpty(_txtBulletin.Text))
                {
                    try { Clipboard.SetText(_txtBulletin.Text); } catch { }
                }
            };
            var btnCloseTxt = new Button
            {
                Text = "✕",
                Location = new Point(304, 0),
                Size = new Size(26, 23),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(241, 245, 249),
                ForeColor = Color.FromArgb(71, 85, 105),
                Font = new Font("Segoe UI", 8.2f, FontStyle.Bold),
                Cursor = Cursors.Hand
            };
            btnCloseTxt.FlatAppearance.BorderSize = 0;
            btnCloseTxt.Click += (s, e) => ToggleTextSidePanel();

            _cmbBulletin = new ComboBox
            {
                Location = new Point(2, 28),
                Width = 348,
                DropDownStyle = ComboBoxStyle.DropDownList,
                Font = new Font("Segoe UI", 8.6f, FontStyle.Bold)
            };
            for (int i = 0; i < SynopticChartsService.BulletinDescriptors.Length; i++)
                _cmbBulletin.Items.Add(SynopticChartsService.BulletinDescriptors[i]);
            _cmbBulletin.SelectedIndex = 0;
            _cmbBulletin.SelectedIndexChanged += (s, e) =>
            {
                if (!_suppressUi) LoadSelectedBulletinAsync(false);
            };

            txtHdr.Controls.AddRange(new Control[] { lblTxtTitle, btnCopy, btnCloseTxt, _cmbBulletin });

            _lblBulletinMeta = new Label
            {
                Dock = DockStyle.Top,
                Height = 36,
                Font = new Font("Segoe UI", 8.0f, FontStyle.Bold),
                ForeColor = Color.FromArgb(71, 85, 105),
                BackColor = Color.FromArgb(248, 250, 252),
                Padding = new Padding(6, 4, 6, 4)
            };

            _txtBulletin = new TextBox
            {
                Dock = DockStyle.Fill,
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Vertical,
                WordWrap = true,
                BackColor = Color.White,
                ForeColor = Color.FromArgb(30, 41, 59),
                BorderStyle = BorderStyle.FixedSingle,
                Font = new Font("Segoe UI", 9.0f),
                Text = "Vyberte meteorologickou službu výše — načte se oficiální textový rozbor synoptické situace."
            };

            _textSidePanel.Controls.Add(_txtBulletin);
            _textSidePanel.Controls.Add(_lblBulletinMeta);
            _textSidePanel.Controls.Add(txtHdr);

            _contentPanel = new Panel
            {
                Dock = DockStyle.Fill,
                AutoScroll = true,
                BackColor = Color.FromArgb(241, 245, 249),
                Padding = new Padding(8)
            };

            Controls.Add(_contentPanel);
            Controls.Add(_textSidePanel);
            Controls.Add(topBar);
            SyncServiceCheckAvailability();
        }

        private void ToggleTextSidePanel()
        {
            _textSidePanel.Visible = !_textSidePanel.Visible;
            _btnToggleText.BackColor = _textSidePanel.Visible ? Color.FromArgb(15, 118, 110) : Color.FromArgb(100, 116, 139);
            if (_textSidePanel.Visible)
                LoadSelectedBulletinAsync(false);
            if (_catalog != null)
                RenderActiveStepAsync();
        }

        private void OpenBulletinForService(string bulletinId)
        {
            if (string.IsNullOrEmpty(bulletinId)) return;
            _suppressUi = true;
            try
            {
                for (int i = 0; i < _cmbBulletin.Items.Count; i++)
                {
                    var item = _cmbBulletin.Items[i] as SynopticTextBulletin;
                    if (item != null && string.Equals(item.Id, bulletinId, StringComparison.OrdinalIgnoreCase))
                    {
                        _cmbBulletin.SelectedIndex = i;
                        break;
                    }
                }
            }
            finally
            {
                _suppressUi = false;
            }
            if (!_textSidePanel.Visible)
            {
                _textSidePanel.Visible = true;
                _btnToggleText.BackColor = Color.FromArgb(15, 118, 110);
                if (_catalog != null) RenderActiveStepAsync();
            }
            LoadSelectedBulletinAsync(false);
        }

        private async void LoadSelectedBulletinAsync(bool bypassCache)
        {
            try
            {
                if (IsDisposed || Disposing) return;
                var sel = _cmbBulletin.SelectedItem as SynopticTextBulletin;
                if (sel == null) return;

                int myGen = ++_bulletinGen;
                SynopticTextBulletin cached;
                if (!bypassCache && _bulletinCache.TryGetValue(sel.Id, out cached) && cached != null)
                {
                    ApplyBulletinToUi(cached);
                    return;
                }

                _lblBulletinMeta.Text = "Načítám " + sel.SelectorLabel + "...";
                _txtBulletin.Text = "Stahuji oficiální textovou synoptickou situaci...";

                var loaded = await SynopticChartsService.FetchTextBulletinAsync(sel.Id, bypassCache, CancellationToken.None);
                if (IsDisposed || Disposing || myGen != _bulletinGen) return;

                if (string.IsNullOrEmpty(loaded.Error))
                    _bulletinCache[sel.Id] = loaded;
                ApplyBulletinToUi(loaded);
            }
            catch (Exception ex)
            {
                AppLogger.Error("SynopticChartsControl.LoadSelectedBulletinAsync: " + ex.Message);
            }
        }

        private void ApplyBulletinToUi(SynopticTextBulletin b)
        {
            if (b == null || IsDisposed || Disposing) return;
            if (!string.IsNullOrEmpty(b.Error))
            {
                _lblBulletinMeta.Text = b.SelectorLabel;
                _lblBulletinMeta.ForeColor = Color.FromArgb(185, 28, 28);
                _txtBulletin.Text = b.Error;
                return;
            }

            _lblBulletinMeta.ForeColor = b.AccentColor;
            string meta = (b.AuthorOrSource ?? b.SelectorLabel);
            if (!string.IsNullOrEmpty(b.IssuedLabel))
                meta += "\r\n" + b.IssuedLabel;
            _lblBulletinMeta.Text = meta;

            string body = "";
            if (!string.IsNullOrEmpty(b.Title))
                body = b.Title + "\r\n" + new string('─', Math.Min(46, b.Title.Length)) + "\r\n\r\n";
            body += (b.BodyText ?? "").Replace("\r\n", "\n").Replace("\n", "\r\n");
            _txtBulletin.Text = body;
            _txtBulletin.SelectionStart = 0;
            _txtBulletin.SelectionLength = 0;
        }

        private bool IsAnalysisMode()
        {
            return _rbAnalysis != null && _rbAnalysis.Checked;
        }

        private void UpdateModeButtonStyles()
        {
            bool ana = IsAnalysisMode();
            _rbAnalysis.BackColor = ana ? Color.FromArgb(15, 23, 42) : Color.FromArgb(226, 232, 240);
            _rbAnalysis.ForeColor = ana ? Color.White : Color.FromArgb(30, 41, 59);
            _rbAnalysis.FlatAppearance.BorderSize = 0;

            _rbForecast.BackColor = !ana ? Color.FromArgb(15, 23, 42) : Color.FromArgb(226, 232, 240);
            _rbForecast.ForeColor = !ana ? Color.White : Color.FromArgb(30, 41, 59);
            _rbForecast.FlatAppearance.BorderSize = 0;
        }

        private void SyncServiceCheckAvailability()
        {
            bool ana = IsAnalysisMode();
            _suppressUi = true;
            try
            {
                for (int i = 0; i < _serviceChecks.Count; i++)
                {
                    var svc = _serviceChecks[i].Tag as SynopticServiceInfo;
                    if (svc == null) continue;
                    bool supported = ana ? svc.SupportsAnalysis : svc.SupportsForecast;
                    _serviceChecks[i].Enabled = supported;
                    if (!supported) _serviceChecks[i].Checked = false;
                }
                if (GetSelectedServices().Count == 0 && _serviceChecks.Count > 0)
                    _serviceChecks[0].Checked = true;
            }
            finally
            {
                _suppressUi = false;
            }
        }

        private List<SynopticServiceInfo> GetSelectedServices()
        {
            bool ana = IsAnalysisMode();
            var list = new List<SynopticServiceInfo>();
            for (int i = 0; i < _serviceChecks.Count; i++)
            {
                var svc = _serviceChecks[i].Tag as SynopticServiceInfo;
                if (svc != null && _serviceChecks[i].Enabled && _serviceChecks[i].Checked &&
                    (ana ? svc.SupportsAnalysis : svc.SupportsForecast))
                {
                    list.Add(svc);
                }
            }
            return list;
        }

        public async Task LoadCatalogAsync(bool? forceAnalysisMode = null, bool bypassCache = false)
        {
            if (IsDisposed || Disposing) return;

            StopPlay();
            if (forceAnalysisMode.HasValue)
            {
                _suppressUi = true;
                try
                {
                    _rbAnalysis.Checked = forceAnalysisMode.Value;
                    _rbForecast.Checked = !forceAnalysisMode.Value;
                    UpdateModeButtonStyles();
                }
                finally
                {
                    _suppressUi = false;
                }
                SyncServiceCheckAvailability();
            }

            if (_textSidePanel.Visible)
                LoadSelectedBulletinAsync(bypassCache);

            if (_catalog != null && !bypassCache)
            {
                RebuildMasterTimes();
                RenderActiveStepAsync();
                return;
            }

            CancelCurrent();
            var myCts = new CancellationTokenSource();
            _cts = myCts;
            var ct = myCts.Token;

            _btnRefresh.Enabled = false;
            _lblStep.Text = "Načítám aktuální synoptické mapy (ČHMÚ, DWD, UK Met Office, KNMI, Met Éireann)...";
            _lblStep.ForeColor = Color.FromArgb(37, 99, 235);

            try
            {
                var cat = await SynopticChartsService.FetchCatalogAsync(bypassCache, _log, ct);
                if (ct.IsCancellationRequested || _cts != myCts || IsDisposed || Disposing)
                    return;

                _catalog = cat;
                RebuildMasterTimes();
                RenderActiveStepAsync();
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                if (!IsDisposed && !Disposing)
                {
                    _lblStep.Text = "Chyba načtení synoptických map: " + ex.Message;
                    _lblStep.ForeColor = Color.FromArgb(185, 28, 28);
                }
            }
            finally
            {
                if (!IsDisposed && !Disposing)
                    _btnRefresh.Enabled = true;
            }
        }

        private List<SynopticChartItem> GetActiveModeItems()
        {
            if (_catalog == null) return new List<SynopticChartItem>();
            return IsAnalysisMode() ? _catalog.Analyses : _catalog.Forecasts;
        }

        private void RebuildMasterTimes()
        {
            _masterTimes.Clear();
            var selected = GetSelectedServices();
            var items = GetActiveModeItems();
            var selIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < selected.Count; i++) selIds.Add(selected[i].Id);

            var unique = new HashSet<DateTime>();
            for (int i = 0; i < items.Count; i++)
            {
                if (selIds.Contains(items[i].ServiceId) && unique.Add(items[i].ValidUtc))
                    _masterTimes.Add(items[i].ValidUtc);
            }
            _masterTimes.Sort();

            if (_masterTimes.Count == 0)
            {
                _trkTime.Enabled = false;
                _btnPlay.Enabled = false;
                _btnPrev.Enabled = false;
                _btnNext.Enabled = false;
                _lblStep.Text = "Pro zvolenou kombinaci služeb nejsou k dispozici žádné synoptické mapy.";
                _lblStep.ForeColor = Color.FromArgb(185, 28, 28);
                return;
            }

            int defaultIdx = IsAnalysisMode() ? (_masterTimes.Count - 1) : 0;

            _suppressUi = true;
            try
            {
                _trkTime.Minimum = 0;
                _trkTime.Maximum = Math.Max(0, _masterTimes.Count - 1);
                _trkTime.Value = defaultIdx;
                bool canStep = _masterTimes.Count > 1;
                _trkTime.Enabled = canStep;
                _btnPlay.Enabled = canStep;
                _btnPrev.Enabled = canStep;
                _btnNext.Enabled = canStep;
            }
            finally
            {
                _suppressUi = false;
            }
        }

        private SynopticChartItem FindBestChartForService(string serviceId, DateTime targetUtc, out double diffHours)
        {
            diffHours = double.MaxValue;
            var items = GetActiveModeItems();
            SynopticChartItem best = null;
            for (int i = 0; i < items.Count; i++)
            {
                if (!string.Equals(items[i].ServiceId, serviceId, StringComparison.OrdinalIgnoreCase))
                    continue;
                double d = Math.Abs((items[i].ValidUtc - targetUtc).TotalHours);
                if (d < diffHours)
                {
                    diffHours = d;
                    best = items[i];
                }
            }
            if (diffHours > 12.1) return null;
            return best;
        }

        private class LoadedCard
        {
            public SynopticServiceInfo Service;
            public SynopticChartItem Item;
            public double DiffHours;
            public Bitmap Image;
            public string Error;
        }

        private async void RenderActiveStepAsync()
        {
            try
            {
                if (_catalog == null || _masterTimes.Count == 0 || IsDisposed || Disposing) return;
                int myGen = ++_renderGen;
                int idx = Math.Max(0, Math.Min(_masterTimes.Count - 1, _trkTime.Value));
                DateTime targetUtc = _masterTimes[idx];
                DateTime targetLocal = targetUtc.ToLocalTime();

                var services = GetSelectedServices();
                if (services.Count == 0) return;

                string modeStr = IsAnalysisMode() ? "Analýza" : "Předpověď";
                _lblStep.Text = string.Format(
                    CultureInfo.InvariantCulture,
                    "{0}: {1:dd.MM.yyyy HH:mm} UTC ({2:HH:mm} místní čas) | Krok {3}/{4} | Načítám...",
                    modeStr, targetUtc, targetLocal, idx + 1, _masterTimes.Count);
                _lblStep.ForeColor = Color.FromArgb(37, 99, 235);

                var myCts = _cts;
                CancellationToken ct = myCts != null ? myCts.Token : CancellationToken.None;
                int maxW = services.Count == 1 ? 2200 : 1280;

                var loadTasks = new List<Task<LoadedCard>>(services.Count);
                for (int i = 0; i < services.Count; i++)
                {
                    var svc = services[i];
                    double diffH;
                    var item = FindBestChartForService(svc.Id, targetUtc, out diffH);
                    loadTasks.Add(LoadSingleCardAsync(svc, item, diffH, maxW, ct));
                }

                var cards = await Task.WhenAll(loadTasks);
                if (IsDisposed || Disposing || myGen != _renderGen)
                {
                    for (int i = 0; i < cards.Length; i++)
                        try { if (cards[i].Image != null) cards[i].Image.Dispose(); } catch { }
                    return;
                }

                _lblStep.Text = string.Format(
                    CultureInfo.InvariantCulture,
                    "{0}: {1:dd.MM.yyyy HH:mm} UTC ({2:HH:mm} místní čas) | Krok {3}/{4}",
                    modeStr, targetUtc, targetLocal, idx + 1, _masterTimes.Count);
                _lblStep.ForeColor = Color.FromArgb(6, 95, 70);
                _lblHint.Text = services.Count == 1
                    ? "Kolečko = zoom, tažení = posun"
                    : "Kliknutím na mapu otevřete velký detail";

                DisplayLoadedCards(cards);
            }
            catch (Exception ex)
            {
                AppLogger.Error("SynopticChartsControl.RenderActiveStepAsync: " + ex.Message);
            }
        }

        private static async Task<LoadedCard> LoadSingleCardAsync(SynopticServiceInfo svc, SynopticChartItem item, double diffH, int maxW, CancellationToken ct)
        {
            var card = new LoadedCard { Service = svc, Item = item, DiffHours = diffH };
            if (item == null)
            {
                card.Error = "Pro tento termín nemá služba vydanou mapu (±12 h).";
                return card;
            }
            try
            {
                card.Image = await SynopticChartsService.DownloadChartBitmapAsync(item.ImageUrl, maxW, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                card.Error = "Nepodařilo se stáhnout mapu: " + ex.Message;
            }
            return card;
        }

        private void DisplayLoadedCards(LoadedCard[] cards)
        {
            Point savedScroll = _contentPanel.AutoScrollPosition;
            _contentPanel.SuspendLayout();
            try
            {
                var oldBitmaps = new List<Bitmap>(_activeBitmaps);
                _activeBitmaps.Clear();

                while (_contentPanel.Controls.Count > 0)
                {
                    Control c = _contentPanel.Controls[0];
                    _contentPanel.Controls.RemoveAt(0);
                    DetachImages(c);
                    try { c.Dispose(); } catch { }
                }

                for (int i = 0; i < oldBitmaps.Count; i++)
                    try { oldBitmaps[i].Dispose(); } catch { }

                int count = cards.Length;
                int availW = Math.Max(460, _contentPanel.ClientSize.Width - 26);
                int availH = Math.Max(440, _contentPanel.ClientSize.Height - 20);

                if (count == 1)
                {
                    var panel = CreateSingleZoomableCard(cards[0], availW, availH);
                    panel.Location = new Point(4, 4);
                    _contentPanel.Controls.Add(panel);
                    return;
                }

                // Stack cleanly or 2-column grid depending on available width
                int cols = availW >= 820 ? (count == 3 && availW >= 1180 ? 3 : 2) : 1;
                int gap = 10;
                int cardW = Math.Max(420, (availW - (cols - 1) * gap) / cols);
                int cardH = Math.Max(310, (int)Math.Round(cardW * 0.68) + 34);

                for (int i = 0; i < count; i++)
                {
                    int row = i / cols;
                    int col = i % cols;
                    var panel = CreateGridComparisonCard(cards[i], cardW, cardH);
                    panel.Location = new Point(4 + col * (cardW + gap), 4 + row * (cardH + gap));
                    _contentPanel.Controls.Add(panel);
                }
            }
            finally
            {
                _contentPanel.ResumeLayout(true);
                _contentPanel.AutoScrollPosition = new Point(-savedScroll.X, -savedScroll.Y);
            }
        }

        private Panel CreateSingleZoomableCard(LoadedCard c, int width, int height)
        {
            var panel = new Panel
            {
                Size = new Size(width, height),
                BackColor = Color.White,
                BorderStyle = BorderStyle.FixedSingle
            };

            var hdr = BuildCardHeader(c, true);
            panel.Controls.Add(hdr);

            if (c.Image != null)
            {
                _activeBitmaps.Add(c.Image);
                var zpb = new ZoomablePictureBox
                {
                    Dock = DockStyle.Fill,
                    Image = c.Image,
                    BackColor = Color.White
                };
                panel.Controls.Add(zpb);
                zpb.BringToFront();
            }
            else
            {
                var err = BuildErrorLabel(c.Error);
                panel.Controls.Add(err);
                err.BringToFront();
            }
            return panel;
        }

        private Panel CreateGridComparisonCard(LoadedCard c, int width, int height)
        {
            var panel = new Panel
            {
                Size = new Size(width, height),
                BackColor = Color.White,
                BorderStyle = BorderStyle.FixedSingle
            };

            var hdr = BuildCardHeader(c, false);
            panel.Controls.Add(hdr);

            if (c.Image != null)
            {
                _activeBitmaps.Add(c.Image);
                var pic = new PictureBox
                {
                    Dock = DockStyle.Fill,
                    Image = c.Image,
                    SizeMode = PictureBoxSizeMode.Zoom,
                    BackColor = Color.White,
                    Cursor = Cursors.Hand
                };
                var itemRef = c.Item;
                var svcRef = c.Service;
                pic.Click += async (s, e) => await ShowZoomDetailModalAsync(svcRef, itemRef);
                panel.Controls.Add(pic);
                pic.BringToFront();
            }
            else
            {
                var err = BuildErrorLabel(c.Error);
                panel.Controls.Add(err);
                err.BringToFront();
            }
            return panel;
        }

        private Panel BuildCardHeader(LoadedCard c, bool showSaveButton)
        {
            var hdr = new Panel
            {
                Dock = DockStyle.Top,
                Height = 32,
                BackColor = Color.FromArgb(15, 23, 42)
            };

            var strip = new Panel
            {
                Dock = DockStyle.Top,
                Height = 3,
                BackColor = c.Service != null ? c.Service.AccentColor : Color.FromArgb(37, 99, 235)
            };

            string title = c.Service != null ? c.Service.ShortName : "Synoptická mapa";
            if (c.Item != null)
            {
                title += "  •  " + c.Item.FormatShortTag();
                if (c.DiffHours >= 0.5)
                    title += string.Format(CultureInfo.InvariantCulture, " [±{0:0}h]", c.DiffHours);
            }

            var lbl = new Label
            {
                Text = title,
                Dock = DockStyle.Fill,
                ForeColor = Color.White,
                Font = new Font("Segoe UI", 8.4f, FontStyle.Bold),
                TextAlign = ContentAlignment.MiddleLeft,
                Padding = new Padding(8, 0, 4, 0)
            };

            if (c.Service != null && !string.IsNullOrEmpty(c.Service.DefaultTextBulletinId))
            {
                var btnTxt = new Button
                {
                    Text = "📄 Text",
                    Dock = DockStyle.Right,
                    Width = 64,
                    FlatStyle = FlatStyle.Flat,
                    BackColor = Color.FromArgb(30, 41, 59),
                    ForeColor = Color.FromArgb(186, 230, 253),
                    Font = new Font("Segoe UI", 7.8f, FontStyle.Bold),
                    Cursor = Cursors.Hand
                };
                btnTxt.FlatAppearance.BorderSize = 0;
                string bulId = c.Service.DefaultTextBulletinId;
                btnTxt.Click += (s, e) => OpenBulletinForService(bulId);
                hdr.Controls.Add(btnTxt);
            }

            if (showSaveButton && c.Image != null)
            {
                var btnSave = new Button
                {
                    Text = "💾 PNG",
                    Dock = DockStyle.Right,
                    Width = 62,
                    FlatStyle = FlatStyle.Flat,
                    BackColor = Color.FromArgb(30, 41, 59),
                    ForeColor = Color.White,
                    Font = new Font("Segoe UI", 7.8f, FontStyle.Bold),
                    Cursor = Cursors.Hand
                };
                btnSave.FlatAppearance.BorderSize = 0;
                var imgRef = c.Image;
                var itemRef = c.Item;
                btnSave.Click += (s, e) => SaveBitmapDialog(imgRef, itemRef);
                hdr.Controls.Add(btnSave);
            }

            hdr.Controls.Add(lbl);
            hdr.Controls.Add(strip);
            return hdr;
        }

        private static Label BuildErrorLabel(string message)
        {
            return new Label
            {
                Text = message ?? "Mapa není dostupná.",
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleCenter,
                Font = new Font("Segoe UI", 9.0f, FontStyle.Regular),
                ForeColor = Color.FromArgb(100, 116, 139),
                BackColor = Color.FromArgb(248, 250, 252)
            };
        }

        private async Task ShowZoomDetailModalAsync(SynopticServiceInfo svc, SynopticChartItem item)
        {
            if (item == null || IsDisposed || Disposing) return;
            Bitmap hiRes = null;
            try
            {
                hiRes = await SynopticChartsService.DownloadChartBitmapAsync(item.ImageUrl, 2400, CancellationToken.None);
                if (IsDisposed || Disposing) return;

                using (var dlg = new Form())
                {
                    dlg.Text = (svc != null ? svc.DisplayName : "Synoptická mapa") + "  —  " + item.FormatShortTag();
                    dlg.Size = new Size(1220, 840);
                    dlg.StartPosition = FormStartPosition.CenterParent;
                    dlg.BackColor = Color.White;

                    var bar = new Panel { Dock = DockStyle.Top, Height = 34, BackColor = Color.FromArgb(15, 23, 42) };
                    var lbl = new Label
                    {
                        Text = "  " + dlg.Text + "   |   Kolečko myši = přiblížení, tažení = posun, dvojklik = reset",
                        Dock = DockStyle.Fill,
                        ForeColor = Color.White,
                        Font = new Font("Segoe UI", 8.8f, FontStyle.Bold),
                        TextAlign = ContentAlignment.MiddleLeft
                    };
                    var btnSave = new Button
                    {
                        Text = "💾 Uložit PNG",
                        Dock = DockStyle.Right,
                        Width = 104,
                        FlatStyle = FlatStyle.Flat,
                        BackColor = Color.FromArgb(37, 99, 235),
                        ForeColor = Color.White,
                        Font = new Font("Segoe UI", 8.2f, FontStyle.Bold),
                        Cursor = Cursors.Hand
                    };
                    btnSave.FlatAppearance.BorderSize = 0;
                    btnSave.Click += (s, e) => SaveBitmapDialog(hiRes, item);
                    bar.Controls.Add(lbl);
                    bar.Controls.Add(btnSave);

                    var zpb = new ZoomablePictureBox
                    {
                        Dock = DockStyle.Fill,
                        Image = hiRes,
                        BackColor = Color.White
                    };
                    dlg.Controls.Add(zpb);
                    dlg.Controls.Add(bar);
                    dlg.ShowDialog(FindForm());
                }
            }
            catch (Exception ex)
            {
                if (!IsDisposed && !Disposing)
                    MessageBox.Show(this, "Nepodařilo se otevřít detail synoptické mapy: " + ex.Message, "Chyba", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally
            {
                if (hiRes != null) try { hiRes.Dispose(); } catch { }
            }
        }

        private void SaveBitmapDialog(Bitmap bmp, SynopticChartItem item)
        {
            if (bmp == null) return;
            using (var sfd = new SaveFileDialog())
            {
                sfd.Filter = "PNG obrázek (*.png)|*.png";
                string prefix = item != null
                    ? (item.ServiceId + "_" + (item.IsAnalysis ? "analyza_" : "predpoved_") + item.ValidUtc.ToString("yyyyMMdd_HHmm'Z'", CultureInfo.InvariantCulture))
                    : "synopticka_mapa";
                sfd.FileName = prefix + ".png";
                if (sfd.ShowDialog(FindForm()) == DialogResult.OK)
                {
                    try
                    {
                        bmp.Save(sfd.FileName, ImageFormat.Png);
                    }
                    catch (Exception ex)
                    {
                        MessageBox.Show(this, "Uložení selhalo: " + ex.Message, "Chyba", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    }
                }
            }
        }

        private static void DetachImages(Control root)
        {
            if (root == null) return;
            var pb = root as PictureBox;
            if (pb != null) pb.Image = null;
            var zpb = root as ZoomablePictureBox;
            if (zpb != null) zpb.Image = null;
            for (int i = 0; i < root.Controls.Count; i++)
                DetachImages(root.Controls[i]);
        }

        private void StepBy(int delta)
        {
            if (!_trkTime.Enabled || _trkTime.Maximum <= 0) return;
            int next = Math.Max(0, Math.Min(_trkTime.Maximum, _trkTime.Value + delta));
            _trkTime.Value = next;
        }

        private void TogglePlay()
        {
            if (_playTimer.Enabled) StopPlay();
            else
            {
                if (_trkTime.Value >= _trkTime.Maximum) _trkTime.Value = 0;
                _playTimer.Start();
                _btnPlay.Text = "⏸ Pauza";
            }
        }

        private void StopPlay()
        {
            if (_playTimer != null) _playTimer.Stop();
            if (_btnPlay != null && !_btnPlay.IsDisposed) _btnPlay.Text = "▶ Přehrát";
        }

        private void AdvanceStep()
        {
            if (!_trkTime.Enabled || _trkTime.Maximum <= 0) { StopPlay(); return; }
            int next = _trkTime.Value + 1;
            if (next > _trkTime.Maximum) next = 0;
            _trkTime.Value = next;
        }

        private void CancelCurrent()
        {
            var cts = _cts;
            _cts = null;
            if (cts != null)
            {
                try { cts.Cancel(); } catch { }
                try { cts.Dispose(); } catch { }
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                StopPlay();
                CancelCurrent();
                if (_playTimer != null) try { _playTimer.Dispose(); } catch { }
                for (int i = 0; i < _activeBitmaps.Count; i++)
                    try { _activeBitmaps[i].Dispose(); } catch { }
                _activeBitmaps.Clear();
            }
            base.Dispose(disposing);
        }
    }
}

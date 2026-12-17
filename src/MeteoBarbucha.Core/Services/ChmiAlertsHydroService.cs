using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using MeteoBarbucha.Core.Geo;
using MeteoBarbucha.Core.Infrastructure;

namespace MeteoBarbucha.Core.Services
{
    public enum AlertSeverityLevel
    {
        None = 0,
        Minor = 1,
        Moderate = 2,
        Severe = 3,
        Extreme = 4
    }

    public class ChmiAlertItem
    {
        public string Identifier { get; set; }
        public string Event { get; set; }
        public string PhenomenonType { get; set; }
        public AlertSeverityLevel Severity { get; set; }
        public int AwarenessLevel { get; set; }
        public string AwarenessColor { get; set; }
        public string ResponseType { get; set; }
        public string Urgency { get; set; }
        public string Certainty { get; set; }
        public DateTimeOffset? Onset { get; set; }
        public DateTimeOffset? Expires { get; set; }
        public string Description { get; set; }
        public string Instruction { get; set; }
        public string Situation { get; set; }
        public string WebUrl { get; set; }
        public List<string> AffectedOrpCodes { get; set; }
        public List<string> AffectedEmmaIds { get; set; }
        public List<string> AffectedAreaDescriptions { get; set; }
        public List<string> AffectedOrpNames { get; set; }

        public ChmiAlertItem()
        {
            AffectedOrpCodes = new List<string>();
            AffectedEmmaIds = new List<string>();
            AffectedAreaDescriptions = new List<string>();
            AffectedOrpNames = new List<string>();
        }

        public string SeverityDisplayCs
        {
            get
            {
                if (AwarenessLevel >= 4 || Severity == AlertSeverityLevel.Extreme)
                    return "Extrémní stupeň nebezpečí";
                if (AwarenessLevel == 3 || Severity == AlertSeverityLevel.Severe)
                    return "Vysoký stupeň nebezpečí";
                if (AwarenessLevel == 2 || Severity == AlertSeverityLevel.Moderate)
                    return "Nízký stupeň nebezpečí";
                if (Severity == AlertSeverityLevel.Minor)
                    return "Informační / nízký";
                return "Bez výstrahy";
            }
        }

        public string ValidityDisplayCs
        {
            get
            {
                var cz = CultureInfo.GetCultureInfo("cs-CZ");
                string from = Onset.HasValue ? Onset.Value.ToLocalTime().ToString("dd.MM. HH:mm", cz) : "?";
                string to = Expires.HasValue ? Expires.Value.ToLocalTime().ToString("dd.MM. HH:mm", cz) : "do odvolání";
                return from + " – " + to;
            }
        }

        public bool IsActiveAt(DateTimeOffset utcNow)
        {
            if (Expires.HasValue && Expires.Value.ToUniversalTime() <= utcNow.ToUniversalTime())
                return false;
            return true;
        }
    }

    public class ChmiAlertsFeed
    {
        public string SourceFileName { get; set; }
        public string Identifier { get; set; }
        public DateTimeOffset? SentAt { get; set; }
        public List<ChmiAlertItem> ActiveAlerts { get; set; }
        public List<ChmiAlertItem> AllNonEmptyAlerts { get; set; }

        public ChmiAlertsFeed()
        {
            ActiveAlerts = new List<ChmiAlertItem>();
            AllNonEmptyAlerts = new List<ChmiAlertItem>();
        }

        public string SummaryCs
        {
            get
            {
                if (ActiveAlerts.Count == 0)
                    return "Aktuálně bez platných výstrah ČHMÚ";

                var distinctOrps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < ActiveAlerts.Count; i++)
                {
                    foreach (string code in ActiveAlerts[i].AffectedOrpCodes)
                        distinctOrps.Add(code);
                }

                var cz = CultureInfo.GetCultureInfo("cs-CZ");
                return string.Format(
                    cz,
                    "Aktivní výstrahy ČHMÚ: {0} (zasaženo {1} ORP)",
                    ActiveAlerts.Count,
                    distinctOrps.Count);
            }
        }
    }

    public class HydroStationObservation
    {
        public string ObjId { get; set; }
        public string Dbc { get; set; }
        public string StationName { get; set; }
        public string RiverName { get; set; }
        public string Category { get; set; }
        public string BasinOffice { get; set; }
        public string HydroOrderCode { get; set; }
        public string BasinName { get; set; }
        public double Latitude { get; set; }
        public double Longitude { get; set; }

        public double? WaterLevelCm { get; set; }
        public double? DischargeM3s { get; set; }
        public double? WaterTempC { get; set; }
        public DateTime? ObservedAtUtc { get; set; }
        public DateTime? ObservedAtLocal { get; set; }

        public string SpaType { get; set; }
        public double? DryH { get; set; }
        public double? Spa1H { get; set; }
        public double? Spa2H { get; set; }
        public double? Spa3H { get; set; }
        public double? Spa4H { get; set; }
        public double? DryQ { get; set; }
        public double? Spa1Q { get; set; }
        public double? Spa2Q { get; set; }
        public double? Spa3Q { get; set; }
        public double? Spa4Q { get; set; }

        public bool HasForecast { get; set; }
        public int SpaLevel { get; set; }
        public bool IsExtremeFlood { get; set; }
        public bool IsDrought { get; set; }

        public string SpaLabelCs
        {
            get
            {
                if (IsExtremeFlood) return "3. SPA+ (extrémní povodeň)";
                switch (SpaLevel)
                {
                    case 3: return "3. SPA (ohrožení)";
                    case 2: return "2. SPA (pohotovost)";
                    case 1: return "1. SPA (bdělost)";
                    default: return IsDrought ? "Sucho" : "Normální";
                }
            }
        }

        public string FormattedLevelCs
        {
            get
            {
                if (!WaterLevelCm.HasValue) return "—";
                return WaterLevelCm.Value.ToString("0", CultureInfo.GetCultureInfo("cs-CZ")) + " cm";
            }
        }

        public string FormattedDischargeCs
        {
            get
            {
                if (!DischargeM3s.HasValue) return "—";
                string fmt = DischargeM3s.Value < 10.0 ? "0.00" : "0.0";
                return DischargeM3s.Value.ToString(fmt, CultureInfo.GetCultureInfo("cs-CZ")) + " m³/s";
            }
        }
    }

    /// <summary>
    /// Fetches and parses live ČHMÚ SIVS CAP 1.2 XML alerts mapped to Czech ORP codes
    /// and real-time ČHMÚ hydrology station observations (water level, discharge, SPA 0–3).
    /// </summary>
    public static class ChmiAlertsHydroService
    {
        public const string CapDirectoryUrl = "https://opendata.chmi.cz/meteorology/weather/alerts/cap/";
        public const string HydroMeta1Url = "https://opendata.chmi.cz/hydrology/now/metadata/meta1.json";
        public const string HydroMeta3Url = "https://opendata.chmi.cz/hydrology/now/metadata/meta3.json";
        public const string HydroDataBaseUrl = "https://opendata.chmi.cz/hydrology/now/data/";

        private static readonly TimeSpan Meta1CacheTtl = TimeSpan.FromHours(6);
        private static readonly TimeSpan Meta3CacheTtl = TimeSpan.FromHours(24);

        // Matches nginx/Apache directory listing entries with their modification date, e.g.:
        // <a href="alert_cap_50_131234.xml">...</a>  13-Dec-2026 12:35  1579689
        private static readonly Regex CapDirEntryRegex = new Regex(
            @"href\s*=\s*""(?<file>alert_cap_(?<type>\d+)_[^""]+\.xml)""[^<\r\n]*</a>\s+(?<date>\d{2}-[A-Za-z]{3}-\d{4}\s+\d{2}:\d{2})",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex CapHrefFallbackRegex = new Regex(
            @"href\s*=\s*""(?<file>alert_cap_(?<type>\d+)_[^""]+\.xml)""",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Dictionary<string, string> CzechRegionNameToCode = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "Hlavní město Praha", "PH" },
            { "Středočeský kraj", "SC" },
            { "Jihočeský kraj", "JC" },
            { "Plzeňský kraj", "PL" },
            { "Karlovarský kraj", "KV" },
            { "Ústecký kraj", "UL" },
            { "Liberecký kraj", "LB" },
            { "Královéhradecký kraj", "HK" },
            { "Pardubický kraj", "PA" },
            { "Kraj Vysočina", "VY" },
            { "Jihomoravský kraj", "JM" },
            { "Olomoucký kraj", "OL" },
            { "Zlínský kraj", "ZL" },
            { "Moravskoslezský kraj", "MS" }
        };

        public static string LastErrorSummary { get; private set; }

        public static Task<ChmiAlertsFeed> FetchActiveAlertsAsync(CancellationToken ct = default)
        {
            return FetchActiveAlertsAsync(ct, null, null);
        }

        public static async Task<ChmiAlertsFeed> FetchActiveAlertsAsync(
            CancellationToken ct,
            HttpClient httpClientOverride,
            DateTimeOffset? utcNowOverride = null)
        {
            var listingResp = await OperationalHttp.GetChmiStringAsync(CapDirectoryUrl, ct, httpClientOverride).ConfigureAwait(false);
            if (string.IsNullOrEmpty(listingResp.Content))
            {
                LastErrorSummary = "ČHMÚ CAP výpis: " + (listingResp.Error ?? "prázdný výpis");
                AppLogger.Warn("ChmiAlertsHydroService: " + LastErrorSummary);
                return new ChmiAlertsFeed();
            }

            string latestFile = SelectLatestSivsCapFileName(listingResp.Content);
            if (string.IsNullOrEmpty(latestFile))
            {
                LastErrorSummary = "ČHMÚ CAP: v adresáři nebyl nalezen žádný XML soubor.";
                return new ChmiAlertsFeed();
            }

            string xmlUrl = CapDirectoryUrl + latestFile;
            var xmlResp = await OperationalHttp.GetChmiStringAsync(xmlUrl, ct, httpClientOverride).ConfigureAwait(false);
            if (string.IsNullOrEmpty(xmlResp.Content))
            {
                LastErrorSummary = "ČHMÚ CAP (" + latestFile + "): " + (xmlResp.Error ?? "prázdný XML");
                AppLogger.Warn("ChmiAlertsHydroService: " + LastErrorSummary);
                return new ChmiAlertsFeed { SourceFileName = latestFile };
            }

            try
            {
                var feed = ParseCapXml(xmlResp.Content, latestFile, utcNowOverride);
                LastErrorSummary = null;
                return feed;
            }
            catch (Exception ex)
            {
                LastErrorSummary = "ČHMÚ CAP parsování (" + latestFile + "): " + OperationalHttp.FormatDetailedError(ex);
                AppLogger.Warn("ChmiAlertsHydroService: " + LastErrorSummary);
                return new ChmiAlertsFeed { SourceFileName = latestFile };
            }
        }

        public static string SelectLatestSivsCapFileName(string directoryHtml)
        {
            if (string.IsNullOrEmpty(directoryHtml))
                return null;

            var sivsEntries = new List<(string File, DateTime ModifiedUtc)>();
            var otherEntries = new List<(string File, DateTime ModifiedUtc)>();

            foreach (Match m in CapDirEntryRegex.Matches(directoryHtml))
            {
                string file = m.Groups["file"].Value;
                string type = m.Groups["type"].Value;
                string dateStr = m.Groups["date"].Value;

                DateTime modUtc;
                if (!DateTime.TryParseExact(
                    dateStr,
                    "dd-MMM-yyyy HH:mm",
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                    out modUtc))
                {
                    modUtc = DateTime.MinValue;
                }

                if (string.Equals(type, "50", StringComparison.Ordinal))
                    sivsEntries.Add((file, modUtc));
                else
                    otherEntries.Add((file, modUtc));
            }

            if (sivsEntries.Count > 0)
            {
                sivsEntries.Sort((a, b) =>
                {
                    int cmp = a.ModifiedUtc.CompareTo(b.ModifiedUtc);
                    return cmp != 0 ? cmp : string.Compare(a.File, b.File, StringComparison.OrdinalIgnoreCase);
                });
                return sivsEntries[sivsEntries.Count - 1].File;
            }

            if (otherEntries.Count > 0)
            {
                otherEntries.Sort((a, b) => a.ModifiedUtc.CompareTo(b.ModifiedUtc));
                return otherEntries[otherEntries.Count - 1].File;
            }

            // Fallback when listing format omits timestamps.
            string fallback = null;
            foreach (Match m in CapHrefFallbackRegex.Matches(directoryHtml))
            {
                if (string.Equals(m.Groups["type"].Value, "50", StringComparison.Ordinal))
                    fallback = m.Groups["file"].Value;
                else if (fallback == null)
                    fallback = m.Groups["file"].Value;
            }
            return fallback;
        }

        public static ChmiAlertsFeed ParseCapXml(
            string xml,
            string sourceFileName = null,
            DateTimeOffset? utcNowOverride = null)
        {
            var feed = new ChmiAlertsFeed { SourceFileName = sourceFileName };
            if (string.IsNullOrWhiteSpace(xml))
                return feed;

            DateTimeOffset nowUtc = utcNowOverride ?? DateTimeOffset.UtcNow;
            XDocument doc = XDocument.Parse(xml, LoadOptions.None);
            XElement root = doc.Root;
            if (root == null)
                return feed;

            feed.Identifier = GetChildValue(root, "identifier");
            string sentRaw = GetChildValue(root, "sent");
            if (DateTimeOffset.TryParse(sentRaw, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTimeOffset sentDto))
                feed.SentAt = sentDto;

            var infoElements = root.Elements().Where(e => string.Equals(e.Name.LocalName, "info", StringComparison.OrdinalIgnoreCase)).ToList();
            bool hasCzechBlocks = infoElements.Any(e =>
                string.Equals(GetChildValue(e, "language"), "cs", StringComparison.OrdinalIgnoreCase));

            foreach (XElement info in infoElements)
            {
                string lang = GetChildValue(info, "language");
                if (hasCzechBlocks && !string.IsNullOrEmpty(lang) && !string.Equals(lang, "cs", StringComparison.OrdinalIgnoreCase))
                    continue;

                string responseType = GetChildValue(info, "responseType");
                string eventName = GetChildValue(info, "event");

                if (string.Equals(responseType, "None", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (string.IsNullOrWhiteSpace(eventName))
                    continue;
                if (eventName.StartsWith("Žádná výstraha", StringComparison.OrdinalIgnoreCase) ||
                    eventName.StartsWith("Žádný výhled", StringComparison.OrdinalIgnoreCase))
                    continue;

                var item = new ChmiAlertItem
                {
                    Identifier = feed.Identifier,
                    Event = eventName.Trim(),
                    ResponseType = responseType,
                    Urgency = GetChildValue(info, "urgency"),
                    Certainty = GetChildValue(info, "certainty"),
                    Severity = ParseSeverity(GetChildValue(info, "severity")),
                    Description = (GetChildValue(info, "description") ?? string.Empty).Trim(),
                    Instruction = (GetChildValue(info, "instruction") ?? string.Empty).Trim(),
                    WebUrl = GetChildValue(info, "web")
                };

                string onsetRaw = GetChildValue(info, "onset");
                if (DateTimeOffset.TryParse(onsetRaw, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTimeOffset onsetDto))
                    item.Onset = onsetDto;

                string expiresRaw = GetChildValue(info, "expires");
                if (DateTimeOffset.TryParse(expiresRaw, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTimeOffset expDto))
                    item.Expires = expDto;

                foreach (XElement param in info.Elements().Where(e => string.Equals(e.Name.LocalName, "parameter", StringComparison.OrdinalIgnoreCase)))
                {
                    string pName = GetChildValue(param, "valueName");
                    string pVal = GetChildValue(param, "value");
                    if (string.IsNullOrEmpty(pName) || string.IsNullOrEmpty(pVal))
                        continue;

                    if (string.Equals(pName, "awareness_level", StringComparison.OrdinalIgnoreCase))
                    {
                        ParseAwarenessLevel(pVal, item);
                    }
                    else if (string.Equals(pName, "awareness_type", StringComparison.OrdinalIgnoreCase))
                    {
                        int semi = pVal.IndexOf(';');
                        item.PhenomenonType = semi >= 0 && semi + 1 < pVal.Length
                            ? pVal.Substring(semi + 1).Trim()
                            : pVal.Trim();
                    }
                    else if (string.Equals(pName, "situation", StringComparison.OrdinalIgnoreCase))
                    {
                        item.Situation = pVal.Trim();
                    }
                    else if (string.Equals(pName, "eventEndingTime", StringComparison.OrdinalIgnoreCase) && !item.Expires.HasValue)
                    {
                        if (DateTimeOffset.TryParse(pVal, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTimeOffset endDto))
                            item.Expires = endDto;
                    }
                }

                if (item.AwarenessLevel == 0)
                    item.AwarenessLevel = MapSeverityToDefaultAwarenessLevel(item.Severity);

                var orpCodeSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var emmaSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var orpNameSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                foreach (XElement area in info.Elements().Where(e => string.Equals(e.Name.LocalName, "area", StringComparison.OrdinalIgnoreCase)))
                {
                    string areaDesc = (GetChildValue(area, "areaDesc") ?? string.Empty).Trim();
                    if (!string.IsNullOrEmpty(areaDesc))
                    {
                        item.AffectedAreaDescriptions.Add(areaDesc);
                        ExtractOrpNamesFromAreaDesc(areaDesc, orpNameSet);
                    }

                    foreach (XElement geo in area.Elements().Where(e => string.Equals(e.Name.LocalName, "geocode", StringComparison.OrdinalIgnoreCase)))
                    {
                        string gName = GetChildValue(geo, "valueName");
                        string gVal = (GetChildValue(geo, "value") ?? string.Empty).Trim();
                        if (string.IsNullOrEmpty(gVal))
                            continue;

                        if (string.Equals(gName, "CISORP", StringComparison.OrdinalIgnoreCase))
                        {
                            if (orpCodeSet.Add(gVal))
                                item.AffectedOrpCodes.Add(gVal);
                        }
                        else if (string.Equals(gName, "EMMA_ID", StringComparison.OrdinalIgnoreCase))
                        {
                            if (emmaSet.Add(gVal))
                                item.AffectedEmmaIds.Add(gVal);
                        }
                    }
                }

                item.AffectedOrpNames.AddRange(orpNameSet);
                item.AffectedOrpNames.Sort(StringComparer.Create(CultureInfo.GetCultureInfo("cs-CZ"), true));

                feed.AllNonEmptyAlerts.Add(item);
                if (item.IsActiveAt(nowUtc))
                    feed.ActiveAlerts.Add(item);
            }

            Comparison<ChmiAlertItem> alertSorter = (a, b) =>
            {
                int cmp = b.AwarenessLevel.CompareTo(a.AwarenessLevel);
                if (cmp != 0) return cmp;
                cmp = b.Severity.CompareTo(a.Severity);
                if (cmp != 0) return cmp;
                DateTimeOffset ao = a.Onset ?? DateTimeOffset.MaxValue;
                DateTimeOffset bo = b.Onset ?? DateTimeOffset.MaxValue;
                return ao.CompareTo(bo);
            };
            feed.ActiveAlerts.Sort(alertSorter);
            feed.AllNonEmptyAlerts.Sort(alertSorter);

            return feed;
        }

        private static string GetChildValue(XElement parent, string localName)
        {
            XElement child = parent.Elements().FirstOrDefault(e => string.Equals(e.Name.LocalName, localName, StringComparison.OrdinalIgnoreCase));
            return child != null ? child.Value : null;
        }

        private static AlertSeverityLevel ParseSeverity(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
                return AlertSeverityLevel.None;
            switch (raw.Trim().ToLowerInvariant())
            {
                case "extreme": return AlertSeverityLevel.Extreme;
                case "severe": return AlertSeverityLevel.Severe;
                case "moderate": return AlertSeverityLevel.Moderate;
                case "minor": return AlertSeverityLevel.Minor;
                default: return AlertSeverityLevel.None;
            }
        }

        private static int MapSeverityToDefaultAwarenessLevel(AlertSeverityLevel sev)
        {
            switch (sev)
            {
                case AlertSeverityLevel.Extreme: return 4;
                case AlertSeverityLevel.Severe: return 3;
                case AlertSeverityLevel.Moderate: return 2;
                case AlertSeverityLevel.Minor: return 1;
                default: return 0;
            }
        }

        private static void ParseAwarenessLevel(string raw, ChmiAlertItem item)
        {
            // Typical ČHMÚ SIVS format: "2; yellow; Moderate" or "3; orange; Severe" or "4; red; Extreme"
            string[] parts = raw.Split(';');
            if (parts.Length >= 1 && int.TryParse(parts[0].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int lvl))
                item.AwarenessLevel = lvl;
            if (parts.Length >= 2)
                item.AwarenessColor = parts[1].Trim().ToLowerInvariant();
            if (parts.Length >= 3)
            {
                var parsed = ParseSeverity(parts[2]);
                if (parsed > item.Severity)
                    item.Severity = parsed;
            }
        }

        private static void ExtractOrpNamesFromAreaDesc(string areaDesc, HashSet<string> target)
        {
            int openParen = areaDesc.IndexOf('(');
            int closeParen = areaDesc.LastIndexOf(')');
            if (openParen >= 0 && closeParen > openParen)
            {
                string inside = areaDesc.Substring(openParen + 1, closeParen - openParen - 1);
                string[] parts = inside.Split(',');
                for (int i = 0; i < parts.Length; i++)
                {
                    string name = parts[i].Trim();
                    if (!string.IsNullOrEmpty(name))
                        target.Add(name);
                }
                return;
            }

            // Whole region specified without explicit ORP parenthetical list -> expand using OrpCatalog.
            if (CzechRegionNameToCode.TryGetValue(areaDesc.Trim(), out string regionCode))
            {
                var allOrps = OrpCatalog.GetAllOrps();
                for (int i = 0; i < allOrps.Count; i++)
                {
                    if (string.Equals(allOrps[i].RegionCode, regionCode, StringComparison.OrdinalIgnoreCase))
                        target.Add(allOrps[i].Name);
                }
            }
        }

        public static Task<List<HydroStationObservation>> FetchHydroStationsAsync(CancellationToken ct = default)
        {
            return FetchHydroStationsAsync(ct, maxStations: 80, httpClientOverride: null, cacheDirOverride: null);
        }

        public static async Task<List<HydroStationObservation>> FetchHydroStationsAsync(
            CancellationToken ct,
            int maxStations = 80,
            HttpClient httpClientOverride = null,
            string cacheDirOverride = null)
        {
            string meta1Json = DiskCache.TryGet("chmi_hydro_meta1_v1", Meta1CacheTtl, cacheDirOverride);
            if (string.IsNullOrEmpty(meta1Json))
            {
                var m1Resp = await OperationalHttp.GetChmiStringAsync(HydroMeta1Url, ct, httpClientOverride).ConfigureAwait(false);
                if (!string.IsNullOrEmpty(m1Resp.Content))
                {
                    meta1Json = m1Resp.Content;
                    DiskCache.Put("chmi_hydro_meta1_v1", meta1Json, cacheDirOverride);
                }
                else
                {
                    DateTime staleAt;
                    meta1Json = DiskCache.TryGetStale("chmi_hydro_meta1_v1", out staleAt, cacheDirOverride);
                    if (string.IsNullOrEmpty(meta1Json))
                    {
                        LastErrorSummary = "ČHMÚ hydrologie metadata: " + (m1Resp.Error ?? "prázdná odpověď");
                        AppLogger.Warn("ChmiAlertsHydroService: " + LastErrorSummary);
                        return new List<HydroStationObservation>();
                    }
                }
            }

            string meta3Json = DiskCache.TryGet("chmi_hydro_meta3_v1", Meta3CacheTtl, cacheDirOverride);
            if (string.IsNullOrEmpty(meta3Json))
            {
                var m3Resp = await OperationalHttp.GetChmiStringAsync(HydroMeta3Url, ct, httpClientOverride).ConfigureAwait(false);
                if (!string.IsNullOrEmpty(m3Resp.Content))
                {
                    meta3Json = m3Resp.Content;
                    DiskCache.Put("chmi_hydro_meta3_v1", meta3Json, cacheDirOverride);
                }
            }

            List<HydroStationObservation> stations;
            try
            {
                stations = ParseHydroMetadata(meta1Json, meta3Json);
            }
            catch (Exception ex)
            {
                LastErrorSummary = "ČHMÚ hydrologie metadata parsování: " + OperationalHttp.FormatDetailedError(ex);
                AppLogger.Warn("ChmiAlertsHydroService: " + LastErrorSummary);
                return new List<HydroStationObservation>();
            }

            if (stations.Count == 0)
                return stations;

            // Prioritize official Category A flood-reporting profiles, forecast stations, and stations with SPA thresholds.
            stations.Sort((a, b) =>
            {
                int scoreA = GetStationPriorityScore(a);
                int scoreB = GetStationPriorityScore(b);
                int cmp = scoreB.CompareTo(scoreA);
                if (cmp != 0) return cmp;
                return string.Compare(a.StationName, b.StationName, StringComparison.OrdinalIgnoreCase);
            });

            List<HydroStationObservation> selected = (maxStations > 0 && stations.Count > maxStations)
                ? stations.GetRange(0, maxStations)
                : stations;

            var populated = new ConcurrentBag<HydroStationObservation>();
            using (var sem = new SemaphoreSlim(16))
            {
                var tasks = selected.Select(async st =>
                {
                    await sem.WaitAsync(ct).ConfigureAwait(false);
                    try
                    {
                        string dataUrl = HydroDataBaseUrl + st.ObjId + ".json";
                        var resp = await OperationalHttp.GetChmiStringAsync(dataUrl, ct, httpClientOverride).ConfigureAwait(false);
                        if (!string.IsNullOrEmpty(resp.Content))
                        {
                            ApplyHydroStationDataJson(st, resp.Content);
                            populated.Add(st);
                        }
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch
                    {
                        // Skip individual broken station JSON without aborting the rest.
                    }
                    finally
                    {
                        sem.Release();
                    }
                }).ToArray();

                await Task.WhenAll(tasks).ConfigureAwait(false);
            }

            var result = populated.ToList();
            result.Sort((a, b) =>
            {
                int cmp = b.IsExtremeFlood.CompareTo(a.IsExtremeFlood);
                if (cmp != 0) return cmp;
                cmp = b.SpaLevel.CompareTo(a.SpaLevel);
                if (cmp != 0) return cmp;
                return string.Compare(a.StationName, b.StationName, CultureInfo.GetCultureInfo("cs-CZ"), CompareOptions.IgnoreCase);
            });

            LastErrorSummary = null;
            return result;
        }

        private static int GetStationPriorityScore(HydroStationObservation st)
        {
            int score = 0;
            if (string.Equals(st.Category, "A", StringComparison.OrdinalIgnoreCase)) score += 100;
            else if (string.Equals(st.Category, "B", StringComparison.OrdinalIgnoreCase)) score += 40;
            if (st.HasForecast) score += 30;
            if (st.Spa1H.HasValue || st.Spa1Q.HasValue) score += 20;
            return score;
        }

        public static List<HydroStationObservation> ParseHydroMetadata(string meta1Json, string meta3Json = null)
        {
            var list = new List<HydroStationObservation>();
            if (string.IsNullOrWhiteSpace(meta1Json))
                return list;

            var categoryMap = new Dictionary<string, (string Category, string BasinOffice, string HydroOrderCode)>(StringComparer.OrdinalIgnoreCase);
            if (!string.IsNullOrWhiteSpace(meta3Json))
            {
                try
                {
                    using (var doc3 = JsonDocument.Parse(meta3Json))
                    {
                        if (TryGetDataCollection(doc3.RootElement, out string[] h3, out JsonElement v3))
                        {
                            int iObj = Array.IndexOf(h3, "objID");
                            int iCat = Array.IndexOf(h3, "KATEGORIE");
                            int iPob = Array.IndexOf(h3, "POB");
                            int iHlgp = Array.IndexOf(h3, "HLGP4");
                            if (iObj >= 0)
                            {
                                foreach (JsonElement row in v3.EnumerateArray())
                                {
                                    if (row.ValueKind != JsonValueKind.Array) continue;
                                    string id = ReadCellString(row, iObj);
                                    if (string.IsNullOrEmpty(id)) continue;
                                    categoryMap[id] = (ReadCellString(row, iCat), ReadCellString(row, iPob), ReadCellString(row, iHlgp));
                                }
                            }
                        }
                    }
                }
                catch
                {
                    // meta3 enrichment is optional.
                }
            }

            using (var doc = JsonDocument.Parse(meta1Json))
            {
                if (!TryGetDataCollection(doc.RootElement, out string[] header, out JsonElement values))
                    return list;

                int iObj = Array.IndexOf(header, "objID");
                int iDbc = Array.IndexOf(header, "DBC");
                int iName = Array.IndexOf(header, "STATION_NAME");
                int iStream = Array.IndexOf(header, "STREAM_NAME");
                int iGeo1 = Array.IndexOf(header, "GEOGR1");
                int iGeo2 = Array.IndexOf(header, "GEOGR2");
                int iSpaTyp = Array.IndexOf(header, "SPA_TYP");
                int iDryH = Array.IndexOf(header, "DRYH");
                int iSpa1H = Array.IndexOf(header, "SPA1H");
                int iSpa2H = Array.IndexOf(header, "SPA2H");
                int iSpa3H = Array.IndexOf(header, "SPA3H");
                int iSpa4H = Array.IndexOf(header, "SPA4H");
                int iDryQ = Array.IndexOf(header, "DRYQ");
                int iSpa1Q = Array.IndexOf(header, "SPA1Q");
                int iSpa2Q = Array.IndexOf(header, "SPA2Q");
                int iSpa3Q = Array.IndexOf(header, "SPA3Q");
                int iSpa4Q = Array.IndexOf(header, "SPA4Q");
                int iFcst = Array.IndexOf(header, "ISFORECAST");

                foreach (JsonElement row in values.EnumerateArray())
                {
                    if (row.ValueKind != JsonValueKind.Array)
                        continue;

                    string objId = ReadCellString(row, iObj);
                    if (string.IsNullOrEmpty(objId))
                        continue;

                    double? g1 = ReadCellDouble(row, iGeo1);
                    double? g2 = ReadCellDouble(row, iGeo2);
                    double lat = 0.0;
                    double lon = 0.0;
                    if (g1.HasValue && g2.HasValue)
                    {
                        // Auto-detect swapped GEOGR1/GEOGR2 for Czech Republic bounds (lat 48..51.5, lon 11.5..19.5).
                        if (g1.Value >= 48.0 && g1.Value <= 51.5 && g2.Value >= 11.5 && g2.Value <= 19.5)
                        {
                            lat = g1.Value;
                            lon = g2.Value;
                        }
                        else if (g2.Value >= 48.0 && g2.Value <= 51.5 && g1.Value >= 11.5 && g1.Value <= 19.5)
                        {
                            lat = g2.Value;
                            lon = g1.Value;
                        }
                        else
                        {
                            lat = g1.Value;
                            lon = g2.Value;
                        }
                    }

                    var st = new HydroStationObservation
                    {
                        ObjId = objId,
                        Dbc = ReadCellString(row, iDbc),
                        StationName = ReadCellString(row, iName) ?? objId,
                        RiverName = ReadCellString(row, iStream) ?? string.Empty,
                        Latitude = lat,
                        Longitude = lon,
                        SpaType = ReadCellString(row, iSpaTyp),
                        DryH = ReadCellDouble(row, iDryH),
                        Spa1H = ReadCellDouble(row, iSpa1H),
                        Spa2H = ReadCellDouble(row, iSpa2H),
                        Spa3H = ReadCellDouble(row, iSpa3H),
                        Spa4H = ReadCellDouble(row, iSpa4H),
                        DryQ = ReadCellDouble(row, iDryQ),
                        Spa1Q = ReadCellDouble(row, iSpa1Q),
                        Spa2Q = ReadCellDouble(row, iSpa2Q),
                        Spa3Q = ReadCellDouble(row, iSpa3Q),
                        Spa4Q = ReadCellDouble(row, iSpa4Q),
                        HasForecast = (ReadCellDouble(row, iFcst) ?? 0.0) >= 0.5
                    };

                    if (categoryMap.TryGetValue(objId, out var catInfo))
                    {
                        st.Category = catInfo.Category;
                        st.BasinOffice = catInfo.BasinOffice;
                        st.HydroOrderCode = catInfo.HydroOrderCode;
                    }
                    st.BasinName = ResolveCzechBasinName(st.HydroOrderCode, st.BasinOffice);

                    list.Add(st);
                }
            }

            return list;
        }

        /// <summary>
        /// Maps official Czech hydrological catchment code (HLGP4 / č.h.p.) and ČHMÚ branch code (POB)
        /// into human-readable Czech river basins (Povodí Labe, Vltavy, Ohře, Moravy, Dyje, Odry).
        /// </summary>
        public static string ResolveCzechBasinName(string hydroOrderCode, string basinOffice)
        {
            if (!string.IsNullOrWhiteSpace(hydroOrderCode))
            {
                string code = hydroOrderCode.Trim();
                // Official ČHMÚ HLGP4 hydrological order prefixes:
                // 1-01..1-05 Horní a střední Labe | 1-06..1-12 Vltava (vč. Berounky, Sázavy, Otavy, Lužnice)
                // 1-13..1-15 Ohře a dolní Labe | 2-xx Odra | 4-10..4-13 Morava | 4-14..4-17 Dyje | 4-02 Dunaj/Šumava
                string[] parts = code.Split('-');
                if (parts.Length >= 2 && int.TryParse(parts[0], out int mainSea) && int.TryParse(parts[1], out int sub))
                {
                    if (mainSea == 1)
                    {
                        if (sub >= 1 && sub <= 5) return "Povodí Labe (horní a střední)";
                        if (sub >= 6 && sub <= 12) return "Povodí Vltavy";
                        return "Povodí Ohře a dolního Labe";
                    }
                    if (mainSea == 2) return "Povodí Odry";
                    if (mainSea == 4)
                    {
                        if (sub >= 14 && sub <= 17) return "Povodí Dyje";
                        if (sub >= 10 && sub <= 13) return "Povodí Moravy";
                        return "Povodí Moravy a Dunaje";
                    }
                }
            }

            switch ((basinOffice ?? "").Trim().ToUpperInvariant())
            {
                case "HK": return "Povodí Labe (horní a střední)";
                case "PR":
                case "CB":
                case "PL": return "Povodí Vltavy";
                case "UL": return "Povodí Ohře a dolního Labe";
                case "BR": return "Povodí Moravy";
                case "OS": return "Povodí Odry";
                default: return "Ostatní toky";
            }
        }

        public static void ApplyHydroStationDataJson(HydroStationObservation station, string stationJson)
        {
            if (station == null || string.IsNullOrWhiteSpace(stationJson))
                return;

            using (var doc = JsonDocument.Parse(stationJson))
            {
                if (!doc.RootElement.TryGetProperty("objList", out JsonElement objList) || objList.ValueKind != JsonValueKind.Array)
                    return;

                foreach (JsonElement obj in objList.EnumerateArray())
                {
                    if (!obj.TryGetProperty("tsList", out JsonElement tsList) || tsList.ValueKind != JsonValueKind.Array)
                        continue;

                    foreach (JsonElement ts in tsList.EnumerateArray())
                    {
                        string conId = ts.TryGetProperty("tsConID", out JsonElement idEl) && idEl.ValueKind == JsonValueKind.String
                            ? idEl.GetString()
                            : null;
                        if (string.IsNullOrEmpty(conId))
                            continue;

                        if (!ts.TryGetProperty("tsData", out JsonElement tsData) || tsData.ValueKind != JsonValueKind.Array)
                            continue;

                        double? latestVal = null;
                        DateTime? latestDtUtc = null;

                        foreach (JsonElement pt in tsData.EnumerateArray())
                        {
                            if (!pt.TryGetProperty("value", out JsonElement valEl))
                                continue;
                            double? v = TryReadJsonDouble(valEl);
                            if (!v.HasValue)
                                continue;

                            DateTime? dtUtc = null;
                            if (pt.TryGetProperty("dt", out JsonElement dtEl) && dtEl.ValueKind == JsonValueKind.String)
                            {
                                if (DateTime.TryParse(
                                    dtEl.GetString(),
                                    CultureInfo.InvariantCulture,
                                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                                    out DateTime parsedDt))
                                {
                                    dtUtc = parsedDt;
                                }
                            }

                            if (!latestDtUtc.HasValue || !dtUtc.HasValue || dtUtc.Value >= latestDtUtc.Value)
                            {
                                latestVal = v;
                                latestDtUtc = dtUtc;
                            }
                        }

                        if (!latestVal.HasValue)
                            continue;

                        if (string.Equals(conId, "H", StringComparison.OrdinalIgnoreCase))
                        {
                            station.WaterLevelCm = latestVal;
                            if (latestDtUtc.HasValue && (!station.ObservedAtUtc.HasValue || latestDtUtc.Value > station.ObservedAtUtc.Value))
                            {
                                station.ObservedAtUtc = latestDtUtc;
                                station.ObservedAtLocal = OperationalHttp.UtcToPragueLocal(latestDtUtc.Value);
                            }
                        }
                        else if (string.Equals(conId, "Q", StringComparison.OrdinalIgnoreCase))
                        {
                            station.DischargeM3s = latestVal;
                            if (latestDtUtc.HasValue && (!station.ObservedAtUtc.HasValue || latestDtUtc.Value > station.ObservedAtUtc.Value))
                            {
                                station.ObservedAtUtc = latestDtUtc;
                                station.ObservedAtLocal = OperationalHttp.UtcToPragueLocal(latestDtUtc.Value);
                            }
                        }
                        else if (string.Equals(conId, "TH", StringComparison.OrdinalIgnoreCase))
                        {
                            station.WaterTempC = latestVal;
                        }
                    }
                }
            }

            ComputeSpaLevel(station);
        }

        public static int ComputeSpaLevel(HydroStationObservation station)
        {
            if (station == null)
                return 0;

            bool preferQ = string.Equals(station.SpaType, "Q", StringComparison.OrdinalIgnoreCase);
            int levelH = EvaluateThresholds(station.WaterLevelCm, station.Spa1H, station.Spa2H, station.Spa3H, station.Spa4H, out bool extremeH);
            int levelQ = EvaluateThresholds(station.DischargeM3s, station.Spa1Q, station.Spa2Q, station.Spa3Q, station.Spa4Q, out bool extremeQ);

            int level;
            bool extreme;
            if (preferQ && (station.Spa1Q.HasValue || station.Spa2Q.HasValue || station.Spa3Q.HasValue))
            {
                level = levelQ;
                extreme = extremeQ;
            }
            else if (!preferQ && (station.Spa1H.HasValue || station.Spa2H.HasValue || station.Spa3H.HasValue))
            {
                level = levelH;
                extreme = extremeH;
            }
            else
            {
                level = Math.Max(levelH, levelQ);
                extreme = extremeH || extremeQ;
            }

            station.SpaLevel = level;
            station.IsExtremeFlood = extreme;

            bool droughtH = station.WaterLevelCm.HasValue && station.DryH.HasValue && station.WaterLevelCm.Value <= station.DryH.Value;
            bool droughtQ = station.DischargeM3s.HasValue && station.DryQ.HasValue && station.DischargeM3s.Value <= station.DryQ.Value;
            station.IsDrought = level == 0 && (preferQ ? (droughtQ || droughtH) : (droughtH || droughtQ));

            return level;
        }

        private static int EvaluateThresholds(double? val, double? spa1, double? spa2, double? spa3, double? spa4, out bool isExtreme)
        {
            isExtreme = false;
            if (!val.HasValue)
                return 0;
            double v = val.Value;
            if (spa4.HasValue && v >= spa4.Value)
            {
                isExtreme = true;
                return 3;
            }
            if (spa3.HasValue && v >= spa3.Value) return 3;
            if (spa2.HasValue && v >= spa2.Value) return 2;
            if (spa1.HasValue && v >= spa1.Value) return 1;
            return 0;
        }

        private static bool TryGetDataCollection(JsonElement root, out string[] header, out JsonElement values)
        {
            header = null;
            values = default;

            if (!root.TryGetProperty("data", out JsonElement data1) || data1.ValueKind != JsonValueKind.Object)
                return false;
            if (!data1.TryGetProperty("data", out JsonElement data2) || data2.ValueKind != JsonValueKind.Object)
                return false;
            if (!data2.TryGetProperty("header", out JsonElement hdrEl) || hdrEl.ValueKind != JsonValueKind.String)
                return false;
            if (!data2.TryGetProperty("values", out values) || values.ValueKind != JsonValueKind.Array)
                return false;

            header = hdrEl.GetString().Split(',');
            return true;
        }

        private static string ReadCellString(JsonElement row, int idx)
        {
            if (idx < 0 || idx >= row.GetArrayLength())
                return null;
            JsonElement cell = row[idx];
            if (cell.ValueKind == JsonValueKind.String)
                return cell.GetString();
            if (cell.ValueKind == JsonValueKind.Number)
                return cell.GetRawText();
            return null;
        }

        private static double? ReadCellDouble(JsonElement row, int idx)
        {
            if (idx < 0 || idx >= row.GetArrayLength())
                return null;
            return TryReadJsonDouble(row[idx]);
        }

        private static double? TryReadJsonDouble(JsonElement el)
        {
            if (el.ValueKind == JsonValueKind.Number && el.TryGetDouble(out double d) && !double.IsNaN(d) && !double.IsInfinity(d))
                return d;
            if (el.ValueKind == JsonValueKind.String &&
                double.TryParse(el.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double s) &&
                !double.IsNaN(s) && !double.IsInfinity(s))
                return s;
            return null;
        }
    }
}

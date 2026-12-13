using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using MeteoBarbucha.Core.Infrastructure;

namespace MeteoBarbucha.Core.Services
{
    public class RadiosondeLevel
    {
        public double PressureHpa { get; set; }
        public double AltitudeM { get; set; }
        public double TempC { get; set; }
        public double DewPointC { get; set; }
        public double RelativeHumidityPct { get; set; }
        public double WindDirDeg { get; set; }
        public double WindSpeedMs { get; set; }
        public double Latitude { get; set; }
        public double Longitude { get; set; }
    }

    public class RadiosondeProfile
    {
        public string StationId { get; set; }
        public string StationName { get; set; }
        public DateTime ObservedAtUtc { get; set; }
        public DateTime ObservedAtLocal { get; set; }
        public string SourceFileName { get; set; }
        public List<RadiosondeLevel> Levels { get; set; }

        public double? MuCape { get; set; }
        public double? MuCinh { get; set; }
        public double? ConvectiveTempC { get; set; }

        public RadiosondeProfile()
        {
            Levels = new List<RadiosondeLevel>();
        }

        public double? T850 => GetTemperatureAtPressure(850.0);
        public double? T700 => GetTemperatureAtPressure(700.0);
        public double? T500 => GetTemperatureAtPressure(500.0);

        public double? GetTemperatureAtPressure(double targetPressureHpa)
        {
            return InterpolateLogPressure(targetPressureHpa, l => l.TempC);
        }

        public double? GetDewPointAtPressure(double targetPressureHpa)
        {
            return InterpolateLogPressure(targetPressureHpa, l => l.DewPointC);
        }

        public double? GetAltitudeAtPressure(double targetPressureHpa)
        {
            return InterpolateLogPressure(targetPressureHpa, l => l.AltitudeM);
        }

        /// <summary>
        /// Vertically interpolates a profile variable in ln(P) space (meteorologically exact
        /// for Skew-T / hypsometric profiles). Assumes Levels are sorted by descending PressureHpa.
        /// </summary>
        private double? InterpolateLogPressure(double targetPressureHpa, Func<RadiosondeLevel, double> selector)
        {
            if (Levels == null || Levels.Count == 0 || targetPressureHpa <= 0.0)
                return null;

            double maxP = Levels[0].PressureHpa;
            double minP = Levels[Levels.Count - 1].PressureHpa;
            if (targetPressureHpa > maxP + 2.0 || targetPressureHpa < minP - 2.0)
                return null;

            if (targetPressureHpa >= maxP)
                return selector(Levels[0]);
            if (targetPressureHpa <= minP)
                return selector(Levels[Levels.Count - 1]);

            double lnTarget = Math.Log(targetPressureHpa);

            for (int i = 0; i < Levels.Count - 1; i++)
            {
                double p0 = Levels[i].PressureHpa;
                double p1 = Levels[i + 1].PressureHpa;
                if (targetPressureHpa <= p0 && targetPressureHpa >= p1)
                {
                    if (Math.Abs(p0 - p1) < 1e-6)
                        return selector(Levels[i]);

                    double ln0 = Math.Log(p0);
                    double ln1 = Math.Log(p1);
                    double frac = (lnTarget - ln0) / (ln1 - ln0);
                    double v0 = selector(Levels[i]);
                    double v1 = selector(Levels[i + 1]);
                    return v0 + frac * (v1 - v0);
                }
            }

            return null;
        }

        /// <summary>
        /// Returns a thinned subset of levels spaced by at least minDeltaHpa (preserving surface
        /// and top levels) for fast rendering without losing vertical structure.
        /// </summary>
        public List<RadiosondeLevel> GetThinnedLevels(double minDeltaHpa = 2.0)
        {
            var result = new List<RadiosondeLevel>();
            if (Levels == null || Levels.Count == 0)
                return result;

            result.Add(Levels[0]);
            double lastP = Levels[0].PressureHpa;
            for (int i = 1; i < Levels.Count - 1; i++)
            {
                if (Math.Abs(lastP - Levels[i].PressureHpa) >= minDeltaHpa)
                {
                    result.Add(Levels[i]);
                    lastP = Levels[i].PressureHpa;
                }
            }
            if (Levels.Count > 1)
                result.Add(Levels[Levels.Count - 1]);
            return result;
        }

        public string DisplaySummaryCs
        {
            get
            {
                var cz = CultureInfo.GetCultureInfo("cs-CZ");
                string t850 = T850.HasValue ? T850.Value.ToString("0.0", cz) + " °C" : "—";
                string t500 = T500.HasValue ? T500.Value.ToString("0.0", cz) + " °C" : "—";
                return string.Format(
                    cz,
                    "{0} ({1:dd.MM. HH:mm} UTC) • T850: {2} • T500: {3} ({4} hladin)",
                    StationName,
                    ObservedAtUtc,
                    t850,
                    t500,
                    Levels.Count);
            }
        }
    }

    /// <summary>
    /// Downloads and parses live vertical atmospheric radiosoundings from ČHMÚ OpenData
    /// for Praha-Libuš (11520) and Prostějov (11747) into structured RadiosondeProfile curves.
    /// </summary>
    public static class ChmiRadiosondeService
    {
        public const string PrahaLibusCode = "11520";
        public const string ProstejovCode = "11747";
        public const string RadiosondeBaseUrl = "https://opendata.chmi.cz/meteorology/weather/radiosounding/";

        private static readonly TimeSpan SoundingCacheTtl = TimeSpan.FromMinutes(30);

        // Matches main full ascent CSV files such as "26121312_Praha_ascent_111511.csv"
        // while excluding summary files like "26121312_Praha_ascent_vypis_111511.csv".
        private static readonly Regex AscentCsvHrefRegex = new Regex(
            @"href\s*=\s*""(?<file>(?<stamp>\d{8})_(?<st>Praha|Prostejov)_ascent_(?<launch>\d{6})\.csv)""",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        public static string LastErrorSummary { get; private set; }

        public static (string StationId, string StationName, string FolderName) ResolveStation(string stationCode)
        {
            string s = (stationCode ?? string.Empty).Trim();
            if (string.Equals(s, ProstejovCode, StringComparison.OrdinalIgnoreCase) ||
                s.Contains("Prost", StringComparison.OrdinalIgnoreCase))
            {
                return (ProstejovCode, "Prostějov", "Prostejov");
            }

            return (PrahaLibusCode, "Praha-Libuš", "Praha");
        }

        public static Task<RadiosondeProfile> FetchLatestSoundingAsync(
            string stationCode = PrahaLibusCode,
            CancellationToken ct = default)
        {
            return FetchLatestSoundingAsync(stationCode, ct, null, null);
        }

        public static async Task<RadiosondeProfile> FetchLatestSoundingAsync(
            string stationCode,
            CancellationToken ct,
            HttpClient httpClientOverride,
            string cacheDirOverride = null)
        {
            var station = ResolveStation(stationCode);
            string dirUrl = RadiosondeBaseUrl + station.FolderName + "/recent/ascent/";

            var listingResp = await OperationalHttp.GetChmiStringAsync(dirUrl, ct, httpClientOverride).ConfigureAwait(false);
            if (string.IsNullOrEmpty(listingResp.Content))
            {
                LastErrorSummary = string.Format(
                    CultureInfo.InvariantCulture,
                    "ČHMÚ radiosondáž ({0}): {1}",
                    station.StationName,
                    listingResp.Error ?? "prázdný výpis");
                AppLogger.Warn("ChmiRadiosondeService: " + LastErrorSummary);
                return null;
            }

            var latest = SelectLatestAscentCsvFile(listingResp.Content);
            if (string.IsNullOrEmpty(latest.FileName))
            {
                LastErrorSummary = "ČHMÚ radiosondáž (" + station.StationName + "): nenalezen žádný ascent CSV soubor.";
                AppLogger.Warn("ChmiRadiosondeService: " + LastErrorSummary);
                return null;
            }

            string cacheKey = "chmi_sonde_" + station.StationId + "_" + latest.FileName;
            string csvText = DiskCache.TryGet(cacheKey, SoundingCacheTtl, cacheDirOverride);
            if (string.IsNullOrEmpty(csvText))
            {
                string csvUrl = dirUrl + latest.FileName;
                var csvResp = await OperationalHttp.GetChmiStringAsync(csvUrl, ct, httpClientOverride).ConfigureAwait(false);
                if (string.IsNullOrEmpty(csvResp.Content))
                {
                    LastErrorSummary = "ČHMÚ radiosondáž (" + latest.FileName + "): " + (csvResp.Error ?? "prázdný CSV");
                    AppLogger.Warn("ChmiRadiosondeService: " + LastErrorSummary);
                    return null;
                }
                csvText = csvResp.Content;
                DiskCache.Put(cacheKey, csvText, cacheDirOverride);
            }

            RadiosondeProfile profile = ParseRadiosondeCsv(
                csvText,
                station.StationId,
                station.StationName,
                latest.FileName,
                latest.ObservedAtUtc);

            if (profile == null || profile.Levels.Count == 0)
            {
                LastErrorSummary = "ČHMÚ radiosondáž (" + latest.FileName + "): nepodařilo se dekódovat žádné hladiny.";
                return null;
            }

            // Best-effort fetch of matching *_vypis_*.csv for MU CAPE / CINH / Tkonv indices.
            string vypisFile = latest.FileName.Replace("_ascent_", "_ascent_vypis_", StringComparison.OrdinalIgnoreCase);
            string vypisCacheKey = "chmi_sonde_vypis_" + station.StationId + "_" + vypisFile;
            string vypisText = DiskCache.TryGet(vypisCacheKey, SoundingCacheTtl, cacheDirOverride);
            if (string.IsNullOrEmpty(vypisText))
            {
                var vypisResp = await OperationalHttp.GetChmiStringAsync(dirUrl + vypisFile, ct, httpClientOverride).ConfigureAwait(false);
                if (!string.IsNullOrEmpty(vypisResp.Content))
                {
                    vypisText = vypisResp.Content;
                    DiskCache.Put(vypisCacheKey, vypisText, cacheDirOverride);
                }
            }
            if (!string.IsNullOrEmpty(vypisText))
                ApplyVypisIndices(profile, vypisText);

            LastErrorSummary = null;
            return profile;
        }

        public static (string FileName, DateTime ObservedAtUtc) SelectLatestAscentCsvFile(string directoryHtml)
        {
            if (string.IsNullOrEmpty(directoryHtml))
                return (null, DateTime.MinValue);

            string bestFile = null;
            DateTime bestUtc = DateTime.MinValue;

            foreach (Match m in AscentCsvHrefRegex.Matches(directoryHtml))
            {
                string file = m.Groups["file"].Value;
                if (TryParseSoundingTimestampUtc(file, out DateTime utc))
                {
                    if (bestFile == null || utc > bestUtc ||
                        (utc == bestUtc && string.Compare(file, bestFile, StringComparison.OrdinalIgnoreCase) > 0))
                    {
                        bestFile = file;
                        bestUtc = utc;
                    }
                }
            }

            return (bestFile, bestUtc);
        }

        public static bool TryParseSoundingTimestampUtc(string fileName, out DateTime observedAtUtc)
        {
            observedAtUtc = DateTime.MinValue;
            if (string.IsNullOrEmpty(fileName) || fileName.Length < 8)
                return false;

            string stamp = fileName.Substring(0, 8);
            if (!DateTime.TryParseExact(
                stamp,
                "yyMMddHH",
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out observedAtUtc))
            {
                return false;
            }
            return true;
        }

        /// <summary>
        /// Parses ČHMÚ OpenData ascent CSV format:
        ///   sep=,
        ///   min,sec,altitude_m,pressure_hPa,temp_C,rh_pct,dewpoint_C,wind_dir_deg,wind_speed_ms,lat,lon
        /// </summary>
        public static RadiosondeProfile ParseRadiosondeCsv(
            string csv,
            string stationId,
            string stationName,
            string fileName,
            DateTime observedAtUtc)
        {
            var profile = new RadiosondeProfile
            {
                StationId = stationId,
                StationName = stationName,
                SourceFileName = fileName,
                ObservedAtUtc = DateTime.SpecifyKind(observedAtUtc, DateTimeKind.Utc),
                ObservedAtLocal = OperationalHttp.UtcToPragueLocal(observedAtUtc)
            };

            if (string.IsNullOrWhiteSpace(csv))
                return profile;

            char sep = ',';
            string[] lines = csv.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i].Trim();
                if (string.IsNullOrEmpty(line))
                    continue;

                if (line.StartsWith("sep=", StringComparison.OrdinalIgnoreCase))
                {
                    if (line.Length >= 5)
                        sep = line[4];
                    continue;
                }

                string[] cols = line.Split(sep);
                if (cols.Length < 9)
                    continue;

                if (!TryParseInvDouble(cols[2], out double altM) ||
                    !TryParseInvDouble(cols[3], out double pressHpa) ||
                    !TryParseInvDouble(cols[4], out double tempC) ||
                    !TryParseInvDouble(cols[5], out double rhPct) ||
                    !TryParseInvDouble(cols[6], out double dewC) ||
                    !TryParseInvDouble(cols[7], out double windDir) ||
                    !TryParseInvDouble(cols[8], out double windSpd))
                {
                    continue;
                }

                if (pressHpa <= 0.0 || pressHpa > 1100.0)
                    continue;
                if (tempC < -120.0 || tempC > 70.0 || dewC < -140.0 || dewC > 60.0)
                    continue;

                double lat = 0.0;
                double lon = 0.0;
                if (cols.Length >= 11)
                {
                    TryParseInvDouble(cols[9], out lat);
                    TryParseInvDouble(cols[10], out lon);
                }

                profile.Levels.Add(new RadiosondeLevel
                {
                    AltitudeM = altM,
                    PressureHpa = pressHpa,
                    TempC = tempC,
                    RelativeHumidityPct = Math.Max(0.0, Math.Min(100.0, rhPct)),
                    DewPointC = dewC,
                    WindDirDeg = ((windDir % 360.0) + 360.0) % 360.0,
                    WindSpeedMs = Math.Max(0.0, windSpd),
                    Latitude = lat,
                    Longitude = lon
                });
            }

            // Sort monotonically from surface (highest pressure) to stratosphere (lowest pressure).
            profile.Levels.Sort((a, b) =>
            {
                int cmp = b.PressureHpa.CompareTo(a.PressureHpa);
                return cmp != 0 ? cmp : a.AltitudeM.CompareTo(b.AltitudeM);
            });

            return profile;
        }

        public static void ApplyVypisIndices(RadiosondeProfile profile, string vypisCsv)
        {
            if (profile == null || string.IsNullOrWhiteSpace(vypisCsv))
                return;

            string[] lines = vypisCsv.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i].Trim();
                if (string.IsNullOrEmpty(line) || line.StartsWith("sep=", StringComparison.OrdinalIgnoreCase))
                    continue;

                string[] cols = line.Split(',');
                if (cols.Length < 2)
                    continue;

                string key = cols[0].Trim();
                if (!TryParseInvDouble(cols[1], out double val))
                    continue;

                if (string.Equals(key, "MU CAPE", StringComparison.OrdinalIgnoreCase))
                    profile.MuCape = val;
                else if (string.Equals(key, "MU CINH", StringComparison.OrdinalIgnoreCase))
                    profile.MuCinh = val;
                else if (string.Equals(key, "Tkonv", StringComparison.OrdinalIgnoreCase))
                    profile.ConvectiveTempC = val;
            }
        }

        private static bool TryParseInvDouble(string s, out double val)
        {
            return double.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out val) &&
                   !double.IsNaN(val) && !double.IsInfinity(val);
        }
    }
}

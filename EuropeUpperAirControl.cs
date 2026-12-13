using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace MeteoSrazky
{
    public class EuropeUpperAirData
    {
        // Domain 35°N–62°N, 20°W–40°E: centered on Central Europe/Czechia, 100% inside ECMWF, GFS, ICON-EU, GEM & ARPEGE
        public const double MinLat = 35.0;
        public const double MaxLat = 62.0;
        public const double MinLon = -20.0;
        public const double MaxLon = 40.0;
        public const int GridRows = 11;
        public const int GridCols = 15;

        public string ModelId { get; set; }
        public string ModelDisplayName { get; set; }
        public string ModelRunLabel { get; set; }
        public int ForecastDays { get; set; }
        public DateTime FetchedAt { get; set; }
        public List<string> Times { get; set; }

        // Indexed by [row * GridCols + col][timeIdx]
        public double?[][] T850 { get; set; }
        public double?[][] Z850 { get; set; }
        public double?[][] Ws850 { get; set; }
        public double?[][] Wd850 { get; set; }

        public double?[][] Rh700 { get; set; }
        public double?[][] Z700 { get; set; }
        public double?[][] Ws700 { get; set; }
        public double?[][] Wd700 { get; set; }

        public double?[][] T500 { get; set; }
        public double?[][] Z500 { get; set; }
        public double?[][] Ws500 { get; set; }
        public double?[][] Wd500 { get; set; }

        private Dictionary<string, int> _timeLookup;
        private DateTime[] _parsedTimes;

        public EuropeUpperAirData()
        {
            Times = new List<string>();
        }

        public static double RowToLat(int r)
        {
            return MinLat + r * (MaxLat - MinLat) / (GridRows - 1);
        }

        public static double ColToLon(int c)
        {
            return MinLon + c * (MaxLon - MinLon) / (GridCols - 1);
        }

        public int GetTimeIndexForIso(string iso)
        {
            if (string.IsNullOrEmpty(iso) || Times == null || Times.Count == 0)
                return -1;

            if (_timeLookup == null)
            {
                _timeLookup = new Dictionary<string, int>(StringComparer.Ordinal);
                _parsedTimes = new DateTime[Times.Count];
                for (int i = 0; i < Times.Count; i++)
                {
                    if (!string.IsNullOrEmpty(Times[i]) && !_timeLookup.ContainsKey(Times[i]))
                        _timeLookup[Times[i]] = i;
                    DateTime dt;
                    if (DateTime.TryParse(Times[i], CultureInfo.InvariantCulture, DateTimeStyles.None, out dt))
                        _parsedTimes[i] = dt;
                    else
                        _parsedTimes[i] = DateTime.MinValue;
                }
            }

            int exactIdx;
            if (_timeLookup.TryGetValue(iso, out exactIdx))
                return exactIdx;

            DateTime target;
            if (!DateTime.TryParse(iso, CultureInfo.InvariantCulture, DateTimeStyles.None, out target))
                return -1;

            int bestIdx = -1;
            double bestMin = 95.0; // accept within <= 95 min for 3h-aligned models
            for (int i = 0; i < _parsedTimes.Length; i++)
            {
                if (_parsedTimes[i] == DateTime.MinValue) continue;
                double diff = Math.Abs((_parsedTimes[i] - target).TotalMinutes);
                if (diff < bestMin)
                {
                    bestMin = diff;
                    bestIdx = i;
                }
            }
            return bestIdx;
        }

        public static double? GetGridCell(double?[][] field, int r, int c, int ti)
        {
            int idx = r * GridCols + c;
            if (field == null || idx < 0 || idx >= field.Length) return null;
            double?[] ser = field[idx];
            if (ser == null || ti < 0 || ti >= ser.Length) return null;
            return ser[ti];
        }

        public double[,] ExtractSlice(double?[][] field, int ti)
        {
            var slice = new double[GridRows, GridCols];
            for (int r = 0; r < GridRows; r++)
            {
                for (int c = 0; c < GridCols; c++)
                {
                    double? v = GetGridCell(field, r, c, ti);
                    slice[r, c] = v.HasValue ? v.Value : double.NaN;
                }
            }
            return slice;
        }

        public static double SampleBicubicSlice(double[,] slice, double lat, double lon)
        {
            if (slice == null) return double.NaN;
            double fy = (lat - MinLat) / (MaxLat - MinLat) * (GridRows - 1);
            double fx = (lon - MinLon) / (MaxLon - MinLon) * (GridCols - 1);
            if (fy < 0.0) fy = 0.0;
            if (fy > GridRows - 1) fy = GridRows - 1;
            if (fx < 0.0) fx = 0.0;
            if (fx > GridCols - 1) fx = GridCols - 1;

            int r0 = (int)Math.Floor(fy);
            int c0 = (int)Math.Floor(fx);
            if (r0 >= GridRows - 1) r0 = GridRows - 2;
            if (c0 >= GridCols - 1) c0 = GridCols - 2;
            double ty = fy - r0;
            double tx = fx - c0;

            double rVal0, rVal1, rVal2, rVal3;
            bool ok = true;
            rVal0 = EvalCatmullRow(slice, ClampRow(r0 - 1), c0, tx, ref ok);
            rVal1 = EvalCatmullRow(slice, ClampRow(r0), c0, tx, ref ok);
            rVal2 = EvalCatmullRow(slice, ClampRow(r0 + 1), c0, tx, ref ok);
            rVal3 = EvalCatmullRow(slice, ClampRow(r0 + 2), c0, tx, ref ok);

            if (ok)
                return CatmullRom(rVal0, rVal1, rVal2, rVal3, ty);

            return SampleBilinearSlice(slice, r0, c0, tx, ty);
        }

        private static int ClampRow(int r)
        {
            return r < 0 ? 0 : (r >= GridRows ? GridRows - 1 : r);
        }

        private static int ClampCol(int c)
        {
            return c < 0 ? 0 : (c >= GridCols ? GridCols - 1 : c);
        }

        private static double EvalCatmullRow(double[,] slice, int r, int c0, double tx, ref bool ok)
        {
            if (!ok) return double.NaN;
            double p0 = slice[r, ClampCol(c0 - 1)];
            double p1 = slice[r, ClampCol(c0)];
            double p2 = slice[r, ClampCol(c0 + 1)];
            double p3 = slice[r, ClampCol(c0 + 2)];
            if (double.IsNaN(p0) || double.IsNaN(p1) || double.IsNaN(p2) || double.IsNaN(p3))
            {
                ok = false;
                return double.NaN;
            }
            return CatmullRom(p0, p1, p2, p3, tx);
        }

        private static double CatmullRom(double p0, double p1, double p2, double p3, double t)
        {
            double t2 = t * t;
            double t3 = t2 * t;
            return 0.5 * (
                (2.0 * p1) +
                (-p0 + p2) * t +
                (2.0 * p0 - 5.0 * p1 + 4.0 * p2 - p3) * t2 +
                (-p0 + 3.0 * p1 - 3.0 * p2 + p3) * t3);
        }

        private static double SampleBilinearSlice(double[,] slice, int r0, int c0, double tx, double ty)
        {
            double v00 = slice[r0, c0];
            double v10 = slice[r0, c0 + 1];
            double v01 = slice[r0 + 1, c0];
            double v11 = slice[r0 + 1, c0 + 1];
            double sum = 0.0, wSum = 0.0;
            if (!double.IsNaN(v00)) { double w = (1.0 - tx) * (1.0 - ty); sum += v00 * w; wSum += w; }
            if (!double.IsNaN(v10)) { double w = tx * (1.0 - ty); sum += v10 * w; wSum += w; }
            if (!double.IsNaN(v01)) { double w = (1.0 - tx) * ty; sum += v01 * w; wSum += w; }
            if (!double.IsNaN(v11)) { double w = tx * ty; sum += v11 * w; wSum += w; }
            return wSum > 0.01 ? (sum / wSum) : double.NaN;
        }

        public double? SampleBicubic(double?[][] field, double lat, double lon, int ti)
        {
            if (field == null || ti < 0) return null;
            double[,] slice = ExtractSlice(field, ti);
            double v = SampleBicubicSlice(slice, lat, lon);
            return double.IsNaN(v) ? (double?)null : v;
        }

        public double? SampleBilinear(double?[][] field, double lat, double lon, int ti)
        {
            if (field == null || ti < 0) return null;
            double fy = (lat - MinLat) / (MaxLat - MinLat) * (GridRows - 1);
            double fx = (lon - MinLon) / (MaxLon - MinLon) * (GridCols - 1);
            if (fy < 0 || fy > GridRows - 1 || fx < 0 || fx > GridCols - 1) return null;

            int r0 = Math.Max(0, Math.Min(GridRows - 2, (int)Math.Floor(fy)));
            int c0 = Math.Max(0, Math.Min(GridCols - 2, (int)Math.Floor(fx)));
            double ty = fy - r0;
            double tx = fx - c0;

            double? v00 = GetGridCell(field, r0, c0, ti);
            double? v10 = GetGridCell(field, r0, c0 + 1, ti);
            double? v01 = GetGridCell(field, r0 + 1, c0, ti);
            double? v11 = GetGridCell(field, r0 + 1, c0 + 1, ti);

            double sum = 0.0, wSum = 0.0;
            if (v00.HasValue) { double w = (1 - tx) * (1 - ty); sum += v00.Value * w; wSum += w; }
            if (v10.HasValue) { double w = tx * (1 - ty); sum += v10.Value * w; wSum += w; }
            if (v01.HasValue) { double w = (1 - tx) * ty; sum += v01.Value * w; wSum += w; }
            if (v11.HasValue) { double w = tx * ty; sum += v11.Value * w; wSum += w; }
            return wSum > 0.01 ? (double?)(sum / wSum) : null;
        }
    }

    public static class EuropeUpperAirService
    {
        private static readonly HttpClient _http = CreateHttpClient();

        public static readonly WeatherModelInfo[] SupportedEuropeModels = new WeatherModelInfo[]
        {
            new WeatherModelInfo { Id = "ecmwf_ifs025", DisplayName = "ECMWF IFS 0.25°", Provider = "ECMWF" },
            new WeatherModelInfo { Id = "gfs_global", DisplayName = "GFS Global", Provider = "NOAA" },
            new WeatherModelInfo { Id = "icon_eu", DisplayName = "ICON-EU (DWD)", Provider = "DWD" },
            new WeatherModelInfo { Id = "gem_global", DisplayName = "GEM Global", Provider = "CMC" },
            new WeatherModelInfo { Id = "meteofrance_arpege_europe", DisplayName = "ARPEGE Europe", Provider = "Météo-France" }
        };

        public static Color GetModelAccentColor(string modelId)
        {
            if (string.Equals(modelId, "ecmwf_ifs025", StringComparison.OrdinalIgnoreCase))
                return Color.FromArgb(37, 99, 235);    // royal blue
            if (string.Equals(modelId, "gfs_global", StringComparison.OrdinalIgnoreCase))
                return Color.FromArgb(220, 38, 38);    // crimson
            if (string.Equals(modelId, "icon_eu", StringComparison.OrdinalIgnoreCase))
                return Color.FromArgb(5, 150, 105);    // emerald
            if (string.Equals(modelId, "gem_global", StringComparison.OrdinalIgnoreCase))
                return Color.FromArgb(124, 58, 237);   // violet
            if (string.Equals(modelId, "meteofrance_arpege_europe", StringComparison.OrdinalIgnoreCase))
                return Color.FromArgb(217, 119, 6);    // amber
            return Color.FromArgb(30, 41, 59);
        }

        private static HttpClient CreateHttpClient()
        {
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
            var c = new HttpClient { Timeout = TimeSpan.FromSeconds(45) };
            c.DefaultRequestHeaders.UserAgent.ParseAdd("MeteoBarbuchaCZ/" + UpdateService.CurrentVersion);
            return c;
        }

        public static bool IsSupportedEuropeModel(string modelId)
        {
            if (string.IsNullOrEmpty(modelId)) return false;
            foreach (var m in SupportedEuropeModels)
                if (string.Equals(m.Id, modelId, StringComparison.OrdinalIgnoreCase))
                    return true;
            return false;
        }

        public static string ResolveEuropeModelId(string requestedId)
        {
            if (!string.IsNullOrEmpty(requestedId))
            {
                foreach (var m in SupportedEuropeModels)
                    if (string.Equals(m.Id, requestedId, StringComparison.OrdinalIgnoreCase))
                        return m.Id;
            }
            return "ecmwf_ifs025";
        }

        public static string GetDisplayNameForId(string modelId)
        {
            foreach (var m in SupportedEuropeModels)
                if (string.Equals(m.Id, modelId, StringComparison.OrdinalIgnoreCase))
                    return m.DisplayName;
            return modelId ?? "ECMWF IFS 0.25°";
        }

        public static async Task<EuropeUpperAirData> FetchAsync(
            string modelId,
            int forecastDays,
            string openMeteoCustomKeyOrUrl,
            Action<string> log,
            CancellationToken ct)
        {
            string apiModel = ResolveEuropeModelId(modelId);
            int maxDays = (apiModel == "icon_eu" || apiModel == "meteofrance_arpege_europe") ? 5 : 10;
            int effDays = Math.Max(1, Math.Min(maxDays, forecastDays));

            int totalPts = EuropeUpperAirData.GridRows * EuropeUpperAirData.GridCols;
            var lats = new List<string>(totalPts);
            var lons = new List<string>(totalPts);
            for (int r = 0; r < EuropeUpperAirData.GridRows; r++)
            {
                double lat = EuropeUpperAirData.RowToLat(r);
                for (int c = 0; c < EuropeUpperAirData.GridCols; c++)
                {
                    double lon = EuropeUpperAirData.ColToLon(c);
                    lats.Add(lat.ToString("0.00", CultureInfo.InvariantCulture));
                    lons.Add(lon.ToString("0.00", CultureInfo.InvariantCulture));
                }
            }

            const string vars =
                "temperature_850hPa,geopotential_height_850hPa,wind_speed_850hPa,wind_direction_850hPa," +
                "relative_humidity_700hPa,geopotential_height_700hPa,wind_speed_700hPa,wind_direction_700hPa," +
                "temperature_500hPa,geopotential_height_500hPa,wind_speed_500hPa,wind_direction_500hPa";

            string query = string.Format(
                CultureInfo.InvariantCulture,
                "latitude={0}&longitude={1}&hourly={2}&models={3}&forecast_days={4}&timezone=Europe%2FPrague",
                string.Join(",", lats),
                string.Join(",", lons),
                vars,
                apiModel,
                effDays);

            string url = WeatherService.BuildOpenMeteoForecastUrl(query, openMeteoCustomKeyOrUrl);
            string json = DiskCache.TryGet(url);
            if (!string.IsNullOrEmpty(json))
            {
                if (log != null) log("Výšková analýza Evropy (" + GetDisplayNameForId(apiModel) + ") načtena z 12h mezipaměti.");
            }
            else
            {
                if (log != null) log("Stahuji výškovou analýzu Evropy 850/700/500 hPa (" + GetDisplayNameForId(apiModel) + ", " + totalPts + " bodů × 12 proměnných)...");
                try
                {
                    using (var resp = await _http.GetAsync(url, ct).ConfigureAwait(false))
                    {
                        if ((int)resp.StatusCode == 429)
                            throw new Exception("Open-Meteo limit dotazů (HTTP 429) — zkuste znovu za 30 s.");
                        resp.EnsureSuccessStatusCode();
                        json = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                    }
                    DiskCache.Put(url, json);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch
                {
                    DateTime staleAt;
                    json = DiskCache.TryGetStale(url, out staleAt);
                    if (string.IsNullOrEmpty(json))
                        throw;
                }
            }

            string runLabel = await TryFetchShortRunLabelAsync(apiModel, ct).ConfigureAwait(false);

            var ser = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
            object parsed = ser.DeserializeObject(json);
            object[] items = parsed as object[];
            if (items == null) items = new object[] { parsed };

            var res = new EuropeUpperAirData
            {
                ModelId = apiModel,
                ModelDisplayName = GetDisplayNameForId(apiModel),
                ModelRunLabel = runLabel,
                ForecastDays = effDays,
                FetchedAt = DateTime.Now,
                T850 = new double?[totalPts][],
                Z850 = new double?[totalPts][],
                Ws850 = new double?[totalPts][],
                Wd850 = new double?[totalPts][],
                Rh700 = new double?[totalPts][],
                Z700 = new double?[totalPts][],
                Ws700 = new double?[totalPts][],
                Wd700 = new double?[totalPts][],
                T500 = new double?[totalPts][],
                Z500 = new double?[totalPts][],
                Ws500 = new double?[totalPts][],
                Wd500 = new double?[totalPts][]
            };

            for (int i = 0; i < Math.Min(items.Length, totalPts); i++)
            {
                var ptDict = items[i] as Dictionary<string, object>;
                if (ptDict == null || !ptDict.ContainsKey("hourly")) continue;
                var h = ptDict["hourly"] as Dictionary<string, object>;
                if (h == null) continue;

                if (res.Times.Count == 0 && h.ContainsKey("time"))
                {
                    var tArr = h["time"] as object[];
                    if (tArr != null)
                        foreach (var t in tArr)
                            res.Times.Add(Convert.ToString(t, CultureInfo.InvariantCulture));
                }

                res.T850[i] = ReadArr(h, "temperature_850hPa", apiModel, 1.0);
                res.Z850[i] = ReadArr(h, "geopotential_height_850hPa", apiModel, 0.1); // gpdm
                res.Ws850[i] = ReadArr(h, "wind_speed_850hPa", apiModel, 1.0 / 3.6);  // m/s
                res.Wd850[i] = ReadArr(h, "wind_direction_850hPa", apiModel, 1.0);

                res.Rh700[i] = ReadArr(h, "relative_humidity_700hPa", apiModel, 1.0);
                res.Z700[i] = ReadArr(h, "geopotential_height_700hPa", apiModel, 0.1);
                res.Ws700[i] = ReadArr(h, "wind_speed_700hPa", apiModel, 1.0 / 3.6);
                res.Wd700[i] = ReadArr(h, "wind_direction_700hPa", apiModel, 1.0);

                res.T500[i] = ReadArr(h, "temperature_500hPa", apiModel, 1.0);
                res.Z500[i] = ReadArr(h, "geopotential_height_500hPa", apiModel, 0.1);
                res.Ws500[i] = ReadArr(h, "wind_speed_500hPa", apiModel, 1.0 / 3.6);
                res.Wd500[i] = ReadArr(h, "wind_direction_500hPa", apiModel, 1.0);
            }

            // Trim trailing empty steps
            int lastValid = -1;
            int centerR = EuropeUpperAirData.GridRows / 2;
            int centerC = EuropeUpperAirData.GridCols / 2;
            for (int ti = res.Times.Count - 1; ti >= 0; ti--)
            {
                if (EuropeUpperAirData.GetGridCell(res.Z500, centerR, centerC, ti).HasValue ||
                    EuropeUpperAirData.GetGridCell(res.Z850, centerR, centerC, ti).HasValue)
                {
                    lastValid = ti;
                    break;
                }
            }
            if (lastValid >= 0 && lastValid + 1 < res.Times.Count)
                res.Times.RemoveRange(lastValid + 1, res.Times.Count - (lastValid + 1));

            return res;
        }

        private static async Task<string> TryFetchShortRunLabelAsync(string apiModel, CancellationToken ct)
        {
            try
            {
                string metaUrl = "https://api.open-meteo.com/data/" + apiModel + "/static/meta.json";
                string metaJson = DiskCache.TryGet(metaUrl, TimeSpan.FromMinutes(30));
                if (string.IsNullOrEmpty(metaJson))
                {
                    using (var resp = await _http.GetAsync(metaUrl, ct).ConfigureAwait(false))
                    {
                        if (!resp.IsSuccessStatusCode) return null;
                        metaJson = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                        DiskCache.Put(metaUrl, metaJson);
                    }
                }
                var ser = new JavaScriptSerializer();
                var dict = ser.DeserializeObject(metaJson) as Dictionary<string, object>;
                if (dict != null && dict.ContainsKey("last_run_initialisation_time") && dict["last_run_initialisation_time"] != null)
                {
                    long unixSec = Convert.ToInt64(dict["last_run_initialisation_time"], CultureInfo.InvariantCulture);
                    DateTime utc = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(unixSec);
                    return utc.ToString("dd.MM. HH'Z'", CultureInfo.InvariantCulture);
                }
            }
            catch { }
            return null;
        }

        private static double?[] ReadArr(Dictionary<string, object> hourly, string varName, string modelId, double scale)
        {
            string key = varName + "_" + modelId;
            if (!hourly.ContainsKey(key) && hourly.ContainsKey(varName))
                key = varName;
            if (!hourly.ContainsKey(key)) return null;
            var raw = hourly[key] as object[];
            if (raw == null) return null;
            var arr = new double?[raw.Length];
            for (int i = 0; i < raw.Length; i++)
            {
                if (raw[i] != null)
                    arr[i] = Math.Round(Convert.ToDouble(raw[i], CultureInfo.InvariantCulture) * scale, 2);
            }
            return arr;
        }
    }

    public static class EuropeUpperAirRenderer
    {
        private static readonly CultureInfo CsCz = CultureInfo.GetCultureInfo("cs-CZ");

        // Conformal Web Mercator bounds
        private static readonly double MercMinY = LatToMercY(EuropeUpperAirData.MinLat);
        private static readonly double MercMaxY = LatToMercY(EuropeUpperAirData.MaxLat);
        public static readonly double ConformalAspect =
            ((EuropeUpperAirData.MaxLon - EuropeUpperAirData.MinLon) * Math.PI / 180.0) / (MercMaxY - MercMinY);

        private struct ColorStop
        {
            public readonly double Val;
            public readonly int R, G, B;
            public ColorStop(double val, int r, int g, int b)
            {
                Val = val; R = r; G = g; B = b;
            }
        }

        // Calibrated continuous meteorological palettes (readable under dark isohypses & coastlines)
        private static readonly ColorStop[] RampT850 = new ColorStop[]
        {
            new ColorStop(-24,  91,  33, 182), // deep violet
            new ColorStop(-18,  79,  70, 229), // indigo
            new ColorStop(-12,  59, 130, 246), // royal blue
            new ColorStop( -6,  56, 189, 248), // sky blue
            new ColorStop( -2, 147, 228, 253), // pale ice blue
            new ColorStop(  0, 224, 247, 250), // crisp 0 °C transition
            new ColorStop(  2, 209, 250, 229), // soft mint
            new ColorStop(  6, 167, 243, 160), // fresh green
            new ColorStop( 10, 254, 240, 138), // soft yellow
            new ColorStop( 14, 253, 186, 116), // warm peach
            new ColorStop( 18, 251, 146,  60), // orange
            new ColorStop( 22, 239,  68,  68), // red
            new ColorStop( 28, 190,  24,  93)  // magenta-crimson
        };

        private static readonly ColorStop[] RampRh700 = new ColorStop[]
        {
            new ColorStop(  0, 250, 246, 236), // dry warm ivory
            new ColorStop( 30, 245, 242, 228), // dry sand
            new ColorStop( 45, 230, 243, 233), // very pale sage
            new ColorStop( 60, 183, 228, 199), // soft mint
            new ColorStop( 75,  99, 194, 152), // medium emerald-teal
            new ColorStop( 88,  34, 148, 128), // rich teal
            new ColorStop(100,  15,  96, 118)  // deep moist cyan-blue
        };

        private static readonly ColorStop[] RampT500 = new ColorStop[]
        {
            new ColorStop(-46,  88,  28, 135), // deep purple
            new ColorStop(-40, 124,  58, 237), // violet
            new ColorStop(-34,  59, 130, 246), // royal blue
            new ColorStop(-28,  56, 189, 248), // sky blue
            new ColorStop(-22, 125, 226, 209), // aquamarine
            new ColorStop(-16, 190, 242, 150), // soft lime
            new ColorStop(-10, 254, 232, 120), // warm yellow
            new ColorStop( -4, 251, 146,  60)  // warm orange
        };

        public static double LatToMercY(double latDeg)
        {
            double clamped = Math.Max(-85.0, Math.Min(85.0, latDeg));
            return Math.Log(Math.Tan(Math.PI / 4.0 + clamped * Math.PI / 360.0));
        }

        public static double MercYToLat(double mercY)
        {
            return (2.0 * Math.Atan(Math.Exp(mercY)) - Math.PI / 2.0) * 180.0 / Math.PI;
        }

        /// <summary>
        /// Computes an exact 1:1 conformal Web Mercator rectangle centered inside available margins.
        /// Guarantees Europe is NEVER stretched or squished regardless of bitmap size.
        /// </summary>
        public static Rectangle GetMapRect(int width, int height, bool compact)
        {
            int top = compact ? 38 : 48;
            int bottom = compact ? 52 : 60;
            int left = compact ? 36 : 44;
            int right = compact ? 14 : 20;

            int availW = Math.Max(120, width - left - right);
            int availH = Math.Max(90, height - top - bottom);

            int fitW = availW;
            int fitH = (int)Math.Round(fitW / ConformalAspect);
            if (fitH > availH)
            {
                fitH = availH;
                fitW = (int)Math.Round(fitH * ConformalAspect);
            }

            int x = left + (availW - fitW) / 2;
            int y = top + (availH - fitH) / 2;
            return new Rectangle(x, y, Math.Max(80, fitW), Math.Max(60, fitH));
        }

        public static Rectangle GetMapRect(int width, int height)
        {
            return GetMapRect(width, height, width < 700);
        }

        public static PointF Project(double lat, double lon, Rectangle rect)
        {
            double tx = (lon - EuropeUpperAirData.MinLon) / (EuropeUpperAirData.MaxLon - EuropeUpperAirData.MinLon);
            double my = LatToMercY(lat);
            double ty = (my - MercMinY) / (MercMaxY - MercMinY);
            float x = (float)(rect.Left + tx * rect.Width);
            float y = (float)(rect.Bottom - ty * rect.Height);
            return new PointF(x, y);
        }

        public static bool ScreenToLatLon(Point pt, Rectangle mapRect, out double lat, out double lon)
        {
            lat = 0; lon = 0;
            if (!mapRect.Contains(pt) || mapRect.Width <= 0 || mapRect.Height <= 0) return false;
            double tx = (double)(pt.X - mapRect.Left) / mapRect.Width;
            double ty = (double)(mapRect.Bottom - pt.Y) / mapRect.Height;
            lon = EuropeUpperAirData.MinLon + tx * (EuropeUpperAirData.MaxLon - EuropeUpperAirData.MinLon);
            double my = MercMinY + ty * (MercMaxY - MercMinY);
            lat = MercYToLat(my);
            return true;
        }

        private static Color SampleRamp(double value, ColorStop[] ramp)
        {
            if (value <= ramp[0].Val)
                return Color.FromArgb(255, ramp[0].R, ramp[0].G, ramp[0].B);
            int last = ramp.Length - 1;
            if (value >= ramp[last].Val)
                return Color.FromArgb(255, ramp[last].R, ramp[last].G, ramp[last].B);

            for (int i = 0; i < last; i++)
            {
                if (value >= ramp[i].Val && value <= ramp[i + 1].Val)
                {
                    double f = (value - ramp[i].Val) / (ramp[i + 1].Val - ramp[i].Val);
                    int r = (int)Math.Round(ramp[i].R + (ramp[i + 1].R - ramp[i].R) * f);
                    int g = (int)Math.Round(ramp[i].G + (ramp[i + 1].G - ramp[i].G) * f);
                    int b = (int)Math.Round(ramp[i].B + (ramp[i + 1].B - ramp[i].B) * f);
                    return Color.FromArgb(255, r, g, b);
                }
            }
            return Color.FromArgb(255, ramp[last].R, ramp[last].G, ramp[last].B);
        }

        private static ColorStop[] GetRampForLevel(int levelHpa)
        {
            return levelHpa == 850 ? RampT850 : (levelHpa == 700 ? RampRh700 : RampT500);
        }

        public static Bitmap RenderUnavailableCard(string modelName, string runLabel, int levelHpa, string targetIso, int width, int height)
        {
            var bmp = new Bitmap(width, height, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
                g.Clear(Color.FromArgb(248, 250, 252));

                string title = string.IsNullOrEmpty(runLabel) ? modelName : (modelName + " [" + runLabel + "]");
                using (var hdr = new SolidBrush(Color.FromArgb(30, 41, 59)))
                    g.FillRectangle(hdr, 0, 0, width, 34);
                using (var f1 = new Font("Segoe UI", 9.5f, FontStyle.Bold))
                using (var f2 = new Font("Segoe UI", 9.5f, FontStyle.Regular))
                using (var wb = new SolidBrush(Color.White))
                using (var mb = new SolidBrush(Color.FromArgb(100, 116, 139)))
                {
                    g.DrawString(title + "  —  " + levelHpa + " hPa", f1, wb, 10, 7);
                    string msg = "Model nemá data pro krok " + (targetIso ?? "").Replace("T", " ") + "\n(kratší předpovědní horizont modelu)";
                    var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                    g.DrawString(msg, f2, mb, new RectangleF(16, 40, width - 32, height - 50), sf);
                }
            }
            return bmp;
        }

        public static Bitmap RenderLevelMap(EuropeUpperAirData data, int levelHpa, int ti, int width = 980, int height = 670, bool compact = false)
        {
            if (width < 700) compact = true;
            var bmp = new Bitmap(width, height, PixelFormat.Format32bppArgb);
            Rectangle mapRect = GetMapRect(width, height, compact);

            double?[][] scalarField = levelHpa == 850 ? data.T850 : (levelHpa == 700 ? data.Rh700 : data.T500);
            double?[][] zField = levelHpa == 850 ? data.Z850 : (levelHpa == 700 ? data.Z700 : data.Z500);
            double?[][] wsField = levelHpa == 850 ? data.Ws850 : (levelHpa == 700 ? data.Ws700 : data.Ws500);
            double?[][] wdField = levelHpa == 850 ? data.Wd850 : (levelHpa == 700 ? data.Wd700 : data.Wd500);

            double[,] scalarSlice = data.ExtractSlice(scalarField, ti);
            double[,] zSlice = data.ExtractSlice(zField, ti);
            ColorStop[] ramp = GetRampForLevel(levelHpa);

            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
                g.Clear(Color.FromArgb(248, 250, 252));

                // Top header bar with subtle model accent strip
                int hdrH = compact ? 34 : 44;
                Color accent = EuropeUpperAirService.GetModelAccentColor(data.ModelId);
                using (var hBrush = new SolidBrush(Color.FromArgb(15, 23, 42)))
                    g.FillRectangle(hBrush, 0, 0, width, hdrH);
                using (var accBrush = new SolidBrush(accent))
                    g.FillRectangle(accBrush, 0, 0, width, 3);

                string levelShort = levelHpa == 850
                    ? "850 hPa (Z + T + vítr)"
                    : (levelHpa == 700 ? "700 hPa (RH + Z + vítr)" : "500 hPa (Z + T + vítr)");
                string levelLong = levelHpa == 850
                    ? "850 hPa — Geopotenciál (gpdm) + Teplota (°C) + Vítr"
                    : (levelHpa == 700
                        ? "700 hPa — Relativní vlhkost (%) + Geopotenciál (gpdm) + Vítr"
                        : "500 hPa — Geopotenciál (gpdm) + Teplota (°C) + Vítr");

                string modelStr = string.IsNullOrEmpty(data.ModelRunLabel)
                    ? data.ModelDisplayName
                    : (data.ModelDisplayName + " [" + data.ModelRunLabel + "]");

                string stepStr = (ti >= 0 && ti < data.Times.Count) ? data.Times[ti].Replace("T", " ") : "";
                DateTime dtStep;
                if (ti >= 0 && ti < data.Times.Count && DateTime.TryParse(data.Times[ti], CultureInfo.InvariantCulture, DateTimeStyles.None, out dtStep))
                    stepStr = dtStep.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture);

                using (var titleFont = new Font("Segoe UI", compact ? 9.6f : 11.4f, FontStyle.Bold))
                using (var subFont = new Font("Segoe UI", compact ? 7.6f : 8.5f, FontStyle.Regular))
                using (var whiteBrush = new SolidBrush(Color.White))
                using (var mutedBrush = new SolidBrush(Color.FromArgb(176, 192, 212)))
                {
                    if (compact)
                    {
                        g.DrawString(modelStr + "  •  " + levelShort, titleFont, whiteBrush, 10, 5);
                        g.DrawString("Platnost: " + stepStr + "  |  Izohypsy 4 gpdm", subFont, mutedBrush, 10, 20);
                    }
                    else
                    {
                        g.DrawString(levelLong + "  —  " + modelStr, titleFont, whiteBrush, 14, 6);
                        g.DrawString("Evropa (Mercator 20°W–40°E, 35°N–62°N)   |   Platnost: " + stepStr + "   |   Izohypsy po 4 gpdm + praporky větru (5/10/50 kt)", subFont, mutedBrush, 14, 25);
                    }
                }

                // 1) Smooth Catmull-Rom bicubic scalar fill via LockBits
                g.Flush();
                double minS, maxS;
                RenderScalarFieldBicubicLockBits(bmp, mapRect, scalarSlice, ramp, levelHpa == 700, out minS, out maxS);

                // Clip map contents cleanly
                Region prevClip = g.Clip;
                g.SetClip(mapRect);

                // 2) Subtle graticule (10° lat/lon)
                using (var gratPen = new Pen(Color.FromArgb(48, 15, 23, 42), 0.75f) { DashStyle = DashStyle.Dot })
                {
                    for (int lat = 40; lat <= 60; lat += 10)
                    {
                        PointF a = Project(lat, EuropeUpperAirData.MinLon, mapRect);
                        PointF b = Project(lat, EuropeUpperAirData.MaxLon, mapRect);
                        g.DrawLine(gratPen, a, b);
                    }
                    for (int lon = -10; lon <= 30; lon += 10)
                    {
                        PointF a = Project(EuropeUpperAirData.MinLat, lon, mapRect);
                        PointF b = Project(EuropeUpperAirData.MaxLat, lon, mapRect);
                        g.DrawLine(gratPen, a, b);
                    }
                }

                // 3) High-resolution Natural Earth 1:50m coastlines & country borders + highlighted Czechia
                using (var coastHalo = new Pen(Color.FromArgb(145, 255, 255, 255), compact ? 1.8f : 2.3f) { LineJoin = LineJoin.Round })
                using (var coastPen = new Pen(Color.FromArgb(215, 30, 41, 59), compact ? 0.95f : 1.15f) { LineJoin = LineJoin.Round })
                using (var borderPen = new Pen(Color.FromArgb(130, 51, 65, 85), compact ? 0.65f : 0.8f) { LineJoin = LineJoin.Round })
                using (var czHalo = new Pen(Color.FromArgb(230, 255, 255, 255), compact ? 2.8f : 3.6f) { LineJoin = LineJoin.Round })
                using (var czPen = new Pen(Color.FromArgb(220, 38, 38), compact ? 1.55f : 2.0f) { LineJoin = LineJoin.Round })
                {
                    for (int i = 0; i < EuropeGeoData.CountryBorders.Length; i++)
                        DrawGeoPolyline(g, EuropeGeoData.CountryBorders[i], mapRect, borderPen);

                    for (int i = 0; i < EuropeGeoData.Coastlines.Length; i++)
                        DrawGeoPolyline(g, EuropeGeoData.Coastlines[i], mapRect, coastHalo);
                    for (int i = 0; i < EuropeGeoData.Coastlines.Length; i++)
                        DrawGeoPolyline(g, EuropeGeoData.Coastlines[i], mapRect, coastPen);

                    // Exact Czech Republic border highlighted in the center
                    var czPts = new PointF[CzechData.CzechBorderLatLon.Length];
                    for (int i = 0; i < czPts.Length; i++)
                        czPts[i] = Project(CzechData.CzechBorderLatLon[i].Y, CzechData.CzechBorderLatLon[i].X, mapRect);
                    if (czPts.Length >= 3)
                    {
                        g.DrawPolygon(czHalo, czPts);
                        g.DrawPolygon(czPen, czPts);
                    }
                    PointF prg = Project(50.0755, 14.4378, mapRect);
                    using (var dotW = new SolidBrush(Color.White))
                    using (var dotR = new SolidBrush(Color.FromArgb(185, 28, 28)))
                    {
                        g.FillEllipse(dotW, prg.X - 3f, prg.Y - 3f, 6f, 6f);
                        g.FillEllipse(dotR, prg.X - 1.8f, prg.Y - 1.8f, 3.6f, 3.6f);
                    }
                }

                // 4) Prepare smooth contour grids (88x124 full / 64x92 compact)
                int cRows = compact ? 64 : 88;
                int cCols = compact ? 92 : 124;
                double[,] zGrid = BuildSmoothContourGrid(zSlice, cRows, cCols, 2);
                double[,] tGrid = (levelHpa == 850 || levelHpa == 500) ? BuildSmoothContourGrid(scalarSlice, cRows, cCols, 2) : null;

                var pendingLabels = new List<ContourLabelItem>();

                // 4a) Smooth Bicubic+Smoothed Isotherm lines (labels deferred above wind barbs)
                if (levelHpa == 850 && tGrid != null)
                {
                    DrawStitchedContours(g, mapRect, tGrid, -24.0, 24.0, 4.0,
                        Color.FromArgb(95, 71, 85, 105), compact ? 0.7f : 0.85f, DashStyle.Dash, false, null, double.NaN, compact, pendingLabels);
                    DrawStitchedContours(g, mapRect, tGrid, 0.0, 0.0, 100.0,
                        Color.FromArgb(29, 78, 216), compact ? 1.55f : 2.0f, DashStyle.Dash, true, "0°C", double.NaN, compact, pendingLabels);
                }
                else if (levelHpa == 500 && tGrid != null)
                {
                    DrawStitchedContours(g, mapRect, tGrid, -44.0, -4.0, 4.0,
                        Color.FromArgb(185, 185, 28, 28), compact ? 0.95f : 1.15f, DashStyle.Dash, !compact, null, double.NaN, compact, pendingLabels);
                }

                // 5) Silky-smooth Geopotential Isohypse lines (every 4 gpdm)
                double zMin = levelHpa == 850 ? 104.0 : (levelHpa == 700 ? 256.0 : 476.0);
                double zMax = levelHpa == 850 ? 176.0 : (levelHpa == 700 ? 340.0 : 608.0);
                double majorHighlight = levelHpa == 850 ? 148.0 : (levelHpa == 700 ? 300.0 : 552.0);
                DrawStitchedContours(g, mapRect, zGrid, zMin, zMax, 4.0,
                    Color.FromArgb(235, 15, 23, 42), compact ? 1.25f : 1.55f, DashStyle.Solid, true, null, majorHighlight, compact, pendingLabels);

                // 6) Clean Wind Barbs across Europe (drawn BEFORE labels & H/L pills so text is always unobstructed)
                DrawEuropeWindBarbs(g, mapRect, wsField, wdField, ti, compact);

                // 7) Synoptic H/L centers + crisp unobstructed contour labels on top
                var centerPts = DrawSynopticCentersFromGrid(g, mapRect, zGrid, compact);
                DrawPendingContourLabels(g, pendingLabels, centerPts, compact);

                g.Clip = prevClip;

                // Crisp map frame + lat/lon coordinate labels
                using (var framePen = new Pen(Color.FromArgb(71, 85, 105), 1.2f))
                using (var axisFont = new Font("Segoe UI", compact ? 7.2f : 8.0f))
                using (var axisBrush = new SolidBrush(Color.FromArgb(71, 85, 105)))
                {
                    g.DrawRectangle(framePen, mapRect);
                    for (int lat = 40; lat <= 60; lat += 10)
                    {
                        PointF p = Project(lat, EuropeUpperAirData.MinLon, mapRect);
                        string lbl = lat + "°N";
                        SizeF sz = g.MeasureString(lbl, axisFont);
                        g.DrawString(lbl, axisFont, axisBrush, mapRect.Left - sz.Width - 3, p.Y - sz.Height / 2f);
                    }
                    for (int lon = -10; lon <= 30; lon += 10)
                    {
                        PointF p = Project(EuropeUpperAirData.MinLat, lon, mapRect);
                        string lbl = lon < 0 ? ((-lon) + "°W") : (lon == 0 ? "0°" : (lon + "°E"));
                        SizeF sz = g.MeasureString(lbl, axisFont);
                        g.DrawString(lbl, axisFont, axisBrush, p.X - sz.Width / 2f, mapRect.Bottom + 2);
                    }
                }

                // 7) Smooth continuous gradient legend strip at bottom
                DrawSmoothLegend(g, width, height, mapRect, levelHpa, ramp, minS, maxS, compact);
            }

            return bmp;
        }

        private static void RenderScalarFieldBicubicLockBits(
            Bitmap bmp,
            Rectangle mapRect,
            double[,] slice,
            ColorStop[] ramp,
            bool clampPercent,
            out double minS,
            out double maxS)
        {
            minS = double.MaxValue;
            maxS = double.MinValue;

            BitmapData bd = bmp.LockBits(new Rectangle(0, 0, bmp.Width, bmp.Height), ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
            int stride = bd.Stride;
            int totalBytes = Math.Abs(stride) * bmp.Height;
            byte[] pixels = new byte[totalBytes];
            Marshal.Copy(bd.Scan0, pixels, 0, totalBytes);

            int x0 = Math.Max(0, mapRect.Left);
            int x1 = Math.Min(bmp.Width - 1, mapRect.Right - 1);
            int y0 = Math.Max(0, mapRect.Top);
            int y1 = Math.Min(bmp.Height - 1, mapRect.Bottom - 1);

            double invW = 1.0 / Math.Max(1, mapRect.Width);
            double invH = 1.0 / Math.Max(1, mapRect.Height);
            double lonSpan = EuropeUpperAirData.MaxLon - EuropeUpperAirData.MinLon;
            double mercSpan = MercMaxY - MercMinY;

            // Precompute longitudes per x column
            int colCount = Math.Max(0, x1 - x0 + 1);
            double[] lons = new double[colCount];
            for (int i = 0; i < colCount; i++)
                lons[i] = EuropeUpperAirData.MinLon + (x0 + i - mapRect.Left) * invW * lonSpan;

            for (int y = y0; y <= y1; y++)
            {
                double ty = (mapRect.Bottom - y) * invH;
                double lat = MercYToLat(MercMinY + ty * mercSpan);
                int rowOff = y * stride;

                for (int i = 0; i < colCount; i++)
                {
                    double v = EuropeUpperAirData.SampleBicubicSlice(slice, lat, lons[i]);
                    Color c;
                    if (!double.IsNaN(v))
                    {
                        if (clampPercent) v = Math.Max(0.0, Math.Min(100.0, v));
                        if (v < minS) minS = v;
                        if (v > maxS) maxS = v;
                        c = SampleRamp(v, ramp);
                    }
                    else
                    {
                        c = Color.FromArgb(241, 245, 249);
                    }
                    int idx = rowOff + (x0 + i) * 4;
                    pixels[idx] = c.B;
                    pixels[idx + 1] = c.G;
                    pixels[idx + 2] = c.R;
                    pixels[idx + 3] = 255;
                }
            }

            Marshal.Copy(pixels, 0, bd.Scan0, totalBytes);
            bmp.UnlockBits(bd);
        }

        private static double[,] BuildSmoothContourGrid(double[,] slice, int rows, int cols, int smoothPasses)
        {
            var grid = new double[rows, cols];
            double mercSpan = MercMaxY - MercMinY;
            double lonSpan = EuropeUpperAirData.MaxLon - EuropeUpperAirData.MinLon;

            // Evaluate directly in Mercator Y × Lon so visual contour curvature is isotropic
            for (int r = 0; r < rows; r++)
            {
                double my = MercMinY + mercSpan * r / (rows - 1);
                double lat = MercYToLat(my);
                for (int c = 0; c < cols; c++)
                {
                    double lon = EuropeUpperAirData.MinLon + lonSpan * c / (cols - 1);
                    grid[r, c] = EuropeUpperAirData.SampleBicubicSlice(slice, lat, lon);
                }
            }

            for (int pass = 0; pass < smoothPasses; pass++)
            {
                var next = new double[rows, cols];
                for (int r = 0; r < rows; r++)
                {
                    for (int c = 0; c < cols; c++)
                    {
                        double center = grid[r, c];
                        if (double.IsNaN(center) || r == 0 || r == rows - 1 || c == 0 || c == cols - 1)
                        {
                            next[r, c] = center;
                            continue;
                        }
                        double sum = 0.0, w = 0.0;
                        for (int dr = -1; dr <= 1; dr++)
                        {
                            for (int dc = -1; dc <= 1; dc++)
                            {
                                double val = grid[r + dr, c + dc];
                                if (double.IsNaN(val)) continue;
                                double kw = (dr == 0 && dc == 0) ? 4.0 : ((dr == 0 || dc == 0) ? 2.0 : 1.0);
                                sum += val * kw;
                                w += kw;
                            }
                        }
                        next[r, c] = w > 0.0 ? (sum / w) : center;
                    }
                }
                grid = next;
            }
            return grid;
        }

        private static void DrawGeoPolyline(Graphics g, float[] coords, Rectangle mapRect, Pen pen)
        {
            int n = coords.Length / 2;
            if (n < 2) return;
            var pts = new PointF[n];
            for (int i = 0; i < n; i++)
                pts[i] = Project(coords[i * 2 + 1], coords[i * 2], mapRect);
            g.DrawLines(pen, pts);
        }

        private struct Seg2D
        {
            public PointF A;
            public PointF B;
            public Seg2D(PointF a, PointF b) { A = a; B = b; }
        }

        private static long QuantizeKey(PointF p)
        {
            long qx = (long)Math.Round(p.X * 16.0f);
            long qy = (long)Math.Round(p.Y * 16.0f);
            return (qx << 32) ^ (qy & 0xFFFFFFFFL);
        }

        private static List<List<PointF>> StitchSegments(List<Seg2D> segs)
        {
            var result = new List<List<PointF>>();
            if (segs.Count == 0) return result;

            var adj = new Dictionary<long, List<int>>(segs.Count * 2);
            for (int i = 0; i < segs.Count; i++)
            {
                long ka = QuantizeKey(segs[i].A);
                long kb = QuantizeKey(segs[i].B);
                List<int> la;
                if (!adj.TryGetValue(ka, out la)) { la = new List<int>(2); adj[ka] = la; }
                la.Add(i);
                if (kb != ka)
                {
                    List<int> lb;
                    if (!adj.TryGetValue(kb, out lb)) { lb = new List<int>(2); adj[kb] = lb; }
                    lb.Add(i);
                }
            }

            var used = new bool[segs.Count];
            for (int i = 0; i < segs.Count; i++)
            {
                if (used[i]) continue;
                used[i] = true;

                var chain = new List<PointF>(16);
                chain.Add(segs[i].A);
                chain.Add(segs[i].B);

                // Extend forward from chain tail
                while (true)
                {
                    PointF tail = chain[chain.Count - 1];
                    long kt = QuantizeKey(tail);
                    List<int> list;
                    if (!adj.TryGetValue(kt, out list)) break;
                    int nextSeg = -1;
                    for (int j = 0; j < list.Count; j++)
                    {
                        if (!used[list[j]]) { nextSeg = list[j]; break; }
                    }
                    if (nextSeg < 0) break;
                    used[nextSeg] = true;
                    long ka = QuantizeKey(segs[nextSeg].A);
                    chain.Add(ka == kt ? segs[nextSeg].B : segs[nextSeg].A);
                }

                // Extend backward from chain head
                var prefix = new List<PointF>();
                PointF head = chain[0];
                while (true)
                {
                    long kh = QuantizeKey(head);
                    List<int> list;
                    if (!adj.TryGetValue(kh, out list)) break;
                    int nextSeg = -1;
                    for (int j = 0; j < list.Count; j++)
                    {
                        if (!used[list[j]]) { nextSeg = list[j]; break; }
                    }
                    if (nextSeg < 0) break;
                    used[nextSeg] = true;
                    long ka = QuantizeKey(segs[nextSeg].A);
                    head = (ka == kh) ? segs[nextSeg].B : segs[nextSeg].A;
                    prefix.Add(head);
                }

                if (prefix.Count > 0)
                {
                    prefix.Reverse();
                    prefix.AddRange(chain);
                    result.Add(prefix);
                }
                else
                {
                    result.Add(chain);
                }
            }
            return result;
        }

        private struct ContourLabelItem
        {
            public PointF Pt;
            public string Text;
            public Color Color;
        }

        private static void DrawStitchedContours(
            Graphics g,
            Rectangle mapRect,
            double[,] grid,
            double minLvl,
            double maxLvl,
            double step,
            Color lineColor,
            float width,
            DashStyle dash,
            bool drawLabels,
            string fixedLabel,
            double majorHighlightLvl,
            bool compact,
            List<ContourLabelItem> pendingLabels)
        {
            int rows = grid.GetLength(0);
            int cols = grid.GetLength(1);
            double actualMin = double.MaxValue, actualMax = double.MinValue;

            for (int r = 0; r < rows; r++)
            {
                for (int c = 0; c < cols; c++)
                {
                    double v = grid[r, c];
                    if (double.IsNaN(v)) continue;
                    if (v < actualMin) actualMin = v;
                    if (v > actualMax) actualMax = v;
                }
            }
            if (actualMin == double.MaxValue) return;

            double startL = fixedLabel != null ? minLvl : Math.Max(minLvl, Math.Ceiling(actualMin / step) * step);
            double endL = fixedLabel != null ? minLvl : Math.Min(maxLvl, actualMax);

            // Precompute screen X and Y coordinates of the Mercator-uniform contour grid
            float[] xs = new float[cols];
            float[] ys = new float[rows];
            for (int c = 0; c < cols; c++)
                xs[c] = mapRect.Left + (float)c * mapRect.Width / (cols - 1);
            for (int r = 0; r < rows; r++)
                ys[r] = mapRect.Bottom - (float)r * mapRect.Height / (rows - 1);

            var seg = new List<PointF>(4);

            using (var haloPen = new Pen(Color.FromArgb(180, 255, 255, 255), width + 1.8f) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round })
            using (var linePen = new Pen(lineColor, width) { DashStyle = dash, LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round })
            using (var majorHalo = new Pen(Color.FromArgb(200, 255, 255, 255), width + 2.6f) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round })
            using (var majorPen = new Pen(lineColor, width + 0.75f) { DashStyle = dash, LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round })
            {
                if (dash == DashStyle.Dash)
                {
                    linePen.DashPattern = new float[] { 5.0f, 3.5f };
                    majorPen.DashPattern = new float[] { 5.0f, 3.5f };
                }

                for (double lvl = startL; lvl <= endL + 1e-6; lvl += step)
                {
                    var rawSegs = new List<Seg2D>(128);
                    for (int r = 0; r < rows - 1; r++)
                    {
                        float y0 = ys[r];
                        float y1 = ys[r + 1];
                        for (int c = 0; c < cols - 1; c++)
                        {
                            double g00 = grid[r, c];
                            double g10 = grid[r, c + 1];
                            double g11 = grid[r + 1, c + 1];
                            double g01 = grid[r + 1, c];
                            if (double.IsNaN(g00) || double.IsNaN(g10) || double.IsNaN(g11) || double.IsNaN(g01))
                                continue;

                            double v00 = g00 - lvl;
                            double v10 = g10 - lvl;
                            double v11 = g11 - lvl;
                            double v01 = g01 - lvl;

                            if ((v00 > 0 && v10 > 0 && v11 > 0 && v01 > 0) ||
                                (v00 <= 0 && v10 <= 0 && v11 <= 0 && v01 <= 0))
                                continue;

                            float x0 = xs[c];
                            float x1 = xs[c + 1];
                            PointF p00 = new PointF(x0, y0);
                            PointF p10 = new PointF(x1, y0);
                            PointF p11 = new PointF(x1, y1);
                            PointF p01 = new PointF(x0, y1);

                            seg.Clear();
                            AddCrossing(seg, p00, v00, p10, v10);
                            AddCrossing(seg, p10, v10, p11, v11);
                            AddCrossing(seg, p11, v11, p01, v01);
                            AddCrossing(seg, p01, v01, p00, v00);

                            if (seg.Count == 2)
                            {
                                rawSegs.Add(new Seg2D(seg[0], seg[1]));
                            }
                            else if (seg.Count == 4)
                            {
                                double center = 0.25 * (v00 + v10 + v11 + v01);
                                if ((center > 0) == (v00 > 0))
                                {
                                    rawSegs.Add(new Seg2D(seg[0], seg[3]));
                                    rawSegs.Add(new Seg2D(seg[1], seg[2]));
                                }
                                else
                                {
                                    rawSegs.Add(new Seg2D(seg[0], seg[1]));
                                    rawSegs.Add(new Seg2D(seg[2], seg[3]));
                                }
                            }
                        }
                    }

                    if (rawSegs.Count == 0) continue;
                    var chains = StitchSegments(rawSegs);
                    bool isMajor = !double.IsNaN(majorHighlightLvl) && Math.Abs(lvl - majorHighlightLvl) < 0.01;

                    if (dash == DashStyle.Solid)
                    {
                        Pen hp = isMajor ? majorHalo : haloPen;
                        for (int ci = 0; ci < chains.Count; ci++)
                        {
                            if (chains[ci].Count >= 2)
                                g.DrawLines(hp, chains[ci].ToArray());
                        }
                    }

                    Pen lp = isMajor ? majorPen : linePen;
                    for (int ci = 0; ci < chains.Count; ci++)
                    {
                        if (chains[ci].Count >= 2)
                            g.DrawLines(lp, chains[ci].ToArray());
                    }

                    if (drawLabels && pendingLabels != null)
                    {
                        string lbl = fixedLabel ?? lvl.ToString("0", CultureInfo.InvariantCulture);
                        float edgePad = compact ? 20f : 26f;

                        for (int ci = 0; ci < chains.Count; ci++)
                        {
                            var ch = chains[ci];
                            if (ch.Count < 6) continue;
                            int[] picks = ch.Count > 36
                                ? new[] { ch.Count / 4, ch.Count / 2, (3 * ch.Count) / 4 }
                                : (ch.Count > 18 ? new[] { ch.Count / 3, (2 * ch.Count) / 3 } : new[] { ch.Count / 2 });

                            foreach (int pi in picks)
                            {
                                PointF pt = ch[pi];
                                if (pt.X < mapRect.Left + edgePad || pt.X > mapRect.Right - edgePad ||
                                    pt.Y < mapRect.Top + edgePad || pt.Y > mapRect.Bottom - edgePad)
                                    continue;
                                pendingLabels.Add(new ContourLabelItem { Pt = pt, Text = lbl, Color = lineColor });
                            }
                        }
                    }
                }
            }
        }

        private static void DrawPendingContourLabels(Graphics g, List<ContourLabelItem> items, List<PointF> centerPts, bool compact)
        {
            if (items == null || items.Count == 0) return;
            var drawn = new List<PointF>();
            float minDistSq = compact ? (56f * 56f) : (74f * 74f);
            float centerAvoidSq = compact ? (30f * 30f) : (40f * 40f);

            using (var lblFont = new Font("Segoe UI", compact ? 7.2f : 8.1f, FontStyle.Bold))
            using (var lblBg = new SolidBrush(Color.FromArgb(236, 255, 255, 255)))
            {
                for (int i = 0; i < items.Count; i++)
                {
                    var it = items[i];
                    PointF pt = it.Pt;
                    bool clash = false;
                    if (centerPts != null)
                    {
                        for (int k = 0; k < centerPts.Count; k++)
                        {
                            float dx = pt.X - centerPts[k].X;
                            float dy = pt.Y - centerPts[k].Y;
                            if (dx * dx + dy * dy < centerAvoidSq) { clash = true; break; }
                        }
                    }
                    if (clash) continue;

                    for (int j = 0; j < drawn.Count; j++)
                    {
                        float dx = pt.X - drawn[j].X;
                        float dy = pt.Y - drawn[j].Y;
                        if (dx * dx + dy * dy < minDistSq) { clash = true; break; }
                    }
                    if (clash) continue;
                    drawn.Add(pt);

                    SizeF sz = g.MeasureString(it.Text, lblFont);
                    RectangleF box = new RectangleF(pt.X - sz.Width / 2f - 2f, pt.Y - sz.Height / 2f - 0.5f, sz.Width + 4f, sz.Height + 1f);
                    g.FillRectangle(lblBg, box);
                    using (var bPen = new Pen(Color.FromArgb(90, it.Color), 0.7f))
                    using (var fBrush = new SolidBrush(it.Color))
                    {
                        g.DrawRectangle(bPen, box.X, box.Y, box.Width, box.Height);
                        g.DrawString(it.Text, lblFont, fBrush, box.X + 2f, box.Y + 0.5f);
                    }
                }
            }
        }

        private static void AddCrossing(List<PointF> pts, PointF a, double va, PointF b, double vb)
        {
            if ((va > 0.0 && vb <= 0.0) || (va <= 0.0 && vb > 0.0))
            {
                double t = va / (va - vb);
                pts.Add(new PointF(a.X + (float)(t * (b.X - a.X)), a.Y + (float)(t * (b.Y - a.Y))));
            }
        }

        private struct CenterCandidate
        {
            public PointF Pt;
            public double Val;
            public bool IsHigh;
        }

        private static List<PointF> DrawSynopticCentersFromGrid(Graphics g, Rectangle mapRect, double[,] zGrid, bool compact)
        {
            var drawn = new List<PointF>();
            int rows = zGrid.GetLength(0);
            int cols = zGrid.GetLength(1);
            int rad = Math.Max(4, Math.Min(rows, cols) / 10);

            var highs = new List<CenterCandidate>();
            var lows = new List<CenterCandidate>();

            double gMin = double.MaxValue, gMax = double.MinValue;
            for (int r = rad; r < rows - rad; r++)
            {
                for (int c = rad; c < cols - rad; c++)
                {
                    double v = zGrid[r, c];
                    if (double.IsNaN(v)) continue;
                    if (v < gMin) gMin = v;
                    if (v > gMax) gMax = v;

                    bool isLocalMax = true, isLocalMin = true;
                    for (int dr = -rad; dr <= rad && (isLocalMax || isLocalMin); dr++)
                    {
                        for (int dc = -rad; dc <= rad; dc++)
                        {
                            if (dr == 0 && dc == 0) continue;
                            double nv = zGrid[r + dr, c + dc];
                            if (double.IsNaN(nv)) { isLocalMax = false; isLocalMin = false; break; }
                            if (nv > v) isLocalMax = false;
                            if (nv < v) isLocalMin = false;
                        }
                    }

                    if (isLocalMax || isLocalMin)
                    {
                        float x = mapRect.Left + (float)c * mapRect.Width / (cols - 1);
                        float y = mapRect.Bottom - (float)r * mapRect.Height / (rows - 1);
                        var cand = new CenterCandidate { Pt = new PointF(x, y), Val = v, IsHigh = isLocalMax };
                        if (isLocalMax) highs.Add(cand);
                        if (isLocalMin) lows.Add(cand);
                    }
                }
            }

            if (gMax - gMin < 3.0) return drawn;

            highs.Sort((a, b) => b.Val.CompareTo(a.Val));
            lows.Sort((a, b) => a.Val.CompareTo(b.Val));

            float minSepSq = compact ? (75f * 75f) : (120f * 120f);
            int maxPerType = compact ? 1 : 2;

            using (var bigFont = new Font("Segoe UI", compact ? 11.0f : 13.5f, FontStyle.Bold))
            using (var valFont = new Font("Segoe UI", compact ? 7.2f : 8.2f, FontStyle.Bold))
            using (var bgBrush = new SolidBrush(Color.FromArgb(232, 255, 255, 255)))
            using (var hBrush = new SolidBrush(Color.FromArgb(29, 78, 216)))
            using (var hPen = new Pen(Color.FromArgb(140, 29, 78, 216), 1.2f))
            using (var lBrush = new SolidBrush(Color.FromArgb(220, 38, 38)))
            using (var lPen = new Pen(Color.FromArgb(140, 220, 38, 38), 1.2f))
            {
                DrawCenterList(g, highs, maxPerType, minSepSq, drawn, bigFont, valFont, bgBrush, hBrush, hPen, "H", compact);
                DrawCenterList(g, lows, maxPerType, minSepSq, drawn, bigFont, valFont, bgBrush, lBrush, lPen, "L", compact);
            }
            return drawn;
        }

        private static void DrawCenterList(
            Graphics g, List<CenterCandidate> list, int maxCount, float minSepSq, List<PointF> drawn,
            Font bigFont, Font valFont, Brush bgBrush, Brush fgBrush, Pen ringPen, string letter, bool compact)
        {
            int count = 0;
            for (int i = 0; i < list.Count && count < maxCount; i++)
            {
                PointF p = list[i].Pt;
                bool clash = false;
                for (int j = 0; j < drawn.Count; j++)
                {
                    float dx = p.X - drawn[j].X;
                    float dy = p.Y - drawn[j].Y;
                    if (dx * dx + dy * dy < minSepSq) { clash = true; break; }
                }
                if (clash) continue;
                drawn.Add(p);
                count++;

                float r = compact ? 11.5f : 14f;
                g.FillEllipse(bgBrush, p.X - r, p.Y - r, r * 2f, r * 2f);
                g.DrawEllipse(ringPen, p.X - r, p.Y - r, r * 2f, r * 2f);
                SizeF lsz = g.MeasureString(letter, bigFont);
                g.DrawString(letter, bigFont, fgBrush, p.X - lsz.Width / 2f + 0.5f, p.Y - lsz.Height / 2f + 0.5f);

                string vStr = list[i].Val.ToString("0", CultureInfo.InvariantCulture);
                SizeF vsz = g.MeasureString(vStr, valFont);
                RectangleF vBox = new RectangleF(p.X - vsz.Width / 2f - 2f, p.Y + r + 1f, vsz.Width + 4f, vsz.Height);
                g.FillRectangle(bgBrush, vBox);
                g.DrawString(vStr, valFont, fgBrush, vBox.X + 2f, vBox.Y);
            }
        }

        private static void DrawEuropeWindBarbs(
            Graphics g, Rectangle mapRect,
            double?[][] wsField, double?[][] wdField, int ti, bool compact)
        {
            int stepR = compact ? 2 : 1;
            int stepC = compact ? 2 : 1;
            float staffLen = compact ? 13.5f : 17.5f;

            using (var haloPen = new Pen(Color.FromArgb(160, 255, 255, 255), compact ? 2.1f : 2.5f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            using (var barbPen = new Pen(Color.FromArgb(205, 15, 23, 42), compact ? 1.05f : 1.25f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            using (var barbBrush = new SolidBrush(Color.FromArgb(205, 15, 23, 42)))
            {
                for (int r = 1; r < EuropeUpperAirData.GridRows - 1; r += stepR)
                {
                    double lat = EuropeUpperAirData.RowToLat(r);
                    for (int c = 1; c < EuropeUpperAirData.GridCols - 1; c += stepC)
                    {
                        double lon = EuropeUpperAirData.ColToLon(c);
                        double? spd = EuropeUpperAirData.GetGridCell(wsField, r, c, ti);
                        double? dir = EuropeUpperAirData.GetGridCell(wdField, r, c, ti);
                        if (!spd.HasValue || !dir.HasValue) continue;

                        PointF pt = Project(lat, lon, mapRect);
                        DrawWindBarb(g, pt, spd.Value, dir.Value, staffLen, haloPen, barbPen, barbBrush);
                    }
                }
            }
        }

        private static void DrawWindBarb(Graphics g, PointF origin, double speedMs, double dirDeg, float staffLen, Pen haloPen, Pen pen, Brush brush)
        {
            double knots = speedMs * 1.94384;
            int roundedKt = (int)(Math.Round(knots / 5.0) * 5);
            if (roundedKt < 3)
            {
                g.DrawEllipse(haloPen, origin.X - 2.6f, origin.Y - 2.6f, 5.2f, 5.2f);
                g.DrawEllipse(pen, origin.X - 2.6f, origin.Y - 2.6f, 5.2f, 5.2f);
                return;
            }

            double rad = dirDeg * Math.PI / 180.0;
            float ux = (float)Math.Sin(rad);
            float uy = -(float)Math.Cos(rad);
            float px = (float)Math.Cos(rad);
            float py = (float)Math.Sin(rad);
            float sc = staffLen / 20f;

            PointF tip = new PointF(origin.X + ux * staffLen, origin.Y + uy * staffLen);
            g.DrawLine(haloPen, origin, tip);
            g.DrawLine(pen, origin, tip);
            g.FillEllipse(brush, origin.X - 1.5f, origin.Y - 1.5f, 3.0f, 3.0f);

            int rem = roundedKt;
            float pos = staffLen;
            while (rem >= 50 && pos > 4f * sc)
            {
                PointF p1 = new PointF(origin.X + ux * pos, origin.Y + uy * pos);
                PointF p2 = new PointF(origin.X + ux * (pos - 5.2f * sc), origin.Y + uy * (pos - 5.2f * sc));
                PointF pApex = new PointF(p1.X + px * 7.8f * sc, p1.Y + py * 7.8f * sc);
                g.FillPolygon(brush, new PointF[] { p1, p2, pApex });
                rem -= 50;
                pos -= 6.2f * sc;
            }
            while (rem >= 10 && pos > 2.5f * sc)
            {
                PointF pBase = new PointF(origin.X + ux * pos, origin.Y + uy * pos);
                PointF pEnd = new PointF(pBase.X + px * 7.5f * sc + ux * 1.6f * sc, pBase.Y + py * 7.5f * sc + uy * 1.6f * sc);
                g.DrawLine(haloPen, pBase, pEnd);
                g.DrawLine(pen, pBase, pEnd);
                rem -= 10;
                pos -= 3.4f * sc;
            }
            if (rem >= 5 && pos > 1.8f * sc)
            {
                if (roundedKt == 5) pos = staffLen - 3.4f * sc;
                PointF pBase = new PointF(origin.X + ux * pos, origin.Y + uy * pos);
                PointF pEnd = new PointF(pBase.X + px * 4.2f * sc + ux * 0.9f * sc, pBase.Y + py * 4.2f * sc + uy * 0.9f * sc);
                g.DrawLine(haloPen, pBase, pEnd);
                g.DrawLine(pen, pBase, pEnd);
            }
        }

        private static void DrawSmoothLegend(
            Graphics g, int width, int height, Rectangle mapRect,
            int levelHpa, ColorStop[] ramp, double minS, double maxS, bool compact)
        {
            int barY = mapRect.Bottom + (compact ? 20 : 24);
            int barH = compact ? 10 : 12;
            string legendLbl = levelHpa == 850 ? "T850 (°C)" : (levelHpa == 700 ? "RH700 (%)" : "T500 (°C)");
            string unit = levelHpa == 700 ? "%" : "°C";
            double minV = ramp[0].Val;
            double maxV = ramp[ramp.Length - 1].Val;
            double[] ticks = levelHpa == 850
                ? new double[] { -24, -16, -8, 0, 8, 16, 24 }
                : (levelHpa == 700
                    ? new double[] { 0, 30, 50, 70, 85, 100 }
                    : new double[] { -44, -36, -28, -20, -12, -4 });

            using (var lblFont = new Font("Segoe UI", compact ? 7.6f : 8.4f, FontStyle.Bold))
            using (var tickFont = new Font("Segoe UI", compact ? 7.0f : 7.6f))
            using (var textBrush = new SolidBrush(Color.FromArgb(30, 41, 59)))
            using (var mutedBrush = new SolidBrush(Color.FromArgb(71, 85, 105)))
            using (var borderPen = new Pen(Color.FromArgb(148, 163, 184), 1f))
            {
                int lblX = mapRect.Left;
                g.DrawString(legendLbl, lblFont, textBrush, lblX, barY - 1);

                int barX = lblX + (compact ? 62 : 72);
                int barW = compact ? Math.Max(140, mapRect.Right - barX - 108) : Math.Min(330, Math.Max(200, mapRect.Width - 430));

                // Smooth 1px continuous gradient bar
                for (int px = 0; px < barW; px++)
                {
                    double v = minV + (maxV - minV) * px / Math.Max(1, barW - 1);
                    using (var pen = new Pen(SampleRamp(v, ramp), 1f))
                        g.DrawLine(pen, barX + px, barY, barX + px, barY + barH);
                }
                g.DrawRectangle(borderPen, barX, barY, barW, barH);

                // Tick labels
                for (int i = 0; i < ticks.Length; i++)
                {
                    double tv = ticks[i];
                    float tx = barX + (float)((tv - minV) / (maxV - minV) * barW);
                    g.DrawLine(borderPen, tx, barY + barH, tx, barY + barH + 3);
                    string s = tv.ToString("0", CultureInfo.InvariantCulture);
                    SizeF ssz = g.MeasureString(s, tickFont);
                    g.DrawString(s, tickFont, mutedBrush, tx - ssz.Width / 2f, barY + barH + 2);
                }

                // Right-side min..max range
                if (minS < double.MaxValue)
                {
                    string stats = compact
                        ? string.Format(CsCz, "{0:0.0}..{1:0.0} {2}", minS, maxS, unit)
                        : string.Format(CsCz, "Rozsah Evropa: {0:0.0} až {1:0.0} {2}  |  ČR zvýrazněna červeně", minS, maxS, unit);
                    SizeF ssz = g.MeasureString(stats, compact ? tickFont : lblFont);
                    g.DrawString(stats, compact ? tickFont : lblFont, textBrush, mapRect.Right - ssz.Width, barY - 1);
                }
            }
        }
    }

    public class EuropeUpperAirControl : UserControl
    {
        private static readonly CultureInfo CsCz = CultureInfo.GetCultureInfo("cs-CZ");
        private static readonly int[] SynopticLevels = new int[] { 850, 700, 500 };

        private readonly List<CheckBox> _modelChecks = new List<CheckBox>();
        private readonly ComboBox _cmbDays;
        private readonly Button _btnLoad;
        private readonly Button _btnPrev;
        private readonly Button _btnPlay;
        private readonly Button _btnNext;
        private readonly CheckBox _chkStep3h;
        private readonly TrackBar _trkTime;
        private readonly Label _lblStep;
        private readonly Label _lblCursor;
        private readonly Panel _scrollPanel;
        private readonly System.Windows.Forms.Timer _playTimer;

        private readonly Func<Tuple<string, int, string>> _getQueryContext;
        private readonly Action<string> _log;

        private readonly Dictionary<string, EuropeUpperAirData> _modelCache = new Dictionary<string, EuropeUpperAirData>(StringComparer.OrdinalIgnoreCase);
        private readonly List<string> _activeModelIds = new List<string>();
        private readonly List<string> _masterTimes = new List<string>();
        private readonly List<string> _stepIsos = new List<string>();
        private readonly List<Bitmap> _activeBitmaps = new List<Bitmap>();

        private CancellationTokenSource _cts;
        private int _renderGen;
        private bool _suppressUi;

        public bool HasData { get { return _modelCache.Count > 0; } }

        public EuropeUpperAirControl(Func<Tuple<string, int, string>> getQueryContext, Action<string> log)
        {
            _getQueryContext = getQueryContext;
            _log = log;
            Dock = DockStyle.Fill;
            BackColor = Color.FromArgb(241, 245, 249);

            // Top bar (2 compact rows: multi-model checkboxes + master timeline & cursor readout)
            var topBar = new Panel
            {
                Dock = DockStyle.Top,
                Height = 82,
                BackColor = Color.White,
                Padding = new Padding(10, 5, 10, 4)
            };

            var lblMod = new Label
            {
                Text = "Modely (srovnání vedle sebe):",
                Location = new Point(10, 11),
                AutoSize = true,
                Font = new Font("Segoe UI", 8.6f, FontStyle.Bold),
                ForeColor = Color.FromArgb(30, 41, 59)
            };
            topBar.Controls.Add(lblMod);

            int cx = 194;
            for (int i = 0; i < EuropeUpperAirService.SupportedEuropeModels.Length; i++)
            {
                var m = EuropeUpperAirService.SupportedEuropeModels[i];
                string shortLbl = m.Id == "ecmwf_ifs025" ? "ECMWF"
                    : (m.Id == "gfs_global" ? "GFS"
                    : (m.Id == "icon_eu" ? "ICON-EU"
                    : (m.Id == "gem_global" ? "GEM" : "ARPEGE")));
                var chk = new CheckBox
                {
                    Text = shortLbl,
                    Tag = m.Id,
                    Checked = (i == 0),
                    Location = new Point(cx, 9),
                    AutoSize = true,
                    Font = new Font("Segoe UI", 8.6f, FontStyle.Bold),
                    ForeColor = EuropeUpperAirService.GetModelAccentColor(m.Id),
                    Cursor = Cursors.Hand
                };
                chk.CheckedChanged += async (s, e) =>
                {
                    if (_suppressUi) return;
                    if (GetCheckedModelIds().Count == 0)
                    {
                        _suppressUi = true;
                        chk.Checked = true;
                        _suppressUi = false;
                        return;
                    }
                    if (HasData)
                        await LoadEuropeAsync();
                };
                _modelChecks.Add(chk);
                topBar.Controls.Add(chk);
                cx += (shortLbl.Length >= 6 ? 78 : 66);
            }

            var lblDays = new Label
            {
                Text = "Horizont:",
                Location = new Point(cx + 8, 11),
                AutoSize = true,
                Font = new Font("Segoe UI", 8.6f, FontStyle.Bold)
            };
            _cmbDays = new ComboBox
            {
                Location = new Point(cx + 68, 7),
                Width = 72,
                DropDownStyle = ComboBoxStyle.DropDownList
            };
            _cmbDays.Items.AddRange(new object[] { "3 dny", "5 dnů", "7 dnů", "10 dnů" });
            _cmbDays.SelectedIndex = 1;

            _btnLoad = new Button
            {
                Text = "⟳ Načíst Evropu",
                Location = new Point(cx + 148, 6),
                Size = new Size(126, 27),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(37, 99, 235),
                ForeColor = Color.White,
                Font = new Font("Segoe UI", 8.5f, FontStyle.Bold),
                Cursor = Cursors.Hand
            };
            _btnLoad.FlatAppearance.BorderSize = 0;
            _btnLoad.Click += async (s, e) => await LoadEuropeAsync();

            _chkStep3h = new CheckBox
            {
                Text = "Krok 3 h",
                Checked = true,
                Location = new Point(cx + 282, 10),
                AutoSize = true,
                Font = new Font("Segoe UI", 8.4f, FontStyle.Bold),
                Cursor = Cursors.Hand
            };
            _chkStep3h.CheckedChanged += (s, e) => { RebuildMasterSteps(); RenderCurrentStepAsync(); };

            // Row 2: master synchronized timeline + cursor readout
            _btnPrev = new Button
            {
                Text = "◀",
                Location = new Point(10, 44),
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
                Location = new Point(44, 44),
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
                Location = new Point(128, 44),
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
                Location = new Point(164, 42),
                AutoSize = false,
                Size = new Size(250, 28),
                Minimum = 0,
                Maximum = 0,
                TickStyle = TickStyle.None,
                Enabled = false
            };
            _trkTime.ValueChanged += (s, e) =>
            {
                if (!_suppressUi) RenderCurrentStepAsync();
            };

            _lblStep = new Label
            {
                Text = "Zaškrtněte 1 nebo více modelů a klikněte na „Načíst Evropu“ (850 / 700 / 500 hPa).",
                Location = new Point(422, 49),
                AutoSize = true,
                Font = new Font("Segoe UI", 8.5f, FontStyle.Bold),
                ForeColor = Color.FromArgb(37, 99, 235)
            };

            _lblCursor = new Label
            {
                Text = "",
                Location = new Point(775, 49),
                AutoSize = true,
                Font = new Font("Segoe UI", 8.2f),
                ForeColor = Color.FromArgb(51, 65, 85)
            };

            topBar.Controls.AddRange(new Control[]
            {
                lblDays, _cmbDays, _btnLoad, _chkStep3h,
                _btnPrev, _btnPlay, _btnNext, _trkTime, _lblStep, _lblCursor
            });

            _playTimer = new System.Windows.Forms.Timer { Interval = 950 };
            _playTimer.Tick += (s, e) => AdvanceStep();

            _scrollPanel = new Panel
            {
                Dock = DockStyle.Fill,
                AutoScroll = true,
                BackColor = Color.FromArgb(241, 245, 249),
                Padding = new Padding(10)
            };

            Controls.Add(_scrollPanel);
            Controls.Add(topBar);
        }

        private List<string> GetCheckedModelIds()
        {
            var list = new List<string>();
            for (int i = 0; i < _modelChecks.Count; i++)
            {
                if (_modelChecks[i].Checked)
                {
                    string id = _modelChecks[i].Tag as string;
                    if (!string.IsNullOrEmpty(id)) list.Add(id);
                }
            }
            return list;
        }

        public void SelectModelsIfSupported(IEnumerable<string> modelIds)
        {
            if (modelIds == null) return;
            var supported = new List<string>();
            foreach (var raw in modelIds)
            {
                if (EuropeUpperAirService.IsSupportedEuropeModel(raw) && !supported.Contains(raw))
                    supported.Add(raw);
            }
            if (supported.Count == 0) return;

            _suppressUi = true;
            try
            {
                for (int i = 0; i < _modelChecks.Count; i++)
                {
                    string id = _modelChecks[i].Tag as string;
                    bool check = false;
                    for (int j = 0; j < Math.Min(3, supported.Count); j++)
                    {
                        if (string.Equals(id, supported[j], StringComparison.OrdinalIgnoreCase))
                        {
                            check = true;
                            break;
                        }
                    }
                    _modelChecks[i].Checked = check;
                }
            }
            finally
            {
                _suppressUi = false;
            }
        }

        public void SelectModelIfSupported(string modelId)
        {
            string resolved = EuropeUpperAirService.ResolveEuropeModelId(modelId);
            SelectModelsIfSupported(new string[] { resolved });
        }

        public async Task LoadEuropeAsync(string preferredModelId = null, int? preferredDays = null, IEnumerable<string> preferredModelIds = null)
        {
            if (IsDisposed || Disposing) return;

            StopPlay();
            if (preferredModelIds != null)
                SelectModelsIfSupported(preferredModelIds);
            else if (!string.IsNullOrEmpty(preferredModelId))
                SelectModelIfSupported(preferredModelId);

            if (preferredDays.HasValue)
            {
                _suppressUi = true;
                try
                {
                    if (preferredDays.Value <= 3) _cmbDays.SelectedIndex = 0;
                    else if (preferredDays.Value <= 5) _cmbDays.SelectedIndex = 1;
                    else if (preferredDays.Value <= 7) _cmbDays.SelectedIndex = 2;
                    else _cmbDays.SelectedIndex = 3;
                }
                finally
                {
                    _suppressUi = false;
                }
            }

            var selectedIds = GetCheckedModelIds();
            if (selectedIds.Count == 0) selectedIds.Add("ecmwf_ifs025");

            CancelCurrent();
            var myCts = new CancellationTokenSource();
            _cts = myCts;
            var ct = myCts.Token;

            int days = _cmbDays.SelectedIndex == 0 ? 3 : (_cmbDays.SelectedIndex == 2 ? 7 : (_cmbDays.SelectedIndex == 3 ? 10 : 5));
            string customOm = null;
            if (_getQueryContext != null)
            {
                var ctx = _getQueryContext();
                if (ctx != null) customOm = ctx.Item3;
            }

            // Determine which models need fetching (reuse already-fetched models with sufficient horizon!)
            var toFetch = new List<string>();
            for (int i = 0; i < selectedIds.Count; i++)
            {
                string id = selectedIds[i];
                int maxModelDays = (id == "icon_eu" || id == "meteofrance_arpege_europe") ? 5 : 10;
                int neededDays = Math.Min(days, maxModelDays);
                EuropeUpperAirData cached;
                if (!_modelCache.TryGetValue(id, out cached) || cached == null || cached.ForecastDays < neededDays)
                    toFetch.Add(id);
            }

            _btnLoad.Enabled = false;
            if (toFetch.Count > 0)
            {
                var names = new List<string>();
                for (int i = 0; i < toFetch.Count; i++)
                    names.Add(EuropeUpperAirService.GetDisplayNameForId(toFetch[i]));
                _lblStep.Text = "Stahuji Evropu: " + string.Join(", ", names) + "...";
                _lblStep.ForeColor = Color.FromArgb(37, 99, 235);
            }

            try
            {
                if (toFetch.Count > 0)
                {
                    var tasks = new List<Task<EuropeUpperAirData>>();
                    for (int i = 0; i < toFetch.Count; i++)
                        tasks.Add(EuropeUpperAirService.FetchAsync(toFetch[i], days, customOm, _log, ct));

                    var results = await Task.WhenAll(tasks);
                    if (ct.IsCancellationRequested || _cts != myCts || IsDisposed || Disposing)
                        return;

                    for (int i = 0; i < results.Length; i++)
                    {
                        if (results[i] != null)
                            _modelCache[results[i].ModelId] = results[i];
                    }
                }

                if (ct.IsCancellationRequested || _cts != myCts || IsDisposed || Disposing)
                    return;

                _activeModelIds.Clear();
                for (int i = 0; i < selectedIds.Count; i++)
                {
                    if (_modelCache.ContainsKey(selectedIds[i]))
                        _activeModelIds.Add(selectedIds[i]);
                }

                RebuildMasterSteps();
                RenderCurrentStepAsync();
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                if (!IsDisposed && !Disposing)
                {
                    _lblStep.Text = "Chyba stažení Evropy: " + ex.Message;
                    _lblStep.ForeColor = Color.FromArgb(185, 28, 28);
                }
            }
            finally
            {
                if (!IsDisposed && !Disposing)
                    _btnLoad.Enabled = true;
            }
        }

        private void RebuildMasterSteps()
        {
            string prevIso = (_stepIsos.Count > 0 && _trkTime.Value >= 0 && _trkTime.Value < _stepIsos.Count)
                ? _stepIsos[_trkTime.Value]
                : null;

            _masterTimes.Clear();
            _stepIsos.Clear();

            var unionSet = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < _activeModelIds.Count; i++)
            {
                EuropeUpperAirData d;
                if (!_modelCache.TryGetValue(_activeModelIds[i], out d) || d == null || d.Times == null) continue;
                for (int t = 0; t < d.Times.Count; t++)
                {
                    if (!string.IsNullOrEmpty(d.Times[t]) && unionSet.Add(d.Times[t]))
                        _masterTimes.Add(d.Times[t]);
                }
            }
            _masterTimes.Sort(StringComparer.Ordinal);

            if (_masterTimes.Count == 0)
            {
                _trkTime.Enabled = false;
                _btnPlay.Enabled = false;
                _btnPrev.Enabled = false;
                _btnNext.Enabled = false;
                return;
            }

            bool step3h = _chkStep3h.Checked;
            for (int i = 0; i < _masterTimes.Count; i++)
            {
                if (!step3h)
                {
                    _stepIsos.Add(_masterTimes[i]);
                }
                else
                {
                    DateTime dt;
                    if (DateTime.TryParse(_masterTimes[i], CultureInfo.InvariantCulture, DateTimeStyles.None, out dt))
                    {
                        if (dt.Hour % 3 == 0) _stepIsos.Add(_masterTimes[i]);
                    }
                    else if (i % 3 == 0)
                    {
                        _stepIsos.Add(_masterTimes[i]);
                    }
                }
            }
            if (_stepIsos.Count == 0) _stepIsos.Add(_masterTimes[0]);

            int bestIdx = 0;
            if (!string.IsNullOrEmpty(prevIso))
            {
                int found = _stepIsos.IndexOf(prevIso);
                if (found >= 0) bestIdx = found;
            }
            if (bestIdx == 0 && string.IsNullOrEmpty(prevIso))
            {
                DateTime now = DateTime.Now;
                double bestDiff = double.MaxValue;
                for (int k = 0; k < _stepIsos.Count; k++)
                {
                    DateTime dt;
                    if (DateTime.TryParse(_stepIsos[k], CultureInfo.InvariantCulture, DateTimeStyles.None, out dt))
                    {
                        double diff = Math.Abs((dt - now).TotalHours);
                        if (diff < bestDiff) { bestDiff = diff; bestIdx = k; }
                    }
                }
            }

            _suppressUi = true;
            try
            {
                _trkTime.Minimum = 0;
                _trkTime.Maximum = Math.Max(0, _stepIsos.Count - 1);
                _trkTime.Value = Math.Max(0, Math.Min(_stepIsos.Count - 1, bestIdx));
                bool canStep = _stepIsos.Count > 1;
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

        private string GetActiveStepIso()
        {
            if (_stepIsos.Count == 0) return null;
            int k = Math.Max(0, Math.Min(_stepIsos.Count - 1, _trkTime.Value));
            return _stepIsos[k];
        }

        private class RenderedCell
        {
            public EuropeUpperAirData Data;
            public int LevelHpa;
            public int TimeIdx;
            public Bitmap Image;
            public bool Compact;
        }

        private async void RenderCurrentStepAsync()
        {
            try
            {
                string targetIso = GetActiveStepIso();
                if (string.IsNullOrEmpty(targetIso) || _activeModelIds.Count == 0 || IsDisposed || Disposing)
                    return;

                int myGen = ++_renderGen;
                var modelsSnapshot = new List<EuropeUpperAirData>();
                for (int i = 0; i < _activeModelIds.Count; i++)
                {
                    EuropeUpperAirData d;
                    if (_modelCache.TryGetValue(_activeModelIds[i], out d) && d != null)
                        modelsSnapshot.Add(d);
                }
                if (modelsSnapshot.Count == 0) return;

                int modelCount = modelsSnapshot.Count;
                bool multi = modelCount > 1;
                int availW = Math.Max(820, _scrollPanel.ClientSize.Width - 36);

                // Compute clean conformal bitmap dimensions matching viewport
                int bmpW, bmpH;
                if (!multi)
                {
                    bmpW = Math.Min(1040, Math.Max(820, availW));
                    bmpH = (int)Math.Round((bmpW - 64) / EuropeUpperAirRenderer.ConformalAspect) + 108;
                }
                else
                {
                    int cols = Math.Min(modelCount, 3);
                    int perCard = (availW - (cols - 1) * 12) / cols;
                    bmpW = Math.Max(460, Math.Min(640, perCard));
                    bmpH = (int)Math.Round((bmpW - 50) / EuropeUpperAirRenderer.ConformalAspect) + 92;
                }

                string ts = targetIso.Replace("T", " ");
                DateTime dt;
                if (DateTime.TryParse(targetIso, CultureInfo.InvariantCulture, DateTimeStyles.None, out dt))
                    ts = dt.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture);

                if (!multi)
                {
                    string rp = !string.IsNullOrEmpty(modelsSnapshot[0].ModelRunLabel) ? (" [" + modelsSnapshot[0].ModelRunLabel + "]") : "";
                    _lblStep.Text = string.Format(CultureInfo.InvariantCulture, "Krok: {0} ({1}/{2})  |  {3}{4}",
                        ts, _trkTime.Value + 1, _stepIsos.Count, modelsSnapshot[0].ModelDisplayName, rp);
                }
                else
                {
                    _lblStep.Text = string.Format(CultureInfo.InvariantCulture, "Krok: {0} ({1}/{2})  |  Srovnání {3} modelů vedle sebe",
                        ts, _trkTime.Value + 1, _stepIsos.Count, modelCount);
                }
                _lblStep.ForeColor = Color.FromArgb(6, 95, 70);

                var cells = await Task.Run(() =>
                {
                    var list = new List<RenderedCell>(SynopticLevels.Length * modelsSnapshot.Count);
                    for (int li = 0; li < SynopticLevels.Length; li++)
                    {
                        int lvl = SynopticLevels[li];
                        for (int mi = 0; mi < modelsSnapshot.Count; mi++)
                        {
                            var md = modelsSnapshot[mi];
                            int ti = md.GetTimeIndexForIso(targetIso);
                            Bitmap b = ti >= 0
                                ? EuropeUpperAirRenderer.RenderLevelMap(md, lvl, ti, bmpW, bmpH, multi)
                                : EuropeUpperAirRenderer.RenderUnavailableCard(md.ModelDisplayName, md.ModelRunLabel, lvl, targetIso, bmpW, bmpH);
                            list.Add(new RenderedCell
                            {
                                Data = md,
                                LevelHpa = lvl,
                                TimeIdx = ti,
                                Image = b,
                                Compact = multi
                            });
                        }
                    }
                    return list;
                });

                if (IsDisposed || Disposing || myGen != _renderGen)
                {
                    for (int i = 0; i < cells.Count; i++)
                        try { if (cells[i].Image != null) cells[i].Image.Dispose(); } catch { }
                    return;
                }

                ApplyRenderedGrid(cells, modelsSnapshot.Count, bmpW, bmpH, targetIso);
            }
            catch (Exception ex)
            {
                AppLogger.Error("EuropeUpperAirControl.RenderCurrentStepAsync: " + ex.Message);
            }
        }

        private void ApplyRenderedGrid(List<RenderedCell> cells, int modelCount, int bmpW, int bmpH, string targetIso)
        {
            Point savedScroll = _scrollPanel.AutoScrollPosition;
            _scrollPanel.SuspendLayout();
            try
            {
                // Detach old controls & dispose old bitmaps safely
                var oldBitmaps = new List<Bitmap>(_activeBitmaps);
                _activeBitmaps.Clear();

                while (_scrollPanel.Controls.Count > 0)
                {
                    Control c = _scrollPanel.Controls[0];
                    _scrollPanel.Controls.RemoveAt(0);
                    DetachPictureBoxes(c);
                    try { c.Dispose(); } catch { }
                }

                for (int i = 0; i < oldBitmaps.Count; i++)
                    try { oldBitmaps[i].Dispose(); } catch { }

                bool multi = modelCount > 1;
                int yCursor = 8;
                int gap = 12;

                for (int li = 0; li < SynopticLevels.Length; li++)
                {
                    int lvl = SynopticLevels[li];
                    string levelBanner = lvl == 850
                        ? "1. Hladina 850 hPa — Geopotenciál (gpdm) + Teplota (°C) + Vítr (Evropa)"
                        : (lvl == 700
                            ? "2. Hladina 700 hPa — Relativní vlhkost (%) + Geopotenciál (gpdm) + Vítr (Evropa)"
                            : "3. Hladina 500 hPa — Geopotenciál (gpdm) + Teplota (°C) + Vítr (Evropa)");

                    int rowTotalW = multi ? (modelCount * bmpW + (modelCount - 1) * gap) : bmpW;

                    var hdrLbl = new Label
                    {
                        Text = "  " + levelBanner + "   (kliknutím na libovolnou mapu otevřete velký detail)",
                        Location = new Point(10, yCursor),
                        Size = new Size(Math.Max(680, rowTotalW), 26),
                        BackColor = Color.FromArgb(30, 41, 59),
                        ForeColor = Color.White,
                        Font = new Font("Segoe UI", 8.8f, FontStyle.Bold),
                        TextAlign = ContentAlignment.MiddleLeft
                    };
                    _scrollPanel.Controls.Add(hdrLbl);
                    yCursor += 30;

                    for (int mi = 0; mi < modelCount; mi++)
                    {
                        var cell = cells[li * modelCount + mi];
                        _activeBitmaps.Add(cell.Image);

                        var card = new Panel
                        {
                            Location = new Point(10 + mi * (bmpW + gap), yCursor),
                            Size = new Size(bmpW, bmpH),
                            BackColor = Color.White,
                            BorderStyle = BorderStyle.FixedSingle
                        };

                        var pic = new PictureBox
                        {
                            Dock = DockStyle.Fill,
                            Image = cell.Image,
                            SizeMode = PictureBoxSizeMode.Zoom,
                            BackColor = Color.FromArgb(248, 250, 252),
                            Cursor = Cursors.Hand
                        };

                        var cellRef = cell;
                        string isoRef = targetIso;
                        pic.MouseMove += (s, e) => OnMapMouseMove(pic, cellRef, e.Location);
                        pic.MouseLeave += (s, e) => _lblCursor.Text = "";
                        pic.Click += (s, e) => ShowHighResZoomModal(cellRef, isoRef);

                        card.Controls.Add(pic);
                        _scrollPanel.Controls.Add(card);
                    }

                    yCursor += bmpH + 16;
                }
            }
            finally
            {
                _scrollPanel.ResumeLayout(true);
                _scrollPanel.AutoScrollPosition = new Point(-savedScroll.X, -savedScroll.Y);
            }
        }

        private static void DetachPictureBoxes(Control root)
        {
            if (root == null) return;
            var pb = root as PictureBox;
            if (pb != null) pb.Image = null;
            for (int i = 0; i < root.Controls.Count; i++)
                DetachPictureBoxes(root.Controls[i]);
        }

        private void OnMapMouseMove(PictureBox pic, RenderedCell cell, Point mousePt)
        {
            if (cell == null || cell.Data == null || cell.TimeIdx < 0 || pic.Image == null)
            {
                _lblCursor.Text = "";
                return;
            }

            int imgW = pic.Image.Width;
            int imgH = pic.Image.Height;
            float scale = Math.Min((float)pic.ClientSize.Width / imgW, (float)pic.ClientSize.Height / imgH);
            float dispW = imgW * scale;
            float dispH = imgH * scale;
            float offX = (pic.ClientSize.Width - dispW) / 2f;
            float offY = (pic.ClientSize.Height - dispH) / 2f;

            Point bmpPt = new Point((int)Math.Round((mousePt.X - offX) / scale), (int)Math.Round((mousePt.Y - offY) / scale));
            Rectangle mapRect = EuropeUpperAirRenderer.GetMapRect(imgW, imgH, cell.Compact);
            double lat, lon;
            if (!EuropeUpperAirRenderer.ScreenToLatLon(bmpPt, mapRect, out lat, out lon))
            {
                _lblCursor.Text = "";
                return;
            }

            var d = cell.Data;
            int ti = cell.TimeIdx;
            int lvl = cell.LevelHpa;
            double?[][] sc = lvl == 850 ? d.T850 : (lvl == 700 ? d.Rh700 : d.T500);
            double?[][] zf = lvl == 850 ? d.Z850 : (lvl == 700 ? d.Z700 : d.Z500);
            double?[][] ws = lvl == 850 ? d.Ws850 : (lvl == 700 ? d.Ws700 : d.Ws500);
            double?[][] wd = lvl == 850 ? d.Wd850 : (lvl == 700 ? d.Wd700 : d.Wd500);

            double? vSc = d.SampleBicubic(sc, lat, lon, ti);
            if (lvl == 700 && vSc.HasValue) vSc = Math.Max(0.0, Math.Min(100.0, vSc.Value));
            double? vZ = d.SampleBicubic(zf, lat, lon, ti);
            double? vWs = d.SampleBilinear(ws, lat, lon, ti);
            double? vWd = d.SampleBilinear(wd, lat, lon, ti);

            string scLbl = lvl == 700 ? "RH" : "T";
            string scUnit = lvl == 700 ? "%" : "°C";
            string lonStr = lon < 0 ? ((-lon).ToString("0.0", CsCz) + "°W") : (lon.ToString("0.0", CsCz) + "°E");
            _lblCursor.Text = string.Format(
                CsCz,
                "{0} {1} hPa ({2:0.0}°N, {3}): {4}={5} {6} | Z={7} gpdm | Vítr={8}",
                d.ModelDisplayName.Split(' ')[0], lvl, lat, lonStr, scLbl,
                vSc.HasValue ? vSc.Value.ToString("0.0", CsCz) : "—", scUnit,
                vZ.HasValue ? vZ.Value.ToString("0.0", CsCz) : "—",
                vWs.HasValue ? (vWs.Value.ToString("0.0", CsCz) + " m/s" + (vWd.HasValue ? " " + CzechData.FormatWindDirectionCardinal(vWd.Value) : "")) : "—");
        }

        private void ShowHighResZoomModal(RenderedCell cell, string targetIso)
        {
            if (cell == null || cell.Data == null || cell.TimeIdx < 0) return;
            Bitmap hiRes = EuropeUpperAirRenderer.RenderLevelMap(cell.Data, cell.LevelHpa, cell.TimeIdx, 1140, 780, false);
            try
            {
                using (var dlg = new Form())
                {
                    string runPart = !string.IsNullOrEmpty(cell.Data.ModelRunLabel) ? (" [" + cell.Data.ModelRunLabel + "]") : "";
                    dlg.Text = string.Format(CultureInfo.InvariantCulture, "Výšková analýza Evropy — {0}{1} — {2} hPa ({3})",
                        cell.Data.ModelDisplayName, runPart, cell.LevelHpa, (targetIso ?? "").Replace("T", " "));
                    dlg.Size = new Size(1180, 830);
                    dlg.StartPosition = FormStartPosition.CenterParent;
                    dlg.BackColor = Color.White;
                    var pb = new PictureBox
                    {
                        Dock = DockStyle.Fill,
                        Image = hiRes,
                        SizeMode = PictureBoxSizeMode.Zoom,
                        BackColor = Color.FromArgb(248, 250, 252)
                    };
                    dlg.Controls.Add(pb);
                    dlg.ShowDialog(FindForm());
                }
            }
            finally
            {
                try { hiRes.Dispose(); } catch { }
            }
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

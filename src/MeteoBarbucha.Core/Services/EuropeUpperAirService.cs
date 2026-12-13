using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MeteoBarbucha.Core.Infrastructure;
using MeteoBarbucha.Core.Models;

namespace MeteoBarbucha.Core.Services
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
                    if (DateTime.TryParse(Times[i], CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime dt))
                        _parsedTimes[i] = dt;
                    else
                        _parsedTimes[i] = DateTime.MinValue;
                }
            }

            if (_timeLookup.TryGetValue(iso, out int exactIdx))
                return exactIdx;

            if (!DateTime.TryParse(iso, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime target))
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

            bool ok = true;
            double rVal0 = EvalCatmullRow(slice, ClampRow(r0 - 1), c0, tx, ref ok);
            double rVal1 = EvalCatmullRow(slice, ClampRow(r0), c0, tx, ref ok);
            double rVal2 = EvalCatmullRow(slice, ClampRow(r0 + 1), c0, tx, ref ok);
            double rVal3 = EvalCatmullRow(slice, ClampRow(r0 + 2), c0, tx, ref ok);

            if (ok)
                return CatmullRom(rVal0, rVal1, rVal2, rVal3, ty);

            return SampleBilinearSlice(slice, r0, c0, tx, ty);
        }

        private static int ClampRow(int r) => r < 0 ? 0 : (r >= GridRows ? GridRows - 1 : r);
        private static int ClampCol(int c) => c < 0 ? 0 : (c >= GridCols ? GridCols - 1 : c);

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
        private static readonly HttpClient _http = HttpNetworkHelper.CreateHttpClient(TimeSpan.FromSeconds(45));

        public static readonly WeatherModelInfo[] SupportedEuropeModels = new WeatherModelInfo[]
        {
            new WeatherModelInfo { Id = ModelIds.EcmwfIfs, DisplayName = "ECMWF IFS 0.25°", Provider = "ECMWF" },
            new WeatherModelInfo { Id = ModelIds.GfsGlobal, DisplayName = "GFS Global", Provider = "NOAA" },
            new WeatherModelInfo { Id = ModelIds.IconEu, DisplayName = "ICON-EU (DWD)", Provider = "DWD" },
            new WeatherModelInfo { Id = ModelIds.GemGlobal, DisplayName = "GEM Global", Provider = "CMC" },
            new WeatherModelInfo { Id = ModelIds.ArpegeEurope, DisplayName = "ARPEGE Europe", Provider = "Météo-France" }
        };

        public static RgbaColor GetModelAccentColor(string modelId)
        {
            if (string.Equals(modelId, ModelIds.EcmwfIfs, StringComparison.OrdinalIgnoreCase))
                return RgbaColor.FromArgb(37, 99, 235);    // royal blue
            if (string.Equals(modelId, ModelIds.GfsGlobal, StringComparison.OrdinalIgnoreCase))
                return RgbaColor.FromArgb(220, 38, 38);    // crimson
            if (string.Equals(modelId, ModelIds.IconEu, StringComparison.OrdinalIgnoreCase))
                return RgbaColor.FromArgb(5, 150, 105);    // emerald
            if (string.Equals(modelId, ModelIds.GemGlobal, StringComparison.OrdinalIgnoreCase))
                return RgbaColor.FromArgb(124, 58, 237);   // violet
            if (string.Equals(modelId, ModelIds.ArpegeEurope, StringComparison.OrdinalIgnoreCase))
                return RgbaColor.FromArgb(217, 119, 6);    // amber
            return RgbaColor.FromArgb(30, 41, 59);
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
            return ModelIds.EcmwfIfs;
        }

        public static string GetDisplayNameForId(string modelId)
        {
            foreach (var m in SupportedEuropeModels)
                if (string.Equals(m.Id, modelId, StringComparison.OrdinalIgnoreCase))
                    return m.DisplayName;
            return modelId ?? "ECMWF IFS 0.25°";
        }

        public static Task<EuropeUpperAirData> FetchEuropeAsync(
            string modelId,
            CancellationToken ct = default,
            int forecastDays = 5,
            string openMeteoCustomKeyOrUrl = null,
            Action<string> log = null)
        {
            return FetchAsync(modelId, forecastDays, openMeteoCustomKeyOrUrl, log, ct);
        }

        public static async Task<EuropeUpperAirData> FetchAsync(
            string modelId,
            int forecastDays,
            string openMeteoCustomKeyOrUrl,
            Action<string> log,
            CancellationToken ct)
        {
            string apiModel = ResolveEuropeModelId(modelId);
            int maxDays = (apiModel == ModelIds.IconEu || apiModel == ModelIds.ArpegeEurope) ? 5 : 10;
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
                log?.Invoke("Výšková analýza Evropy (" + GetDisplayNameForId(apiModel) + ") načtena z 12h mezipaměti.");
            }
            else
            {
                log?.Invoke("Stahuji výškovou analýzu Evropy 850/700/500 hPa (" + GetDisplayNameForId(apiModel) + ", " + totalPts + " bodů × 12 proměnných)...");
                try
                {
                    using (var resp = await _http.GetAsync(url, ct).ConfigureAwait(false))
                    {
                        if ((int)resp.StatusCode == 429)
                            throw new Exception("Open-Meteo limit dotazů (HTTP 429) — zkuste znovu za 30 s.");
                        resp.EnsureSuccessStatusCode();
                        json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                    }
                    DiskCache.Put(url, json);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    json = DiskCache.TryGetStale(url, out _);
                    if (string.IsNullOrEmpty(json))
                        throw new Exception("Výšková analýza Evropy selhala: " + HttpNetworkHelper.FormatDetailedError(ex), ex);
                }
            }

            string runLabel = await TryFetchShortRunLabelAsync(apiModel, ct).ConfigureAwait(false);

            using var doc = JsonDocument.Parse(json);
            var items = new List<JsonElement>();
            if (doc.RootElement.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement el in doc.RootElement.EnumerateArray())
                    items.Add(el);
            }
            else
            {
                items.Add(doc.RootElement);
            }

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

            for (int i = 0; i < Math.Min(items.Count, totalPts); i++)
            {
                if (!HttpNetworkHelper.TryGetProperty(items[i], "hourly", out JsonElement h)) continue;

                if (res.Times.Count == 0 && HttpNetworkHelper.TryGetProperty(h, "time", out JsonElement tArr) && tArr.ValueKind == JsonValueKind.Array)
                {
                    foreach (JsonElement t in tArr.EnumerateArray())
                        res.Times.Add(t.GetString());
                }

                res.T850[i] = HttpNetworkHelper.ReadDoubleArray(h, "temperature_850hPa", apiModel, true, 1.0);
                res.Z850[i] = HttpNetworkHelper.ReadDoubleArray(h, "geopotential_height_850hPa", apiModel, true, 0.1); // gpdm
                res.Ws850[i] = HttpNetworkHelper.ReadDoubleArray(h, "wind_speed_850hPa", apiModel, true, 1.0 / 3.6);  // m/s
                res.Wd850[i] = HttpNetworkHelper.ReadDoubleArray(h, "wind_direction_850hPa", apiModel, true, 1.0);

                res.Rh700[i] = HttpNetworkHelper.ReadDoubleArray(h, "relative_humidity_700hPa", apiModel, true, 1.0);
                res.Z700[i] = HttpNetworkHelper.ReadDoubleArray(h, "geopotential_height_700hPa", apiModel, true, 0.1);
                res.Ws700[i] = HttpNetworkHelper.ReadDoubleArray(h, "wind_speed_700hPa", apiModel, true, 1.0 / 3.6);
                res.Wd700[i] = HttpNetworkHelper.ReadDoubleArray(h, "wind_direction_700hPa", apiModel, true, 1.0);

                res.T500[i] = HttpNetworkHelper.ReadDoubleArray(h, "temperature_500hPa", apiModel, true, 1.0);
                res.Z500[i] = HttpNetworkHelper.ReadDoubleArray(h, "geopotential_height_500hPa", apiModel, true, 0.1);
                res.Ws500[i] = HttpNetworkHelper.ReadDoubleArray(h, "wind_speed_500hPa", apiModel, true, 1.0 / 3.6);
                res.Wd500[i] = HttpNetworkHelper.ReadDoubleArray(h, "wind_direction_500hPa", apiModel, true, 1.0);
            }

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
                        metaJson = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                        DiskCache.Put(metaUrl, metaJson);
                    }
                }
                using var doc = JsonDocument.Parse(metaJson);
                long? unixSec = HttpNetworkHelper.GetNullableInt64(doc.RootElement, "last_run_initialisation_time");
                if (unixSec.HasValue)
                {
                    DateTime utc = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(unixSec.Value);
                    return utc.ToString("dd.MM. HH'Z'", CultureInfo.InvariantCulture);
                }
            }
            catch { }
            return null;
        }
    }
}

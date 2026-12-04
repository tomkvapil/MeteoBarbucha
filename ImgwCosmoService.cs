using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace MeteoSrazky
{
    /// <summary>
    /// Downloads and decodes Polish IMGW-PIB COSMO 2k8 GRIB1 open-data forecasts directly in C#.
    /// Supports sparse 6-hour step (recommended) or full 1-hour step, deletes raw GRIB1 files immediately
    /// after decoding, and caches only compact decoded Czechia grid values (~40 KB) in DiskCache.
    /// </summary>
    public static class ImgwCosmoService
    {
        public const string ModelId = "imgw_cosmo_pl";
        private static readonly HttpClient _http = CreateClient();

        private class ImgwFileEntry
        {
            public string FileName;
            public string Url;
            public DateTime RunUtc;
            public DateTime ValidLocal;
            public int LeadHours;
        }

        private class DecodedStepPayload
        {
            public DateTime ValidLocal;
            public int LeadHours;
            public double?[] RegVals;
            public double?[] GridVals;
            public double?[] GridDirs;
        }

        private static HttpClient CreateClient()
        {
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12 | SecurityProtocolType.Tls11 | SecurityProtocolType.Tls;
            var c = new HttpClient { Timeout = TimeSpan.FromSeconds(120) };
            c.DefaultRequestHeaders.UserAgent.ParseAdd("MeteoBarbuchaCZ/1.4.6");
            return c;
        }

        public static bool IsParameterSupported(WeatherParameter param)
        {
            return param != WeatherParameter.Temperature850hPa &&
                   param != WeatherParameter.Cape &&
                   param != WeatherParameter.FreezingLevelHeight &&
                   param != WeatherParameter.SignificantWeather;
        }

        public static async Task PopulateImgwCosmoAsync(
            WeatherModelInfo model,
            ForecastResult result,
            DateTime windowStart,
            DateTime windowEnd,
            WeatherParameterInfo paramInfo,
            bool sparse6hStep,
            bool forceRefresh,
            Action<string> log,
            Action<int, int, string> progress,
            CancellationToken ct)
        {
            if (result == null || model == null) return;

            bool standaloneGrid = (result.GridPoints == null || result.GridPoints.Count == 0);
            if (result.TimeSteps.Count == 0)
            {
                DateTime cur = windowStart;
                while (cur <= windowEnd)
                {
                    string ts = cur.ToString("yyyy-MM-ddTHH:00", CultureInfo.InvariantCulture);
                    result.Dates.Add(ts);
                    result.TimeSteps.Add(ts);
                    cur = cur.AddHours(1);
                }
            }

            // Ensure grid points exist if IMGW COSMO is the only selected model
            if (standaloneGrid)
            {
                result.GridPoints = BuildStandaloneCzechGrid();
                if (result.Models.Count == 0)
                    result.Models = new List<WeatherModelInfo>();
            }

            if (!IsParameterSupported(paramInfo.Parameter))
            {
                EnsureModelAdded(result, model);
                foreach (var r in CzechData.Regions)
                    result.RegionModelSums[r.Code][model.Id] = null;
                foreach (var gp in result.GridPoints)
                {
                    gp.ModelValues[model.Id] = null;
                    gp.ModelSeries[model.Id] = null;
                }
                log(model.DisplayName + ": parametr '" + paramInfo.DisplayName + "' není v přízemním GRIB1 balíku COSMO_HVD_00 k dispozici (vynecháno).");
                return;
            }

            // Discover latest available IMGW COSMO run (check 18, 12, 06, 00 UTC)
            var runDiscovery = await DiscoverLatestRunFilesAsync(ct).ConfigureAwait(false);
            if (runDiscovery == null || runDiscovery.Count == 0)
            {
                EnsureModelAdded(result, model);
                foreach (var r in CzechData.Regions) result.RegionModelSums[r.Code][model.Id] = null;
                log("⚠ IMGW COSMO 2k8: nepodařilo se načíst seznam běhů z danepubliczne.imgw.pl.");
                return;
            }

            DateTime runUtc = runDiscovery[0].RunUtc;
            string runTag = runUtc.ToString("yyyyMMddHH", CultureInfo.InvariantCulture);
            result.ModelRunUtcTimes[model.Id] = runUtc;
            result.ModelRunTimes[model.Id] = string.Format(CultureInfo.InvariantCulture, "{0:dd.MM.yyyy HH:mm} ({1:HH}Z)", runUtc.ToLocalTime(), runUtc);
            result.ModelNotes[model.Id] = sparse6hStep ? "IMGW GRIB1 (krok 6 h)" : "IMGW GRIB1 (krok 1 h)";

            // Select files covering [windowStart .. windowEnd] (+ preceding step for accumulated precip/snow diff!)
            List<ImgwFileEntry> selectedFiles = SelectFilesForWindow(runDiscovery, windowStart, windowEnd, sparse6hStep);
            if (selectedFiles.Count == 0)
            {
                EnsureModelAdded(result, model);
                foreach (var r in CzechData.Regions) result.RegionModelSums[r.Code][model.Id] = null;
                log("IMGW COSMO 2k8: zvolené období je mimo 60h horizont aktuálního běhu (" + result.ModelRunTimes[model.Id] + ").");
                return;
            }

            bool isAccumulatedParam = (paramInfo.Parameter == WeatherParameter.TotalPrecipitation ||
                                       paramInfo.Parameter == WeatherParameter.Snowfall ||
                                       paramInfo.Parameter == WeatherParameter.WinterRoadIndex);
            bool isWindParam = (paramInfo.Parameter == WeatherParameter.WindSpeed10m || paramInfo.Parameter == WeatherParameter.WindGusts10m);

            // Cache ONLY decoded Czechia values per (runTag, param, leadHour) so raw 153 MB GRIB1 files are NEVER kept!
            var decodedSteps = new List<DecodedStepPayload>(selectedFiles.Count);
            int totalFiles = selectedFiles.Count;
            int doneFiles = 0;

            log(string.Format(
                CultureInfo.InvariantCulture,
                "IMGW COSMO 2k8 (Polsko): běh {0}, stahuji {1} kroků ({2}) — surové GRIB1 se ihned po dekódování mažou.",
                result.ModelRunTimes[model.Id], totalFiles, sparse6hStep ? "řídký krok 6 h" : "hodinový krok 1 h"));

            var wantedKeys = GetWantedGribKeysForParam(paramInfo.Parameter);

            foreach (var f in selectedFiles)
            {
                ct.ThrowIfCancellationRequested();
                string stepCacheKey = string.Format(
                    CultureInfo.InvariantCulture,
                    "imgw_decoded_v2|{0}|{1}|{2}|{3}",
                    runTag, paramInfo.Parameter, f.LeadHours, result.GridPoints.Count);

                string cachedJson = forceRefresh ? null : DiskCache.TryGet(stepCacheKey);
                DecodedStepPayload payload = null;
                if (!string.IsNullOrEmpty(cachedJson))
                {
                    payload = DeserializeStepPayload(cachedJson);
                }

                if (payload == null)
                {
                    string tempDir = Path.Combine(Path.GetTempPath(), "MeteoBarbucha_imgw");
                    Directory.CreateDirectory(tempDir);
                    string tempPath = Path.Combine(tempDir, Guid.NewGuid().ToString("N") + ".grb1");

                    try
                    {
                        var sw = Stopwatch.StartNew();
                        if (progress != null)
                        {
                            progress(doneFiles, totalFiles, string.Format(
                                CultureInfo.InvariantCulture,
                                "IMGW COSMO: stahuji krok {0}/{1} (+{2}h, ~154 MB)...",
                                doneFiles + 1, totalFiles, f.LeadHours));
                        }

                        long bytesLen = await DownloadToTempFileWithProgressAsync(
                            f.Url, tempPath, doneFiles, totalFiles, f.LeadHours, progress, sw, ct).ConfigureAwait(false);

                        double mb = bytesLen / (1024.0 * 1024.0);
                        double mbps = sw.Elapsed.TotalSeconds > 0.1 ? (mb / sw.Elapsed.TotalSeconds) : 0.0;
                        log(string.Format(
                            CultureInfo.InvariantCulture,
                            "  • Krok +{0}h ({1:0.0} MB za {2:0.1} s, {3:0.1} MB/s) — dekóduji GRIB1 a mažu zdroj...",
                            f.LeadHours, mb, sw.Elapsed.TotalSeconds, mbps));

                        payload = DecodeSingleGrib1File(tempPath, f, wantedKeys, paramInfo.Parameter, result.GridPoints);
                        if (payload != null)
                        {
                            DiskCache.Put(stepCacheKey, SerializeStepPayload(payload));
                        }
                    }
                    finally
                    {
                        try
                        {
                            if (File.Exists(tempPath))
                                File.Delete(tempPath);
                        }
                        catch { }
                    }
                }

                if (payload != null)
                    decodedSteps.Add(payload);

                doneFiles++;
                if (progress != null)
                    progress(doneFiles, totalFiles, string.Format(CultureInfo.InvariantCulture, "IMGW COSMO: zpracováno {0}/{1} kroků", doneFiles, totalFiles));
            }

            if (decodedSteps.Count == 0)
            {
                EnsureModelAdded(result, model);
                foreach (var r in CzechData.Regions) result.RegionModelSums[r.Code][model.Id] = null;
                log("⚠ IMGW COSMO 2k8: nepodařilo se dekódovat žádný krok.");
                return;
            }

            // Convert accumulated precip/snow into step increments, then map onto result.TimeSteps (interpolating 6h steps)
            BuildModelResultFromDecodedSteps(
                model, result, decodedSteps, paramInfo, windowStart, windowEnd,
                isAccumulatedParam, isWindParam, sparse6hStep);

            EnsureModelAdded(result, model);
            log("IMGW COSMO 2k8 dokončeno (" + decodedSteps.Count + " dekódovaných kroků uloženo v kompaktní cache).");
        }

        private static async Task<long> DownloadToTempFileWithProgressAsync(
            string url,
            string tempPath,
            int doneFiles,
            int totalFiles,
            int leadH,
            Action<int, int, string> progress,
            Stopwatch sw,
            CancellationToken ct)
        {
            using (var resp = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
            {
                resp.EnsureSuccessStatusCode();
                using (var netStream = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false))
                using (var fs = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 65536, true))
                {
                    byte[] buffer = new byte[65536];
                    long totalBytes = 0;
                    long lastReportMs = 0;
                    int read;
                    while ((read = await netStream.ReadAsync(buffer, 0, buffer.Length, ct).ConfigureAwait(false)) > 0)
                    {
                        await fs.WriteAsync(buffer, 0, read, ct).ConfigureAwait(false);
                        totalBytes += read;
                        long ms = sw.ElapsedMilliseconds;
                        if (progress != null && ms - lastReportMs >= 750)
                        {
                            lastReportMs = ms;
                            double mb = totalBytes / (1024.0 * 1024.0);
                            double mbps = ms > 100 ? (mb / (ms / 1000.0)) : 0.0;
                            progress(doneFiles, totalFiles, string.Format(
                                CultureInfo.InvariantCulture,
                                "IMGW COSMO ({0}/{1}, +{2}h): {3:0.1} MB ({4:0.1} MB/s)",
                                doneFiles + 1, totalFiles, leadH, mb, mbps));
                        }
                    }
                    return totalBytes;
                }
            }
        }

        private static List<Grib1RecordKey> GetWantedGribKeysForParam(WeatherParameter param)
        {
            var keys = new List<Grib1RecordKey>();
            switch (param)
            {
                case WeatherParameter.TotalPrecipitation:
                    keys.Add(new Grib1RecordKey(61, 1, 0)); // TOT_PREC
                    break;
                case WeatherParameter.Snowfall:
                    keys.Add(new Grib1RecordKey(79, 1, 0)); // SNOW_GSP
                    break;
                case WeatherParameter.Temperature2mMax:
                case WeatherParameter.Temperature2mMin:
                    keys.Add(new Grib1RecordKey(11, 105, 2)); // T 2m
                    break;
                case WeatherParameter.DewPoint2m:
                    keys.Add(new Grib1RecordKey(17, 105, 2)); // TD 2m
                    break;
                case WeatherParameter.CloudCover:
                case WeatherParameter.SunshineDuration:
                    keys.Add(new Grib1RecordKey(71, 1, 0)); // CLCT
                    break;
                case WeatherParameter.WindSpeed10m:
                    keys.Add(new Grib1RecordKey(33, 105, 10)); // U 10m
                    keys.Add(new Grib1RecordKey(34, 105, 10)); // V 10m
                    break;
                case WeatherParameter.WindGusts10m:
                    keys.Add(new Grib1RecordKey(187, 105, 10)); // VMAX_10M
                    keys.Add(new Grib1RecordKey(33, 105, 10));
                    keys.Add(new Grib1RecordKey(34, 105, 10));
                    break;
                case WeatherParameter.UtciMax:
                case WeatherParameter.UtciMin:
                    keys.Add(new Grib1RecordKey(11, 105, 2)); // T 2m
                    keys.Add(new Grib1RecordKey(17, 105, 2)); // TD 2m
                    keys.Add(new Grib1RecordKey(33, 105, 10)); // U 10m
                    keys.Add(new Grib1RecordKey(34, 105, 10)); // V 10m
                    keys.Add(new Grib1RecordKey(71, 1, 0)); // CLCT for radiation estimate
                    break;
                case WeatherParameter.WinterRoadIndex:
                    keys.Add(new Grib1RecordKey(11, 105, 2)); // T 2m
                    keys.Add(new Grib1RecordKey(17, 105, 2)); // TD 2m
                    keys.Add(new Grib1RecordKey(61, 1, 0)); // TOT_PREC
                    keys.Add(new Grib1RecordKey(79, 1, 0)); // SNOW_GSP
                    break;
            }
            return keys;
        }

        private static DecodedStepPayload DecodeSingleGrib1File(
            string filePath,
            ImgwFileEntry entry,
            List<Grib1RecordKey> wantedKeys,
            WeatherParameter param,
            List<GeoGridPoint> gridPoints)
        {
            Grib1GridDef grid;
            DateTime refUtc;
            Dictionary<int, float[]> fields;
            using (var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 65536))
            {
                fields = Grib1Decoder.DecodeMatchingRecords(fs, wantedKeys, out grid, out refUtc);
            }
            if (grid == null || fields.Count == 0)
                return null;

            int regCnt = CzechData.Regions.Count;
            var regVals = new double?[regCnt];
            for (int i = 0; i < regCnt; i++)
            {
                double? dirIgnored;
                regVals[i] = EvaluatePointFromFields(fields, grid, CzechData.Regions[i].Latitude, CzechData.Regions[i].Longitude, entry.ValidLocal, param, out dirIgnored);
            }

            var gpVals = new double?[gridPoints.Count];
            var gpDirs = new double?[gridPoints.Count];
            for (int i = 0; i < gridPoints.Count; i++)
            {
                double? wd;
                gpVals[i] = EvaluatePointFromFields(fields, grid, gridPoints[i].Latitude, gridPoints[i].Longitude, entry.ValidLocal, param, out wd);
                gpDirs[i] = wd;
            }

            return new DecodedStepPayload
            {
                ValidLocal = entry.ValidLocal,
                LeadHours = entry.LeadHours,
                RegVals = regVals,
                GridVals = gpVals,
                GridDirs = gpDirs
            };
        }

        private static double? EvaluatePointFromFields(
            Dictionary<int, float[]> fields,
            Grib1GridDef grid,
            double lat,
            double lon,
            DateTime validLocal,
            WeatherParameter param,
            out double? windDirDeg)
        {
            windDirDeg = null;
            float[] f0 = fields.ContainsKey(0) ? fields[0] : null;
            float[] f1 = fields.ContainsKey(1) ? fields[1] : null;
            float[] f2 = fields.ContainsKey(2) ? fields[2] : null;
            float[] f3 = fields.ContainsKey(3) ? fields[3] : null;
            float[] f4 = fields.ContainsKey(4) ? fields[4] : null;

            switch (param)
            {
                case WeatherParameter.TotalPrecipitation:
                case WeatherParameter.Snowfall:
                    return f0 != null ? Grib1Decoder.SampleBilinear(f0, grid, lat, lon) : null;

                case WeatherParameter.Temperature2mMax:
                case WeatherParameter.Temperature2mMin:
                case WeatherParameter.DewPoint2m:
                {
                    double? k = f0 != null ? Grib1Decoder.SampleBilinear(f0, grid, lat, lon) : null;
                    return k.HasValue ? (double?)Math.Round(k.Value - 273.15, 2) : null;
                }

                case WeatherParameter.CloudCover:
                {
                    double? cc = f0 != null ? Grib1Decoder.SampleBilinear(f0, grid, lat, lon) : null;
                    return cc.HasValue ? (double?)Math.Round(Math.Max(0.0, Math.Min(100.0, cc.Value)), 1) : null;
                }

                case WeatherParameter.SunshineDuration:
                {
                    double? cc = f0 != null ? Grib1Decoder.SampleBilinear(f0, grid, lat, lon) : null;
                    if (!cc.HasValue) return null;
                    double dayFrac = SunshineCalculator.GetPrecedingHourDaylightFraction(validLocal, lat, lon);
                    if (dayFrac <= 0.01) return 0.0;
                    return Math.Round(dayFrac * Math.Max(0.0, Math.Min(100.0, 100.0 - cc.Value)), 2);
                }

                case WeatherParameter.WindSpeed10m:
                {
                    double? u = f0 != null ? Grib1Decoder.SampleBilinear(f0, grid, lat, lon) : null;
                    double? v = f1 != null ? Grib1Decoder.SampleBilinear(f1, grid, lat, lon) : null;
                    if (!u.HasValue || !v.HasValue) return null;
                    double spdMs = Math.Sqrt(u.Value * u.Value + v.Value * v.Value);
                    windDirDeg = Math.Round((Math.Atan2(-u.Value, -v.Value) * 180.0 / Math.PI + 360.0) % 360.0, 1);
                    return Math.Round(spdMs * 3.6, 2); // stored internally in km/h, converted to m/s if WindInMs
                }

                case WeatherParameter.WindGusts10m:
                {
                    double? gustMs = f0 != null ? Grib1Decoder.SampleBilinear(f0, grid, lat, lon) : null;
                    if (!gustMs.HasValue) return null;
                    double? u = f1 != null ? Grib1Decoder.SampleBilinear(f1, grid, lat, lon) : null;
                    double? v = f2 != null ? Grib1Decoder.SampleBilinear(f2, grid, lat, lon) : null;
                    if (u.HasValue && v.HasValue)
                        windDirDeg = Math.Round((Math.Atan2(-u.Value, -v.Value) * 180.0 / Math.PI + 360.0) % 360.0, 1);
                    return Math.Round(gustMs.Value * 3.6, 2);
                }

                case WeatherParameter.UtciMax:
                case WeatherParameter.UtciMin:
                {
                    double? tk = f0 != null ? Grib1Decoder.SampleBilinear(f0, grid, lat, lon) : null;
                    double? tdk = f1 != null ? Grib1Decoder.SampleBilinear(f1, grid, lat, lon) : null;
                    double? u = f2 != null ? Grib1Decoder.SampleBilinear(f2, grid, lat, lon) : null;
                    double? v = f3 != null ? Grib1Decoder.SampleBilinear(f3, grid, lat, lon) : null;
                    double? cc = f4 != null ? Grib1Decoder.SampleBilinear(f4, grid, lat, lon) : null;
                    if (!tk.HasValue || !tdk.HasValue || !u.HasValue || !v.HasValue) return null;

                    double tc = tk.Value - 273.15;
                    double tdc = tdk.Value - 273.15;
                    double rh = ComputeRhFromTTd(tc, tdc);
                    double wsKmh = Math.Sqrt(u.Value * u.Value + v.Value * v.Value) * 3.6;
                    double sw = EstimateSolarWm2(validLocal, lat, lon, cc);
                    return Math.Round(UtciCalculator.Compute(tc, rh, wsKmh, sw), 2);
                }

                case WeatherParameter.WinterRoadIndex:
                {
                    double? tk = f0 != null ? Grib1Decoder.SampleBilinear(f0, grid, lat, lon) : null;
                    double? tdk = f1 != null ? Grib1Decoder.SampleBilinear(f1, grid, lat, lon) : null;
                    if (!tk.HasValue) return null;
                    double tc = tk.Value - 273.15;
                    double? tdc = tdk.HasValue ? (double?)(tdk.Value - 273.15) : null;
                    // For WinterRoadIndex on 1st pass we encode T, Td; precip diff is applied below if needed, so use simplified classification
                    double? pAcc = f2 != null ? Grib1Decoder.SampleBilinear(f2, grid, lat, lon) : null;
                    double? sAcc = f3 != null ? Grib1Decoder.SampleBilinear(f3, grid, lat, lon) : null;
                    // Encode packed snow/precip info only? Simpler: evaluate instantaneous hazard using T, Td and whether any precip exists
                    return WinterRoadCalculator.ClassifyHour(tc, tdc, pAcc.HasValue && pAcc.Value > 0.1 ? (double?)0.2 : 0.0, sAcc.HasValue && sAcc.Value > 0.1 ? (double?)0.1 : 0.0, null, null, null, false);
                }

                default:
                    return null;
            }
        }

        private static double ComputeRhFromTTd(double tc, double tdc)
        {
            const double a = 17.625;
            const double b = 243.04;
            double es = Math.Exp((a * tc) / (b + tc));
            double e = Math.Exp((a * tdc) / (b + tdc));
            return Math.Max(5.0, Math.Min(100.0, 100.0 * e / es));
        }

        private static double EstimateSolarWm2(DateTime localDt, double lat, double lon, double? cloudPct)
        {
            double sinElev = SunshineCalculator.GetSolarElevationSin(SunshineCalculator.PragueLocalToUtc(localDt), lat, lon);
            if (sinElev <= 0.0) return 0.0;
            double clearSky = 950.0 * sinElev;
            double cf = cloudPct.HasValue ? Math.Max(0.0, Math.Min(100.0, cloudPct.Value)) / 100.0 : 0.5;
            return Math.Round(clearSky * (1.0 - 0.75 * cf), 1);
        }

        private static void BuildModelResultFromDecodedSteps(
            WeatherModelInfo model,
            ForecastResult result,
            List<DecodedStepPayload> steps,
            WeatherParameterInfo paramInfo,
            DateTime windowStart,
            DateTime windowEnd,
            bool isAccumulatedParam,
            bool isWindParam,
            bool sparse6hStep)
        {
            // If accumulated (TOT_PREC / SNOW_GSP), convert cumulative run totals to per-step increments
            if (paramInfo.Parameter == WeatherParameter.TotalPrecipitation || paramInfo.Parameter == WeatherParameter.Snowfall)
            {
                ConvertAccumulatedToIncremental(steps, paramInfo.Parameter == WeatherParameter.Snowfall);
            }

            var stepTimes = new List<DateTime>(result.TimeSteps.Count);
            for (int t = 0; t < result.TimeSteps.Count; t++)
            {
                DateTime dt;
                DateTime.TryParse(result.TimeSteps[t], CultureInfo.InvariantCulture, DateTimeStyles.None, out dt);
                stepTimes.Add(dt);
            }

            // 14 regional centroids
            for (int rIdx = 0; rIdx < CzechData.Regions.Count; rIdx++)
            {
                var r = CzechData.Regions[rIdx];
                double?[] regSer = InterpolateSeriesForIndex(steps, rIdx, true, stepTimes, isAccumulatedParam);
                if (isWindParam && result.WindInMs && regSer != null)
                {
                    for (int si = 0; si < regSer.Length; si++)
                        if (regSer[si].HasValue) regSer[si] = Math.Round(regSer[si].Value / 3.6, 2);
                }

                double? regAgg;
                if (paramInfo.Parameter == WeatherParameter.SunshineDuration)
                {
                    double sH, dH;
                    regAgg = SunshineCalculator.AggregateWindowSunshinePct(regSer, result.TimeSteps, 0, regSer.Length, r.Latitude, r.Longitude, out sH, out dH);
                }
                else
                {
                    regAgg = AggregateSeries(regSer, paramInfo.Aggregation);
                }

                result.RegionModelSums[r.Code][model.Id] = regAgg;
                if (!result.RegionModelSeries.ContainsKey(r.Code))
                    result.RegionModelSeries[r.Code] = new Dictionary<string, double?[]>();
                result.RegionModelSeries[r.Code][model.Id] = regSer;
            }

            // Grid points
            for (int gi = 0; gi < result.GridPoints.Count; gi++)
            {
                var gp = result.GridPoints[gi];
                double?[] gpSer = InterpolateSeriesForIndex(steps, gi, false, stepTimes, isAccumulatedParam);
                if (isWindParam && result.WindInMs && gpSer != null)
                {
                    for (int si = 0; si < gpSer.Length; si++)
                        if (gpSer[si].HasValue) gpSer[si] = Math.Round(gpSer[si].Value / 3.6, 2);
                }

                double? gpAgg;
                if (paramInfo.Parameter == WeatherParameter.SunshineDuration)
                {
                    double sH, dH;
                    gpAgg = SunshineCalculator.AggregateWindowSunshinePct(gpSer, result.TimeSteps, 0, gpSer.Length, gp.Latitude, gp.Longitude, out sH, out dH);
                }
                else
                {
                    gpAgg = AggregateSeries(gpSer, paramInfo.Aggregation);
                }

                gp.ModelValues[model.Id] = gpAgg;
                gp.ModelSeries[model.Id] = gpSer;

                if (isWindParam)
                {
                    double?[] dirSer = InterpolateWindDirs(steps, gi, stepTimes);
                    gp.WindDirectionSeries[model.Id] = dirSer;
                    gp.WindDirectionValues[model.Id] = FindPeakDir(gpSer, dirSer);
                }
            }
        }

        private static void ConvertAccumulatedToIncremental(List<DecodedStepPayload> steps, bool isSnowKgM2)
        {
            // Keep first step as baseline if it's a pre-window step, or compute delta between consecutive steps
            for (int i = steps.Count - 1; i >= 1; i--)
            {
                int dtH = Math.Max(1, (int)Math.Round((steps[i].ValidLocal - steps[i - 1].ValidLocal).TotalHours));
                for (int r = 0; r < steps[i].RegVals.Length; r++)
                {
                    if (steps[i].RegVals[r].HasValue && steps[i - 1].RegVals[r].HasValue)
                    {
                        double diff = Math.Max(0.0, steps[i].RegVals[r].Value - steps[i - 1].RegVals[r].Value);
                        if (isSnowKgM2) diff *= 1.0; // 1 kg/m2 SWE ≈ 1 cm fresh snow
                        steps[i].RegVals[r] = Math.Round(diff / dtH, 3); // hourly rate
                    }
                }
                for (int g = 0; g < steps[i].GridVals.Length; g++)
                {
                    if (steps[i].GridVals[g].HasValue && steps[i - 1].GridVals[g].HasValue)
                    {
                        double diff = Math.Max(0.0, steps[i].GridVals[g].Value - steps[i - 1].GridVals[g].Value);
                        if (isSnowKgM2) diff *= 1.0;
                        steps[i].GridVals[g] = Math.Round(diff / dtH, 3);
                    }
                }
            }
            if (steps.Count > 1 && steps[0].LeadHours == 0)
            {
                for (int r = 0; r < steps[0].RegVals.Length; r++) steps[0].RegVals[r] = 0.0;
                for (int g = 0; g < steps[0].GridVals.Length; g++) steps[0].GridVals[g] = 0.0;
            }
        }

        private static double?[] InterpolateSeriesForIndex(
            List<DecodedStepPayload> steps,
            int pointIdx,
            bool isRegion,
            List<DateTime> targetTimes,
            bool isHourlyRate)
        {
            var outArr = new double?[targetTimes.Count];
            if (steps.Count == 0) return outArr;

            for (int t = 0; t < targetTimes.Count; t++)
            {
                DateTime target = targetTimes[t];
                DecodedStepPayload left = null, right = null;
                for (int s = 0; s < steps.Count; s++)
                {
                    if (steps[s].ValidLocal <= target)
                        left = steps[s];
                    if (steps[s].ValidLocal >= target)
                    {
                        right = steps[s];
                        break;
                    }
                }

                if (left == null && right == null) continue;
                if (left != null && right != null && left.ValidLocal == right.ValidLocal)
                {
                    var arr = isRegion ? left.RegVals : left.GridVals;
                    if (pointIdx < arr.Length) outArr[t] = arr[pointIdx];
                    continue;
                }

                if (isHourlyRate && right != null)
                {
                    // For accumulated rates, step `right` holds the hourly rate over (left .. right]
                    var arr = isRegion ? right.RegVals : right.GridVals;
                    if (pointIdx < arr.Length && (right.ValidLocal - target).TotalHours <= 6.5)
                        outArr[t] = arr[pointIdx];
                    continue;
                }

                if (left != null && right != null)
                {
                    var lArr = isRegion ? left.RegVals : left.GridVals;
                    var rArr = isRegion ? right.RegVals : right.GridVals;
                    if (pointIdx < lArr.Length && pointIdx < rArr.Length && lArr[pointIdx].HasValue && rArr[pointIdx].HasValue)
                    {
                        double span = (right.ValidLocal - left.ValidLocal).TotalHours;
                        double w = span > 0 ? (target - left.ValidLocal).TotalHours / span : 0.0;
                        outArr[t] = Math.Round(lArr[pointIdx].Value * (1.0 - w) + rArr[pointIdx].Value * w, 2);
                    }
                }
                else if (left != null && (target - left.ValidLocal).TotalHours <= 3.0)
                {
                    var lArr = isRegion ? left.RegVals : left.GridVals;
                    if (pointIdx < lArr.Length) outArr[t] = lArr[pointIdx];
                }
                else if (right != null && (right.ValidLocal - target).TotalHours <= 3.0)
                {
                    var rArr = isRegion ? right.RegVals : right.GridVals;
                    if (pointIdx < rArr.Length) outArr[t] = rArr[pointIdx];
                }
            }
            return outArr;
        }

        private static double?[] InterpolateWindDirs(List<DecodedStepPayload> steps, int pointIdx, List<DateTime> targetTimes)
        {
            var outArr = new double?[targetTimes.Count];
            for (int t = 0; t < targetTimes.Count; t++)
            {
                DateTime target = targetTimes[t];
                DecodedStepPayload best = null;
                double bestDiff = double.MaxValue;
                foreach (var s in steps)
                {
                    double diff = Math.Abs((s.ValidLocal - target).TotalHours);
                    if (diff < bestDiff) { bestDiff = diff; best = s; }
                }
                if (best != null && bestDiff <= 3.5 && best.GridDirs != null && pointIdx < best.GridDirs.Length)
                    outArr[t] = best.GridDirs[pointIdx];
            }
            return outArr;
        }

        private static double? FindPeakDir(double?[] spds, double?[] dirs)
        {
            if (spds == null || dirs == null) return null;
            double maxS = double.MinValue;
            double? bestD = null;
            int n = Math.Min(spds.Length, dirs.Length);
            for (int i = 0; i < n; i++)
            {
                if (spds[i].HasValue && dirs[i].HasValue && spds[i].Value >= maxS)
                {
                    maxS = spds[i].Value;
                    bestD = dirs[i].Value;
                }
            }
            return bestD;
        }

        private static double? AggregateSeries(double?[] arr, TimeAggregation agg)
        {
            if (arr == null || arr.Length == 0) return null;
            double sum = 0, max = double.MinValue, min = double.MaxValue;
            int cnt = 0;
            for (int i = 0; i < arr.Length; i++)
            {
                if (arr[i].HasValue)
                {
                    double d = arr[i].Value;
                    sum += d;
                    if (d > max) max = d;
                    if (d < min) min = d;
                    cnt++;
                }
            }
            if (cnt == 0) return null;
            switch (agg)
            {
                case TimeAggregation.Max: return Math.Round(max, 2);
                case TimeAggregation.Min: return Math.Round(min, 2);
                case TimeAggregation.Mean: return Math.Round(sum / cnt, 2);
                default: return Math.Round(sum, 2);
            }
        }

        private static async Task<List<ImgwFileEntry>> DiscoverLatestRunFilesAsync(CancellationToken ct)
        {
            string[] runs = new string[] { "18", "12", "06", "00" };
            var ser = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };

            List<ImgwFileEntry> bestList = null;
            DateTime bestRunUtc = DateTime.MinValue;

            foreach (string hh in runs)
            {
                try
                {
                    string url = "https://danepubliczne.imgw.pl/api/data/product/id/COSMO_HVD_" + hh + "_00";
                    string json = DiskCache.TryGet(url, TimeSpan.FromMinutes(20));
                    if (string.IsNullOrEmpty(json))
                    {
                        using (var resp = await _http.GetAsync(url, ct).ConfigureAwait(false))
                        {
                            if (!resp.IsSuccessStatusCode) continue;
                            json = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                            if (!string.IsNullOrEmpty(json))
                                DiskCache.Put(url, json);
                        }
                    }

                    var arr = ser.DeserializeObject(json) as object[];
                    if (arr == null || arr.Length == 0) continue;

                    var parsed = new List<ImgwFileEntry>();
                    DateTime runUtc = DateTime.MinValue;
                    foreach (var o in arr)
                    {
                        var dict = o as Dictionary<string, object>;
                        if (dict == null || !dict.ContainsKey("file") || !dict.ContainsKey("url")) continue;
                        string fname = Convert.ToString(dict["file"], CultureInfo.InvariantCulture);
                        string furl = Convert.ToString(dict["url"], CultureInfo.InvariantCulture);
                        if (string.IsNullOrEmpty(fname) || fname.EndsWith("c", StringComparison.OrdinalIgnoreCase) || fname.EndsWith(".txt", StringComparison.OrdinalIgnoreCase))
                            continue;

                        // Format: 202612031200_202612031300_lfff00010000
                        if (fname.Length < 25 || fname[12] != '_') continue;
                        DateTime rUtc, vUtc;
                        if (!DateTime.TryParseExact(fname.Substring(0, 12), "yyyyMMddHHmm", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out rUtc))
                            continue;
                        if (!DateTime.TryParseExact(fname.Substring(13, 12), "yyyyMMddHHmm", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out vUtc))
                            continue;

                        runUtc = rUtc;
                        parsed.Add(new ImgwFileEntry
                        {
                            FileName = fname,
                            Url = furl,
                            RunUtc = rUtc,
                            ValidLocal = vUtc.ToLocalTime(),
                            LeadHours = (int)Math.Round((vUtc - rUtc).TotalHours)
                        });
                    }

                    if (parsed.Count > 5 && runUtc > bestRunUtc)
                    {
                        bestRunUtc = runUtc;
                        bestList = parsed;
                    }
                }
                catch (OperationCanceledException) { throw; }
                catch { }
            }

            if (bestList != null)
                bestList.Sort((a, b) => a.LeadHours.CompareTo(b.LeadHours));
            return bestList;
        }

        private static List<ImgwFileEntry> SelectFilesForWindow(
            List<ImgwFileEntry> allFiles,
            DateTime windowStart,
            DateTime windowEnd,
            bool sparse6hStep)
        {
            var selected = new List<ImgwFileEntry>();
            int stepHours = sparse6hStep ? 6 : 1;

            ImgwFileEntry baselineBeforeStart = null;
            foreach (var f in allFiles)
            {
                if (f.ValidLocal <= windowStart)
                {
                    if (!sparse6hStep || (f.LeadHours % 6 == 0))
                        baselineBeforeStart = f;
                }
            }
            if (baselineBeforeStart != null && baselineBeforeStart.ValidLocal < windowStart)
                selected.Add(baselineBeforeStart);

            foreach (var f in allFiles)
            {
                if (f.ValidLocal < windowStart || f.ValidLocal > windowEnd.AddHours(sparse6hStep ? 5 : 0))
                    continue;
                if (sparse6hStep && (f.LeadHours % stepHours != 0))
                    continue;
                if (!selected.Contains(f))
                    selected.Add(f);
            }

            return selected;
        }

        private static List<GeoGridPoint> BuildStandaloneCzechGrid()
        {
            var gridPts = new List<GeoGridPoint>();
            for (double lat = 48.55; lat <= 51.06; lat += 0.25)
            {
                for (double lon = 12.10; lon <= 18.85; lon += 0.35)
                {
                    double rLat = Math.Round(lat, 2);
                    double rLon = Math.Round(lon, 2);
                    if (!CzechData.IsNearOrInsideCzechia(rLat, rLon, 0.26))
                        continue;
                    gridPts.Add(new GeoGridPoint
                    {
                        Latitude = rLat,
                        Longitude = rLon,
                        RegionCode = CzechData.FindRegionCode(rLat, rLon)
                    });
                }
            }
            return gridPts;
        }

        private static void EnsureModelAdded(ForecastResult result, WeatherModelInfo model)
        {
            foreach (var existing in result.Models)
                if (existing.Id == model.Id) return;
            result.Models.Add(model);
        }

        private static string SerializeStepPayload(DecodedStepPayload p)
        {
            var sb = new System.Text.StringBuilder();
            sb.Append(p.ValidLocal.ToString("yyyy-MM-ddTHH:00", CultureInfo.InvariantCulture)).Append("|");
            sb.Append(p.LeadHours.ToString(CultureInfo.InvariantCulture)).Append("|");
            sb.Append(JoinNullableArray(p.RegVals)).Append("|");
            sb.Append(JoinNullableArray(p.GridVals)).Append("|");
            sb.Append(JoinNullableArray(p.GridDirs));
            return sb.ToString();
        }

        private static DecodedStepPayload DeserializeStepPayload(string raw)
        {
            try
            {
                string[] parts = raw.Split('|');
                if (parts.Length < 5) return null;
                DateTime dt = DateTime.ParseExact(parts[0], "yyyy-MM-ddTHH:00", CultureInfo.InvariantCulture);
                int lead = int.Parse(parts[1], CultureInfo.InvariantCulture);
                return new DecodedStepPayload
                {
                    ValidLocal = dt,
                    LeadHours = lead,
                    RegVals = SplitNullableArray(parts[2]),
                    GridVals = SplitNullableArray(parts[3]),
                    GridDirs = SplitNullableArray(parts[4])
                };
            }
            catch
            {
                return null;
            }
        }

        private static string JoinNullableArray(double?[] arr)
        {
            if (arr == null || arr.Length == 0) return "";
            var parts = new string[arr.Length];
            for (int i = 0; i < arr.Length; i++)
                parts[i] = arr[i].HasValue ? arr[i].Value.ToString(CultureInfo.InvariantCulture) : "";
            return string.Join(",", parts);
        }

        private static double?[] SplitNullableArray(string s)
        {
            if (string.IsNullOrEmpty(s)) return new double?[0];
            string[] parts = s.Split(',');
            var arr = new double?[parts.Length];
            for (int i = 0; i < parts.Length; i++)
            {
                double v;
                if (!string.IsNullOrEmpty(parts[i]) && double.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out v))
                    arr[i] = v;
            }
            return arr;
        }
    }
}

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace MeteoSrazky
{
    /// <summary>
    /// Downloads and decodes Polish IMGW-PIB COSMO 2k8 GRIB1 open-data forecasts directly in C#.
    /// Decodes all 8 surface GRIB1 fields in a single pass per step, immediately deletes the raw ~154 MB
    /// GRIB1 file, and caches the compact decoded multi-parameter bundle (~15 KB/step) so switching
    /// between any supported parameter is instantaneous with zero extra downloads.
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

        private class RawSurfaceStep
        {
            public DateTime ValidLocal;
            public int LeadHours;
            public double?[] T2mC;
            public double?[] Td2mC;
            public double?[] U10m;
            public double?[] V10m;
            public double?[] Vmax10m;
            public double?[] Clct;
            public double?[] TotPrec;
            public double?[] SnowGsp;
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
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
            var c = new HttpClient { Timeout = TimeSpan.FromSeconds(120) };
            c.DefaultRequestHeaders.UserAgent.ParseAdd("MeteoBarbuchaCZ/" + UpdateService.CurrentVersion);
            return c;
        }

        /// <summary>
        /// Cleans up any orphaned temporary IMGW GRIB1 files left behind after an abrupt crash or kill.
        /// </summary>
        public static int CleanupOrphanTempFiles(TimeSpan maxAge)
        {
            int removed = 0;
            try
            {
                string tempDir = Path.Combine(Path.GetTempPath(), "MeteoBarbucha_imgw");
                if (!Directory.Exists(tempDir))
                    return 0;

                DateTime cutoffUtc = DateTime.UtcNow - maxAge;
                string[] files = Directory.GetFiles(tempDir, "*.grb1");
                for (int i = 0; i < files.Length; i++)
                {
                    try
                    {
                        var info = new FileInfo(files[i]);
                        if (info.LastWriteTimeUtc <= cutoffUtc)
                        {
                            info.Delete();
                            removed++;
                        }
                    }
                    catch { }
                }
            }
            catch { }
            return removed;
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

            var rawSteps = new List<RawSurfaceStep>(selectedFiles.Count);
            int totalFiles = selectedFiles.Count;
            int doneFiles = 0;
            int cacheHits = 0;

            var allSurfaceKeys = GetAllSurfaceGribKeys();

            foreach (var f in selectedFiles)
            {
                ct.ThrowIfCancellationRequested();
                string rawCacheKey = string.Format(
                    CultureInfo.InvariantCulture,
                    "imgw_rawsurf_v1|{0}|{1}|{2}",
                    runTag, f.LeadHours, result.GridPoints.Count);

                string cachedRaw = forceRefresh ? null : DiskCache.TryGet(rawCacheKey);
                RawSurfaceStep step = null;
                if (!string.IsNullOrEmpty(cachedRaw))
                {
                    step = DeserializeRawSurfaceStep(cachedRaw);
                    if (step != null) cacheHits++;
                }

                if (step == null)
                {
                    if (doneFiles == 0 && cacheHits == 0)
                    {
                        log(string.Format(
                            CultureInfo.InvariantCulture,
                            "IMGW COSMO 2k8 (Polsko): běh {0}, stahuji {1} kroků ({2}) — dekóduji všechny parametry najednou a mažu GRIB1...",
                            result.ModelRunTimes[model.Id], totalFiles, sparse6hStep ? "řídký krok 6 h" : "hodinový krok 1 h"));
                    }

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
                            "  • Krok +{0}h ({1:0.0} MB za {2:0.0} s, {3:0.0} MB/s) — dekóduji všech 8 přízemních polí a mažu zdroj...",
                            f.LeadHours, mb, sw.Elapsed.TotalSeconds, mbps));

                        step = DecodeAllSurfaceFieldsFromFile(tempPath, f.ValidLocal, f.LeadHours, allSurfaceKeys, result.GridPoints);
                        if (step != null)
                        {
                            DiskCache.Put(rawCacheKey, SerializeRawSurfaceStep(step));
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

                if (step != null)
                    rawSteps.Add(step);

                doneFiles++;
                if (progress != null && step != null && cacheHits == 0)
                    progress(doneFiles, totalFiles, string.Format(CultureInfo.InvariantCulture, "IMGW COSMO: zpracováno {0}/{1} kroků", doneFiles, totalFiles));
            }

            if (rawSteps.Count == 0)
            {
                EnsureModelAdded(result, model);
                foreach (var r in CzechData.Regions) result.RegionModelSums[r.Code][model.Id] = null;
                log("⚠ IMGW COSMO 2k8: nepodařilo se dekódovat žádný krok.");
                return;
            }

            if (cacheHits == rawSteps.Count)
            {
                log("IMGW COSMO 2k8 načteno z kompaktní mezipaměti všech parametrů (0 síťových dotazů, " + cacheHits + " kroků).");
            }
            else
            {
                log("IMGW COSMO 2k8 dokončeno (" + rawSteps.Count + " kroků pro všechny parametry uloženo v kompaktní cache).");
            }

            List<DecodedStepPayload> decodedSteps = DeriveParameterSteps(rawSteps, paramInfo.Parameter, result.GridPoints.Count);
            BuildModelResultFromDecodedSteps(
                model, result, decodedSteps, paramInfo,
                isAccumulatedParam, isWindParam);

            EnsureModelAdded(result, model);
        }

        private static List<Grib1RecordKey> GetAllSurfaceGribKeys()
        {
            return new List<Grib1RecordKey>
            {
                new Grib1RecordKey(11, 105, 2),   // 0: T 2m [K]
                new Grib1RecordKey(17, 105, 2),   // 1: TD 2m [K]
                new Grib1RecordKey(33, 105, 10),  // 2: U 10m [m/s]
                new Grib1RecordKey(34, 105, 10),  // 3: V 10m [m/s]
                new Grib1RecordKey(187, 105, 10), // 4: VMAX_10M [m/s]
                new Grib1RecordKey(71, 1, 0),     // 5: CLCT [%]
                new Grib1RecordKey(61, 1, 0),     // 6: TOT_PREC [kg/m2]
                new Grib1RecordKey(79, 1, 0)      // 7: SNOW_GSP [kg/m2]
            };
        }

        private static RawSurfaceStep DecodeAllSurfaceFieldsFromFile(
            string filePath,
            DateTime validLocal,
            int leadHours,
            List<Grib1RecordKey> allKeys,
            List<GeoGridPoint> gridPoints)
        {
            Grib1GridDef grid;
            DateTime refUtc;
            Dictionary<int, float[]> fields;
            using (var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 65536))
            {
                fields = Grib1Decoder.DecodeMatchingRecords(fs, allKeys, out grid, out refUtc);
            }
            if (grid == null || fields.Count == 0)
                return null;

            int regCnt = CzechData.Regions.Count;
            int totalPts = regCnt + gridPoints.Count;

            var step = new RawSurfaceStep
            {
                ValidLocal = validLocal,
                LeadHours = leadHours,
                T2mC = new double?[totalPts],
                Td2mC = new double?[totalPts],
                U10m = new double?[totalPts],
                V10m = new double?[totalPts],
                Vmax10m = new double?[totalPts],
                Clct = new double?[totalPts],
                TotPrec = new double?[totalPts],
                SnowGsp = new double?[totalPts]
            };

            float[] fT = fields.ContainsKey(0) ? fields[0] : null;
            float[] fTd = fields.ContainsKey(1) ? fields[1] : null;
            float[] fU = fields.ContainsKey(2) ? fields[2] : null;
            float[] fV = fields.ContainsKey(3) ? fields[3] : null;
            float[] fVmax = fields.ContainsKey(4) ? fields[4] : null;
            float[] fClct = fields.ContainsKey(5) ? fields[5] : null;
            float[] fPrec = fields.ContainsKey(6) ? fields[6] : null;
            float[] fSnow = fields.ContainsKey(7) ? fields[7] : null;

            for (int idx = 0; idx < totalPts; idx++)
            {
                double lat = idx < regCnt ? CzechData.Regions[idx].Latitude : gridPoints[idx - regCnt].Latitude;
                double lon = idx < regCnt ? CzechData.Regions[idx].Longitude : gridPoints[idx - regCnt].Longitude;

                if (fT != null)
                {
                    double? v = Grib1Decoder.SampleBilinear(fT, grid, lat, lon);
                    if (v.HasValue) step.T2mC[idx] = Math.Round(v.Value - 273.15, 2);
                }
                if (fTd != null)
                {
                    double? v = Grib1Decoder.SampleBilinear(fTd, grid, lat, lon);
                    if (v.HasValue) step.Td2mC[idx] = Math.Round(v.Value - 273.15, 2);
                }
                if (fU != null)
                {
                    double? v = Grib1Decoder.SampleBilinear(fU, grid, lat, lon);
                    if (v.HasValue) step.U10m[idx] = Math.Round(v.Value, 2);
                }
                if (fV != null)
                {
                    double? v = Grib1Decoder.SampleBilinear(fV, grid, lat, lon);
                    if (v.HasValue) step.V10m[idx] = Math.Round(v.Value, 2);
                }
                if (fVmax != null)
                {
                    double? v = Grib1Decoder.SampleBilinear(fVmax, grid, lat, lon);
                    if (v.HasValue) step.Vmax10m[idx] = Math.Round(v.Value, 2);
                }
                if (fClct != null)
                {
                    double? v = Grib1Decoder.SampleBilinear(fClct, grid, lat, lon);
                    if (v.HasValue) step.Clct[idx] = Math.Round(Math.Max(0.0, Math.Min(100.0, v.Value)), 1);
                }
                if (fPrec != null)
                {
                    double? v = Grib1Decoder.SampleBilinear(fPrec, grid, lat, lon);
                    if (v.HasValue) step.TotPrec[idx] = Math.Round(Math.Max(0.0, v.Value), 3);
                }
                if (fSnow != null)
                {
                    double? v = Grib1Decoder.SampleBilinear(fSnow, grid, lat, lon);
                    if (v.HasValue) step.SnowGsp[idx] = Math.Round(Math.Max(0.0, v.Value), 3);
                }
            }

            return step;
        }

        private static List<DecodedStepPayload> DeriveParameterSteps(
            List<RawSurfaceStep> rawSteps,
            WeatherParameter param,
            int gridCount)
        {
            int regCnt = CzechData.Regions.Count;
            int totalPts = regCnt + gridCount;
            var outList = new List<DecodedStepPayload>(rawSteps.Count);
            var wetMem = new int[totalPts];

            for (int si = 0; si < rawSteps.Count; si++)
            {
                var r = rawSteps[si];
                var prev = si > 0 ? rawSteps[si - 1] : null;
                int dtH = prev != null ? Math.Max(1, (int)Math.Round((r.ValidLocal - prev.ValidLocal).TotalHours)) : 1;

                var payload = new DecodedStepPayload
                {
                    ValidLocal = r.ValidLocal,
                    LeadHours = r.LeadHours,
                    RegVals = new double?[regCnt],
                    GridVals = new double?[gridCount],
                    GridDirs = new double?[gridCount]
                };

                for (int idx = 0; idx < totalPts; idx++)
                {
                    double? val = null;
                    double? dir = null;

                    switch (param)
                    {
                        case WeatherParameter.TotalPrecipitation:
                            if (prev != null && r.TotPrec[idx].HasValue && prev.TotPrec[idx].HasValue)
                                val = Math.Round(Math.Max(0.0, r.TotPrec[idx].Value - prev.TotPrec[idx].Value) / dtH, 3);
                            else if (si == 0 && r.LeadHours == 0)
                                val = 0.0;
                            else if (r.TotPrec[idx].HasValue)
                                val = Math.Round(r.TotPrec[idx].Value / Math.Max(1, r.LeadHours), 3);
                            break;

                        case WeatherParameter.Snowfall:
                            if (prev != null && r.SnowGsp[idx].HasValue && prev.SnowGsp[idx].HasValue)
                                val = Math.Round(Math.Max(0.0, r.SnowGsp[idx].Value - prev.SnowGsp[idx].Value) / dtH, 3);
                            else if (si == 0 && r.LeadHours == 0)
                                val = 0.0;
                            else if (r.SnowGsp[idx].HasValue)
                                val = Math.Round(r.SnowGsp[idx].Value / Math.Max(1, r.LeadHours), 3);
                            break;

                        case WeatherParameter.Temperature2mMax:
                        case WeatherParameter.Temperature2mMin:
                            val = r.T2mC[idx];
                            break;

                        case WeatherParameter.DewPoint2m:
                            val = r.Td2mC[idx];
                            break;

                        case WeatherParameter.CloudCover:
                            val = r.Clct[idx];
                            break;

                        case WeatherParameter.SunshineDuration:
                            if (r.Clct[idx].HasValue)
                            {
                                double lat = idx < regCnt ? CzechData.Regions[idx].Latitude : 49.8;
                                double lon = idx < regCnt ? CzechData.Regions[idx].Longitude : 15.5;
                                double dayFrac = SunshineCalculator.GetPrecedingHourDaylightFraction(r.ValidLocal, lat, lon);
                                val = dayFrac <= 0.01
                                    ? 0.0
                                    : Math.Round(dayFrac * Math.Max(0.0, Math.Min(100.0, 100.0 - r.Clct[idx].Value)), 2);
                            }
                            break;

                        case WeatherParameter.WindSpeed10m:
                            if (r.U10m[idx].HasValue && r.V10m[idx].HasValue)
                            {
                                double u = r.U10m[idx].Value;
                                double v = r.V10m[idx].Value;
                                val = Math.Round(Math.Sqrt(u * u + v * v) * 3.6, 2);
                                dir = Math.Round((Math.Atan2(-u, -v) * 180.0 / Math.PI + 360.0) % 360.0, 1);
                            }
                            break;

                        case WeatherParameter.WindGusts10m:
                            if (r.Vmax10m[idx].HasValue)
                            {
                                val = Math.Round(r.Vmax10m[idx].Value * 3.6, 2);
                                if (r.U10m[idx].HasValue && r.V10m[idx].HasValue)
                                    dir = Math.Round((Math.Atan2(-r.U10m[idx].Value, -r.V10m[idx].Value) * 180.0 / Math.PI + 360.0) % 360.0, 1);
                            }
                            break;

                        case WeatherParameter.UtciMax:
                        case WeatherParameter.UtciMin:
                            if (r.T2mC[idx].HasValue && r.Td2mC[idx].HasValue && r.U10m[idx].HasValue && r.V10m[idx].HasValue)
                            {
                                double tc = r.T2mC[idx].Value;
                                double tdc = r.Td2mC[idx].Value;
                                double rh = ComputeRhFromTTd(tc, tdc);
                                double wsKmh = Math.Sqrt(r.U10m[idx].Value * r.U10m[idx].Value + r.V10m[idx].Value * r.V10m[idx].Value) * 3.6;
                                double lat = idx < regCnt ? CzechData.Regions[idx].Latitude : 49.8;
                                double lon = idx < regCnt ? CzechData.Regions[idx].Longitude : 15.5;
                                double sw = EstimateSolarWm2(r.ValidLocal, lat, lon, r.Clct[idx]);
                                val = Math.Round(UtciCalculator.Compute(tc, rh, wsKmh, sw), 2);
                            }
                            break;

                        case WeatherParameter.WinterRoadIndex:
                            if (r.T2mC[idx].HasValue)
                            {
                                double? pInc = (prev != null && r.TotPrec[idx].HasValue && prev.TotPrec[idx].HasValue)
                                    ? (double?)Math.Max(0.0, (r.TotPrec[idx].Value - prev.TotPrec[idx].Value) / dtH)
                                    : null;
                                double? sInc = (prev != null && r.SnowGsp[idx].HasValue && prev.SnowGsp[idx].HasValue)
                                    ? (double?)Math.Max(0.0, (r.SnowGsp[idx].Value - prev.SnowGsp[idx].Value) / dtH)
                                    : null;
                                bool hasP = (pInc.HasValue && pInc.Value >= 0.08) || (sInc.HasValue && sInc.Value >= 0.05);
                                val = WinterRoadCalculator.ClassifyHour(r.T2mC[idx], r.Td2mC[idx], pInc, sInc, null, null, null, wetMem[idx] > 0);
                                if (hasP) wetMem[idx] = 4;
                                else if (wetMem[idx] > 0) wetMem[idx] = r.T2mC[idx].Value > 4.0 ? Math.Max(0, wetMem[idx] - 2) : (wetMem[idx] - 1);
                            }
                            break;
                    }

                    if (idx < regCnt)
                    {
                        payload.RegVals[idx] = val;
                    }
                    else
                    {
                        payload.GridVals[idx - regCnt] = val;
                        payload.GridDirs[idx - regCnt] = dir;
                    }
                }

                outList.Add(payload);
            }

            return outList;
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
                                "IMGW COSMO ({0}/{1}, +{2}h): {3:0.0} MB ({4:0.0} MB/s)",
                                doneFiles + 1, totalFiles, leadH, mb, mbps));
                        }
                    }
                    return totalBytes;
                }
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
            bool isAccumulatedParam,
            bool isWindParam)
        {
            var stepTimes = new List<DateTime>(result.TimeSteps.Count);
            for (int t = 0; t < result.TimeSteps.Count; t++)
            {
                DateTime dt;
                DateTime.TryParse(result.TimeSteps[t], CultureInfo.InvariantCulture, DateTimeStyles.None, out dt);
                stepTimes.Add(dt);
            }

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

        private static string SerializeRawSurfaceStep(RawSurfaceStep s)
        {
            var sb = new StringBuilder();
            sb.Append(s.ValidLocal.ToString("yyyy-MM-ddTHH:00", CultureInfo.InvariantCulture)).Append("|");
            sb.Append(s.LeadHours.ToString(CultureInfo.InvariantCulture)).Append("|");
            sb.Append(JoinNullableArray(s.T2mC)).Append("|");
            sb.Append(JoinNullableArray(s.Td2mC)).Append("|");
            sb.Append(JoinNullableArray(s.U10m)).Append("|");
            sb.Append(JoinNullableArray(s.V10m)).Append("|");
            sb.Append(JoinNullableArray(s.Vmax10m)).Append("|");
            sb.Append(JoinNullableArray(s.Clct)).Append("|");
            sb.Append(JoinNullableArray(s.TotPrec)).Append("|");
            sb.Append(JoinNullableArray(s.SnowGsp));
            return sb.ToString();
        }

        private static RawSurfaceStep DeserializeRawSurfaceStep(string raw)
        {
            try
            {
                string[] parts = raw.Split('|');
                if (parts.Length < 10) return null;
                return new RawSurfaceStep
                {
                    ValidLocal = DateTime.ParseExact(parts[0], "yyyy-MM-ddTHH:00", CultureInfo.InvariantCulture),
                    LeadHours = int.Parse(parts[1], CultureInfo.InvariantCulture),
                    T2mC = SplitNullableArray(parts[2]),
                    Td2mC = SplitNullableArray(parts[3]),
                    U10m = SplitNullableArray(parts[4]),
                    V10m = SplitNullableArray(parts[5]),
                    Vmax10m = SplitNullableArray(parts[6]),
                    Clct = SplitNullableArray(parts[7]),
                    TotPrec = SplitNullableArray(parts[8]),
                    SnowGsp = SplitNullableArray(parts[9])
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

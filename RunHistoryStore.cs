using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Web.Script.Serialization;

namespace MeteoSrazky
{
    /// <summary>
    /// Stores the two most recent distinct model runs per (Parameter, ModelId) in %AppData%\MeteoBarbucha\runs\
    /// so forecasters can inspect Run-to-Run changes (e.g., 12Z vs 06Z) on maps and tables.
    /// </summary>
    public static class RunHistoryStore
    {
        private static readonly object _sync = new object();

        private static string GetRunsDir()
        {
            string dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "MeteoBarbucha",
                "runs");
            Directory.CreateDirectory(dir);
            return dir;
        }

        private static string GetStorePath(WeatherParameter param, string modelId)
        {
            string safeModel = modelId ?? "unknown";
            foreach (char c in Path.GetInvalidFileNameChars())
                safeModel = safeModel.Replace(c, '_');
            return Path.Combine(GetRunsDir(), param + "_" + safeModel + ".json.gz");
        }

        private static string CoordKey(double lat, double lon)
        {
            return Math.Round(lat, 2).ToString("0.00", CultureInfo.InvariantCulture) + "," +
                   Math.Round(lon, 2).ToString("0.00", CultureInfo.InvariantCulture);
        }

        public static void UpdateAndAttachPreviousRuns(ForecastResult result)
        {
            if (result == null || result.Models == null || result.Models.Count == 0)
                return;

            var paramInfo = CzechData.GetParameterInfo(result.Parameter);
            bool isWind = (result.Parameter == WeatherParameter.WindSpeed10m || result.Parameter == WeatherParameter.WindGusts10m);

            foreach (var r in CzechData.Regions)
            {
                if (!result.PrevRunRegionSums.ContainsKey(r.Code))
                    result.PrevRunRegionSums[r.Code] = new Dictionary<string, double?>();
            }

            foreach (var model in result.Models)
            {
                try
                {
                    ProcessSingleModelRun(result, model.Id, paramInfo, isWind);
                }
                catch (Exception ex)
                {
                    AppLogger.Warn("RunHistoryStore (" + model.Id + "): " + ex.Message);
                }
            }
        }

        private static void ProcessSingleModelRun(ForecastResult result, string modelId, WeatherParameterInfo paramInfo, bool isWind)
        {
            string curRunLabel = null;
            if (result.ModelRunTimes != null)
                result.ModelRunTimes.TryGetValue(modelId, out curRunLabel);

            if (string.IsNullOrWhiteSpace(curRunLabel))
            {
                // Fallback synthetic run bucket (6h synoptic cycle) if provider didn't supply meta run time
                DateTime u = DateTime.UtcNow;
                int cyc = (u.Hour / 6) * 6;
                curRunLabel = string.Format(CultureInfo.InvariantCulture, "{0:dd.MM.yyyy} ({1:00}Z)", u, cyc);
            }

            string path = GetStorePath(result.Parameter, modelId);
            Dictionary<string, object> storeRoot = LoadGzipJson(path);

            Dictionary<string, object> latestSnap = storeRoot != null && storeRoot.ContainsKey("latest")
                ? storeRoot["latest"] as Dictionary<string, object>
                : null;
            Dictionary<string, object> prevSnap = storeRoot != null && storeRoot.ContainsKey("previous")
                ? storeRoot["previous"] as Dictionary<string, object>
                : null;

            Dictionary<string, object> curSnap = BuildSnapshot(result, modelId, curRunLabel, isWind);

            if (latestSnap != null)
            {
                string latestLabel = latestSnap.ContainsKey("runLabel") ? Convert.ToString(latestSnap["runLabel"]) : "";
                if (!string.Equals(latestLabel, curRunLabel, StringComparison.OrdinalIgnoreCase))
                {
                    // A newer model run arrived! Shift old latest -> previous
                    prevSnap = latestSnap;
                    latestSnap = curSnap;
                }
                else
                {
                    // Same run (possibly wider/different time window): merge or refresh latest, keep previous intact
                    latestSnap = MergeSnapshotsSameRun(latestSnap, curSnap);
                }
            }
            else
            {
                latestSnap = curSnap;
            }

            var newRoot = new Dictionary<string, object>();
            newRoot["latest"] = latestSnap;
            if (prevSnap != null)
                newRoot["previous"] = prevSnap;

            SaveGzipJson(path, newRoot);

            if (prevSnap != null)
            {
                AttachPreviousSnapshot(result, modelId, prevSnap, paramInfo, isWind);
            }
        }

        private static Dictionary<string, object> BuildSnapshot(ForecastResult result, string modelId, string runLabel, bool isWind)
        {
            // Normalize wind values to m/s when persisting so unit toggles stay consistent
            double toCanonical = (isWind && !result.WindInMs) ? (1.0 / 3.6) : 1.0;

            var snap = new Dictionary<string, object>();
            snap["runLabel"] = runLabel;
            snap["savedUtc"] = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);
            snap["timeSteps"] = result.TimeSteps != null ? result.TimeSteps.ToArray() : new string[0];

            var regDict = new Dictionary<string, object>();
            foreach (var r in CzechData.Regions)
            {
                double? rv = null;
                if (result.RegionModelSums.ContainsKey(r.Code))
                    result.RegionModelSums[r.Code].TryGetValue(modelId, out rv);
                if (rv.HasValue)
                    regDict[r.Code] = Math.Round(rv.Value * toCanonical, 2);
            }
            snap["regions"] = regDict;

            var ptsDict = new Dictionary<string, object>();
            if (result.GridPoints != null)
            {
                foreach (var gp in result.GridPoints)
                {
                    string ck = CoordKey(gp.Latitude, gp.Longitude);
                    double?[] ser;
                    if (gp.ModelSeries != null && gp.ModelSeries.TryGetValue(modelId, out ser) && ser != null)
                    {
                        var arr = new object[ser.Length];
                        bool any = false;
                        for (int i = 0; i < ser.Length; i++)
                        {
                            if (ser[i].HasValue)
                            {
                                arr[i] = Math.Round(ser[i].Value * toCanonical, 2);
                                any = true;
                            }
                        }
                        if (any)
                            ptsDict[ck] = arr;
                    }
                }
            }
            snap["gridSeries"] = ptsDict;
            return snap;
        }

        private static Dictionary<string, object> MergeSnapshotsSameRun(Dictionary<string, object> oldSnap, Dictionary<string, object> newSnap)
        {
            // Keep whichever has at least as many steps, or prefer newSnap for current active window
            return newSnap;
        }

        private static void AttachPreviousSnapshot(
            ForecastResult result,
            string modelId,
            Dictionary<string, object> prevSnap,
            WeatherParameterInfo paramInfo,
            bool isWind)
        {
            string prevLabel = prevSnap.ContainsKey("runLabel") ? Convert.ToString(prevSnap["runLabel"]) : null;
            if (!string.IsNullOrEmpty(prevLabel))
                result.PreviousModelRunLabels[modelId] = prevLabel;

            double fromCanonical = (isWind && !result.WindInMs) ? 3.6 : 1.0;

            // Map previous timeSteps -> index
            var prevStepIdx = new Dictionary<string, int>();
            if (prevSnap.ContainsKey("timeSteps"))
            {
                var tsArr = prevSnap["timeSteps"] as IList;
                if (tsArr != null)
                {
                    for (int i = 0; i < tsArr.Count; i++)
                    {
                        string ts = Convert.ToString(tsArr[i], CultureInfo.InvariantCulture);
                        if (!string.IsNullOrEmpty(ts) && !prevStepIdx.ContainsKey(ts))
                            prevStepIdx[ts] = i;
                    }
                }
            }

            var gridSerDict = prevSnap.ContainsKey("gridSeries") ? prevSnap["gridSeries"] as Dictionary<string, object> : null;
            if (gridSerDict != null && result.GridPoints != null && result.TimeSteps != null && result.TimeSteps.Count > 0)
            {
                int stepCount = result.TimeSteps.Count;
                foreach (var gp in result.GridPoints)
                {
                    string ck = CoordKey(gp.Latitude, gp.Longitude);
                    if (!gridSerDict.ContainsKey(ck)) continue;
                    var rawArr = gridSerDict[ck] as IList;
                    if (rawArr == null) continue;

                    var aligned = new double?[stepCount];
                    double sum = 0, max = double.MinValue, min = double.MaxValue;
                    int cnt = 0;

                    for (int t = 0; t < stepCount; t++)
                    {
                        int pi;
                        if (prevStepIdx.TryGetValue(result.TimeSteps[t], out pi) && pi < rawArr.Count && rawArr[pi] != null)
                        {
                            double val = Math.Round(Convert.ToDouble(rawArr[pi], CultureInfo.InvariantCulture) * fromCanonical, 2);
                            aligned[t] = val;
                            sum += val;
                            if (val > max) max = val;
                            if (val < min) min = val;
                            cnt++;
                        }
                    }

                    if (cnt > 0)
                    {
                        gp.PrevRunSeries[modelId] = aligned;
                        double aggVal;
                        switch (paramInfo.Aggregation)
                        {
                            case TimeAggregation.Max: aggVal = max; break;
                            case TimeAggregation.Min: aggVal = min; break;
                            case TimeAggregation.Mean: aggVal = sum / cnt; break;
                            default: aggVal = sum; break;
                        }
                        gp.PrevRunValues[modelId] = Math.Round(aggVal, 2);
                    }
                }
            }

            // Regional fallback values
            var regDict = prevSnap.ContainsKey("regions") ? prevSnap["regions"] as Dictionary<string, object> : null;
            foreach (var r in CzechData.Regions)
            {
                // Prefer recomputing from aligned regional grid points if available
                double rSum = 0;
                int rCnt = 0;
                if (result.GridPoints != null)
                {
                    foreach (var gp in result.GridPoints)
                    {
                        double? pv;
                        if (gp.RegionCode == r.Code && gp.PrevRunValues.TryGetValue(modelId, out pv) && pv.HasValue)
                        {
                            rSum += pv.Value;
                            rCnt++;
                        }
                    }
                }

                if (rCnt > 0)
                {
                    result.PrevRunRegionSums[r.Code][modelId] = Math.Round(rSum / rCnt, 2);
                }
                else if (regDict != null && regDict.ContainsKey(r.Code) && regDict[r.Code] != null)
                {
                    result.PrevRunRegionSums[r.Code][modelId] = Math.Round(Convert.ToDouble(regDict[r.Code], CultureInfo.InvariantCulture) * fromCanonical, 2);
                }
            }
        }

        private static Dictionary<string, object> LoadGzipJson(string path)
        {
            lock (_sync)
            {
                if (!File.Exists(path)) return null;
                try
                {
                    using (var fs = File.OpenRead(path))
                    using (var gz = new GZipStream(fs, CompressionMode.Decompress))
                    using (var sr = new StreamReader(gz, Encoding.UTF8))
                    {
                        string json = sr.ReadToEnd();
                        var ser = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
                        return ser.DeserializeObject(json) as Dictionary<string, object>;
                    }
                }
                catch
                {
                    return null;
                }
            }
        }

        private static void SaveGzipJson(string path, Dictionary<string, object> root)
        {
            lock (_sync)
            {
                try
                {
                    var ser = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
                    string json = ser.Serialize(root);
                    byte[] bytes = Encoding.UTF8.GetBytes(json);
                    using (var fs = File.Create(path))
                    using (var gz = new GZipStream(fs, CompressionMode.Compress))
                    {
                        gz.Write(bytes, 0, bytes.Length);
                    }
                }
                catch
                {
                }
            }
        }
    }
}

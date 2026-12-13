using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using MeteoBarbucha.Core.Geo;
using MeteoBarbucha.Core.Models;

namespace MeteoBarbucha.Core.Infrastructure
{
    /// <summary>
    /// Stores the two most recent distinct model runs per (Parameter, ModelId) in %AppData%/MeteoBarbucha/runs/
    /// so forecasters can inspect Run-to-Run changes (e.g., 12Z vs 06Z) on maps and tables.
    /// </summary>
    public static class RunHistoryStore
    {
        private sealed class RunHistoryStoreFile
        {
            [JsonPropertyName("latest")]
            public RunSnapshotDto Latest { get; set; }

            [JsonPropertyName("previous")]
            public RunSnapshotDto Previous { get; set; }
        }

        private sealed class RunSnapshotDto
        {
            [JsonPropertyName("runLabel")]
            public string RunLabel { get; set; }

            [JsonPropertyName("savedUtc")]
            public string SavedUtc { get; set; }

            [JsonPropertyName("timeSteps")]
            public string[] TimeSteps { get; set; }

            [JsonPropertyName("regions")]
            public Dictionary<string, double?> Regions { get; set; }

            [JsonPropertyName("gridSeries")]
            public Dictionary<string, double?[]> GridSeries { get; set; }
        }

        private static readonly object _sync = new object();
        private static readonly JsonSerializerOptions _jsonOptions = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true
        };

        private static string GetRunsDir(string runsDirOverride)
        {
            string dir = string.IsNullOrEmpty(runsDirOverride)
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MeteoBarbucha", "runs")
                : runsDirOverride;
            Directory.CreateDirectory(dir);
            return dir;
        }

        private static string GetStorePath(CzechWeatherParameter param, string modelId, string runsDirOverride)
        {
            string safeModel = modelId ?? "unknown";
            foreach (char c in Path.GetInvalidFileNameChars())
                safeModel = safeModel.Replace(c, '_');
            return Path.Combine(GetRunsDir(runsDirOverride), param + "_" + safeModel + ".json.gz");
        }

        private static string CoordKey(double lat, double lon)
        {
            return Math.Round(lat, 2).ToString("0.00", CultureInfo.InvariantCulture) + "," +
                   Math.Round(lon, 2).ToString("0.00", CultureInfo.InvariantCulture);
        }

        public static void UpdateAndAttachPreviousRuns(ForecastResult result, string runsDirOverride = null)
        {
            if (result == null || result.Models == null || result.Models.Count == 0)
                return;

            var paramInfo = CzechData.GetParameterInfo(result.Parameter);
            bool isWind = (result.Parameter == CzechWeatherParameter.WindSpeed10m ||
                           result.Parameter == CzechWeatherParameter.WindGusts10m);

            foreach (var r in CzechData.Regions)
            {
                if (!result.PrevRunRegionSums.ContainsKey(r.Code))
                    result.PrevRunRegionSums[r.Code] = new Dictionary<string, double?>();
            }

            foreach (var model in result.Models)
            {
                try
                {
                    ProcessSingleModelRun(result, model.Id, paramInfo, isWind, runsDirOverride);
                }
                catch (Exception ex)
                {
                    AppLogger.Warn("RunHistoryStore (" + model.Id + "): " + ex.Message);
                }
            }
        }

        private static void ProcessSingleModelRun(
            ForecastResult result,
            string modelId,
            WeatherParameterInfo paramInfo,
            bool isWind,
            string runsDirOverride)
        {
            string curRunLabel = null;
            if (result.ModelRunTimes != null)
                result.ModelRunTimes.TryGetValue(modelId, out curRunLabel);

            if (string.IsNullOrWhiteSpace(curRunLabel))
            {
                DateTime u = DateTime.UtcNow;
                int cyc = (u.Hour / 6) * 6;
                curRunLabel = string.Format(CultureInfo.InvariantCulture, "{0:dd.MM.yyyy} ({1:00}Z)", u, cyc);
            }

            string path = GetStorePath(result.Parameter, modelId, runsDirOverride);
            RunHistoryStoreFile storeRoot = LoadGzipJson(path);

            RunSnapshotDto latestSnap = storeRoot != null ? storeRoot.Latest : null;
            RunSnapshotDto prevSnap = storeRoot != null ? storeRoot.Previous : null;

            RunSnapshotDto curSnap = BuildSnapshot(result, modelId, curRunLabel, isWind);

            if (latestSnap != null)
            {
                string latestLabel = latestSnap.RunLabel ?? "";
                if (!string.Equals(latestLabel, curRunLabel, StringComparison.OrdinalIgnoreCase))
                {
                    prevSnap = latestSnap;
                    latestSnap = curSnap;
                }
                else
                {
                    latestSnap = MergeSnapshotsSameRun(latestSnap, curSnap);
                }
            }
            else
            {
                latestSnap = curSnap;
            }

            var newRoot = new RunHistoryStoreFile
            {
                Latest = latestSnap,
                Previous = prevSnap
            };

            SaveGzipJson(path, newRoot);

            if (prevSnap != null)
            {
                AttachPreviousSnapshot(result, modelId, prevSnap, paramInfo, isWind);
            }
        }

        private static RunSnapshotDto BuildSnapshot(ForecastResult result, string modelId, string runLabel, bool isWind)
        {
            // Normalize wind values to m/s when persisting so unit toggles stay consistent
            double toCanonical = (isWind && !result.WindInMs) ? (1.0 / 3.6) : 1.0;

            var regDict = new Dictionary<string, double?>();
            foreach (var r in CzechData.Regions)
            {
                double? rv = null;
                if (result.RegionModelSums.ContainsKey(r.Code))
                    result.RegionModelSums[r.Code].TryGetValue(modelId, out rv);
                if (rv.HasValue)
                    regDict[r.Code] = Math.Round(rv.Value * toCanonical, 2);
            }

            var ptsDict = new Dictionary<string, double?[]>();
            if (result.GridPoints != null)
            {
                foreach (var gp in result.GridPoints)
                {
                    string ck = CoordKey(gp.Latitude, gp.Longitude);
                    double?[] ser;
                    if (gp.ModelSeries != null && gp.ModelSeries.TryGetValue(modelId, out ser) && ser != null)
                    {
                        var arr = new double?[ser.Length];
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

            return new RunSnapshotDto
            {
                RunLabel = runLabel,
                SavedUtc = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture),
                TimeSteps = result.TimeSteps != null ? result.TimeSteps.ToArray() : Array.Empty<string>(),
                Regions = regDict,
                GridSeries = ptsDict
            };
        }

        private static RunSnapshotDto MergeSnapshotsSameRun(RunSnapshotDto oldSnap, RunSnapshotDto newSnap)
        {
            return newSnap;
        }

        private static void AttachPreviousSnapshot(
            ForecastResult result,
            string modelId,
            RunSnapshotDto prevSnap,
            WeatherParameterInfo paramInfo,
            bool isWind)
        {
            if (!string.IsNullOrEmpty(prevSnap.RunLabel))
                result.PreviousModelRunLabels[modelId] = prevSnap.RunLabel;

            double fromCanonical = (isWind && !result.WindInMs) ? 3.6 : 1.0;

            var prevStepIdx = new Dictionary<string, int>();
            if (prevSnap.TimeSteps != null)
            {
                for (int i = 0; i < prevSnap.TimeSteps.Length; i++)
                {
                    string ts = prevSnap.TimeSteps[i];
                    if (!string.IsNullOrEmpty(ts) && !prevStepIdx.ContainsKey(ts))
                        prevStepIdx[ts] = i;
                }
            }

            if (prevSnap.GridSeries != null && result.GridPoints != null && result.TimeSteps != null && result.TimeSteps.Count > 0)
            {
                int stepCount = result.TimeSteps.Count;
                foreach (var gp in result.GridPoints)
                {
                    string ck = CoordKey(gp.Latitude, gp.Longitude);
                    double?[] rawArr;
                    if (!prevSnap.GridSeries.TryGetValue(ck, out rawArr) || rawArr == null) continue;

                    var aligned = new double?[stepCount];
                    double sum = 0, max = double.MinValue, min = double.MaxValue;
                    int cnt = 0;

                    for (int t = 0; t < stepCount; t++)
                    {
                        int pi;
                        if (prevStepIdx.TryGetValue(result.TimeSteps[t], out pi) && pi < rawArr.Length && rawArr[pi].HasValue)
                        {
                            double val = Math.Round(rawArr[pi].Value * fromCanonical, 2);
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

            foreach (var r in CzechData.Regions)
            {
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
                else if (prevSnap.Regions != null && prevSnap.Regions.TryGetValue(r.Code, out double? regPrev) && regPrev.HasValue)
                {
                    result.PrevRunRegionSums[r.Code][modelId] = Math.Round(regPrev.Value * fromCanonical, 2);
                }
            }
        }

        private static RunHistoryStoreFile LoadGzipJson(string path)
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
                        return JsonSerializer.Deserialize<RunHistoryStoreFile>(json, _jsonOptions);
                    }
                }
                catch
                {
                    return null;
                }
            }
        }

        private static void SaveGzipJson(string path, RunHistoryStoreFile root)
        {
            lock (_sync)
            {
                try
                {
                    string json = JsonSerializer.Serialize(root, _jsonOptions);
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

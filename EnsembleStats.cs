using System;
using System.Collections.Generic;
using System.Globalization;

namespace MeteoSrazky
{
    public class ModelVerificationStats
    {
        public string ModelId { get; set; }
        public string ModelDisplayName { get; set; }
        public double Bias { get; set; }
        public double Mae { get; set; }
        public double Rmse { get; set; }
        public int SampleCount { get; set; }
        public int StationCount { get; set; }
        public bool IsBestMae { get; set; }
    }

    public class ChmiVerificationSummary
    {
        public Dictionary<string, ModelVerificationStats> ByModel { get; set; }
        public ModelVerificationStats EnsembleMedian { get; set; }
        public ModelVerificationStats EnsembleMean { get; set; }
        public string BestModelId { get; set; }
        public string BestModelName { get; set; }
        public int MatchedHours { get; set; }
        public int MatchedStations { get; set; }
        public bool UsedNearestLeadFallback { get; set; }

        public ChmiVerificationSummary()
        {
            ByModel = new Dictionary<string, ModelVerificationStats>();
        }
    }

    public static class EnsembleStats
    {
        public const string KeyMean = "prumer_modelu";
        public const string KeyMedian = "median_modelu";
        public const string KeyP10 = "p10_modelu";
        public const string KeyP90 = "p90_modelu";
        public const string KeyMax = "max_modelu";
        public const string KeySpread = "rozptyl_modelu";
        public const string KeyAgreement = "shoda_modelu";

        public static bool IsSummaryMapKey(string key)
        {
            return key == KeyMean ||
                   key == KeyMedian ||
                   key == KeyP10 ||
                   key == KeyP90 ||
                   key == KeyMax ||
                   key == KeySpread ||
                   key == KeyAgreement;
        }

        public static bool IsBelowThresholdWarning(WeatherParameter param)
        {
            return param == WeatherParameter.Temperature2mMin || param == WeatherParameter.UtciMin;
        }

        public static bool ExceedsThreshold(double val, double threshold, WeatherParameter param)
        {
            return IsBelowThresholdWarning(param) ? (val <= threshold) : (val >= threshold);
        }

        public static double? ComputePercentile(List<double> values, double percentile)
        {
            if (values == null || values.Count == 0)
                return null;

            var sorted = new List<double>(values);
            sorted.Sort();
            if (sorted.Count == 1)
                return Math.Round(sorted[0], 2);

            double pos = (percentile / 100.0) * (sorted.Count - 1);
            int lower = (int)Math.Floor(pos);
            int upper = (int)Math.Ceiling(pos);
            if (lower == upper)
                return Math.Round(sorted[lower], 2);

            double weight = pos - lower;
            double interp = sorted[lower] * (1.0 - weight) + sorted[upper] * weight;
            return Math.Round(interp, 2);
        }

        public static double? ComputeSummaryFromValues(
            List<double> validValues,
            string summaryKey,
            double effectiveThreshold,
            WeatherParameter param,
            out int agreeHits,
            out int totalCount)
        {
            agreeHits = 0;
            totalCount = validValues != null ? validValues.Count : 0;
            if (validValues == null || validValues.Count == 0)
                return null;

            double sum = 0;
            double min = double.MaxValue;
            double max = double.MinValue;
            for (int i = 0; i < validValues.Count; i++)
            {
                double v = validValues[i];
                sum += v;
                if (v < min) min = v;
                if (v > max) max = v;
                if (ExceedsThreshold(v, effectiveThreshold, param))
                    agreeHits++;
            }

            if (summaryKey == KeyMean)
                return Math.Round(sum / validValues.Count, 2);
            if (summaryKey == KeyMedian)
                return ComputePercentile(validValues, 50.0);
            if (summaryKey == KeyP10)
                return ComputePercentile(validValues, 10.0);
            if (summaryKey == KeyP90)
                return ComputePercentile(validValues, 90.0);
            if (summaryKey == KeyMax)
                return Math.Round(IsBelowThresholdWarning(param) ? min : max, 2);
            if (summaryKey == KeySpread)
                return Math.Round(max - min, 2);
            if (summaryKey == KeyAgreement)
                return Math.Round((agreeHits * 100.0) / validValues.Count, 1);

            return null;
        }

        public static bool IsModelRunStale(ForecastResult result, string modelId)
        {
            if (result == null || result.ModelRunUtcTimes == null || string.IsNullOrEmpty(modelId))
                return false;

            DateTime utcRun;
            if (!result.ModelRunUtcTimes.TryGetValue(modelId, out utcRun))
                return false;

            return (DateTime.UtcNow - utcRun).TotalHours > 12.0;
        }

        public static double? GetModelRunAgeHours(ForecastResult result, string modelId)
        {
            if (result == null || result.ModelRunUtcTimes == null || string.IsNullOrEmpty(modelId))
                return null;

            DateTime utcRun;
            if (!result.ModelRunUtcTimes.TryGetValue(modelId, out utcRun))
                return null;

            return Math.Max(0.0, (DateTime.UtcNow - utcRun).TotalHours);
        }

        public static string FormatShortModelRun(ForecastResult result, string modelId, bool includeDate)
        {
            if (result == null || string.IsNullOrEmpty(modelId))
                return null;

            DateTime utcRun;
            if (result.ModelRunUtcTimes != null && result.ModelRunUtcTimes.TryGetValue(modelId, out utcRun))
            {
                if (includeDate || utcRun.Date != DateTime.UtcNow.Date)
                    return utcRun.ToString("dd.MM. HH'Z'", CultureInfo.InvariantCulture);
                return utcRun.ToString("HH'Z'", CultureInfo.InvariantCulture);
            }

            string rt;
            if (result.ModelRunTimes != null && result.ModelRunTimes.TryGetValue(modelId, out rt) && !string.IsNullOrEmpty(rt))
            {
                int p1 = rt.LastIndexOf('(');
                int p2 = rt.LastIndexOf(')');
                if (p1 >= 0 && p2 > p1 + 1)
                    return rt.Substring(p1 + 1, p2 - p1 - 1).Trim();
                return rt;
            }

            return null;
        }

        public static string FormatModelNameWithRun(ForecastResult result, string modelId, string displayName, bool includeDate)
        {
            string baseName = displayName ?? modelId ?? "";
            string run = FormatShortModelRun(result, modelId, includeDate);
            if (string.IsNullOrEmpty(run))
                return baseName;
            return baseName + " [" + run + "]";
        }

        public static void SnapshotBaseValues(ForecastResult result)
        {
            if (result == null) return;

            result.BaseRegionModelSums.Clear();
            foreach (var kv in result.RegionModelSums)
            {
                var copy = new Dictionary<string, double?>();
                foreach (var mkv in kv.Value)
                    copy[mkv.Key] = mkv.Value;
                result.BaseRegionModelSums[kv.Key] = copy;
            }

            if (result.GridPoints != null)
            {
                foreach (var gp in result.GridPoints)
                {
                    gp.BaseModelValues.Clear();
                    foreach (var mkv in gp.ModelValues)
                        gp.BaseModelValues[mkv.Key] = mkv.Value;
                }
            }
        }

        public static void ApplyRollingWindow(ForecastResult result, int windowHours)
        {
            if (result == null) return;
            result.RollingWindowHours = windowHours;

            if (windowHours <= 0)
            {
                // Restore full-period base values
                foreach (var kv in result.BaseRegionModelSums)
                {
                    if (!result.RegionModelSums.ContainsKey(kv.Key))
                        result.RegionModelSums[kv.Key] = new Dictionary<string, double?>();
                    foreach (var mkv in kv.Value)
                        result.RegionModelSums[kv.Key][mkv.Key] = mkv.Value;
                }

                if (result.GridPoints != null)
                {
                    foreach (var gp in result.GridPoints)
                    {
                        foreach (var mkv in gp.BaseModelValues)
                            gp.ModelValues[mkv.Key] = mkv.Value;
                    }
                }
                return;
            }

            var paramInfo = CzechData.GetParameterInfo(result.Parameter);
            DateTime[] stepTimes = ParseStepTimes(result.TimeSteps);
            bool isCategorical = (result.Parameter == WeatherParameter.WinterRoadIndex || result.Parameter == WeatherParameter.SignificantWeather);

            if (result.GridPoints != null)
            {
                foreach (var gp in result.GridPoints)
                {
                    foreach (var m in result.Models)
                    {
                        double?[] series;
                        if (gp.ModelSeries != null && gp.ModelSeries.TryGetValue(m.Id, out series) && series != null && series.Length > 0)
                        {
                            if (result.Parameter == WeatherParameter.SunshineDuration)
                            {
                                gp.ModelValues[m.Id] = ComputeMaxSlidingSunshineWindow(series, result.TimeSteps, windowHours, gp.Latitude, gp.Longitude);
                            }
                            else
                            {
                                gp.ModelValues[m.Id] = ComputeMaxSlidingWindow(series, stepTimes, windowHours, paramInfo.Aggregation, isCategorical);
                            }
                        }
                    }
                }
            }

            // Recompute regional values from RegionModelSeries first, falling back to nearest grid point
            foreach (var r in CzechData.Regions)
            {
                GeoGridPoint nearest = FindNearestGridPoint(result.GridPoints, r.Latitude, r.Longitude);
                foreach (var m in result.Models)
                {
                    double?[] regSer = null;
                    if (result.RegionModelSeries != null && result.RegionModelSeries.ContainsKey(r.Code))
                        result.RegionModelSeries[r.Code].TryGetValue(m.Id, out regSer);

                    if (regSer != null && regSer.Length > 0)
                    {
                        if (result.Parameter == WeatherParameter.SunshineDuration)
                            result.RegionModelSums[r.Code][m.Id] = ComputeMaxSlidingSunshineWindow(regSer, result.TimeSteps, windowHours, r.Latitude, r.Longitude);
                        else
                            result.RegionModelSums[r.Code][m.Id] = ComputeMaxSlidingWindow(regSer, stepTimes, windowHours, paramInfo.Aggregation, isCategorical);
                    }
                    else if (nearest != null && nearest.ModelValues.ContainsKey(m.Id) && nearest.ModelValues[m.Id].HasValue)
                    {
                        result.RegionModelSums[r.Code][m.Id] = nearest.ModelValues[m.Id];
                    }
                    else if (result.BaseRegionModelSums.ContainsKey(r.Code) && result.BaseRegionModelSums[r.Code].ContainsKey(m.Id))
                    {
                        // For regional-only models without hourly series (e.g. Meteologix), leave null in short window mode to avoid false comparison
                        result.RegionModelSums[r.Code][m.Id] = null;
                    }
                }
            }
        }

        private static DateTime[] ParseStepTimes(List<string> timeSteps)
        {
            if (timeSteps == null || timeSteps.Count == 0)
                return null;
            var arr = new DateTime[timeSteps.Count];
            for (int i = 0; i < timeSteps.Count; i++)
            {
                DateTime dt;
                if (!DateTime.TryParse(timeSteps[i], CultureInfo.InvariantCulture, DateTimeStyles.None, out dt))
                    return null;
                arr[i] = dt;
            }
            return arr;
        }

        private static GeoGridPoint FindNearestGridPoint(List<GeoGridPoint> pts, double lat, double lon)
        {
            if (pts == null || pts.Count == 0) return null;
            GeoGridPoint best = null;
            double bestD2 = double.MaxValue;
            for (int i = 0; i < pts.Count; i++)
            {
                double dLat = pts[i].Latitude - lat;
                double dLon = (pts[i].Longitude - lon) * 0.65;
                double d2 = dLat * dLat + dLon * dLon;
                if (d2 < bestD2)
                {
                    bestD2 = d2;
                    best = pts[i];
                }
            }
            return best;
        }

        public static double? ComputeMaxSlidingWindow(double?[] series, int windowHours, TimeAggregation agg)
        {
            return ComputeMaxSlidingWindow(series, null, windowHours, agg, false);
        }

        public static double? ComputeMaxSlidingWindow(double?[] series, DateTime[] stepTimes, int windowHours, TimeAggregation agg, bool isCategorical)
        {
            if (series == null || series.Length == 0)
                return null;

            bool useRollingMean = (windowHours >= 3 && agg != TimeAggregation.Sum && !isCategorical);
            double best = agg == TimeAggregation.Min ? double.MaxValue : double.MinValue;
            bool anyValid = false;

            if (stepTimes != null && stepTimes.Length == series.Length && series.Length >= 1)
            {
                double stepH = 1.0;
                if (series.Length >= 2)
                {
                    double minDelta = double.MaxValue;
                    for (int i = 1; i < stepTimes.Length; i++)
                    {
                        double dh = (stepTimes[i] - stepTimes[i - 1]).TotalHours;
                        if (dh > 0.01 && dh < minDelta) minDelta = dh;
                    }
                    if (minDelta < double.MaxValue) stepH = Math.Max(1.0, minDelta);
                }

                DateTime periodStart = stepTimes[0];
                DateTime periodEnd = stepTimes[series.Length - 1].AddHours(stepH);
                double totalSpanH = Math.Max(stepH, (periodEnd - periodStart).TotalHours);
                double effWinH = Math.Max(stepH, Math.Min((double)windowHours, totalSpanH));

                for (int start = 0; start < series.Length; start++)
                {
                    DateTime wStart = stepTimes[start];
                    DateTime wEnd = wStart.AddHours(effWinH);
                    if (wEnd > periodEnd.AddMinutes(1))
                        break;

                    double sum = 0;
                    double wMax = double.MinValue;
                    double wMin = double.MaxValue;
                    int cnt = 0;

                    for (int k = start; k < series.Length; k++)
                    {
                        if (stepTimes[k] >= wEnd) break;
                        double? v = series[k];
                        if (v.HasValue)
                        {
                            sum += v.Value;
                            if (v.Value > wMax) wMax = v.Value;
                            if (v.Value < wMin) wMin = v.Value;
                            cnt++;
                        }
                    }

                    if (cnt == 0) continue;

                    double windowVal;
                    if (agg == TimeAggregation.Sum)
                        windowVal = sum;
                    else if (useRollingMean || agg == TimeAggregation.Mean)
                        windowVal = sum / cnt;
                    else if (agg == TimeAggregation.Min)
                        windowVal = wMin;
                    else
                        windowVal = wMax;

                    if (!anyValid)
                    {
                        best = windowVal;
                        anyValid = true;
                    }
                    else if (agg == TimeAggregation.Min)
                    {
                        if (windowVal < best) best = windowVal;
                    }
                    else
                    {
                        if (windowVal > best) best = windowVal;
                    }
                }

                return anyValid ? (double?)Math.Round(best, 2) : null;
            }

            int w = Math.Max(1, Math.Min(windowHours, series.Length));
            for (int start = 0; start <= series.Length - w; start++)
            {
                double sum = 0;
                double wMax = double.MinValue;
                double wMin = double.MaxValue;
                int cnt = 0;

                for (int k = 0; k < w; k++)
                {
                    double? v = series[start + k];
                    if (v.HasValue)
                    {
                        sum += v.Value;
                        if (v.Value > wMax) wMax = v.Value;
                        if (v.Value < wMin) wMin = v.Value;
                        cnt++;
                    }
                }

                if (cnt == 0) continue;

                double windowVal;
                if (agg == TimeAggregation.Sum)
                    windowVal = sum;
                else if (useRollingMean || agg == TimeAggregation.Mean)
                    windowVal = sum / cnt;
                else if (agg == TimeAggregation.Min)
                    windowVal = wMin;
                else
                    windowVal = wMax;

                if (!anyValid)
                {
                    best = windowVal;
                    anyValid = true;
                }
                else if (agg == TimeAggregation.Min)
                {
                    if (windowVal < best) best = windowVal;
                }
                else
                {
                    if (windowVal > best) best = windowVal;
                }
            }

            return anyValid ? (double?)Math.Round(best, 2) : null;
        }

        private static double? ComputeMaxSlidingSunshineWindow(double?[] series, List<string> timeSteps, int windowHours, double latDeg, double lonDeg)
        {
            if (series == null || series.Length == 0)
                return null;

            int w = Math.Max(1, Math.Min(windowHours, series.Length));
            double minDaylight = Math.Min(0.5, w * 0.25);
            double best = double.MinValue;
            double fallbackBest = double.MinValue;
            bool anyValid = false;
            bool anyFallback = false;

            for (int start = 0; start <= series.Length - w; start++)
            {
                double sH, dH;
                double? pct = SunshineCalculator.AggregateWindowSunshinePct(series, timeSteps, start, w, latDeg, lonDeg, out sH, out dH);
                if (pct.HasValue)
                {
                    if (dH >= minDaylight)
                    {
                        if (!anyValid || pct.Value > best)
                        {
                            best = pct.Value;
                            anyValid = true;
                        }
                    }
                    else if (!anyFallback || pct.Value > fallbackBest)
                    {
                        fallbackBest = pct.Value;
                        anyFallback = true;
                    }
                }
            }
            if (anyValid) return (double?)Math.Round(best, 1);
            return anyFallback ? (double?)Math.Round(fallbackBest, 1) : null;
        }

        private sealed class VerifAccum
        {
            public double SumErr;
            public double SumAbsErr;
            public double SumSqErr;
            public int Count;
            public HashSet<string> Stations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            public void Add(string wsi, double err)
            {
                SumErr += err;
                SumAbsErr += Math.Abs(err);
                SumSqErr += err * err;
                Count++;
                if (!string.IsNullOrEmpty(wsi))
                    Stations.Add(wsi);
            }

            public ModelVerificationStats ToStats(string id, string name)
            {
                if (Count <= 0) return null;
                return new ModelVerificationStats
                {
                    ModelId = id,
                    ModelDisplayName = name,
                    Bias = Math.Round(SumErr / Count, 2),
                    Mae = Math.Round(SumAbsErr / Count, 2),
                    Rmse = Math.Round(Math.Sqrt(SumSqErr / Count), 2),
                    SampleCount = Count,
                    StationCount = Stations.Count
                };
            }
        }

        /// <summary>
        /// Computes live verification metrics (Bias = Model - Obs, MAE, RMSE) for every model
        /// and ensemble summary against matched ČHMÚ OpenData station observations.
        /// </summary>
        public static ChmiVerificationSummary ComputeChmiVerification(ForecastResult result)
        {
            if (result == null ||
                !ChmiOpenDataService.IsParameterSupported(result.Parameter) ||
                result.ChmiStations == null || result.ChmiStations.Count == 0 ||
                result.GridPoints == null || result.GridPoints.Count == 0 ||
                result.Models == null || result.Models.Count == 0 ||
                result.TimeSteps == null || result.TimeSteps.Count == 0)
            {
                return null;
            }

            bool isWind = (result.Parameter == WeatherParameter.WindSpeed10m ||
                           result.Parameter == WeatherParameter.WindGusts10m);
            double obsScale = (isWind && !result.WindInMs) ? 3.6 : 1.0;

            // Match each ČHMÚ station to nearest model grid point within 35 km
            var pairs = new List<Tuple<ChmiStationObservation, GeoGridPoint>>();
            for (int i = 0; i < result.ChmiStations.Count; i++)
            {
                var st = result.ChmiStations[i];
                if (st == null) continue;
                GeoGridPoint bestGp = null;
                double bestKm = 35.0;
                double cosLat = Math.Cos(st.Latitude * Math.PI / 180.0);
                for (int g = 0; g < result.GridPoints.Count; g++)
                {
                    var gp = result.GridPoints[g];
                    double dLatKm = (gp.Latitude - st.Latitude) * 111.1;
                    double dLonKm = (gp.Longitude - st.Longitude) * 111.1 * cosLat;
                    double km = Math.Sqrt(dLatKm * dLatKm + dLonKm * dLonKm);
                    if (km < bestKm)
                    {
                        bestKm = km;
                        bestGp = gp;
                    }
                }
                if (bestGp != null)
                    pairs.Add(Tuple.Create(st, bestGp));
            }

            if (pairs.Count == 0)
                return null;

            // Determine candidate step indices
            var stepIndices = new List<int>();
            if (result.SelectedTimeStepIndex >= 0 && result.SelectedTimeStepIndex < result.TimeSteps.Count)
            {
                stepIndices.Add(result.SelectedTimeStepIndex);
            }
            else
            {
                for (int s = 0; s < result.TimeSteps.Count; s++)
                    stepIndices.Add(s);
            }

            var modelAcc = new Dictionary<string, VerifAccum>();
            foreach (var m in result.Models)
                modelAcc[m.Id] = new VerifAccum();
            var medAcc = new VerifAccum();
            var avgAcc = new VerifAccum();

            var matchedHourKeys = new HashSet<string>(StringComparer.Ordinal);
            var matchedStationIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var ensVals = new List<double>(result.Models.Count);

            // Pass 1: Exact hourly timestamp overlap (TimeSteps[s] == ChmiStation.HourlyValues[key])
            for (int si = 0; si < stepIndices.Count; si++)
            {
                int stepIdx = stepIndices[si];
                string timeKey = result.TimeSteps[stepIdx];
                if (string.IsNullOrEmpty(timeKey)) continue;

                for (int p = 0; p < pairs.Count; p++)
                {
                    var st = pairs[p].Item1;
                    var gp = pairs[p].Item2;
                    double? obsRaw;
                    if (st.HourlyValues == null || !st.HourlyValues.TryGetValue(timeKey, out obsRaw) || !obsRaw.HasValue)
                        continue;

                    double obsVal = obsRaw.Value * obsScale;
                    ensVals.Clear();
                    bool anyModel = false;

                    for (int mi = 0; mi < result.Models.Count; mi++)
                    {
                        string mId = result.Models[mi].Id;
                        double?[] series;
                        if (gp.ModelSeries != null &&
                            gp.ModelSeries.TryGetValue(mId, out series) &&
                            series != null && stepIdx < series.Length &&
                            series[stepIdx].HasValue)
                        {
                            double mVal = series[stepIdx].Value;
                            modelAcc[mId].Add(st.Wsi, mVal - obsVal);
                            ensVals.Add(mVal);
                            anyModel = true;
                        }
                    }

                    if (anyModel)
                    {
                        matchedHourKeys.Add(timeKey);
                        matchedStationIds.Add(st.Wsi);
                        double? med = ComputePercentile(ensVals, 50.0);
                        if (med.HasValue)
                            medAcc.Add(st.Wsi, med.Value - obsVal);
                        double sumE = 0;
                        for (int k = 0; k < ensVals.Count; k++) sumE += ensVals[k];
                        avgAcc.Add(st.Wsi, (sumE / ensVals.Count) - obsVal);
                    }
                }
            }

            bool usedLeadFallback = false;

            // Pass 2: If forecast window starts within <= 3 hours of latest observation (no exact past overlap yet),
            // verify lead-0 step against current station value. Do NOT verify far-future windows (> 3 h away).
            if (matchedHourKeys.Count == 0 && result.SelectedTimeStepIndex < 0 && result.TimeSteps.Count > 0)
            {
                DateTime firstStepDt;
                if (DateTime.TryParseExact(result.TimeSteps[0], "yyyy-MM-ddTHH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out firstStepDt))
                {
                    for (int p = 0; p < pairs.Count; p++)
                    {
                        var st = pairs[p].Item1;
                        var gp = pairs[p].Item2;
                        if (!st.CurrentValue.HasValue || st.ObservedAtLocal == DateTime.MinValue)
                            continue;
                        if (Math.Abs((firstStepDt - st.ObservedAtLocal).TotalHours) > 3.0)
                            continue;

                        double obsVal = st.CurrentValue.Value * obsScale;
                        ensVals.Clear();
                        bool anyModel = false;

                        for (int mi = 0; mi < result.Models.Count; mi++)
                        {
                            string mId = result.Models[mi].Id;
                            double?[] series;
                            if (gp.ModelSeries != null &&
                                gp.ModelSeries.TryGetValue(mId, out series) &&
                                series != null && series.Length > 0 &&
                                series[0].HasValue)
                            {
                                double mVal = series[0].Value;
                                modelAcc[mId].Add(st.Wsi, mVal - obsVal);
                                ensVals.Add(mVal);
                                anyModel = true;
                            }
                        }

                        if (anyModel)
                        {
                            usedLeadFallback = true;
                            matchedStationIds.Add(st.Wsi);
                            double? med = ComputePercentile(ensVals, 50.0);
                            if (med.HasValue)
                                medAcc.Add(st.Wsi, med.Value - obsVal);
                            double sumE = 0;
                            for (int k = 0; k < ensVals.Count; k++) sumE += ensVals[k];
                            avgAcc.Add(st.Wsi, (sumE / ensVals.Count) - obsVal);
                        }
                    }
                }
            }

            if (matchedStationIds.Count == 0)
                return null;

            var summary = new ChmiVerificationSummary
            {
                MatchedHours = usedLeadFallback ? 1 : matchedHourKeys.Count,
                MatchedStations = matchedStationIds.Count,
                UsedNearestLeadFallback = usedLeadFallback,
                EnsembleMedian = medAcc.ToStats(KeyMedian, "Medián"),
                EnsembleMean = avgAcc.ToStats(KeyMean, "Průměr")
            };

            int maxSamples = 0;
            foreach (var m in result.Models)
            {
                var st = modelAcc[m.Id].ToStats(m.Id, m.DisplayName);
                if (st != null)
                {
                    summary.ByModel[m.Id] = st;
                    if (st.SampleCount > maxSamples)
                        maxSamples = st.SampleCount;
                }
            }

            if (summary.ByModel.Count == 0)
                return null;

            int minSamplesForBest = Math.Max(1, maxSamples / 2);
            double bestMae = double.MaxValue;
            string bestId = null;
            string bestName = null;
            foreach (var m in result.Models)
            {
                ModelVerificationStats st;
                if (!summary.ByModel.TryGetValue(m.Id, out st) || st.SampleCount < minSamplesForBest)
                    continue;
                if (st.Mae < bestMae)
                {
                    bestMae = st.Mae;
                    bestId = m.Id;
                    bestName = m.DisplayName;
                }
            }

            if (!string.IsNullOrEmpty(bestId))
            {
                summary.BestModelId = bestId;
                summary.BestModelName = bestName;
                foreach (var kv in summary.ByModel)
                {
                    if (kv.Value.SampleCount >= minSamplesForBest && Math.Abs(kv.Value.Mae - bestMae) <= 0.05)
                        kv.Value.IsBestMae = true;
                }
            }

            return summary;
        }
    }
}

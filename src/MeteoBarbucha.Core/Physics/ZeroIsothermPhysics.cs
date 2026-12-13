using System;
using System.Collections.Generic;

namespace MeteoBarbucha.Core.Physics
{
    public class ZeroIsothermStepInfo
    {
        public double? ZeroTempHpa;
        public double? ZeroTempMeters;
        public bool HasWarmNoseAloft;
        public double? WetBulbZeroHpa;
        public double? WetBulbZeroMeters;
        public double? CclHpa;
        public double? CclMeters;
        public double? ConvectiveTempC;
    }

    public static class ZeroIsothermPhysics
    {
        public static readonly int[] Levels = { 1000, 975, 950, 925, 900, 850, 800, 700, 600, 500 };

        private const double Cp = 1004.0;
        private const double Lv = 2.501e6;
        private const double Eps = 0.622;

        public static double SaturationVaporPressureHpa(double tempC)
        {
            return 6.112 * Math.Exp((17.67 * tempC) / (tempC + 243.5));
        }

        public static double DewPointFromVaporPressure(double eHpa)
        {
            double clamped = Math.Max(0.01, eHpa);
            double lnRatio = Math.Log(clamped / 6.112);
            return (243.5 * lnRatio) / (17.67 - lnRatio);
        }

        public static double ComputeDewPointC(double tempC, double rhPct)
        {
            double rh = Math.Max(1.0, Math.Min(100.0, rhPct));
            double e = (rh / 100.0) * SaturationVaporPressureHpa(tempC);
            return DewPointFromVaporPressure(e);
        }

        /// <summary>
        /// Exact isobaric wet-bulb temperature Tw (°C) at pressure pHpa (hPa)
        /// by solving e_s(Tw) + (Cp * p / (Eps * Lv)) * (Tw - T) = (RH / 100) * e_s(T).
        /// </summary>
        public static double ComputeIsobaricWetBulbC(double tempC, double rhPct, double pHpa)
        {
            double rh = Math.Max(1.0, Math.Min(100.0, rhPct));
            if (rh >= 99.9) return tempC;

            double es = SaturationVaporPressureHpa(tempC);
            double e = (rh / 100.0) * es;
            double td = DewPointFromVaporPressure(e);
            double gamma = (Cp * Math.Max(100.0, pHpa)) / (Eps * Lv);

            double lo = td - 0.5;
            double hi = tempC + 0.5;
            for (int iter = 0; iter < 28; iter++)
            {
                double mid = 0.5 * (lo + hi);
                double f = SaturationVaporPressureHpa(mid) + gamma * (mid - tempC) - e;
                if (f > 0.0)
                    hi = mid;
                else
                    lo = mid;
            }
            return 0.5 * (lo + hi);
        }

        public static double ComputeWetBulbTemperature(double tempC, double rhPct, double pressureHpa)
        {
            return ComputeIsobaricWetBulbC(tempC, rhPct, pressureHpa);
        }

        /// <summary>
        /// Computes saturation mixing ratio r (kg/kg) at dewpoint tdC and pressure pHpa.
        /// </summary>
        public static double MixingRatioFromDewPoint(double tdC, double pHpa)
        {
            double e = SaturationVaporPressureHpa(tdC);
            double denom = Math.Max(10.0, pHpa - e);
            return Eps * e / denom;
        }

        /// <summary>
        /// Saturation temperature (°C) along constant mixing ratio line r at pressure pHpa.
        /// </summary>
        public static double SaturationTempForMixingRatio(double mixingRatio, double pHpa)
        {
            double e = (mixingRatio * pHpa) / (Eps + mixingRatio);
            return DewPointFromVaporPressure(e);
        }

        /// <summary>
        /// Finds the highest (lowest-pressure) 0 °C crossing in a vertical profile between 1000 and 500 hPa,
        /// and flags whether an elevated warm nose (> 0 °C above a sub-freezing lower layer) exists.
        /// </summary>
        public static double? FindPrimaryZeroCrossingHpa(
            Func<int, double?> getValAtLevel,
            out bool hasWarmNoseAloft)
        {
            hasWarmNoseAloft = false;
            var validP = new List<int>(Levels.Length);
            var validV = new List<double>(Levels.Length);
            for (int i = 0; i < Levels.Length; i++)
            {
                double? v = getValAtLevel(Levels[i]);
                if (v.HasValue)
                {
                    validP.Add(Levels[i]);
                    validV.Add(v.Value);
                }
            }
            if (validP.Count < 2)
                return null;

            bool lowestIsFreezing = validV[0] <= 0.0;
            double? primaryZeroP = null;

            for (int i = 0; i < validP.Count - 1; i++)
            {
                double v1 = validV[i];
                double v2 = validV[i + 1];
                int p1 = validP[i];
                int p2 = validP[i + 1];

                if (lowestIsFreezing && (v1 > 0.1 || v2 > 0.1))
                    hasWarmNoseAloft = true;

                if (v1 > 0.0 && v2 <= 0.0)
                {
                    double frac = v1 / (v1 - v2);
                    double logP = Math.Log(p1) + frac * (Math.Log(p2) - Math.Log(p1));
                    primaryZeroP = Math.Exp(logP);
                }
                else if (v1 <= 0.0 && v2 > 0.0)
                {
                    hasWarmNoseAloft = true;
                }
            }

            if (!primaryZeroP.HasValue)
            {
                if (validV[validV.Count - 1] > 0.0)
                    return 500.0;
                return null; // Entire column <= 0 °C
            }

            return primaryZeroP;
        }

        /// <summary>
        /// Computes the Convective Condensation Level (CCL) as the intersection of the
        /// surface/boundary-layer constant mixing-ratio line with the environmental T(p) curve,
        /// plus the convective temperature Tc (°C) obtained by dry-adiabatic descent to surface pressure.
        /// </summary>
        public static double? ComputeCclHpa(
            double surfacePressureHpa,
            double surfaceTdC,
            Func<double, double?> envTempAtPressure,
            out double? convectiveTempC)
        {
            convectiveTempC = null;
            double pSurf = Math.Max(700.0, Math.Min(1040.0, surfacePressureHpa));
            double r0 = MixingRatioFromDewPoint(surfaceTdC, pSurf);

            double pStart = Math.Min(1000.0, pSurf);
            double? prevDiff = null;
            double prevP = pStart;

            for (double p = pStart; p >= 500.0; p -= 5.0)
            {
                double? tEnv = envTempAtPressure(p);
                if (!tEnv.HasValue) continue;

                double tSat = SaturationTempForMixingRatio(r0, p);
                double diff = tEnv.Value - tSat; // positive when unsaturated; <= 0 at/above CCL

                if (diff <= 0.0)
                {
                    double cclP = p;
                    double cclT = tSat;
                    if (prevDiff.HasValue && prevDiff.Value > 0.0 && prevDiff.Value - diff > 1e-6)
                    {
                        double frac = prevDiff.Value / (prevDiff.Value - diff);
                        cclP = prevP + frac * (p - prevP);
                        cclT = SaturationTempForMixingRatio(r0, cclP);
                    }
                    double tcK = (cclT + 273.15) * Math.Pow(pSurf / cclP, 0.2857);
                    convectiveTempC = tcK - 273.15;
                    return cclP;
                }

                prevDiff = diff;
                prevP = p;
            }

            return null;
        }

        public static double? ComputeCcl(
            double surfacePressureHpa,
            double surfaceTdC,
            Func<double, double?> envTempAtPressure,
            out double? convectiveTempC)
        {
            return ComputeCclHpa(surfacePressureHpa, surfaceTdC, envTempAtPressure, out convectiveTempC);
        }

        /// <summary>
        /// Interpolates a vertical profile value at target pressure pTarget using logarithmic pressure coordinates Math.Log(p).
        /// </summary>
        public static double? InterpolateLevelValue(Dictionary<int, double?[]> map, double pTarget, int stepIndex)
        {
            if (map == null) return null;
            if (pTarget >= Levels[0]) return GetSeriesVal(map, Levels[0], stepIndex);
            if (pTarget <= Levels[Levels.Length - 1]) return GetSeriesVal(map, Levels[Levels.Length - 1], stepIndex);

            for (int i = 0; i < Levels.Length - 1; i++)
            {
                int p1 = Levels[i];
                int p2 = Levels[i + 1];
                if (pTarget <= p1 && pTarget >= p2)
                {
                    double? v1 = GetSeriesVal(map, p1, stepIndex);
                    double? v2 = GetSeriesVal(map, p2, stepIndex);
                    if (!v1.HasValue || !v2.HasValue) return v1 ?? v2;
                    double frac = (Math.Log(p1) - Math.Log(pTarget)) / (Math.Log(p1) - Math.Log(p2));
                    return v1.Value + frac * (v2.Value - v1.Value);
                }
            }
            return null;
        }

        private static double? GetSeriesVal(Dictionary<int, double?[]> map, int p, int stepIndex)
        {
            double?[] arr;
            if (map.TryGetValue(p, out arr) && arr != null && stepIndex >= 0 && stepIndex < arr.Length)
                return arr[stepIndex];
            return null;
        }

        public static int ApproxAltitudeMeters(double hpa)
        {
            return (int)Math.Round(44330.0 * (1.0 - Math.Pow(hpa / 1013.25, 0.1903)));
        }
    }
}

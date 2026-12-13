using System;

namespace MeteoBarbucha.Core.Physics
{
    /// <summary>
    /// Classifies winter and road weather hazards on a 0..5 severity scale:
    /// 0 = Bez zimních jevů / Sucho
    /// 1 = Déšť (mokrá vozovka, T > 0 °C)
    /// 2 = Déšť se sněhem / mokrý sníh
    /// 3 = Sněžení (sněhová pokrývka na vozovce)
    /// 4 = Náledí / namrzání vozovky (zmrazky, jíní)
    /// 5 = Mrznoucí déšť / ledovka (kritické)
    /// </summary>
    public static class WinterRoadCalculator
    {
        public static int ClassifyHour(
            double? temp2mC,
            double? dewPoint2mC,
            double? precipMm,
            double? snowCm,
            double? freezingLevelM,
            double? temp850C,
            double? wmoCode,
            bool recentWetSurface)
        {
            if (!temp2mC.HasValue)
                return 0;

            double t = temp2mC.Value;
            double td = dewPoint2mC ?? (t - 2.0);
            double pr = precipMm ?? 0.0;
            double sn = snowCm ?? 0.0;
            int wmo = wmoCode.HasValue ? (int)Math.Round(wmoCode.Value) : -1;

            // 1. Explicit WMO freezing drizzle / freezing rain codes (56, 57, 66, 67)
            if (wmo == 56 || wmo == 57 || wmo == 66 || wmo == 67)
            {
                if (pr >= 0.05 || t <= 0.8)
                    return 5;
            }

            bool hasPrecip = (pr >= 0.10 || sn >= 0.08);

            if (hasPrecip)
            {
                // Check for warm nose aloft (freezing rain / ice pellets -> Ledovka = 5)
                bool warmAloft = (temp850C.HasValue && temp850C.Value > 0.2) ||
                                 (freezingLevelM.HasValue && freezingLevelM.Value > 950.0 && sn < 0.05);
                if (t <= 0.3 && warmAloft)
                    return 5;

                // Explicit WMO sleet / rain-and-snow mixed codes (68, 69) -> Déšť se sněhem = 2
                if (wmo == 68 || wmo == 69)
                    return 2;

                // Pure snowfall on sub-zero or snow-dominated near-zero road (Sněžení = 3)
                bool snowDominates = (sn >= 0.30 && sn >= pr * 0.65);
                if (t <= 0.2 || (snowDominates && t <= 1.0) || (wmo >= 71 && wmo <= 77 && t <= 0.8) || wmo == 85 || wmo == 86)
                    return 3;

                // Sleet / wet snow transition zone (Déšť se sněhem = 2)
                double wetBulbApprox = t - (t - td) * 0.33;
                if (t <= 1.8 || wetBulbApprox <= 0.6 || sn >= 0.05)
                    return 2;

                // Liquid rain above freezing (Déšť / mokrá vozovka = 1)
                return 1;
            }

            // No active precipitation — check road icing / black ice / hoarfrost (Náledí = 4)
            if (t <= 0.0)
            {
                // Wet road freezing after rain/snow in previous hours -> black ice (náledí / zmrazky)
                if (recentWetSurface)
                    return 4;

                // Hoarfrost / freezing fog deposition on sub-zero road (Td close to T and freezing fog or high RH)
                if ((t - td) <= 1.2 && (wmo == 45 || wmo == 48 || t <= -1.0))
                    return 4;
            }

            return 0;
        }

        public static double?[] ComputeSeries(
            double?[] tempArr,
            double?[] dewArr,
            double?[] precipArr,
            double?[] snowArr,
            double?[] freezeArr,
            double?[] t850Arr,
            double?[] wmoArr)
        {
            if (tempArr == null || tempArr.Length == 0)
                return null;

            int len = tempArr.Length;
            var outArr = new double?[len];
            int wetMemoryHours = 0;

            for (int i = 0; i < len; i++)
            {
                double? t = tempArr[i];
                if (!t.HasValue)
                {
                    outArr[i] = null;
                    continue;
                }

                double? td = (dewArr != null && i < dewArr.Length) ? dewArr[i] : null;
                double? pr = (precipArr != null && i < precipArr.Length) ? precipArr[i] : null;
                double? sn = (snowArr != null && i < snowArr.Length) ? snowArr[i] : null;
                double? frz = (freezeArr != null && i < freezeArr.Length) ? freezeArr[i] : null;
                double? t850 = (t850Arr != null && i < t850Arr.Length) ? t850Arr[i] : null;
                double? wmo = (wmoArr != null && i < wmoArr.Length) ? wmoArr[i] : null;

                bool wasWet = wetMemoryHours > 0;
                int cat = ClassifyHour(t, td, pr, sn, frz, t850, wmo, wasWet);
                outArr[i] = cat;

                if ((pr.HasValue && pr.Value >= 0.1) || (sn.HasValue && sn.Value >= 0.1))
                {
                    wetMemoryHours = 4; // Road remains wet for ~4 hours after precipitation unless dried
                }
                else if (wetMemoryHours > 0)
                {
                    if (t.Value > 4.0)
                        wetMemoryHours = Math.Max(0, wetMemoryHours - 2);
                    else
                        wetMemoryHours--;
                }
            }

            return outArr;
        }

        public static string GetShortLabel(double code)
        {
            int c = (int)Math.Round(code);
            switch (c)
            {
                case 0: return "Bez jevů";
                case 1: return "Déšť";
                case 2: return "Déšť se sn.";
                case 3: return "Sněžení";
                case 4: return "Náledí";
                default: return c >= 5 ? "Ledovka!" : "Bez jevů";
            }
        }

        public static string GetFullLabel(double code)
        {
            int c = (int)Math.Round(code);
            switch (c)
            {
                case 0: return "0 — Bez zimních jevů (sucho)";
                case 1: return "1 — Déšť (mokrá vozovka, >0 °C)";
                case 2: return "2 — Déšť se sněhem / mokrý sníh";
                case 3: return "3 — Sněžení (sníh na vozovce)";
                case 4: return "4 — Náledí / namrzání vozovky";
                default: return c >= 5 ? "5 — Mrznoucí déšť / ledovka!" : "0 — Bez zimních jevů";
            }
        }
    }
}

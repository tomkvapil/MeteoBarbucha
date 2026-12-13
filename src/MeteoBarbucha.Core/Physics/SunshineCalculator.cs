using System;
using System.Collections.Generic;
using System.Globalization;
using MeteoBarbucha.Core.Models;

namespace MeteoBarbucha.Core.Physics
{
    /// <summary>
    /// Computes astronomical daylight duration and relative sunshine duration (%)
    /// over any forecast time window for Czech Republic coordinates (Europe/Prague).
    /// </summary>
    public static class SunshineCalculator
    {
        // Standard WMO / astronomical sunrise/sunset refraction threshold (-0.833 deg)
        private const double SunriseHorizonSin = -0.014538; // sin(-0.833 deg)

        public static DateTime PragueLocalToUtc(DateTime localPrague)
        {
            // EU DST rule: last Sunday of March 02:00 local (01:00 UTC) to last Sunday of October 03:00 local (01:00 UTC)
            int year = localPrague.Year;
            DateTime marchEnd = new DateTime(year, 3, 31);
            DateTime dstStartLocal = marchEnd.AddDays(-(int)marchEnd.DayOfWeek).AddHours(2);

            DateTime octEnd = new DateTime(year, 10, 31);
            DateTime dstEndLocal = octEnd.AddDays(-(int)octEnd.DayOfWeek).AddHours(3);

            bool isSummerTime = (localPrague >= dstStartLocal && localPrague < dstEndLocal);
            return DateTime.SpecifyKind(localPrague.AddHours(isSummerTime ? -2 : -1), DateTimeKind.Utc);
        }

        public static double GetSolarElevationSin(DateTime utcInstant, double latDeg, double lonDeg)
        {
            int doy = utcInstant.DayOfYear;
            double fracHour = utcInstant.Hour + utcInstant.Minute / 60.0 + utcInstant.Second / 3600.0;
            double gamma = 2.0 * Math.PI / 365.0 * (doy - 1 + (fracHour - 12.0) / 24.0);

            // Spencer (1971) equation of time (minutes) and solar declination (radians)
            double eqTimeMin = 229.18 * (0.000075
                + 0.001868 * Math.Cos(gamma)
                - 0.032077 * Math.Sin(gamma)
                - 0.014615 * Math.Cos(2.0 * gamma)
                - 0.040849 * Math.Sin(2.0 * gamma));

            double declRad = 0.006918
                - 0.399912 * Math.Cos(gamma)
                + 0.070257 * Math.Sin(gamma)
                - 0.006758 * Math.Cos(2.0 * gamma)
                + 0.000907 * Math.Sin(2.0 * gamma)
                - 0.002697 * Math.Cos(3.0 * gamma)
                + 0.001480 * Math.Sin(3.0 * gamma);

            double trueSolarTimeMin = fracHour * 60.0 + eqTimeMin + 4.0 * lonDeg;
            double hourAngleDeg = (trueSolarTimeMin / 4.0) - 180.0;
            double hourAngleRad = hourAngleDeg * Math.PI / 180.0;
            double latRad = latDeg * Math.PI / 180.0;

            return Math.Sin(latRad) * Math.Sin(declRad) + Math.Cos(latRad) * Math.Cos(declRad) * Math.Cos(hourAngleRad);
        }

        /// <summary>
        /// Fraction [0.0 .. 1.0] of the preceding hour [localEndHour - 1h .. localEndHour] with sun above horizon.
        /// 1-minute astronomical integration (~0.01 h accuracy). Matches Open-Meteo & Bright Sky convention.
        /// </summary>
        public static double GetPrecedingHourDaylightFraction(DateTime localEndHour, double latDeg, double lonDeg)
        {
            int up = 0;
            const int samples = 60;
            for (int k = 0; k < samples; k++)
            {
                DateTime sampleLocal = localEndHour.AddSeconds(-3570 + k * 60);
                DateTime sampleUtc = PragueLocalToUtc(sampleLocal);
                if (GetSolarElevationSin(sampleUtc, latDeg, lonDeg) > SunriseHorizonSin)
                    up++;
            }
            return (double)up / samples;
        }

        /// <summary>
        /// Fraction [0.0 .. 1.0] of the preceding UTC hour [utcEnd - 1h .. utcEnd] with sun above horizon.
        /// 1-minute astronomical integration (samples = 60).
        /// </summary>
        public static double GetPrecedingHourDaylightFraction(double latDeg, double lonDeg, DateTime utcEnd)
        {
            DateTime utcBase = utcEnd.Kind == DateTimeKind.Local
                ? utcEnd.ToUniversalTime()
                : DateTime.SpecifyKind(utcEnd, DateTimeKind.Utc);

            int up = 0;
            const int samples = 60;
            for (int k = 0; k < samples; k++)
            {
                DateTime sampleUtc = utcBase.AddSeconds(-3570 + k * 60);
                if (GetSolarElevationSin(sampleUtc, latDeg, lonDeg) > SunriseHorizonSin)
                    up++;
            }
            return (double)up / samples;
        }

        /// <summary>
        /// Fraction [0.0 .. 1.0] of the following hour [localStartHour .. localStartHour + 1h] with sun above horizon.
        /// 1-minute astronomical integration (~0.01 h accuracy).
        /// </summary>
        public static double GetFollowingHourDaylightFraction(DateTime localStartHour, double latDeg, double lonDeg)
        {
            int up = 0;
            const int samples = 60;
            for (int k = 0; k < samples; k++)
            {
                DateTime sampleLocal = localStartHour.AddSeconds(30 + k * 60);
                DateTime sampleUtc = PragueLocalToUtc(sampleLocal);
                if (GetSolarElevationSin(sampleUtc, latDeg, lonDeg) > SunriseHorizonSin)
                    up++;
            }
            return (double)up / samples;
        }

        /// <summary>
        /// Converts Open-Meteo sunshine_duration seconds (0..3600) into % of that hour (0..100).
        /// Clamps minor negative GRIB artifacts (e.g. -1.0 s).
        /// </summary>
        public static double SecondsToHourPct(double seconds)
        {
            double clamped = Math.Max(0.0, Math.Min(3600.0, seconds));
            return Math.Round((clamped / 3600.0) * 100.0, 2);
        }

        /// <summary>
        /// Computes relative sunshine duration (%) over a window of hourly series values (each 0..100 % of 1 hour),
        /// normalized by astronomical daylight hours in that exact window.
        /// </summary>
        public static double? AggregateWindowSunshinePct(
            double?[] hourlyPctOfHourSeries,
            IList<string> timeSteps,
            int startIndex,
            int count,
            double latDeg,
            double lonDeg,
            out double actualSunHours,
            out double possibleDaylightHours)
        {
            actualSunHours = 0.0;
            possibleDaylightHours = 0.0;

            if (hourlyPctOfHourSeries == null || hourlyPctOfHourSeries.Length == 0 || count <= 0)
                return null;

            int endExclusive = Math.Min(hourlyPctOfHourSeries.Length, startIndex + count);
            int validCnt = 0;

            for (int i = Math.Max(0, startIndex); i < endExclusive; i++)
            {
                if (!hourlyPctOfHourSeries[i].HasValue)
                    continue;

                validCnt++;
                double hSun = Math.Max(0.0, Math.Min(1.0, hourlyPctOfHourSeries[i].Value / 100.0));
                actualSunHours += hSun;

                double hDay = 0.5;
                if (timeSteps != null && i < timeSteps.Count)
                {
                    DateTime dt;
                    if (DateTime.TryParse(timeSteps[i], CultureInfo.InvariantCulture, DateTimeStyles.None, out dt))
                    {
                        hDay = GetPrecedingHourDaylightFraction(dt, latDeg, lonDeg);
                    }
                }
                possibleDaylightHours += hDay;
            }

            if (validCnt == 0)
                return null;

            actualSunHours = Math.Round(actualSunHours, 2);
            possibleDaylightHours = Math.Round(possibleDaylightHours, 2);

            if (possibleDaylightHours < 0.05)
            {
                // Pure nighttime window
                return 0.0;
            }

            double pct = (actualSunHours / possibleDaylightHours) * 100.0;
            return Math.Round(Math.Max(0.0, Math.Min(100.0, pct)), 1);
        }

        public static double? ComputePointSunshineHoursAndDaylight(
            GeoGridPoint gp,
            string modelId,
            ForecastResult result,
            out double sunHours,
            out double daylightHours)
        {
            sunHours = 0.0;
            daylightHours = 0.0;
            if (gp == null || result == null || string.IsNullOrEmpty(modelId))
                return null;

            double?[] ser;
            if (gp.ModelSeries == null || !gp.ModelSeries.TryGetValue(modelId, out ser) || ser == null)
                return null;

            if (result.SelectedTimeStepIndex >= 0 && result.SelectedTimeStepIndex < ser.Length)
            {
                return AggregateWindowSunshinePct(ser, result.TimeSteps, result.SelectedTimeStepIndex, 1, gp.Latitude, gp.Longitude, out sunHours, out daylightHours);
            }

            return AggregateWindowSunshinePct(ser, result.TimeSteps, 0, ser.Length, gp.Latitude, gp.Longitude, out sunHours, out daylightHours);
        }
    }
}

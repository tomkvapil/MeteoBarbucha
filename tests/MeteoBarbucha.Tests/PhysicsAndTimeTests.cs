using System;
using System.Collections.Generic;
using System.Linq;
using MeteoBarbucha.Core.Models;
using MeteoBarbucha.Core.Physics;
using Xunit;

namespace MeteoBarbucha.Tests
{
    public class PhysicsAndTimeTests
    {
        [Fact]
        public void ForecastPeriodPresets_Evening2100_ShiftsOnlyRanniAndSilniceNocni_NeverSilniceRanni()
        {
            var evening = new DateTime(2026, 12, 13, 21, 0, 0);
            List<ForecastPresetGroup> groups = ForecastPeriodPresets.GetGroups(evening);

            Assert.Equal(10, groups.Count);

            var ranni = groups.Single(g => g.Name == "Ranní");
            var silNocni = groups.Single(g => g.Name == "Silnice — Noční");
            var silRanni = groups.Single(g => g.Name == "Silnice — Ranní");

            Assert.Contains("[+1d]", ranni.Items[0].Label);
            Assert.Contains("14.12.", ranni.Items[0].Label);
            var ranniRange = ranni.Items[0].RangeFactory(evening);
            Assert.Equal(new DateTime(2026, 12, 14, 6, 0, 0), ranniRange.Item1);
            Assert.Equal(new DateTime(2026, 12, 14, 22, 0, 0), ranniRange.Item2);

            Assert.Contains("[+1d]", silNocni.Items[0].Label);
            Assert.Contains("14.12.", silNocni.Items[0].Label);
            var silNocniRange = silNocni.Items[0].RangeFactory(evening);
            Assert.Equal(new DateTime(2026, 12, 14, 4, 0, 0), silNocniRange.Item1);
            Assert.Equal(new DateTime(2026, 12, 14, 7, 0, 0), silNocniRange.Item2);

            Assert.DoesNotContain("[+1d]", silRanni.Items[0].Label);
            Assert.Contains("13.12.", silRanni.Items[0].Label);
            var silRanniRange = silRanni.Items[0].RangeFactory(evening);
            Assert.Equal(new DateTime(2026, 12, 13, 10, 0, 0), silRanniRange.Item1);
            Assert.Equal(new DateTime(2026, 12, 13, 13, 0, 0), silRanniRange.Item2);
        }

        [Fact]
        public void ForecastPeriodPresets_AfterMidnight0130_TargetsCurrentDayWithNoShift()
        {
            var afterMidnight = new DateTime(2026, 12, 14, 1, 30, 0);
            List<ForecastPresetGroup> groups = ForecastPeriodPresets.GetGroups(afterMidnight);

            var ranni = groups.Single(g => g.Name == "Ranní");
            var silNocni = groups.Single(g => g.Name == "Silnice — Noční");
            var silRanni = groups.Single(g => g.Name == "Silnice — Ranní");

            Assert.DoesNotContain("[+1d]", ranni.Items[0].Label);
            Assert.Contains("14.12.", ranni.Items[0].Label);
            Assert.Equal(new DateTime(2026, 12, 14, 6, 0, 0), ranni.Items[0].RangeFactory(afterMidnight).Item1);

            Assert.DoesNotContain("[+1d]", silNocni.Items[0].Label);
            Assert.Contains("14.12.", silNocni.Items[0].Label);
            Assert.Equal(new DateTime(2026, 12, 14, 4, 0, 0), silNocni.Items[0].RangeFactory(afterMidnight).Item1);

            Assert.DoesNotContain("[+1d]", silRanni.Items[0].Label);
            Assert.Contains("14.12.", silRanni.Items[0].Label);
            Assert.Equal(new DateTime(2026, 12, 14, 10, 0, 0), silRanni.Items[0].RangeFactory(afterMidnight).Item1);
        }

        [Fact]
        public void ForecastPeriodPresets_BoundaryHours13And14_MatchExactChmiShiftRules()
        {
            var at13 = new DateTime(2026, 12, 13, 13, 0, 0);
            var g13 = ForecastPeriodPresets.GetGroups(at13);
            Assert.DoesNotContain("[+1d]", g13.Single(g => g.Name == "Ranní").Items[0].Label);
            Assert.Contains("[+1d]", g13.Single(g => g.Name == "Silnice — Noční").Items[0].Label);
            Assert.DoesNotContain("[+1d]", g13.Single(g => g.Name == "Silnice — Ranní").Items[0].Label);

            var at14 = new DateTime(2026, 12, 13, 14, 0, 0);
            var g14 = ForecastPeriodPresets.GetGroups(at14);
            Assert.Contains("[+1d]", g14.Single(g => g.Name == "Ranní").Items[0].Label);
            Assert.Contains("[+1d]", g14.Single(g => g.Name == "Silnice — Noční").Items[0].Label);
            Assert.DoesNotContain("[+1d]", g14.Single(g => g.Name == "Silnice — Ranní").Items[0].Label);
        }

        [Fact]
        public void ForecastPeriodPresets_Ikonky_CoversFourDaysMorningAndAfternoon()
        {
            var winterNow = new DateTime(2026, 12, 29, 15, 0, 0);
            var ikonky = ForecastPeriodPresets.GetGroups(winterNow).Single(g => g.Name == "Ikonky");
            Assert.Equal(8, ikonky.Items.Count);
            Assert.Contains("29.12.", ikonky.Items[0].Label);
            Assert.Contains("01.01.", ikonky.Items[6].Label);
            Assert.Contains("01.01.", ikonky.Items[7].Label);

            var day3Morning = ikonky.Items[6].RangeFactory(winterNow);
            Assert.Equal(new DateTime(2027, 1, 1, 5, 0, 0), day3Morning.Item1);
            Assert.Equal(new DateTime(2027, 1, 1, 8, 0, 0), day3Morning.Item2);

            var day3Afternoon = ikonky.Items[7].RangeFactory(winterNow);
            Assert.Equal(new DateTime(2027, 1, 1, 12, 0, 0), day3Afternoon.Item1);
            Assert.Equal(new DateTime(2027, 1, 1, 16, 0, 0), day3Afternoon.Item2);

            var summerNow = new DateTime(2026, 7, 10, 10, 0, 0);
            var summerIkonky = ForecastPeriodPresets.GetGroups(summerNow).Single(g => g.Name == "Ikonky");
            Assert.Equal(8, summerIkonky.Items.Count);
            var summerDay3Afternoon = summerIkonky.Items[7].RangeFactory(summerNow);
            Assert.Equal(new DateTime(2026, 7, 13, 17, 0, 0), summerDay3Afternoon.Item2);
        }

        [Fact]
        public void HalfOpenInterval_06To22_ProducesExactly16HourlySteps_WithoutOverlap()
        {
            var start = new DateTime(2026, 12, 14, 6, 0, 0);
            var end = new DateTime(2026, 12, 14, 22, 0, 0);

            List<DateTime> steps = ForecastPeriodPresets.GetHalfOpenHourlySteps(start, end);
            Assert.Equal(16, steps.Count);
            Assert.Equal(new DateTime(2026, 12, 14, 6, 0, 0), steps[0]);
            Assert.Equal(new DateTime(2026, 12, 14, 21, 0, 0), steps[^1]);
            Assert.Equal(new DateTime(2026, 12, 14, 21, 0, 0), ForecastPeriodPresets.GetInclusiveLastHour(start, end));

            // Adjacent night period [22:00, 07:00) must not overlap 21:00
            List<DateTime> nightSteps = ForecastPeriodPresets.GetHalfOpenHourlySteps(end, new DateTime(2026, 12, 15, 7, 0, 0));
            Assert.Equal(9, nightSteps.Count);
            Assert.Empty(steps.Intersect(nightSteps));
        }

        [Fact]
        public void SunshineCalculator_PrahaDec19_OneMinuteIntegrationMatchesAstronomicalDaylight()
        {
            double totalLocal = 0.0;
            double totalUtc = 0.0;
            var dayStartLocal = new DateTime(2026, 12, 19, 0, 0, 0);
            var dayStartUtc = new DateTime(2026, 12, 19, 0, 0, 0, DateTimeKind.Utc);

            for (int h = 1; h <= 24; h++)
            {
                totalLocal += SunshineCalculator.GetPrecedingHourDaylightFraction(dayStartLocal.AddHours(h), 50.08, 14.44);
                totalUtc += SunshineCalculator.GetPrecedingHourDaylightFraction(50.08, 14.44, dayStartUtc.AddHours(h));
            }

            Assert.InRange(totalLocal, 8.07 - 0.05, 8.07 + 0.05);
            Assert.InRange(totalUtc, 8.07 - 0.05, 8.07 + 0.05);
        }

        [Fact]
        public void EnsembleStats_SparseRollingWindows_AndVerification_AndRunBadgeFormatting()
        {
            // Sparse 3h series
            var times3h = new DateTime[]
            {
                new DateTime(2026, 12, 14, 0, 0, 0),
                new DateTime(2026, 12, 14, 3, 0, 0),
                new DateTime(2026, 12, 14, 6, 0, 0),
                new DateTime(2026, 12, 14, 9, 0, 0),
                new DateTime(2026, 12, 14, 12, 0, 0)
            };
            var precip3h = new double?[] { 1.0, 4.0, 6.0, 2.0, 0.5 };
            double? max6hSum = EnsembleStats.ComputeMaxSlidingWindow(precip3h, times3h, 6, TimeAggregation.Sum, false);
            Assert.Equal(10.0, max6hSum);

            // Sparse 6h series with requested 3h window still returns non-null
            var times6h = new DateTime[]
            {
                new DateTime(2026, 12, 14, 0, 0, 0),
                new DateTime(2026, 12, 14, 6, 0, 0),
                new DateTime(2026, 12, 14, 12, 0, 0)
            };
            var precip6h = new double?[] { 2.0, 9.5, 1.0 };
            double? max3hOnSparse6h = EnsembleStats.ComputeMaxSlidingWindow(precip6h, times6h, 3, TimeAggregation.Sum, false);
            Assert.Equal(9.5, max3hOnSparse6h);

            // Model run badge formatting & ČHMÚ verification
            var res = new ForecastResult
            {
                Parameter = CzechWeatherParameter.Temperature2mMax,
                TimeSteps = new List<string> { "2026-12-14T12:00" },
                Models = new List<WeatherModelInfo>
                {
                    new WeatherModelInfo { Id = "icon_d2", DisplayName = "ICON-D2" },
                    new WeatherModelInfo { Id = "ecmwf_ifs025", DisplayName = "ECMWF" }
                },
                ModelRunUtcTimes = new Dictionary<string, DateTime>
                {
                    { "icon_d2", DateTime.UtcNow.Date.AddHours(6) }
                },
                GridPoints = new List<GeoGridPoint>
                {
                    new GeoGridPoint
                    {
                        Latitude = 50.08,
                        Longitude = 14.44,
                        RegionCode = "PH",
                        ModelSeries = new Dictionary<string, double?[]>
                        {
                            { "icon_d2", new double?[] { 6.0 } },
                            { "ecmwf_ifs025", new double?[] { 8.0 } }
                        }
                    }
                },
                ChmiStations = new List<ChmiStationObservation>
                {
                    new ChmiStationObservation
                    {
                        Wsi = "0-20000-0-11520",
                        Name = "Praha-Libuš",
                        Latitude = 50.0077,
                        Longitude = 14.4467,
                        HourlyValues = new Dictionary<string, double?> { { "2026-12-14T12:00", 5.0 } }
                    }
                }
            };

            Assert.Equal("ICON-D2 [06Z]", EnsembleStats.FormatModelNameWithRun(res, "icon_d2", "ICON-D2", false));

            ChmiVerificationSummary verif = EnsembleStats.ComputeChmiVerification(res);
            Assert.NotNull(verif);
            Assert.Equal("icon_d2", verif.BestModelId);
            Assert.Equal(1.0, verif.ByModel["icon_d2"].Bias);
            Assert.Equal(1.0, verif.ByModel["icon_d2"].Mae);
            Assert.Equal(1.0, verif.ByModel["icon_d2"].Rmse);
            Assert.True(verif.ByModel["icon_d2"].IsBestMae);
            Assert.Equal(3.0, verif.ByModel["ecmwf_ifs025"].Bias);
        }

        [Fact]
        public void ZeroIsothermPhysics_WetBulbAndCclAndWarmNoseDetection()
        {
            // Saturated air: Tw == T within 0.05 °C
            double twSat = ZeroIsothermPhysics.ComputeWetBulbTemperature(5.0, 100.0, 1000.0);
            Assert.InRange(twSat, 4.95, 5.05);

            // Unsaturated air (T=10°C, RH=50%, 1000 hPa): Tw ~ 5.2 °C
            double twUnsat = ZeroIsothermPhysics.ComputeWetBulbTemperature(10.0, 50.0, 1000.0);
            Assert.True(twUnsat < 10.0);
            Assert.InRange(twUnsat, 4.5, 6.0);

            // CCL on realistic profile (T decreases linearly with ln(p))
            double? cclP = ZeroIsothermPhysics.ComputeCcl(
                1000.0,
                8.0,
                p => 16.0 - (1000.0 - p) * 0.06,
                out double? tc);
            Assert.NotNull(cclP);
            Assert.InRange(cclP.Value, 500.0, 1000.0);
            Assert.NotNull(tc);
            Assert.True(tc.Value >= 16.0);

            // Warm nose aloft detection: sub-zero at 1000 hPa, +2°C at 850 hPa, freezing again at 700 hPa
            var profile = new Dictionary<int, double>
            {
                { 1000, -1.5 }, { 975, -0.8 }, { 950, -0.2 }, { 925, 0.5 }, { 900, 1.5 },
                { 850, 2.0 }, { 800, 0.4 }, { 700, -3.5 }, { 600, -9.0 }, { 500, -16.0 }
            };
            double? zeroP = ZeroIsothermPhysics.FindPrimaryZeroCrossingHpa(
                p => profile.TryGetValue(p, out double v) ? v : (double?)null,
                out bool hasWarmNose);
            Assert.True(hasWarmNose);
            Assert.NotNull(zeroP);
            Assert.InRange(zeroP.Value, 700.0, 800.0);
        }

        [Fact]
        public void WinterRoadAndUtciCalculators_ProduceExpectedPhysicalRegimes()
        {
            // Freezing rain (warm aloft + sub-zero surface + precip) -> 5
            int ledovka = WinterRoadCalculator.ClassifyHour(-0.5, -1.0, 1.2, 0.0, 1400.0, 2.5, null, false);
            Assert.Equal(5, ledovka);
            Assert.Equal("Ledovka!", WinterRoadCalculator.GetShortLabel(ledovka));

            // Snowfall -> 3
            int snow = WinterRoadCalculator.ClassifyHour(-2.0, -3.0, 1.0, 1.2, 0.0, -6.0, 73, false);
            Assert.Equal(3, snow);

            // Black ice after wet surface -> 4
            int blackIce = WinterRoadCalculator.ClassifyHour(-1.0, -4.0, 0.0, 0.0, 0.0, -5.0, 3, true);
            Assert.Equal(4, blackIce);

            // UTCI regimes
            double utciNeutral = UtciCalculator.Compute(20.0, 50.0, 5.0, 0.0);
            Assert.InRange(utciNeutral, 17.0, 22.0);

            double utciColdWind = UtciCalculator.Compute(-10.0, 80.0, 36.0, 0.0);
            Assert.True(utciColdWind < -20.0);

            double utciHotSun = UtciCalculator.Compute(32.0, 60.0, 5.0, 800.0);
            Assert.True(utciHotSun > 36.0);
        }
    }
}

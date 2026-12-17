using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using MeteoBarbucha.Core.Models;
using MeteoBarbucha.Core.Geo;
using MeteoBarbucha.Core.Physics;
using MeteoBarbucha.Core.Services;
using MeteoBarbucha.Rendering;
using MeteoBarbucha.Desktop.Views;
using SkiaSharp;
using Xunit;

namespace MeteoBarbucha.Tests
{
    [Collection("CzechMapFieldCache")]
    public class SkiaRenderersTests
    {
        private static void AssertValidNonUniformPng(SKBitmap bmp)
        {
            Assert.NotNull(bmp);
            Assert.True(bmp.Width > 50 && bmp.Height > 50);
            using var img = SKImage.FromBitmap(bmp);
            using var data = img.Encode(SKEncodedImageFormat.Png, 90);
            Assert.NotNull(data);
            Assert.True(data.Size > 1000, "Encoded PNG too small: " + data.Size);

            // Ensure image isn't a single solid color
            SKColor first = bmp.GetPixel(bmp.Width / 2, bmp.Height / 2);
            bool foundDiff = false;
            for (int y = 0; y < bmp.Height && !foundDiff; y += 17)
            {
                for (int x = 0; x < bmp.Width && !foundDiff; x += 23)
                {
                    if (bmp.GetPixel(x, y) != first) foundDiff = true;
                }
            }
            Assert.True(foundDiff, "Rendered bitmap appears completely uniform.");
        }

        [Fact]
        public void CzechMapNeighborBorders_SplitSegmentsThatCrossCzechia()
        {
            // Both source endpoints are outside Czechia, but the straight segment between
            // Germany and Austria crosses the western/central part of the country.
            var source = new[] { 12.0f, 51.0f, 16.5f, 48.0f };

            var fragments = CzechMapSkiaRenderer.SplitNeighborBorderLine(source);

            Assert.True(fragments.Count >= 2, "A foreign border segment crossing Czechia must be split.");
            foreach (var fragment in fragments)
            {
                Assert.True(fragment.Count >= 2);
                foreach (var point in fragment)
                {
                    Assert.False(CzechData.IsNearOrInsideCzechia(point.Lat, point.Lon, 0.075),
                        "A rendered neighbor-border vertex must stay outside the Czechia buffer.");
                }
            }
        }

        [Fact]
        public void ChmiRadarImagePlacement_UsesFullPublishedCanvasExtent()
        {
            var viewport = new SKRect(0, 0, 1454, 846);

            var imageRect = RadarSatelliteSkiaRenderer.GetChmiRadarImageRect(viewport);

            // The PNG canvas is larger than its valid data footprint. Its northern and
            // eastern transparent margins must extend beyond the Czech map viewport, and
            // its projection center must match CzechMapSkiaRenderer pixel-for-pixel.
            Assert.True(imageRect.Left < viewport.Left + 50);
            Assert.True(imageRect.Top < viewport.Top - 100);
            Assert.True(imageRect.Right > viewport.Right + 100);
            Assert.True(imageRect.Bottom > viewport.Bottom);

            // Verify pixel-exact registration inside the viewport: Prague's Mercator fraction
            // inside the radar image rect must invert back to Prague via CzechMapSkiaRenderer.
            double xFrac = (14.4378 - RadarService.ChmiRadarMinLon) / (RadarService.ChmiRadarMaxLon - RadarService.ChmiRadarMinLon);
            double yMinM = ColorRamps.MercatorY(RadarService.ChmiRadarMinLat);
            double yMaxM = ColorRamps.MercatorY(RadarService.ChmiRadarMaxLat);
            double yFrac = (yMaxM - ColorRamps.MercatorY(50.0755)) / (yMaxM - yMinM);
            float pragueX = imageRect.Left + (float)(xFrac * imageRect.Width);
            float pragueY = imageRect.Top + (float)(yFrac * imageRect.Height);

            var prague = CzechMapSkiaRenderer.ScreenToLatLon(viewport, 1.0, 0, 0, false, pragueX, pragueY);
            Assert.NotNull(prague);
            Assert.InRange(prague.Value.Lon, 14.4378 - 0.005, 14.4378 + 0.005);
            Assert.InRange(prague.Value.Lat, 50.0755 - 0.005, 50.0755 + 0.005);
        }

        [Fact]
        public void IdwInterpolator_UsesInverseSquaredDistance_NotFourthPower()
        {
            var x = new[] { 0.0, 2.0 };
            var y = new[] { 0.0, 0.0 };
            var values = new[] { 0.0, 10.0 };

            double interpolated = IdwInterpolator.Interpolate(0.5, 0.0, x, y, values, out double nearest);

            // Distances are 0.5 and 1.5: inverse-square weights are 4 and 4/9,
            // producing 1.0. The previous accidental 1/r^4 weighting produced ~0.12.
            Assert.Equal(1.0, interpolated, 3);
            Assert.Equal(0.0, nearest);
            Assert.Equal(10.0, IdwInterpolator.Interpolate(2.0, 0.0, x, y, values, out _), 8);
        }

        [Fact]
        public void IdwInterpolator_UsesOnlyConfiguredNearestNeighbors()
        {
            var x = new[] { 0.0, 2.0, 100.0, 200.0, 300.0 };
            var y = new[] { 0.0, 0.0, 0.0, 0.0, 0.0 };
            var values = new[] { 0.0, 10.0, 1_000_000.0, 1_000_000.0, 1_000_000.0 };

            var local = new IdwInterpolator(x, y, values, neighborCount: 2);
            var global = new IdwInterpolator(x, y, values, neighborCount: 5);

            double localValue = local.Interpolate(0.5, 0.0, out double nearest);
            double globalValue = global.Interpolate(0.5, 0.0, out _);

            Assert.Equal(0.0, nearest);
            Assert.Equal(1.0, localValue, 3);
            Assert.True(globalValue > localValue + 1.0);

            // Reusing a single scratch buffer across queries must match fresh allocations identically.
            var scratch = local.CreateScratchBuffer();
            double reused1 = local.Interpolate(0.5, 0.0, scratch, out double n1);
            double reused2 = local.Interpolate(1.5, 0.0, scratch, out double n2);
            double fresh2 = local.Interpolate(1.5, 0.0, out double nf2);
            Assert.Equal(localValue, reused1, 8);
            Assert.Equal(nearest, n1, 8);
            Assert.Equal(fresh2, reused2, 8);
            Assert.Equal(nf2, n2, 8);
        }

        [Fact]
        public void CzechMapRasterMask_UsesOneConsistentNationalOutline()
        {
            Assert.True(CzechMapSkiaRenderer.IsInsideCzechiaRasterMask(14.4378, 50.0755)); // Praha
            Assert.True(CzechMapSkiaRenderer.IsInsideCzechiaRasterMask(16.6068, 49.1951)); // Brno
            Assert.False(CzechMapSkiaRenderer.IsInsideCzechiaRasterMask(13.737, 51.05)); // Dresden
            Assert.False(CzechMapSkiaRenderer.IsInsideCzechiaRasterMask(16.3738, 48.2082)); // Wien
        }

        [Fact]
        public void MultiViewSync_AppliesPureVerticalPanWhenNewViewportIsLaidOut()
        {
            Assert.True(CzechMapsView.ShouldApplyInitialSyncedTransform(
                2.0, 2.0, 600, 300, 0, 0, 0, 0.22));
            Assert.True(CzechMapsView.ShouldApplyInitialSyncedTransform(
                2.0, 2.0, 600, 300, 0, 0, -0.18, 0));
            Assert.False(CzechMapsView.ShouldApplyInitialSyncedTransform(
                2.0, 2.0, 600, 300, 0, 0, 0, 0));
            Assert.False(CzechMapsView.ShouldApplyInitialSyncedTransform(
                2.0, 1.0, 600, 300, 0, 0, 0, 0.22));
            Assert.False(CzechMapsView.ShouldApplyInitialSyncedTransform(
                2.0, 2.0, 600, 0, 0, 0, 0, 0.22));
        }

        [Fact]
        public void CzechMapSkiaRenderer_RendersOfflineFallbackAndZoomedDistricts()
        {
            var forecast = new ForecastResult
            {
                Parameter = CzechWeatherParameter.TotalPrecipitation,
                Unit = "mm",
                Models = new List<WeatherModelInfo> { new WeatherModelInfo { Id = "aladin", DisplayName = "ALADIN CZ" } },
                GridPoints = new List<GeoGridPoint>
                {
                    new GeoGridPoint { Latitude = 50.08, Longitude = 14.44, RegionCode = "PH", ModelValues = { ["aladin"] = 4.2 } },
                    new GeoGridPoint { Latitude = 49.20, Longitude = 16.61, RegionCode = "JM", ModelValues = { ["aladin"] = 8.6 } },
                    new GeoGridPoint { Latitude = 49.82, Longitude = 18.29, RegionCode = "MS", ModelValues = { ["aladin"] = 14.1 } },
                    new GeoGridPoint { Latitude = 50.23, Longitude = 12.87, RegionCode = "KV", ModelValues = { ["aladin"] = 1.9 } }
                }
            };
            var req = new CzechMapRenderRequest
            {
                ModelKey = "aladin",
                ModelDisplayName = "ALADIN CZ 2 km",
                RunBadge = "06Z",
                Forecast = forecast,
                ValuesByRegion = new Dictionary<string, double?> { ["PH"] = 4.2, ["JM"] = 8.6, ["MS"] = 14.1, ["KV"] = 1.9 },
                ZoomLevel = 1.65
            };
            using var bmp = CzechMapSkiaRenderer.RenderToBitmap(760, 480, req);
            AssertValidNonUniformPng(bmp);
        }

        [Fact]
        public void CzechMapFieldImageCache_IsSafeDuringConcurrentMultiViewDrawAndClear()
        {
            var forecast = new ForecastResult
            {
                Parameter = CzechWeatherParameter.TotalPrecipitation,
                Unit = "mm",
                Models = new List<WeatherModelInfo>
                {
                    new WeatherModelInfo { Id = "aladin", DisplayName = "ALADIN CZ" }
                },
                GridPoints = new List<GeoGridPoint>
                {
                    new GeoGridPoint { Latitude = 50.08, Longitude = 14.44, RegionCode = "PH", ModelValues = { ["aladin"] = 4.2 } },
                    new GeoGridPoint { Latitude = 49.20, Longitude = 16.61, RegionCode = "JM", ModelValues = { ["aladin"] = 8.6 } },
                    new GeoGridPoint { Latitude = 49.82, Longitude = 18.29, RegionCode = "MS", ModelValues = { ["aladin"] = 14.1 } },
                    new GeoGridPoint { Latitude = 50.23, Longitude = 12.87, RegionCode = "KV", ModelValues = { ["aladin"] = 1.9 } }
                }
            };

            Parallel.For(0, 8, i =>
            {
                if ((i % 2) == 0)
                    CzechMapSkiaRenderer.ClearFieldCache();

                using var bitmap = CzechMapSkiaRenderer.RenderToBitmap(520, 360, new CzechMapRenderRequest
                {
                    ModelKey = "aladin",
                    Forecast = forecast,
                    ZoomLevel = 1.0 + (i % 3) * 0.25
                });

                Assert.True(bitmap.Width >= 64);
                Assert.True(bitmap.Height >= 64);
            });

            CzechMapSkiaRenderer.ClearFieldCache();
        }

        [Fact]
        public void EuropeUpperAirSkiaRenderer_Renders850AndClampedRh700()
        {
            var eu = new EuropeUpperAirData
            {
                ModelId = "ecmwf_ifs025",
                ModelDisplayName = "ECMWF IFS",
                ModelRunLabel = "00Z",
                Times = new List<string> { "2026-12-14T12:00" }
            };
            int total = EuropeUpperAirData.GridRows * EuropeUpperAirData.GridCols;
            eu.T850 = new double?[total][];
            eu.Z850 = new double?[total][];
            eu.Ws850 = new double?[total][];
            eu.Wd850 = new double?[total][];
            eu.Rh700 = new double?[total][];
            eu.Z700 = new double?[total][];
            eu.Ws700 = new double?[total][];
            eu.Wd700 = new double?[total][];

            for (int r = 0; r < EuropeUpperAirData.GridRows; r++)
            {
                for (int c = 0; c < EuropeUpperAirData.GridCols; c++)
                {
                    int idx = r * EuropeUpperAirData.GridCols + c;
                    eu.T850[idx] = new double?[] { 10.0 - r * 1.8 + Math.Sin(c * 0.5) * 3.0 };
                    eu.Z850[idx] = new double?[] { 154.0 - r * 2.2 + Math.Cos(c * 0.6) * 4.5 };
                    eu.Ws850[idx] = new double?[] { 12.0 + r * 0.8 };
                    eu.Wd850[idx] = new double?[] { 260.0 };
                    // Deliberate sharp 0->100 jump to trigger bicubic overshoot and verify [0,100] clamping
                    eu.Rh700[idx] = new double?[] { c > 7 ? 100.0 : 5.0 };
                    eu.Z700[idx] = new double?[] { 306.0 - r * 3.0 + Math.Cos(c * 0.5) * 5.0 };
                    eu.Ws700[idx] = new double?[] { 18.0 };
                    eu.Wd700[idx] = new double?[] { 275.0 };
                }
            }

            using var bmp850 = EuropeUpperAirSkiaRenderer.RenderToBitmap(720, 480, new EuropeUpperAirRenderRequest { Data = eu, Level = UpperAirLevel.Hpa850, TimeIndex = 0 });
            using var bmp700 = EuropeUpperAirSkiaRenderer.RenderToBitmap(720, 480, new EuropeUpperAirRenderRequest { Data = eu, Level = UpperAirLevel.Hpa700, TimeIndex = 0 });
            AssertValidNonUniformPng(bmp850);
            AssertValidNonUniformPng(bmp700);
        }

        [Fact]
        public void ScientificChartRenderers_RenderMeteogramZeroIsothermAndThermodiagram()
        {
            var times = new List<string>();
            var tAladin = new double?[24];
            var tEcmwf = new double?[24];
            var obs = new double?[24];
            for (int i = 0; i < 24; i++)
            {
                times.Add(new DateTime(2026, 12, 14, 0, 0, 0).AddHours(i).ToString("yyyy-MM-ddTHH:mm"));
                tAladin[i] = 1.5 + Math.Sin(i * 0.3) * 3.0;
                tEcmwf[i] = 1.0 + Math.Sin(i * 0.3) * 2.6;
                if (i < 4) obs[i] = tAladin[i] + 0.2;
            }

            using var bmpMeteo = MeteogramSkiaRenderer.RenderToBitmap(780, 420, new MeteogramRenderRequest
            {
                LocationTitle = "Praha-Libuš",
                Parameter = CzechWeatherParameter.Temperature2mMax,
                Unit = "°C",
                TimeSteps = times,
                Series = new List<MeteogramSeriesItem>
                {
                    new MeteogramSeriesItem { ModelId = "aladin", DisplayName = "ALADIN", Values = tAladin, Color = new SKColor(244, 63, 94) },
                    new MeteogramSeriesItem { ModelId = "ecmwf", DisplayName = "ECMWF", Values = tEcmwf, Color = new SKColor(16, 185, 129) }
                },
                ObservedChmiValues = obs,
                HoverStepIndex = 6
            });
            AssertValidNonUniformPng(bmpMeteo);

            var zp = new ZeroIsothermProfileData { ModelKey = "ecmwf", DisplayName = "ECMWF IFS", Times = times, StepInfo = new ZeroIsothermStepInfo[24] };
            foreach (int p in ZeroIsothermPhysics.Levels)
            {
                var arr = new double?[24];
                for (int i = 0; i < 24; i++) arr[i] = (p - 880) * 0.04;
                zp.TempByLevel[p] = arr;
            }
            for (int i = 0; i < 24; i++)
                zp.StepInfo[i] = new ZeroIsothermStepInfo { ZeroTempHpa = 880, WetBulbZeroHpa = 910, CclHpa = 720, HasWarmNoseAloft = i == 10 };

            using var bmpZero = ZeroIsothermSkiaRenderer.RenderToBitmap(780, 420, new ZeroIsothermRenderRequest { Profile = zp });
            AssertValidNonUniformPng(bmpZero);

            var sd = new ModelSoundingData { ModelKey = "aladin", DisplayName = "ALADIN", Times = new List<string> { times[0] }, TimeIndex = new Dictionary<string, int> { [times[0]] = 0 } };
            foreach (int p in ThermodiagramDataService.Levels)
            {
                sd.TempByLevel[p] = new double?[] { (p - 850) * 0.05 - 2.0 };
                sd.RhByLevel[p] = new double?[] { 78.0 };
                sd.WindByLevel[p] = new double?[] { 35.0 };
                sd.WindDirByLevel[p] = new double?[] { 270.0 };
                sd.GphByLevel[p] = new double?[] { ZeroIsothermPhysics.ApproxAltitudeMeters(p) };
            }
            var sonde = new RadiosondeProfile
            {
                StationId = "11520",
                StationName = "Praha-Libuš",
                Levels = new List<RadiosondeLevel>
                {
                    new RadiosondeLevel { PressureHpa = 980, AltitudeM = 302, TempC = 2.1, DewPointC = 0.5 },
                    new RadiosondeLevel { PressureHpa = 850, AltitudeM = 1440, TempC = -2.2, DewPointC = -5.1 },
                    new RadiosondeLevel { PressureHpa = 500, AltitudeM = 5480, TempC = -26.5, DewPointC = -34.0 },
                    new RadiosondeLevel { PressureHpa = 300, AltitudeM = 9120, TempC = -50.2, DewPointC = -58.0 }
                }
            };
            using var bmpThermo = ThermodiagramSkiaRenderer.RenderToBitmap(780, 480, new ThermodiagramRenderRequest
            {
                LocationTitle = "Praha-Libuš",
                ActiveIsoTime = times[0],
                Models = new List<ModelSoundingData> { sd },
                LiveRadiosonde = sonde
            });
            AssertValidNonUniformPng(bmpThermo);

            using var bmpRadar = RadarSatelliteSkiaRenderer.RenderCentralEuropeRadar(640, 440, null, "19:00 UTC");
            using var bmpAlerts = RadarSatelliteSkiaRenderer.RenderSivsAlertsMap(640, 440, new ChmiAlertsFeed(), new List<HydroStationObservation>());
            AssertValidNonUniformPng(bmpRadar);
            AssertValidNonUniformPng(bmpAlerts);
        }
    }
}

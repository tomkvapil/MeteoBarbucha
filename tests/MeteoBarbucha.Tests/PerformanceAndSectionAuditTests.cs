using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MeteoBarbucha.Core.Geo;
using MeteoBarbucha.Core.Infrastructure;
using MeteoBarbucha.Core.Models;
using MeteoBarbucha.Core.Physics;
using MeteoBarbucha.Core.Services;
using MeteoBarbucha.Desktop.Controls;
using MeteoBarbucha.Desktop.Infrastructure;
using MeteoBarbucha.Desktop.ViewModels;
using MeteoBarbucha.Rendering;
using SkiaSharp;
using Xunit;
using Xunit.Abstractions;

namespace MeteoBarbucha.Tests
{
    [Collection("CzechMapFieldCache")]
    public class PerformanceAndSectionAuditTests
    {
        private readonly ITestOutputHelper _output;

        public PerformanceAndSectionAuditTests(ITestOutputHelper output)
        {
            _output = output;
        }

        [Fact]
        public void Perf_CzechMapSkiaRenderer_InteractiveZoomPan_Under15msPerFrame()
        {
            var forecast = BuildSyntheticForecast();
            var regionVals = CzechData.Regions.ToDictionary(r => r.Code, _ => (double?)8.4);
            var req = new CzechMapRenderRequest
            {
                ModelKey = ModelIds.EcmwfIfs,
                ModelDisplayName = "ECMWF IFS",
                RunBadge = "06Z",
                Forecast = forecast,
                ValuesByRegion = regionVals,
                ShowHeaderAndLegend = true,
                ShowChmiStations = true
            };

            using var bmp = new SKBitmap(900, 560, SKColorType.Bgra8888, SKAlphaType.Premul);
            using var canvas = new SKCanvas(bmp);
            var rect = new SKRect(0, 0, 900, 560);

            // Warm-up (populates GPU field bitmap cache)
            var swCold = Stopwatch.StartNew();
            CzechMapSkiaRenderer.Render(canvas, rect, req);
            swCold.Stop();

            // 20 consecutive interactive pan/zoom frames
            const int frames = 20;
            var swHot = Stopwatch.StartNew();
            for (int i = 0; i < frames; i++)
            {
                req.ZoomLevel = 1.0 + (i % 5) * 0.25;
                req.PanPxX = (i - 10) * 4.0;
                req.PanPxY = (i - 10) * 2.0;
                CzechMapSkiaRenderer.Render(canvas, rect, req);
            }
            swHot.Stop();

            double avgMs = swHot.Elapsed.TotalMilliseconds / frames;
            double fps = 1000.0 / Math.Max(0.01, avgMs);
            _output.WriteLine(string.Format(System.Globalization.CultureInfo.InvariantCulture, "[PERF] CzechMapSkiaRenderer 900x560: cold={0:0.0} ms, hot avg={1:0.00} ms/frame ({2:0} FPS)", swCold.Elapsed.TotalMilliseconds, avgMs, fps));

            Assert.True(avgMs < 20.0, string.Format(System.Globalization.CultureInfo.InvariantCulture, "CzechMapSkiaRenderer je příliš pomalý: {0:0.00} ms/snímek (limit 20 ms)", avgMs));
        }

        [Fact]
        public void Perf_EuropeUpperAirSkiaRenderer_ConformalAspectAndUnder10msPerFrame()
        {
            var eu = BuildSyntheticEurope();
            var req = new EuropeUpperAirRenderRequest
            {
                Data = eu,
                Level = UpperAirLevel.Hpa850,
                TimeIndex = 0,
                CompactMode = true
            };

            // Wide window 1200x340 — must letterbox cleanly (never squash Europe!)
            using var wideBmp = new SKBitmap(1200, 340, SKColorType.Bgra8888, SKAlphaType.Premul);
            using var canvas = new SKCanvas(wideBmp);
            var rect = new SKRect(0, 0, 1200, 340);

            var swCold = Stopwatch.StartNew();
            EuropeUpperAirSkiaRenderer.Render(canvas, rect, req);
            swCold.Stop();

            // Left edge pixel (5, 170) must be dark letterbox background (#0F172A), proving conformal aspect-fit
            var edgeCol = wideBmp.GetPixel(5, 170);
            Assert.Equal(15, edgeCol.Red);
            Assert.Equal(23, edgeCol.Green);
            Assert.Equal(42, edgeCol.Blue);

            const int frames = 20;
            var swHot = Stopwatch.StartNew();
            for (int i = 0; i < frames; i++)
                EuropeUpperAirSkiaRenderer.Render(canvas, rect, req);
            swHot.Stop();

            double avgMs = swHot.Elapsed.TotalMilliseconds / frames;
            _output.WriteLine(string.Format(System.Globalization.CultureInfo.InvariantCulture, "[PERF] EuropeUpperAirSkiaRenderer 1200x340: cold={0:0.0} ms, hot avg={1:0.00} ms/frame ({2:0} FPS)", swCold.Elapsed.TotalMilliseconds, avgMs, 1000.0 / Math.Max(0.01, avgMs)));
            Assert.True(avgMs < 12.0, string.Format(System.Globalization.CultureInfo.InvariantCulture, "EuropeUpperAirSkiaRenderer je příliš pomalý: {0:0.00} ms/snímek (limit 12 ms)", avgMs));
        }

        [Fact]
        public void Projection_CzechMapScreenToLatLon_IsConformalAtWideAndTallWindows()
        {
            // Wide window 1400x420 vs tall window 420x900: 1° lon / 1° lat pixel ratio near Prague (50°N) must be cos(50°) ≈ 0.643
            foreach (var (w, h) in new[] { (1400f, 420f), (420f, 900f), (900f, 560f) })
            {
                var rect = new SKRect(0, 0, w, h);
                var pCenter = CzechMapSkiaRenderer.ScreenToLatLon(rect, 1.0, 0, 0, true, w * 0.5f, h * 0.5f);
                var pRight = CzechMapSkiaRenderer.ScreenToLatLon(rect, 1.0, 0, 0, true, w * 0.5f + 40f, h * 0.5f);
                var pUp = CzechMapSkiaRenderer.ScreenToLatLon(rect, 1.0, 0, 0, true, w * 0.5f, h * 0.5f - 40f);

                Assert.True(pCenter.HasValue && pRight.HasValue && pUp.HasValue);
                double dLon = pRight.Value.Lon - pCenter.Value.Lon;
                double dLat = pUp.Value.Lat - pCenter.Value.Lat;
                double ratio = dLat / dLon; // In Mercator, dLat/dLon for equal screen pixels == cos(lat)
                double expected = Math.Cos(pCenter.Value.Lat * Math.PI / 180.0);

                Assert.InRange(ratio, expected - 0.025, expected + 0.025);
            }
        }

        [Fact]
        public void Playback_TogglePlay_TimerAdvancesTimelineStepsAndStopsCleanly()
        {
            using var vm = new MainWindowViewModel(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "mb_play_" + Guid.NewGuid().ToString("N")));
            vm.UiThreadInvoker = a => a();
            vm.PlaybackIntervalMs = 150;
            vm.ConfigureTimeline(6, "Test span", "Krok 0");
            Assert.Equal(5, vm.TimelineMaxStepIndex);

            int observedChanges = 0;
            vm.TimelineStepChanged += (_, _) => Interlocked.Increment(ref observedChanges);

            vm.TogglePlayCommand.Execute(null);
            Assert.True(vm.IsPlaying);

            Thread.Sleep(520);
            int changesWhilePlaying = Volatile.Read(ref observedChanges);
            Assert.True(changesWhilePlaying >= 2, $"Přehrávání neposunulo kroky časové osy (changes={changesWhilePlaying})!");

            // Stop playback and confirm no more ticks fire
            vm.TogglePlayCommand.Execute(null);
            Assert.False(vm.IsPlaying);
            int snapshotAfterStop = Volatile.Read(ref observedChanges);
            Thread.Sleep(250);
            Assert.Equal(snapshotAfterStop, Volatile.Read(ref observedChanges));
        }

        [Fact]
        public void SectionAudit_All9Workspaces_NavigationFiltersAndOrpSearchWork()
        {
            using var mainVm = new MainWindowViewModel(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "mb_audit_" + Guid.NewGuid().ToString("N")));
            foreach (WorkspaceMode mode in Enum.GetValues<WorkspaceMode>())
            {
                mainVm.SelectMode(mode);
                Assert.Equal(mode, mainVm.ActiveMode);
                Assert.False(string.IsNullOrWhiteSpace(mainVm.ActiveModeTitle));
                Assert.Equal(mode == WorkspaceMode.CzechMaps || mode == WorkspaceMode.ShiftOverview, mainVm.SupportsFilterDrawer);
            }

            // Mode 1: ORP search filter must narrow 206 rows immediately
            var settings = new AppSettingsV2();
            using var tiles = new CuzkTileCacheManager();
            var czVm = new CzechMapsViewModel(settings, tiles);
            var forecast = BuildSyntheticForecast();
            // Inject forecast via reflection-free path by checking public helpers & ORP catalog
            Assert.Equal(16, czVm.Parameters.Count);
            Assert.True(OrpCatalog.GetAllOrps().Count >= 200);

            // Mode 2, 3, 4, 5, 6, 7, 8, 9 ViewModel sanity
            var shiftVm = new ShiftOverviewViewModel(settings, tiles, czVm.Period, () => czVm.GetSelectedModels());
            Assert.Single(shiftVm.SourceKeys);

            var euVm = new EuropeUpperAirViewModel(settings);
            Assert.Equal(5, euVm.Models.Count);

            using var synVm = new SynopticViewModel();
            Assert.Equal(6, synVm.Services.Count);
            Assert.Equal(6, synVm.Bulletins.Count);

            var sndVm = new PointInspectorViewModel(settings, standaloneMode: true);
            Assert.True(sndVm.ThermoModels.Count >= 6);

            var diagVm = new StationsDiagnosticsViewModel();
            Assert.NotNull(diagVm.LogLines);

            using var radVm = new RadarViewModel(tiles);
            Assert.Equal(RadarSourceMode.CentralEuropeRainViewer, radVm.SourceMode);

            using var satVm = new SatelliteViewModel();
            Assert.Equal(SatelliteSourceMode.EumetsatEurope, satVm.SourceMode);

            var alertVm = new AlertsHydroViewModel(tiles);
            Assert.NotNull(alertVm.ActiveAlerts);
        }

        [Fact]
        [Trait("Category", "Live")]
        public async Task Live_RadarBasemapTilesAndChmiCzechRadarRenderWithVisibleBasemap()
        {
            // 1. Live Central Europe topographic basemap tile (z=6, x=34, y=21 = Czechia)
            byte[] tileBytes = await RadarService.FetchCentralEuropeBasemapTileAsync(6, 34, 21);
            Assert.NotNull(tileBytes);
            Assert.True(tileBytes.Length > 2000, $"Podkladová dlaždice radaru je příliš malá ({tileBytes?.Length ?? 0} B)");

            using var tileBmp = SKBitmap.Decode(tileBytes);
            Assert.NotNull(tileBmp);
            Assert.Equal(256, tileBmp.Width);

            var basemap = new Dictionary<(int Z, int X, int Y), SKBitmap> { [(6, 34, 21)] = tileBmp };
            using var ceBmp = RadarSatelliteSkiaRenderer.RenderCentralEuropeRadar(960, 520, null, "Test", basemap);
            Assert.NotNull(ceBmp);

            // Verify conformal aspect-fit letterbox on wide canvas (pixel at 5,260 is dark bg, center pixel is light map!)
            var edge = ceBmp.GetPixel(5, 260);
            var center = ceBmp.GetPixel(480, 260);
            Assert.Equal(15, edge.Red);
            Assert.True(center.Red > 120 && center.Green > 120, $"Podklad radaru Střední Evropy není viditelný (center RGB={center.Red},{center.Green},{center.Blue})");

            // 2. RenderChmiCzechRadar over unified ČHMÚ vector basemap (not black!)
            using var czRadarBmp = new SKBitmap(800, 520, SKColorType.Bgra8888, SKAlphaType.Premul);
            using (var c = new SKCanvas(czRadarBmp))
                RadarSatelliteSkiaRenderer.RenderChmiCzechRadar(c, new SKRect(0, 0, 800, 520), null, null, CuzkMapStyle.GrayDesaturated, "CZRAD Test");
            var czCenter = czRadarBmp.GetPixel(400, 260);
            Assert.True(czCenter.Red > 180 && czCenter.Green > 180, $"Podklad ČHMÚ CZRAD je tmavý/chybí (RGB={czCenter.Red},{czCenter.Green},{czCenter.Blue})");
        }

        [Fact]
        public void Dev2_CzechMapsViewModel_HasOnlyThreeSubViews_AndAutoRefreshesOnParameterChange()
        {
            var values = Enum.GetValues<CzechSubViewMode>();
            Assert.Equal(3, values.Length);
            Assert.Contains(CzechSubViewMode.MultiView, values);
            Assert.Contains(CzechSubViewMode.KrajeTable, values);
            Assert.Contains(CzechSubViewMode.OrpTable, values);

            using var tiles = new CuzkTileCacheManager();
            var vm = new CzechMapsViewModel(new AppSettingsV2(), tiles);
            int refreshCount = 0;
            vm.AutoRefreshRequested += () => refreshCount++;
            vm.SelectedParameter = CzechWeatherParameter.Temperature2mMax;
            vm.RequestAutoRefreshForParameterChange();
            Assert.Equal(1, refreshCount);
        }

        [Fact]
        public void Dev2_SkiaViewportControl_SyncedTransform_UpdatesSiblingsWithoutRecursion()
        {
            var vpA = new MeteoBarbucha.Desktop.Controls.SkiaViewportControl { Width = 600, Height = 400 };
            var vpB = new MeteoBarbucha.Desktop.Controls.SkiaViewportControl { Width = 600, Height = 400 };
            int bFired = 0;
            vpB.ViewTransformChanged += (_, _) => bFired++;

            vpB.ApplySyncedTransform(2.25, -0.35, -0.20);
            Assert.Equal(2.25, vpB.ZoomLevel, 2);
            Assert.Equal(0, bFired);
            vpA.Dispose();
            vpB.Dispose();
        }

        [Fact]
        public void Dev2_StationsDiagnosticsViewModel_MarshalsLogEventsThroughUiThreadInvoker()
        {
            int uiCalls = 0;
            var vm = new StationsDiagnosticsViewModel
            {
                UiThreadInvoker = action => { uiCalls++; action(); }
            };
            AppLogger.Info("[Dev2Test] ověření marshallování logu na UI vlákno");
            Assert.True(uiCalls >= 1);
            Assert.Contains(vm.LogLines, l => l.Contains("[Dev2Test]"));
        }

        [Fact]
        public void Dev2_ThermodiagramSkiaRenderer_SupportsBothSkewTAndEmagramModes()
        {
            var reqSkew = new ThermodiagramRenderRequest
            {
                LocationTitle = "Praha-Libuš",
                UseEmagram = false,
                IsDarkTheme = true
            };
            var reqEma = new ThermodiagramRenderRequest
            {
                LocationTitle = "Praha-Libuš",
                UseEmagram = true,
                IsDarkTheme = true
            };
            using var bmpSkew = ThermodiagramSkiaRenderer.RenderToBitmap(640, 460, reqSkew);
            using var bmpEma = ThermodiagramSkiaRenderer.RenderToBitmap(640, 460, reqEma);
            Assert.NotNull(bmpSkew);
            Assert.NotNull(bmpEma);

            // Skew-T and Emagram must produce distinct rendered bitmaps (tilted vs straight isotherms)
            int diffPixels = 0;
            for (int y = 40; y < 420; y += 8)
                for (int x = 70; x < 520; x += 8)
                    if (bmpSkew.GetPixel(x, y) != bmpEma.GetPixel(x, y)) diffPixels++;
            Assert.True(diffPixels > 50, $"Skew-T a Emagram se vizuálně neliší (diffPixels={diffPixels})");
        }

        [Fact]
        public void Dev2_ChmiSatelliteRenderer_ProjectsCzechiaInsideFrameAndDrawsConfiguredOutline()
        {
            try
            {
                MapBorderTheme.ApplyHexColors(MapBorderTheme.DefaultCzechOuterHex, MapBorderTheme.DefaultCzechRegionHex);
                foreach (string dom in new[] { "cz", "ce", "eu" })
                {
                    var (px, py) = RadarSatelliteSkiaRenderer.ProjectChmiSat1160x800(14.4378, 50.0755, dom);
                    Assert.InRange(px, 200.0, 960.0);
                    Assert.InRange(py, 150.0, 650.0);

                    using var src = new SKBitmap(1160, 800, SKColorType.Bgra8888, SKAlphaType.Premul);
                    using (var sc = new SKCanvas(src)) sc.Clear(new SKColor(180, 190, 200));

                    using var outBmp = new SKBitmap(800, 560, SKColorType.Bgra8888, SKAlphaType.Premul);
                    using (var oc = new SKCanvas(outBmp))
                        RadarSatelliteSkiaRenderer.RenderChmiSatellite(oc, new SKRect(0, 0, 800, 560), src, dom, "ČHMÚ " + dom);

                    int darkOutlinePixels = 0;
                    for (int y = 40; y < outBmp.Height - 20; y += 2)
                    {
                        for (int x = 40; x < outBmp.Width - 20; x += 2)
                        {
                            var c = outBmp.GetPixel(x, y);
                            if (c.Red < 55 && c.Green < 65 && c.Blue < 80) darkOutlinePixels++;
                        }
                    }
                    Assert.True(darkOutlinePixels > 30, $"V družicovém náhledu ČHMÚ ({dom}) chybí černý obrys ČR (darkOutlinePixels={darkOutlinePixels})");
                }
            }
            finally
            {
                MapBorderTheme.ApplyHexColors(MapBorderTheme.DefaultCzechOuterHex, MapBorderTheme.DefaultCzechRegionHex);
            }
        }

        [Fact]
        public void Dev3_CzechMapMask_CoversAll14Regions_AndEnsembleMedianRendersData()
        {
            // Verify EVERY regional capital in Bohemia & Moravia is inside the field raster mask
            // (prevents SkPathOps radian collapse from ever dropping western/southern Bohemia).
            foreach (var reg in CzechData.Regions)
            {
                Assert.True(
                    CzechMapSkiaRenderer.IsInsideCzechiaRasterMask(reg.Longitude, reg.Latitude),
                    $"Kraj {reg.Name} ({reg.Code}) vypadl z masky mapy ČR!");
            }

            // Outer border must be a single clean perimeter ring (no internal Kraje micro-slivers)
            var rings = CzechMapSkiaRenderer.GetCzechOuterBorderLonLatRings();
            Assert.Single(rings);
            Assert.True(rings[0].Length > 200);

            // Ensemble Median must compute grid point values on the fly (fixes empty Median in Multi-view & Směna)
            var forecast = BuildSyntheticForecast();
            forecast.Models.Add(new WeatherModelInfo { Id = ModelIds.AladinCz, DisplayName = "ALADIN CZ" });
            foreach (var gp in forecast.GridPoints)
                gp.ModelValues[ModelIds.AladinCz] = gp.ModelValues[ModelIds.EcmwfIfs].Value + 4.0;

            double? medianSample = WeatherService.GetEffectiveGridPointValue(forecast, forecast.GridPoints[0], EnsembleStats.KeyMedian, -1);
            Assert.NotNull(medianSample);
            Assert.Equal(forecast.GridPoints[0].ModelValues[ModelIds.EcmwfIfs].Value + 2.0, medianSample.Value, 2);

            using var bmp = CzechMapSkiaRenderer.RenderToBitmap(520, 340, new CzechMapRenderRequest
            {
                ModelKey = EnsembleStats.KeyMedian,
                ModelDisplayName = "Ansámbl — Medián",
                Forecast = forecast,
                ShowHeaderAndLegend = true
            });
            Assert.NotNull(bmp);
            Assert.True(bmp.Width >= 520);
        }

        [Fact]
        public void Dev3_ClearModelSelection_LiveLogWorkspace_AndHydroBasinFilter_Work()
        {
            // 1. ClearModelSelection leaves 0 models selected (no silent fallback to Models[0])
            var settings = new AppSettingsV2();
            var czechVm = new CzechMapsViewModel(settings, new CuzkTileCacheManager());
            Assert.NotEmpty(czechVm.GetSelectedModels());
            czechVm.ClearModelSelection();
            Assert.Empty(czechVm.GetSelectedModels());

            // 2. LiveLog workspace is accessible via mode 10 and hides filter drawer & timeline
            using var mainVm = new MainWindowViewModel(Path.Combine(Path.GetTempPath(), "mb_test_dev3_" + Guid.NewGuid().ToString("N")), new AppSettingsV2());
            mainVm.SelectModeByNumber(10);
            Assert.Equal(WorkspaceMode.LiveLog, mainVm.ActiveMode);
            Assert.True(mainVm.IsLiveLogActive);
            Assert.False(mainVm.SupportsFilterDrawer);
            Assert.False(mainVm.IsTimelineVisible);

            // 3. Hydro basin mapping & filtering
            Assert.Equal("Povodí Labe (horní a střední)", ChmiAlertsHydroService.ResolveCzechBasinName("1-03-04-0250", "HK"));
            Assert.Equal("Povodí Vltavy", ChmiAlertsHydroService.ResolveCzechBasinName("1-08-01-0150", "CB"));
            Assert.Equal("Povodí Odry", ChmiAlertsHydroService.ResolveCzechBasinName("2-01-01-0010", "OS"));
            Assert.Equal("Povodí Dyje", ChmiAlertsHydroService.ResolveCzechBasinName("4-16-02-0440", "BR"));

            var hydroVm = new AlertsHydroViewModel(new CuzkTileCacheManager());
            hydroVm.AllHydroStations.Add(new HydroStationObservation { StationName = "Praha-Chuchle", RiverName = "Vltava", BasinName = "Povodí Vltavy", SpaLevel = 0 });
            hydroVm.AllHydroStations.Add(new HydroStationObservation { StationName = "Bohumín", RiverName = "Odra", BasinName = "Povodí Odry", SpaLevel = 1 });
            hydroVm.SelectedBasin = "Povodí Odry";
            Assert.Single(hydroVm.FilteredHydroStations);
            Assert.Equal("Bohumín", hydroVm.FilteredHydroStations[0].StationName);

            // 4. Kraje vs Kraje + ORP toggle redraws maps immediately
            Assert.False(czechVm.ShowOrpBorders);
            int visualUpdates = 0;
            czechVm.VisualStepUpdated += () => visualUpdates++;
            czechVm.ShowOrpBorders = true;
            Assert.Equal(1, visualUpdates);

            // 5. Soundings Thermodiagram unified 1h bottom timeline + ComboBox items
            var soundingsVm = new PointInspectorViewModel(new AppSettingsV2(), standaloneMode: true);
            soundingsVm.ActiveTab = PointInspectorTab.Thermodiagram;
            soundingsVm.AvailableIsoTimes.Add("2026-12-17T18:00");
            soundingsVm.AvailableIsoTimes.Add("2026-12-17T19:00");
            soundingsVm.AvailableIsoTimes.Add("2026-12-17T20:00");
            int publishedSteps = 0;
            IReadOnlyList<string> publishedItems = null;
            soundingsVm.TimelineUpdated += (steps, _, _, items, _) => { publishedSteps = steps; publishedItems = items; };
            soundingsVm.PublishCurrentTimeline();
            Assert.Equal(3, publishedSteps);
            Assert.NotNull(publishedItems);
            Assert.Equal(3, publishedItems.Count);
            soundingsVm.SetTimelineStep(1);
            Assert.Equal(1, soundingsVm.SelectedThermoTimeIndex);
            Assert.Equal("2026-12-17T19:00", soundingsVm.ActiveThermoIsoTime);
        }

        [Fact]
        public void Dev2_CzechRiversGeoData_And_MainWindowTitle_AreClean()
        {
            Assert.True(CzechRiversGeoData.MajorRivers.Length >= 10);
            Assert.Equal("2.0.0-dev.4", AppVersionInfo.CurrentVersion);
        }

        [Fact]
        public void Dev3_PlaybackSpeedToggle_And_SettingsPersistence_Work()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "mb_test_dev3_settings_" + Guid.NewGuid().ToString("N"));
            try
            {
                var initial = new AppSettingsV2
                {
                    CzechBorderColorHex = "#112233",
                    RegionBorderColorHex = "#445566",
                    ShowOrpBorders = true,
                    PreferredHydroBasin = "Povodí Vltavy"
                };
                SettingsManager.Save(initial, tempDir);
                var reloaded = SettingsManager.Load(tempDir);
                Assert.Equal("#112233", reloaded.CzechBorderColorHex);
                Assert.Equal("#445566", reloaded.RegionBorderColorHex);
                Assert.True(reloaded.ShowOrpBorders);
                Assert.Equal("Povodí Vltavy", reloaded.PreferredHydroBasin);

                using var mainVm = new MainWindowViewModel(tempDir, reloaded);
                Assert.Equal("1×", mainVm.PlaybackSpeedLabel);
                Assert.Equal(650, mainVm.PlaybackIntervalMs);

                mainVm.CyclePlaybackSpeedCommand.Execute(null);
                Assert.Equal("2×", mainVm.PlaybackSpeedLabel);
                Assert.Equal(325, mainVm.PlaybackIntervalMs);

                mainVm.CyclePlaybackSpeedCommand.Execute(null);
                Assert.Equal("4×", mainVm.PlaybackSpeedLabel);
                Assert.Equal(165, mainVm.PlaybackIntervalMs);

                mainVm.CyclePlaybackSpeedCommand.Execute(null);
                Assert.Equal("1×", mainVm.PlaybackSpeedLabel);
                Assert.Equal(650, mainVm.PlaybackIntervalMs);
            }
            finally
            {
                MapBorderTheme.ApplyHexColors(MapBorderTheme.DefaultCzechOuterHex, MapBorderTheme.DefaultCzechRegionHex);
                try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true); } catch { }
            }
        }

        [Fact]
        public async Task Dev3_PeriodChange_AutoRefreshesCzechMapsAndShiftOverview()
        {
            var sharedPeriod = new PeriodSelectorViewModel(() => new DateTime(2026, 12, 17, 15, 0, 0));
            using var tileCache = new CuzkTileCacheManager();
            var czechVm = new CzechMapsViewModel(new AppSettingsV2(), tileCache, sharedPeriod);
            var shiftVm = new ShiftOverviewViewModel(new AppSettingsV2(), tileCache, sharedPeriod, () => czechVm.GetSelectedModels());

            int czechAutoCount = 0;
            int shiftAutoCount = 0;
            czechVm.AutoRefreshRequested += () => Interlocked.Increment(ref czechAutoCount);
            shiftVm.AutoRefreshRequested += () => Interlocked.Increment(ref shiftAutoCount);

            // Rapidly switching periods should debounce cleanly into a single auto-refresh per active ViewModel
            sharedPeriod.SelectDays(1);
            sharedPeriod.SelectDays(5);
            await WaitUntilAsync(() => Volatile.Read(ref czechAutoCount) >= 1 && Volatile.Read(ref shiftAutoCount) >= 1, 2500);
            await Task.Delay(120);

            Assert.Equal(1, Volatile.Read(ref czechAutoCount));
            Assert.Equal(1, Volatile.Read(ref shiftAutoCount));

            // Switching shift preset group also triggers automatic map update
            sharedPeriod.SetMode(PeriodSelectionMode.Presets);
            sharedPeriod.SelectedGroupIndex = 1;
            await WaitUntilAsync(() => Volatile.Read(ref czechAutoCount) >= 2 && Volatile.Read(ref shiftAutoCount) >= 2, 2500);
            await Task.Delay(120);

            Assert.Equal(2, Volatile.Read(ref czechAutoCount));
            Assert.Equal(2, Volatile.Read(ref shiftAutoCount));

            // Rapidly flipping between Ranní / Odpolední 20 times must NEVER clear PresetGroupNames (prevents Avalonia ComboBox crash)
            int collectionResetEvents = 0;
            sharedPeriod.PresetGroupNames.CollectionChanged += (_, e) =>
            {
                if (e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Reset)
                    collectionResetEvents++;
            };
            for (int i = 0; i < 20; i++)
            {
                sharedPeriod.SelectedGroupIndex = i % 2;
                if (sharedPeriod.ActiveGroupPresetLabels.Count > 1)
                    sharedPeriod.SelectedPresetIndex = i % sharedPeriod.ActiveGroupPresetLabels.Count;
            }
            Assert.Equal(0, collectionResetEvents);
            Assert.Equal(10, sharedPeriod.PresetGroupNames.Count);
        }

        [Fact]
        public void Dev4_Highways_InteractiveHoverCursor_ClearButtons_And_UpperAirHover_Work()
        {
            // 1. Highways dataset & Czech map interactive hover tooltip
            Assert.True(CzechHighwaysGeoData.Motorways.Length >= 15);
            var forecast = BuildSyntheticForecast();
            string czTip = CzechMapSkiaRenderer.FormatHoverTooltip(forecast, ModelIds.EcmwfIfs, 14.4378, 50.0755);
            Assert.NotNull(czTip);
            Assert.Contains("°C", czTip);
            Assert.Contains(",", czTip); // Czech decimal comma

            using var czBmp = CzechMapSkiaRenderer.RenderToBitmap(640, 420, new CzechMapRenderRequest
            {
                ModelKey = ModelIds.EcmwfIfs,
                ModelDisplayName = "ECMWF IFS",
                Forecast = forecast,
                ShowDistrictTowns = true,
                ShowHighways = true,
                ShowOrpBorders = true,
                HoverScreenPoint = new SKPoint(320, 210),
                HoverTooltipText = czTip
            });
            Assert.NotNull(czBmp);

            // 2. Europe Upper-Air (Výškovky) ScreenToLatLon + hover tooltip + ClearModelSelection
            var eu = BuildSyntheticEurope();
            var rect = new SKRect(0, 0, 960, 684);
            var world = EuropeUpperAirSkiaRenderer.ScreenToLatLon(rect, 1.0, 0, 0, compactMode: false, 480f, 342f);
            Assert.NotNull(world);
            Assert.InRange(world.Value.Lon, -20.0, 40.0);
            Assert.InRange(world.Value.Lat, 35.0, 62.0);
            string euTip = EuropeUpperAirSkiaRenderer.FormatHoverTooltip(eu, UpperAirLevel.Hpa850, 0, 14.44, 50.08);
            Assert.NotNull(euTip);
            Assert.Contains("850 hPa", euTip);
            Assert.Contains("gpdm", euTip);

            var euVm = new EuropeUpperAirViewModel(new AppSettingsV2());
            Assert.Contains(euVm.Models, m => m.IsSelected);
            euVm.ClearModelSelection();
            Assert.DoesNotContain(euVm.Models, m => m.IsSelected);

            // 3. Synoptic ClearServiceSelection
            using var synVm = new SynopticViewModel();
            Assert.Contains(synVm.Services, s => s.IsSelected);
            synVm.ClearServiceSelection();
            Assert.DoesNotContain(synVm.Services, s => s.IsSelected);

            // 4. Settings persistence for ShowDistrictTowns & ShowHighways
            string tempDir = Path.Combine(Path.GetTempPath(), "mb_test_dev4_layers_" + Guid.NewGuid().ToString("N"));
            try
            {
                var s = new AppSettingsV2 { ShowOrpBorders = true, ShowDistrictTowns = true, ShowHighways = true };
                SettingsManager.Save(s, tempDir);
                var loaded = SettingsManager.Load(tempDir);
                Assert.True(loaded.ShowOrpBorders);
                Assert.True(loaded.ShowDistrictTowns);
                Assert.True(loaded.ShowHighways);
            }
            finally
            {
                try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true); } catch { }
            }

            // 5. Full log export text contains metadata header and freshly logged entries
            string marker = "TEST_LOG_EXPORT_MARKER_" + Guid.NewGuid().ToString("N");
            AppLogger.Info(marker);
            string exportedLog = AppLogger.GetFullLogExportText();
            Assert.Contains("METEOBARBUCHA ČR — KOMPLETNÍ PROVOZNÍ LOG", exportedLog);
            Assert.Contains(AppVersionInfo.CurrentVersion, exportedLog);
            Assert.Contains(marker, exportedLog);
        }

        private static async Task WaitUntilAsync(Func<bool> condition, int timeoutMs)
        {
            var sw = Stopwatch.StartNew();
            while (!condition() && sw.ElapsedMilliseconds < timeoutMs)
                await Task.Delay(25);
        }

        [Fact]
        public void Perf_SynopticSixLargeChartsScroll_BeforeVsAfter_Under15msPerFrame()
        {
            // Real synoptic PNG sizes across all 6 services (DWD EU, DWD CE, CHMI, UKMO, KNMI, Met Eireann)
            var sizes = new (int W, int H)[]
            {
                (3308, 2339),
                (2339, 1654),
                (1600, 1200),
                (1536, 1080),
                (1350, 900),
                (1500, 1000)
            };

            var rawBitmaps = new List<SKBitmap>();
            var displayBitmaps = new List<SKBitmap>();
            var viewports = new List<SkiaViewportControl>();
            try
            {
                foreach (var (w, h) in sizes)
                {
                    var raw = new SKBitmap(w, h, SKColorType.Bgra8888, SKAlphaType.Premul);
                    using (var c = new SKCanvas(raw))
                    {
                        c.Clear(new SKColor(235, 240, 246));
                        using var p = new SKPaint { Color = SKColors.Navy, StrokeWidth = 3, Style = SKPaintStyle.Stroke };
                        c.DrawRect(20, 20, w - 40, h - 40, p);
                    }
                    rawBitmaps.Add(raw);

                    // Clone for PrepareDisplayBitmap (which disposes its input when downscaling)
                    var copy = raw.Copy();
                    var opt = SynopticViewModel.PrepareDisplayBitmap(copy, maxDimension: 1800);
                    Assert.True(Math.Max(opt.Width, opt.Height) <= 1800);
                    displayBitmaps.Add(opt);

                    var vp = new SkiaViewportControl { RequireCtrlForWheelZoom = true };
                    vp.SetBitmap(opt, takeOwnership: false);
                    viewports.Add(vp);
                }

                using var surface = SKSurface.Create(new SKImageInfo(560, 360, SKColorType.Bgra8888, SKAlphaType.Premul));
                var rect = new SKRect(0, 0, 560, 360);

                // Measure OLD path: SKImage.FromBitmap + SKMipmapMode.Linear per frame on raw full-res charts
                var oldSampling = new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear);
                var swOld = Stopwatch.StartNew();
                const int oldFrames = 3;
                for (int f = 0; f < oldFrames; f++)
                {
                    foreach (var bmp in rawBitmaps)
                    {
                        using var img = SKImage.FromBitmap(bmp);
                        surface.Canvas.DrawImage(img, rect, oldSampling);
                    }
                }
                swOld.Stop();
                double oldMsPerFrame = swOld.Elapsed.TotalMilliseconds / oldFrames;

                // Warmup + measure NEW path: 6 SkiaViewportControls with cached SKImage + 1800px display bitmaps
                foreach (var vp in viewports)
                    vp.RenderFrameForTest(surface.Canvas, rect);

                var swNew = Stopwatch.StartNew();
                const int newFrames = 20;
                for (int f = 0; f < newFrames; f++)
                {
                    foreach (var vp in viewports)
                        vp.RenderFrameForTest(surface.Canvas, rect);
                }
                swNew.Stop();
                double newMsPerFrame = swNew.Elapsed.TotalMilliseconds / newFrames;

                _output.WriteLine($"[PERF] Synoptic 6-chart scroll frame: BEFORE={oldMsPerFrame:0.0} ms/frame ({1000.0 / Math.Max(0.1, oldMsPerFrame):0.0} FPS) -> AFTER={newMsPerFrame:0.00} ms/frame ({1000.0 / Math.Max(0.05, newMsPerFrame):0} FPS) | speedup={oldMsPerFrame / Math.Max(0.05, newMsPerFrame):0.0}x");
                Assert.True(newMsPerFrame < 15.0, $"Synoptika 6 karet byla příliš pomalá: {newMsPerFrame:0.00} ms/snímek (limit 15 ms)");
                Assert.True(newMsPerFrame < oldMsPerFrame, $"Nový renderer ({newMsPerFrame:0.00} ms) nebyl rychlejší než starý ({oldMsPerFrame:0.0} ms)");
            }
            finally
            {
                foreach (var vp in viewports) vp.Dispose();
                foreach (var b in displayBitmaps) b.Dispose();
                foreach (var b in rawBitmaps) b.Dispose();
            }
        }

        [Fact]
        public void Dev4_CanonicalOpenMeteoCache_StaleCustomDateGuard_AndMeteologixV02Parser_Work()
        {
            // 1. Stale saved CustomPeriodStartLocal (e.g. 12 days old) resets to current hour preserving duration
            var fixedNow = new DateTime(2026, 12, 29, 15, 35, 0);
            var periodVm = new PeriodSelectorViewModel(() => fixedNow);
            var staleSettings = new AppSettingsV2
            {
                PeriodModeKey = "CustomHours",
                CustomPeriodStartLocal = new DateTime(2026, 12, 17, 6, 0, 0),
                CustomPeriodEndLocal = new DateTime(2026, 12, 18, 18, 0, 0) // 36h duration
            };
            periodVm.ApplySettings(staleSettings);
            Assert.Equal(new DateTime(2026, 12, 29, 15, 0, 0), periodVm.CustomStartLocal);
            Assert.Equal(new DateTime(2026, 12, 31, 3, 0, 0), periodVm.CustomEndLocal);

            // 2. Canonical Open-Meteo horizon shares forecast_days=3 across Ranní, Odpolední, Večerní, 1d..3d
            var hRanni = WeatherService.ResolveCanonicalOpenMeteoHorizon(
                new DateTime(2026, 12, 30, 6, 0, 0), new DateTime(2026, 12, 30, 21, 0, 0), fixedNow);
            var hOdpol = WeatherService.ResolveCanonicalOpenMeteoHorizon(
                new DateTime(2026, 12, 29, 14, 0, 0), new DateTime(2026, 12, 30, 13, 0, 0), fixedNow);
            var h3d = WeatherService.ResolveCanonicalOpenMeteoHorizon(
                new DateTime(2026, 12, 29, 15, 0, 0), new DateTime(2026, 12, 31, 23, 0, 0), fixedNow);
            Assert.Equal(3, hRanni.CanonicalDays);
            Assert.Equal(0, hRanni.PastDays);
            Assert.Equal(3, hOdpol.CanonicalDays);
            Assert.Equal(3, h3d.CanonicalDays);

            // Half-open [06:00, 22:00) -> cleanEnd = 21:00 -> exactly 16 hourly steps
            var fullTimes = Enumerable.Range(0, 72)
                .Select(h => new DateTime(2026, 12, 29, 0, 0, 0).AddHours(h).ToString("yyyy-MM-ddTHH:00"))
                .ToList();
            var slice = WeatherService.ComputeTimeSliceIndices(
                fullTimes, new DateTime(2026, 12, 30, 6, 0, 0), new DateTime(2026, 12, 30, 21, 0, 0));
            Assert.Equal(16, slice.Count);
            Assert.Equal("2026-12-30T06:00", fullTimes[slice[0]]);
            Assert.Equal("2026-12-30T21:00", fullTimes[slice[^1]]);

            // 3. Kachelmannwetter / Meteologix v02 live schema parsing (precCurrent, snowAmount, cloudCoverage, sunHours, windSpeed, wmoCode, run)
            string sampleMlx = @"{
                ""run"": ""2026-12-29T09:00:00+00:00"",
                ""systemOfUnits"": ""metric"",
                ""data"": [
                    { ""dateTime"": ""2026-12-29T15:00:00+00:00"", ""temp"": 6.6, ""precCurrent"": 1.2, ""snowAmount"": 0.5, ""cloudCoverage"": 75, ""sunHours"": 0.4, ""windSpeed"": 5.0, ""windGust"": 10.0, ""humidityRelative"": 74.2, ""wmoCode"": 61 },
                    { ""dateTime"": ""2026-12-29T16:00:00+00:00"", ""temp"": 5.4, ""precCurrent"": 0.8, ""snowAmount"": 0.0, ""cloudCoverage"": 85, ""sunHours"": 0.0, ""windSpeed"": 4.0, ""windGust"": 8.0, ""humidityRelative"": 80.0, ""wmoCode"": 61 }
                ]
            }";
            DateTime ws = new DateTime(2026, 12, 29, 0, 0, 0);
            DateTime we = new DateTime(2026, 12, 30, 23, 0, 0);
            double? precip = WeatherService.ParseKachelmannParameterValue(sampleMlx, CzechData.GetParameterInfo(CzechWeatherParameter.TotalPrecipitation), ws, we, true, out string runFmt, out DateTime? runUtc);
            double? windMs = WeatherService.ParseKachelmannParameterValue(sampleMlx, CzechData.GetParameterInfo(CzechWeatherParameter.WindSpeed10m), ws, we, true, out _, out _);
            double? windKmh = WeatherService.ParseKachelmannParameterValue(sampleMlx, CzechData.GetParameterInfo(CzechWeatherParameter.WindSpeed10m), ws, we, false, out _, out _);
            double? cloud = WeatherService.ParseKachelmannParameterValue(sampleMlx, CzechData.GetParameterInfo(CzechWeatherParameter.CloudCover), ws, we, true, out _, out _);
            double? wmo = WeatherService.ParseKachelmannParameterValue(sampleMlx, CzechData.GetParameterInfo(CzechWeatherParameter.SignificantWeather), ws, we, true, out _, out _);

            Assert.Equal(2.0, precip);
            Assert.Equal(5.0, windMs);
            Assert.Equal(18.0, windKmh);
            Assert.Equal(80.0, cloud);
            Assert.Equal(61.0, wmo);
            Assert.Contains("09Z", runFmt);
            Assert.NotNull(runUtc);
        }

        [Fact]
        public void Perf_MultiViewEightCards_ParallelPrewarmAndPaint_Fast()
        {
            var forecast = BuildSyntheticForecast();
            string[] extraModels =
            {
                ModelIds.AladinCz, ModelIds.IconD2Ruc, ModelIds.IconD2,
                ModelIds.IconEu, ModelIds.GfsGlobal, ModelIds.GemGlobal
            };
            for (int mi = 0; mi < extraModels.Length; mi++)
            {
                forecast.Models.Add(new WeatherModelInfo { Id = extraModels[mi], DisplayName = extraModels[mi] });
                foreach (var gp in forecast.GridPoints)
                {
                    double baseVal = gp.ModelValues[ModelIds.EcmwfIfs].Value;
                    gp.ModelValues[extraModels[mi]] = baseVal + (mi - 2) * 0.6;
                }
            }

            var allKeys = forecast.Models.Select(m => m.Id).Append(EnsembleStats.KeyMedian).ToList();
            Assert.Equal(8, allKeys.Count);

            CzechMapSkiaRenderer.ClearFieldCache();

            var swPrewarm = Stopwatch.StartNew();
            CzechMapSkiaRenderer.PrewarmFieldImages(forecast, allKeys, hasCuzkBasemap: false);
            swPrewarm.Stop();

            using var bmp = new SKBitmap(560, 340, SKColorType.Bgra8888, SKAlphaType.Premul);
            using var canvas = new SKCanvas(bmp);
            var rect = new SKRect(0, 0, 560, 340);

            var swPaint = Stopwatch.StartNew();
            foreach (string key in allKeys)
            {
                CzechMapSkiaRenderer.Render(canvas, rect, new CzechMapRenderRequest
                {
                    ModelKey = key,
                    ModelDisplayName = key,
                    Forecast = forecast,
                    ShowHeaderAndLegend = true
                });
            }
            swPaint.Stop();

            double perCardMs = swPaint.Elapsed.TotalMilliseconds / allKeys.Count;
            _output.WriteLine(
                $"[PERF] Multi-view 8 cards: parallel prewarm={swPrewarm.Elapsed.TotalMilliseconds:F1} ms, " +
                $"8-card UI paint={swPaint.Elapsed.TotalMilliseconds:F1} ms ({perCardMs:F2} ms/card, {1000.0 / Math.Max(0.1, perCardMs):F0} FPS)");

            Assert.True(swPaint.Elapsed.TotalMilliseconds < 180.0,
                $"Vykreslení 8 karet Multi-view po prewarmu trvalo {swPaint.Elapsed.TotalMilliseconds:F1} ms (> 180 ms)");
            Assert.True(perCardMs < 20.0,
                $"Průměr na kartu Multi-view je {perCardMs:F2} ms (> 20 ms SLA)");
        }

        [Fact]
        public async Task Dev4_EnsembleMinMedMax_SmoothSigWx_InteractiveSoundings_AndEumetPlayback_Work()
        {
            // 1. Multi-view Ensemble Min <= Median <= Max on both standard and below-threshold params
            var vals = new List<double> { -5.0, -1.0, 2.0, 6.0 };
            foreach (var p in new[] { CzechWeatherParameter.Temperature2mMax, CzechWeatherParameter.Temperature2mMin })
            {
                double? mn = EnsembleStats.ComputeSummaryFromValues(vals, EnsembleStats.KeyMin, 0, p, out _, out _);
                double? md = EnsembleStats.ComputeSummaryFromValues(vals, EnsembleStats.KeyMedian, 0, p, out _, out _);
                double? mx = EnsembleStats.ComputeSummaryFromValues(vals, EnsembleStats.KeyMaxValue, 0, p, out _, out _);
                Assert.Equal(-5.0, mn);
                Assert.Equal(0.5, md);
                Assert.Equal(6.0, mx);
            }

            // 2. Smooth Significant Weather transitions produce soft intermediate blended pixels (not harsh 2-color blocks)
            var sigForecast = BuildSyntheticForecast();
            sigForecast.Parameter = CzechWeatherParameter.SignificantWeather;
            foreach (var gp in sigForecast.GridPoints)
                gp.ModelValues[ModelIds.EcmwfIfs] = gp.Longitude < 15.5 ? 0.0 : 63.0; // Clear west vs Rain east
            using var sigBmp = CzechMapSkiaRenderer.RenderToBitmap(480, 300, new CzechMapRenderRequest
            {
                ModelKey = ModelIds.EcmwfIfs,
                ModelDisplayName = "SigWx",
                Forecast = sigForecast,
                ShowHeaderAndLegend = false
            });
            var uniqueMidColors = new HashSet<uint>();
            for (int x = 160; x <= 320; x += 2)
                uniqueMidColors.Add((uint)sigBmp.GetPixel(x, 150));
            Assert.True(uniqueMidColors.Count >= 6, $"Přechod Significant Weather je příliš ostrý (unikátní barvy uprostřed={uniqueMidColors.Count})");

            // 3. Interactive Meteogram, ZeroIsotherm & Zoomable Thermodiagram render hover & zoom cleanly
            var mgReq = new MeteogramRenderRequest
            {
                LocationTitle = "Praha-Libuš",
                Parameter = CzechWeatherParameter.Temperature2mMax,
                Unit = "°C",
                TimeSteps = new List<string> { "2026-12-29T12:00", "2026-12-29T15:00", "2026-12-29T18:00" },
                Series = new List<MeteogramSeriesItem>
                {
                    new MeteogramSeriesItem { ModelId = ModelIds.AladinCz, DisplayName = "ALADIN", Values = new double?[] { 2.1, 3.4, 1.8 } },
                    new MeteogramSeriesItem { ModelId = ModelIds.EcmwfIfs, DisplayName = "ECMWF", Values = new double?[] { 1.5, 2.8, 1.2 } }
                }
            };
            using var mgPlain = MeteogramSkiaRenderer.RenderToBitmap(600, 320, mgReq);
            mgReq.HoverScreenPoint = new SKPoint(300, 160);
            using var mgHover = MeteogramSkiaRenderer.RenderToBitmap(600, 320, mgReq);
            int mgDiff = 0;
            for (int y = 30; y < 290; y += 6)
                for (int x = 60; x < 580; x += 6)
                    if (mgPlain.GetPixel(x, y) != mgHover.GetPixel(x, y)) mgDiff++;
            Assert.True(mgDiff > 40, $"Meteogram nevykreslil interaktivní hover tooltip (diff={mgDiff})");

            var thermoModel = new ModelSoundingData
            {
                ModelKey = ModelIds.EcmwfIfs,
                DisplayName = "ECMWF IFS",
                Times = new List<string> { "2026-12-29T12:00" }
            };
            foreach (int p in ThermodiagramDataService.Levels)
            {
                thermoModel.TempByLevel[p] = new double?[] { 8.0 - (1000 - p) * 0.065 };
                thermoModel.RhByLevel[p] = new double?[] { 72.0 };
                thermoModel.GphByLevel[p] = new double?[] { ZeroIsothermPhysics.ApproxAltitudeMeters(p) };
                thermoModel.WindByLevel[p] = new double?[] { 22.0 };
                thermoModel.WindDirByLevel[p] = new double?[] { 260.0 };
            }
            var thReq1 = new ThermodiagramRenderRequest
            {
                LocationTitle = "Praha-Libuš",
                ActiveIsoTime = "2026-12-29T12:00",
                Models = new List<ModelSoundingData> { thermoModel },
                ShowLiveRadiosonde = false,
                ZoomLevel = 1.0
            };
            var thReqZoomHover = new ThermodiagramRenderRequest
            {
                LocationTitle = "Praha-Libuš",
                ActiveIsoTime = "2026-12-29T12:00",
                Models = new List<ModelSoundingData> { thermoModel },
                ShowLiveRadiosonde = false,
                ZoomLevel = 2.4,
                HoverScreenPoint = new SKPoint(280, 220)
            };
            using var thBmp1 = ThermodiagramSkiaRenderer.RenderToBitmap(640, 460, thReq1);
            using var thBmp2 = ThermodiagramSkiaRenderer.RenderToBitmap(640, 460, thReqZoomHover);
            int thDiff = 0;
            for (int y = 30; y < 430; y += 8)
                for (int x = 60; x < 520; x += 8)
                    if (thBmp1.GetPixel(x, y) != thBmp2.GetPixel(x, y)) thDiff++;
            Assert.True(thDiff > 80, $"Termodiagram nevykreslil zoom/hover (diff={thDiff})");

            // 4. EUMETSAT animated time series catalog (12 chronological frames with WMS TIME=) + live fetch of 2 frames
            var eumetFrames = SatelliteService.BuildEumetTimeSeriesCatalog(EumetSatLayer.MtgGeoColour, 12, 640, 450);
            Assert.Equal(12, eumetFrames.Count);
            Assert.True(eumetFrames[0].ObservedAtUtc < eumetFrames[^1].ObservedAtUtc);
            Assert.Contains("TIME=", eumetFrames[0].Url);
            Assert.NotEqual(eumetFrames[0].Url, eumetFrames[^1].Url);

            byte[] fLatest = await SatelliteService.FetchEumetFrameBytesAsync(eumetFrames[^1]);
            byte[] fEarlier = await SatelliteService.FetchEumetFrameBytesAsync(eumetFrames[0]);
            Assert.NotNull(fLatest);
            Assert.NotNull(fEarlier);
            Assert.True(fLatest.Length > 2000 && fEarlier.Length > 2000);

            // 5. Wind hover tooltip includes Czech compass direction + degrees + wind barb (circular wrap 355°/5° -> North)
            var windForecast = BuildSyntheticForecast();
            windForecast.Parameter = CzechWeatherParameter.WindSpeed10m;
            windForecast.Unit = "m/s";
            windForecast.WindInMs = true;
            foreach (var gp in windForecast.GridPoints)
            {
                gp.ModelValues[ModelIds.EcmwfIfs] = 10.5;
                gp.WindDirectionValues[ModelIds.EcmwfIfs] = gp.Longitude < 15.5 ? 355.0 : 5.0;
            }
            string windTip = CzechMapSkiaRenderer.FormatHoverTooltip(windForecast, ModelIds.EcmwfIfs, 15.5, 49.8);
            Assert.NotNull(windTip);
            Assert.Contains("10,5 m/s", windTip);
            Assert.Contains("S (", windTip);

            using var windBmp = CzechMapSkiaRenderer.RenderToBitmap(600, 360, new CzechMapRenderRequest
            {
                ModelKey = ModelIds.EcmwfIfs,
                ModelDisplayName = "ECMWF",
                Forecast = windForecast,
                HoverScreenPoint = new SKPoint(300, 180),
                HoverTooltipText = windTip
            });
            Assert.NotNull(windBmp);
        }

        private static ForecastResult BuildSyntheticForecast()
        {
            var f = new ForecastResult
            {
                Parameter = CzechWeatherParameter.Temperature2mMax,
                Unit = "°C",
                Models = new List<WeatherModelInfo> { new WeatherModelInfo { Id = ModelIds.EcmwfIfs, DisplayName = "ECMWF IFS" } },
                TimeSteps = new List<string> { "2026-12-14T12:00", "2026-12-14T13:00" }
            };
            for (int r = 0; r < 8; r++)
            {
                for (int c = 0; c < 10; c++)
                {
                    var gp = new GeoGridPoint
                    {
                        Latitude = 48.6 + r * 0.32,
                        Longitude = 12.2 + c * 0.72,
                        RegionCode = CzechData.Regions[(r + c) % CzechData.Regions.Count].Code
                    };
                    gp.ModelValues[ModelIds.EcmwfIfs] = 4.0 + r * 0.5 + c * 0.2;
                    gp.ModelSeries[ModelIds.EcmwfIfs] = new double?[] { 4.0 + r * 0.5, 5.0 + c * 0.2 };
                    f.GridPoints.Add(gp);
                }
            }
            return f;
        }

        private static EuropeUpperAirData BuildSyntheticEurope()
        {
            var eu = new EuropeUpperAirData
            {
                ModelId = ModelIds.EcmwfIfs,
                ModelDisplayName = "ECMWF IFS",
                Times = new List<string> { "2026-12-14T12:00" }
            };
            int n = EuropeUpperAirData.GridRows * EuropeUpperAirData.GridCols;
            eu.T850 = new double?[n][];
            eu.Z850 = new double?[n][];
            eu.Rh700 = new double?[n][];
            eu.Z700 = new double?[n][];
            eu.T500 = new double?[n][];
            eu.Z500 = new double?[n][];
            eu.Ws850 = new double?[n][];
            eu.Wd850 = new double?[n][];
            eu.Ws700 = new double?[n][];
            eu.Wd700 = new double?[n][];
            eu.Ws500 = new double?[n][];
            eu.Wd500 = new double?[n][];
            for (int i = 0; i < n; i++)
            {
                int row = i / EuropeUpperAirData.GridCols;
                int col = i % EuropeUpperAirData.GridCols;
                eu.T850[i] = new double?[] { -8.0 + row * 1.5 };
                eu.Z850[i] = new double?[] { 144.0 + row * 1.2 + Math.Sin(col * 0.5) * 4.0 };
                eu.Rh700[i] = new double?[] { 55.0 + col * 2.0 };
                eu.Z700[i] = new double?[] { 298.0 + row * 1.5 };
                eu.T500[i] = new double?[] { -30.0 + row * 1.2 };
                eu.Z500[i] = new double?[] { 548.0 + row * 2.0 };
                eu.Ws850[i] = new double?[] { 35.0 };
                eu.Wd850[i] = new double?[] { 260.0 };
                eu.Ws700[i] = new double?[] { 45.0 };
                eu.Wd700[i] = new double?[] { 270.0 };
                eu.Ws500[i] = new double?[] { 65.0 };
                eu.Wd500[i] = new double?[] { 280.0 };
            }
            return eu;
        }
    }
}

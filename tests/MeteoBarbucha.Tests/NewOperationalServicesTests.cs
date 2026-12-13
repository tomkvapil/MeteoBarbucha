using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using MeteoBarbucha.Core.Services;
using Xunit;

namespace MeteoBarbucha.Tests
{
    public class NewOperationalServicesTests
    {
        private static readonly byte[] MinimalValidPng = new byte[]
        {
            0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A,
            0x00, 0x00, 0x00, 0x0D, 0x49, 0x48, 0x44, 0x52
        };

        private static readonly byte[] MinimalValidJpeg = new byte[]
        {
            0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46, 0x49, 0x46, 0x00, 0x01
        };

        private sealed class DelegateHttpMessageHandler : HttpMessageHandler
        {
            private readonly Func<HttpRequestMessage, HttpResponseMessage> _handler;
            public int CallCount { get; private set; }

            public DelegateHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> handler)
            {
                _handler = handler;
            }

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                CallCount++;
                cancellationToken.ThrowIfCancellationRequested();
                return Task.FromResult(_handler(request));
            }
        }

        // ==================== UNIT TESTS ====================

        [Fact]
        public void CuzkTileService_BuildTileUrl_UsesArcGisZyxOrderAndInvariantCulture()
        {
            string ztm = CuzkTileService.BuildTileUrl(CuzkBasemapLayer.ZtmWm, 8, 138, 87);
            string orto = CuzkTileService.BuildTileUrl(CuzkBasemapLayer.OrtofotoWm, 10, 553, 348);

            Assert.Equal("https://ags.cuzk.gov.cz/arcgis1/rest/services/ZTM_WM/MapServer/tile/8/87/138", ztm);
            Assert.Equal("https://ags.cuzk.gov.cz/arcgis1/rest/services/ORTOFOTO_WM/MapServer/tile/10/348/553", orto);

            var pragueTile = CuzkTileService.LatLonToTile(50.0755, 14.4378, 8);
            Assert.Equal(138, pragueTile.X);
            Assert.InRange(pragueTile.Y, 86, 87);

            var bounds = CuzkTileService.TileToBounds(8, pragueTile.X, pragueTile.Y);
            Assert.InRange(14.4378, bounds.MinLon, bounds.MaxLon);
            Assert.InRange(50.0755, bounds.MinLat, bounds.MaxLat);
        }

        [Fact]
        public async Task CuzkTileService_DiskCacheAndOfflineFallback_WorksGracefully()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "mb_cuzk_test_" + Guid.NewGuid().ToString("N"));
            try
            {
                // 1) Offline failure with empty cache -> returns null without throwing
                var failHandler = new DelegateHttpMessageHandler(_ => throw new HttpRequestException("Offline test"));
                using (var failClient = new HttpClient(failHandler))
                {
                    byte[] offlineTile = await CuzkTileService.GetTilePngAsync(
                        CuzkBasemapLayer.ZtmWm, 8, 138, 87, CancellationToken.None, tempDir, failClient);
                    Assert.Null(offlineTile);
                }

                // 2) Success -> saves to disk cache; second call hits disk without invoking HTTP
                var okHandler = new DelegateHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(MinimalValidPng)
                });
                using (var okClient = new HttpClient(okHandler))
                {
                    byte[] first = await CuzkTileService.GetTilePngAsync(
                        CuzkBasemapLayer.ZtmWm, 8, 138, 87, CancellationToken.None, tempDir, okClient);
                    Assert.NotNull(first);
                    Assert.Equal(MinimalValidPng, first);
                    Assert.Equal(1, okHandler.CallCount);

                    byte[] second = await CuzkTileService.GetTilePngAsync(
                        CuzkBasemapLayer.ZtmWm, 8, 138, 87, CancellationToken.None, tempDir, okClient);
                    Assert.NotNull(second);
                    Assert.Equal(MinimalValidPng, second);
                    Assert.Equal(1, okHandler.CallCount); // Served from disk cache
                }
            }
            finally
            {
                try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true); } catch { }
            }
        }

        [Fact]
        public async Task RadarService_ParsesRainViewerAndChmiListings_AndHandlesOffline()
        {
            string sampleRvJson = @"{
                ""version"": ""2.0"",
                ""generated"": 1797191727,
                ""host"": ""https://tilecache.rainviewer.com"",
                ""radar"": {
                    ""past"": [
                        {""time"": 1797184200, ""path"": ""/v2/radar/a1""},
                        {""time"": 1797184800, ""path"": ""/v2/radar/a2""}
                    ],
                    ""nowcast"": [
                        {""time"": 1797192000, ""path"": ""/v2/radar/n1""}
                    ]
                }
            }";

            var catalog = RadarService.ParseRainViewerCatalog(sampleRvJson);
            Assert.NotNull(catalog);
            Assert.Equal(2, catalog.PastFrames.Count);
            Assert.Single(catalog.NowcastFrames);
            Assert.Equal(3, catalog.AllFrames.Count);
            Assert.Equal(
                "https://tilecache.rainviewer.com/v2/radar/a1/256/6/34/21/2/1_1.png",
                catalog.PastFrames[0].GetTileUrl(6, 34, 21));

            string sampleChmiHtml = @"
                <a href=""pacz2gmaps3.z_max3d.20261213.1950.0.png"">pacz2gmaps3.z_max3d.20261213.1950.0.png</a>
                <a href=""pacz2gmaps3.z_max3d.20261213.1940.0.png"">pacz2gmaps3.z_max3d.20261213.1940.0.png</a>
                <a href=""pacz2gmaps3.z_max3d.20261213.1945.0.png"">pacz2gmaps3.z_max3d.20261213.1945.0.png</a>";

            var frames = RadarService.ParseChmiRadarDirectoryListing(
                sampleChmiHtml, ChmiRadarProduct.MaxZ, "https://opendata.chmi.cz/meteorology/weather/radar/composite/maxz/png/");
            Assert.Equal(3, frames.Count);
            Assert.Equal(new DateTime(2026, 12, 13, 19, 40, 0, DateTimeKind.Utc), frames[0].ObservedAtUtc);
            Assert.Equal(new DateTime(2026, 12, 13, 19, 50, 0, DateTimeKind.Utc), frames[2].ObservedAtUtc);

            // Offline RainViewer returns null gracefully
            var failHandler = new DelegateHttpMessageHandler(_ => throw new HttpRequestException("Offline"));
            using (var failClient = new HttpClient(failHandler))
            {
                var offlineCatalog = await RadarService.FetchCentralEuropeCatalogAsync(CancellationToken.None, failClient);
                Assert.Null(offlineCatalog);
            }
        }

        [Fact]
        public async Task SatelliteService_HandlesNightTimeVisIrAndDwdFallbackGracefully()
        {
            string eumetUrl = SatelliteService.BuildEumetViewWmsUrl(EumetSatLayer.MtgGeoColour, 800, 560);
            Assert.Contains("LAYERS=mtg_fd%3Argb_geocolour", eumetUrl);
            Assert.Contains("CRS=EPSG:3857", eumetUrl);
            Assert.Contains("BBOX=-2226389,4163881,4452779,8859142", eumetUrl);

            // 1) EUMETView returns HTTP 503 -> falls back cleanly to DWD WMS
            var fallbackHandler = new DelegateHttpMessageHandler(req =>
            {
                if (req.RequestUri.Host.Contains("eumetsat.int", StringComparison.OrdinalIgnoreCase))
                    return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(MinimalValidJpeg)
                };
            });
            using (var client = new HttpClient(fallbackHandler))
            {
                var img = await SatelliteService.FetchEumetViewEuropeAsync(
                    EumetSatLayer.MtgGeoColour, 400, 280, CancellationToken.None, client);
                Assert.NotNull(img);
                Assert.True(img.UsedDwdFallback);
                Assert.Equal(MinimalValidJpeg, img.ImageBytes);
            }

            // 2) Night-time vis-ir where _cz has no frames and only old _eu frames exist -> no throw, notice set
            string nightVisIrHtml = @"
                <a href=""202612131530_geo_vis-ir_eu.jpg"">202612131530_geo_vis-ir_eu.jpg</a>
                <a href=""202612131545_geo_vis-ir_eu.jpg"">202612131545_geo_vis-ir_eu.jpg</a>";
            var visHandler = new DelegateHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(nightVisIrHtml, Encoding.UTF8, "text/html")
            });
            using (var client = new HttpClient(visHandler))
            {
                var cat = await SatelliteService.FetchChmiSatelliteCatalogAsync(
                    ChmiSatChannel.VisIr,
                    "cz",
                    12,
                    CancellationToken.None,
                    client,
                    new DateTime(2026, 12, 13, 20, 30, 0, DateTimeKind.Utc));
                Assert.NotNull(cat);
                Assert.True(cat.IsDaytimeChannelStale);
                Assert.False(string.IsNullOrWhiteSpace(cat.NoticeCs));
                Assert.Equal(2, cat.Frames.Count);
                Assert.Equal("eu", cat.Domain);
            }

            // 3) Completely empty vis-ir directory after sunset -> empty list, no throw
            var emptyVisHandler = new DelegateHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("<html><body><pre><a href=\"../\">../</a></pre></body></html>", Encoding.UTF8, "text/html")
            });
            using (var client = new HttpClient(emptyVisHandler))
            {
                var cat = await SatelliteService.FetchChmiSatelliteCatalogAsync(
                    ChmiSatChannel.VisIr, "cz", 12, CancellationToken.None, client);
                Assert.NotNull(cat);
                Assert.Empty(cat.Frames);
                Assert.True(cat.IsDaytimeChannelStale);
                Assert.False(string.IsNullOrWhiteSpace(cat.NoticeCs));
            }
        }

        [Fact]
        public void ChmiAlertsHydroService_CapXmlParser_HandlesActiveMultiOrpAndZeroAlerts()
        {
            // Directory listing must select by modification date, NOT day-of-month string sorting
            string dirHtml = @"
                <a href=""alert_cap_50_311200.xml"">alert_cap_50_311200.xml</a>   31-Mar-2026 14:30   48315
                <a href=""alert_cap_50_131234.xml"">alert_cap_50_131234.xml</a>   13-Dec-2026 12:35 1579689
                <a href=""alert_cap_70_131400.xml"">alert_cap_70_131400.xml</a>   13-Dec-2026 14:00   59000";
            string selected = ChmiAlertsHydroService.SelectLatestSivsCapFileName(dirHtml);
            Assert.Equal("alert_cap_50_131234.xml", selected);

            // Active multi-ORP CAP XML (with English duplicate + inactive None block + expired alert)
            string activeCapXml = @"<?xml version=""1.0"" encoding=""UTF-8""?>
<alert xmlns=""urn:oasis:names:tc:emergency:cap:1.2"">
  <identifier>2.49.0.0.203.0.CZ.261213123439.XOCZ50</identifier>
  <sent>2026-12-13T13:34:39+01:00</sent>
  <info>
    <language>cs</language>
    <event>Žádná výstraha před větrem</event>
    <responseType>None</responseType>
    <severity>Minor</severity>
  </info>
  <info>
    <language>cs</language>
    <event>Rizikové sněhové jevy</event>
    <responseType>Prepare</responseType>
    <urgency>Expected</urgency>
    <severity>Moderate</severity>
    <certainty>Likely</certainty>
    <onset>2026-12-13T14:00:00+01:00</onset>
    <expires>2026-12-14T09:00:00+01:00</expires>
    <description>Sněžení 10 až 20 cm.</description>
    <instruction>Zimní výbava.</instruction>
    <parameter><valueName>awareness_level</valueName><value>2; yellow; Moderate</value></parameter>
    <parameter><valueName>awareness_type</valueName><value>2; snow-ice</value></parameter>
    <parameter><valueName>situation</valueName><value>Studený vzduch ze severu.</value></parameter>
    <area>
      <areaDesc>Liberecký kraj (Frýdlant, Jablonec nad Nisou, Liberec)</areaDesc>
      <geocode><valueName>CISORP</valueName><value>5102</value></geocode>
      <geocode><valueName>EMMA_ID</valueName><value>CZ05102</value></geocode>
      <geocode><valueName>CISORP</valueName><value>5103</value></geocode>
      <geocode><valueName>CISORP</valueName><value>5105</value></geocode>
    </area>
  </info>
  <info>
    <language>en</language>
    <event>Snow/Ice</event>
    <responseType>Prepare</responseType>
    <severity>Moderate</severity>
    <onset>2026-12-13T14:00:00+01:00</onset>
    <expires>2026-12-14T09:00:00+01:00</expires>
  </info>
  <info>
    <language>cs</language>
    <event>Starší náledí</event>
    <responseType>Execute</responseType>
    <severity>Severe</severity>
    <onset>2026-12-13T06:00:00+01:00</onset>
    <expires>2026-12-13T16:00:00+01:00</expires>
  </info>
</alert>";

            var nowUtc = new DateTimeOffset(2026, 12, 13, 20, 0, 0, TimeSpan.Zero);
            var feed = ChmiAlertsHydroService.ParseCapXml(activeCapXml, "alert_cap_50_131234.xml", nowUtc);
            Assert.Equal("2.49.0.0.203.0.CZ.261213123439.XOCZ50", feed.Identifier);
            Assert.Equal(2, feed.AllNonEmptyAlerts.Count);
            Assert.Single(feed.ActiveAlerts);
            var alert = feed.ActiveAlerts[0];
            Assert.Equal("Rizikové sněhové jevy", alert.Event);
            Assert.Equal("snow-ice", alert.PhenomenonType);
            Assert.Equal(AlertSeverityLevel.Moderate, alert.Severity);
            Assert.Equal(2, alert.AwarenessLevel);
            Assert.Equal("yellow", alert.AwarenessColor);
            Assert.Equal(3, alert.AffectedOrpCodes.Count);
            Assert.Contains("5102", alert.AffectedOrpCodes);
            Assert.Contains("Liberec", alert.AffectedOrpNames);

            // Zero active alerts CAP XML
            string zeroAlertsXml = @"<?xml version=""1.0"" encoding=""UTF-8""?>
<alert xmlns=""urn:oasis:names:tc:emergency:cap:1.2"">
  <identifier>2.49.0.0.203.0.CZ.261213000000</identifier>
  <sent>2026-12-13T01:00:00+01:00</sent>
  <info>
    <language>cs</language>
    <event>Žádná výstraha před deštěm</event>
    <responseType>None</responseType>
    <severity>Minor</severity>
  </info>
</alert>";

            var emptyFeed = ChmiAlertsHydroService.ParseCapXml(zeroAlertsXml, "alert_cap_50_130000.xml", nowUtc);
            Assert.Empty(emptyFeed.ActiveAlerts);
            Assert.Contains("bez platných výstrah", emptyFeed.SummaryCs, StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public void ChmiAlertsHydroService_HydroParser_ComputesSpaLevelsAndCzechFormatting()
        {
            string meta1 = @"{
                ""data"": { ""data"": {
                    ""header"": ""objID,DBC,STATION_NAME,STREAM_NAME,GEOGR1,GEOGR2,SPA_TYP,SPAH_DS,SPAH_UNIT,DRYH,SPA1H,SPA2H,SPA3H,SPA4H,SPAQ_DS,SPAQ_UNIT,DRYQ,SPA1Q,SPA2Q,SPA3Q,SPA4Q,ISFORECAST"",
                    ""values"": [
                        [""0-203-1-001000"",""001000"",""Špindlerův Mlýn"",""Labe"",50.723,15.598,""H"",""vodní stav"",""CM"",87,165,200,220,297,""průtok"",""M3_S"",0.419,19.3,39.4,54.5,137,1]
                    ]
                }}
            }";
            string stationJson = @"{
                ""objList"": [{
                    ""objID"": ""0-203-1-001000"",
                    ""tsList"": [
                        {""tsConID"": ""H"", ""unit"": ""CM"", ""tsData"": [{""dt"": ""2026-12-13T18:00:00Z"", ""value"": 205}]},
                        {""tsConID"": ""Q"", ""unit"": ""M3_S"", ""tsData"": [{""dt"": ""2026-12-13T18:00:00Z"", ""value"": 41.25}]}
                    ]
                }]
            }";

            var stations = ChmiAlertsHydroService.ParseHydroMetadata(meta1);
            Assert.Single(stations);
            var st = stations[0];
            ChmiAlertsHydroService.ApplyHydroStationDataJson(st, stationJson);

            Assert.Equal("Špindlerův Mlýn", st.StationName);
            Assert.Equal("Labe", st.RiverName);
            Assert.Equal(205.0, st.WaterLevelCm);
            Assert.Equal(41.25, st.DischargeM3s);
            Assert.Equal(2, st.SpaLevel); // >= 200 cm (SPA2H) and < 220 cm (SPA3H)
            Assert.Contains("2. SPA", st.SpaLabelCs);
            Assert.Contains(",", st.FormattedDischargeCs); // cs-CZ decimal comma
        }

        [Fact]
        public void ChmiRadiosondeService_ParsesCsvAndInterpolatesInLogPressure()
        {
            string listingHtml = @"
                <a href=""26121306_Praha_ascent_053011.csv"">26121306_Praha_ascent_053011.csv</a>
                <a href=""26121312_Praha_ascent_111511.csv"">26121312_Praha_ascent_111511.csv</a>
                <a href=""26121312_Praha_ascent_vypis_111511.csv"">26121312_Praha_ascent_vypis_111511.csv</a>";

            var latest = ChmiRadiosondeService.SelectLatestAscentCsvFile(listingHtml);
            Assert.Equal("26121312_Praha_ascent_111511.csv", latest.FileName);
            Assert.Equal(new DateTime(2026, 12, 13, 12, 0, 0, DateTimeKind.Utc), latest.ObservedAtUtc);

            string sampleCsv = @"sep=,
0,0,304.1,972.58,1.6,90,0.1,223,3.8,50.0078,14.4469
4,30,1384.9,850.00,-0.6,100,-0.6,298,21.8,50.0096,14.5165
10,0,2919.0,700.00,-6.9,97,-7.3,284,24.0,49.9892,14.6159
18,39,5463.6,500.00,-24.2,88,-25.7,283,17.6,49.9609,14.7665";

            var profile = ChmiRadiosondeService.ParseRadiosondeCsv(
                sampleCsv, "11520", "Praha-Libuš", latest.FileName, latest.ObservedAtUtc);

            Assert.Equal(4, profile.Levels.Count);
            Assert.Equal(972.58, profile.Levels[0].PressureHpa);
            Assert.Equal(500.00, profile.Levels[3].PressureHpa);
            Assert.NotNull(profile.T850);
            Assert.NotNull(profile.T500);
            Assert.InRange(profile.T850.Value, -0.61, -0.59);
            Assert.InRange(profile.T500.Value, -24.21, -24.19);

            // Verify ln(P) interpolation at 600 hPa between 700 (-6.9) and 500 (-24.2)
            double expectedFrac = (Math.Log(600.0) - Math.Log(700.0)) / (Math.Log(500.0) - Math.Log(700.0));
            double expectedT600 = -6.9 + expectedFrac * (-24.2 - (-6.9));
            double? actualT600 = profile.GetTemperatureAtPressure(600.0);
            Assert.NotNull(actualT600);
            Assert.InRange(Math.Abs(actualT600.Value - expectedT600), 0.0, 1e-6);
            Assert.Contains(",", profile.DisplaySummaryCs); // cs-CZ decimal comma
        }

        // ==================== LIVE ENDPOINT TESTS ====================

        [Fact]
        [Trait("Category", "Live")]
        public async Task Live_CuzkTileService_FetchesValidZtmAndOrtofotoTiles()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "mb_cuzk_live_" + Guid.NewGuid().ToString("N"));
            try
            {
                byte[] ztm = await CuzkTileService.GetTilePngAsync(
                    CuzkBasemapLayer.ZtmWm, 8, 138, 87, CancellationToken.None, tempDir);
                Assert.NotNull(ztm);
                Assert.True(ztm.Length > 5000, "ZTM tile unexpectedly small: " + ztm.Length);
                Assert.Equal(0x89, ztm[0]);
                Assert.Equal(0x50, ztm[1]);

                byte[] orto = await CuzkTileService.GetTilePngAsync(
                    CuzkBasemapLayer.OrtofotoWm, 8, 138, 87, CancellationToken.None, tempDir);
                Assert.NotNull(orto);
                Assert.True(orto.Length > 5000, "Ortofoto tile unexpectedly small: " + orto.Length);
            }
            finally
            {
                try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true); } catch { }
            }
        }

        [Fact]
        [Trait("Category", "Live")]
        public async Task Live_RadarService_FetchesRainViewerAndChmiCzradProducts()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "mb_radar_live_" + Guid.NewGuid().ToString("N"));
            try
            {
                var rv = await RadarService.FetchCentralEuropeCatalogAsync(CancellationToken.None);
                Assert.NotNull(rv);
                Assert.True(rv.PastFrames.Count >= 6, "Expected >=6 RainViewer past frames, got " + rv.PastFrames.Count);
                Assert.True(rv.PastFrames.Count <= 13);

                byte[] rvTile = await RadarService.FetchRainViewerTileAsync(
                    rv.PastFrames[rv.PastFrames.Count - 1], 6, 34, 21, CancellationToken.None, tempDir);
                Assert.NotNull(rvTile);
                Assert.True(rvTile.Length > 100);
                Assert.Equal(0x89, rvTile[0]);

                var maxZ = await RadarService.FetchChmiRadarFramesAsync(ChmiRadarProduct.MaxZ, 12, CancellationToken.None);
                Assert.True(maxZ.Count >= 6, "Expected >=6 ČHMÚ MaxZ frames, got " + maxZ.Count);
                byte[] maxZPng = await RadarService.FetchChmiRadarImageAsync(maxZ[maxZ.Count - 1], CancellationToken.None, tempDir);
                Assert.NotNull(maxZPng);
                Assert.True(maxZPng.Length > 2000);
                Assert.Equal(0x89, maxZPng[0]);

                var cappi = await RadarService.FetchChmiRadarFramesAsync(ChmiRadarProduct.PseudoCappi2km, 6, CancellationToken.None);
                Assert.True(cappi.Count >= 6);

                var merge1h = await RadarService.FetchChmiRadarFramesAsync(ChmiRadarProduct.Merge1h, 6, CancellationToken.None);
                Assert.True(merge1h.Count >= 6);

                var fctMaxZ = await RadarService.FetchChmiRadarFramesAsync(
                    ChmiRadarProduct.ForecastMaxZ, 6, CancellationToken.None, null, tempDir);
                Assert.True(fctMaxZ.Count >= 3, "Expected >=3 ČHMÚ nowcast MaxZ frames from .tar, got " + fctMaxZ.Count);
                byte[] fctPng = await RadarService.FetchChmiRadarImageAsync(fctMaxZ[0], CancellationToken.None, tempDir);
                Assert.NotNull(fctPng);
                Assert.True(fctPng.Length > 2000);
                Assert.Equal(0x89, fctPng[0]);

                // EchoTop currently has no PNG directory on ČHMÚ OpenData (HDF5 only) -> must return cleanly without throwing
                var echoTop = await RadarService.FetchChmiRadarFramesAsync(ChmiRadarProduct.EchoTop, 6, CancellationToken.None);
                Assert.NotNull(echoTop);
            }
            finally
            {
                try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true); } catch { }
            }
        }

        [Fact]
        [Trait("Category", "Live")]
        public async Task Live_SatelliteService_FetchesEumetViewAndChmiGeoChannels()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "mb_sat_live_" + Guid.NewGuid().ToString("N"));
            try
            {
                var geo = await SatelliteService.FetchEumetViewEuropeAsync(EumetSatLayer.MtgGeoColour, 480, 340, CancellationToken.None);
                Assert.NotNull(geo);
                Assert.NotNull(geo.ImageBytes);
                Assert.True(geo.ImageBytes.Length > 2000);

                var airmass = await SatelliteService.FetchEumetViewEuropeAsync(EumetSatLayer.MsgAirmass, 480, 340, CancellationToken.None);
                Assert.NotNull(airmass);
                Assert.NotNull(airmass.ImageBytes);
                Assert.True(airmass.ImageBytes.Length > 2000);

                var nightM = await SatelliteService.FetchChmiSatelliteFramesAsync(ChmiSatChannel.NightMicrophysics, "cz", 6, CancellationToken.None);
                Assert.True(nightM.Count >= 4, "Expected >=4 ČHMÚ night-M frames, got " + nightM.Count);
                byte[] nightImg = await SatelliteService.FetchChmiSatelliteImageAsync(nightM[nightM.Count - 1], CancellationToken.None, tempDir);
                Assert.NotNull(nightImg);
                Assert.True(nightImg.Length > 5000);

                var ch24m = await SatelliteService.FetchChmiSatelliteFramesAsync(ChmiSatChannel.Microphysics24h, "ce", 4, CancellationToken.None);
                Assert.True(ch24m.Count >= 2);

                // Daytime-only vis-ir must never throw regardless of current time of day
                var visIr = await SatelliteService.FetchChmiSatelliteCatalogAsync(ChmiSatChannel.VisIr, "cz", 6, CancellationToken.None);
                Assert.NotNull(visIr);
            }
            finally
            {
                try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true); } catch { }
            }
        }

        [Fact]
        [Trait("Category", "Live")]
        public async Task Live_ChmiAlertsHydroService_FetchesCapAlertsAndHydrologyStations()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "mb_hydro_live_" + Guid.NewGuid().ToString("N"));
            try
            {
                var alertsFeed = await ChmiAlertsHydroService.FetchActiveAlertsAsync(CancellationToken.None);
                Assert.NotNull(alertsFeed);
                Assert.False(string.IsNullOrWhiteSpace(alertsFeed.SourceFileName));
                Assert.NotNull(alertsFeed.SentAt);
                Assert.NotNull(alertsFeed.ActiveAlerts);
                foreach (var a in alertsFeed.ActiveAlerts)
                {
                    Assert.False(string.IsNullOrWhiteSpace(a.Event));
                    Assert.True(a.AffectedOrpCodes.Count > 0, "Active CAP alert missing CISORP codes: " + a.Event);
                }

                var stations = await ChmiAlertsHydroService.FetchHydroStationsAsync(
                    CancellationToken.None, maxStations: 30, httpClientOverride: null, cacheDirOverride: tempDir);
                Assert.True(stations.Count >= 20, "Expected >=20 live hydrology stations, got " + stations.Count);
                Assert.Contains(stations, s => s.WaterLevelCm.HasValue && !string.IsNullOrWhiteSpace(s.RiverName));
                Assert.All(stations, s =>
                {
                    Assert.False(string.IsNullOrWhiteSpace(s.StationName));
                    Assert.InRange(s.SpaLevel, 0, 3);
                    if (s.Latitude > 0 && s.Longitude > 0)
                    {
                        Assert.InRange(s.Latitude, 48.0, 51.5);
                        Assert.InRange(s.Longitude, 11.5, 19.5);
                    }
                });
            }
            finally
            {
                try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true); } catch { }
            }
        }

        [Fact]
        [Trait("Category", "Live")]
        public async Task Live_ChmiRadiosondeService_FetchesPrahaAndProstejovSoundings()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "mb_sonde_live_" + Guid.NewGuid().ToString("N"));
            try
            {
                var praha = await ChmiRadiosondeService.FetchLatestSoundingAsync(
                    ChmiRadiosondeService.PrahaLibusCode, CancellationToken.None, null, tempDir);
                Assert.NotNull(praha);
                Assert.Equal("11520", praha.StationId);
                Assert.Equal("Praha-Libuš", praha.StationName);
                Assert.True(praha.Levels.Count >= 100, "Expected >=100 sounding levels for Praha, got " + praha.Levels.Count);
                Assert.NotNull(praha.T850);
                Assert.NotNull(praha.T500);
                Assert.InRange(praha.T850.Value, -40.0, 35.0);
                Assert.InRange(praha.T500.Value, -65.0, 5.0);
                Assert.True(praha.T500.Value < praha.T850.Value + 5.0);
                Assert.Contains(",", praha.DisplaySummaryCs);

                var prostejov = await ChmiRadiosondeService.FetchLatestSoundingAsync(
                    ChmiRadiosondeService.ProstejovCode, CancellationToken.None, null, tempDir);
                Assert.NotNull(prostejov);
                Assert.Equal("11747", prostejov.StationId);
                Assert.Equal("Prostějov", prostejov.StationName);
                Assert.True(prostejov.Levels.Count >= 100);
                Assert.NotNull(prostejov.T850);
                Assert.NotNull(prostejov.T500);
            }
            finally
            {
                try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true); } catch { }
            }
        }
    }
}

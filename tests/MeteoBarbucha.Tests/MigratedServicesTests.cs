using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using MeteoBarbucha.Core.Geo;
using MeteoBarbucha.Core.Infrastructure;
using MeteoBarbucha.Core.Models;
using MeteoBarbucha.Core.Services;
using Xunit;

namespace MeteoBarbucha.Tests
{
    public class MigratedServicesTests
    {
        // =========================================================================
        // 1. Offline Unit Tests
        // =========================================================================

        [Fact]
        public void HttpNetworkHelper_FormatDetailedError_PreservesNestedInnerExceptions()
        {
            var root = new InvalidOperationException("TLS handshake failed");
            var mid = new HttpRequestException("Proxy connect error", root);
            var agg = new AggregateException("One or more errors occurred", mid);

            string formatted = HttpNetworkHelper.FormatDetailedError(agg);

            Assert.Contains("HttpRequestException: Proxy connect error", formatted);
            Assert.Contains("InvalidOperationException: TLS handshake failed", formatted);
            Assert.Contains(" -> ", formatted);

            string timeoutMsg = HttpNetworkHelper.FormatDetailedError(new TaskCanceledException());
            Assert.Contains("timeout", timeoutMsg, StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public void UpdateService_UrlValidation_Sha256Parsing_AndVersionComparison()
        {
            Assert.True(UpdateService.IsTrustedDownloadUrl(
                "https://github.com/tomkvapil/MeteoBarbucha/releases/download/v2.0.0/MeteoBarbucha-win-x64.exe"));
            Assert.True(UpdateService.IsTrustedDownloadUrl(
                "https://objects.githubusercontent.com/github-production-release-asset/foo.zip"));
            Assert.False(UpdateService.IsTrustedDownloadUrl(
                "http://github.com/tomkvapil/MeteoBarbucha/releases/download/v2.0.0/MeteoBarbucha.exe"));
            Assert.False(UpdateService.IsTrustedDownloadUrl(
                "https://evil.example.com/MeteoBarbucha.exe"));

            const string expectedExeHash = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
            const string expectedZipHash = "fedcba9876543210fedcba9876543210fedcba9876543210fedcba9876543210";
            string sums =
                expectedZipHash + "  MeteoBarbucha-portable.zip\n" +
                expectedExeHash + " *MeteoBarbucha-win-x64.exe\n";

            Assert.Equal(expectedExeHash, UpdateService.ParseSha256FromSums(sums, "MeteoBarbucha-win-x64.exe"));
            Assert.Equal(expectedZipHash, UpdateService.ParseSha256FromSums(sums, "MeteoBarbucha-portable.zip"));

            Assert.True(UpdateService.CompareVersions("2.0.0", "1.5.0") > 0);
            Assert.True(UpdateService.CompareVersions("1.5.0", "1.5.0") == 0);
            Assert.True(UpdateService.CompareVersions("1.4.9", "1.5.0") < 0);
        }

        [Fact]
        public void Grib1Decoder_DecodesValidSyntheticRecord_AndSamplesBilinearly()
        {
            // Build a valid minimal GRIB1 message: 2x2 regular lat/lon grid (49..50 N, 14..15 E)
            // Param=11 (T2m), LevelType=105, LevelValue=2, RefTime=2026-12-13 06:00 UTC
            // Reference value R = 270.0 K (IBM float32), E = 0, D = 0, 8 bits/value -> packed [0, 2, 4, 6] => [270, 272, 274, 276]
            byte[] grib = BuildSyntheticGrib1Message(
                paramId: 11,
                levelType: 105,
                levelValue: 2,
                ni: 2,
                nj: 2,
                la1Deg: 49.0,
                lo1Deg: 14.0,
                diDeg: 1.0,
                djDeg: 1.0,
                refValue: 270.0,
                packedBytes: new byte[] { 0, 2, 4, 6 });

            using var ms = new MemoryStream(grib);
            var keys = new List<Grib1RecordKey> { new Grib1RecordKey(11, 105, 2) };
            var decoded = Grib1Decoder.DecodeMatchingRecords(ms, keys, out Grib1GridDef grid, out DateTime refTimeUtc);

            Assert.NotNull(grid);
            Assert.Equal(2, grid.Ni);
            Assert.Equal(2, grid.Nj);
            Assert.False(grid.IsRotatedLatLon);
            Assert.Equal(new DateTime(2026, 12, 13, 6, 0, 0, DateTimeKind.Utc), refTimeUtc);

            Assert.True(decoded.ContainsKey(0));
            float[] values = decoded[0];
            Assert.Equal(4, values.Length);
            Assert.InRange(values[0], 269.99f, 270.01f);
            Assert.InRange(values[1], 271.99f, 272.01f);
            Assert.InRange(values[2], 273.99f, 274.01f);
            Assert.InRange(values[3], 275.99f, 276.01f);

            // Center point (49.5 N, 14.5 E) should bilinearly average [270, 272, 274, 276] = 273.0
            double? mid = Grib1Decoder.SampleBilinear(values, grid, 49.5, 14.5);
            Assert.True(mid.HasValue);
            Assert.InRange(mid.Value, 272.99, 273.01);
        }

        [Fact]
        public void ImgwCosmoService_CleanupOrphanTempFiles_RemovesOnlyStaleFiles()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "MeteoBarbucha_ImgwTest_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                string stalePath = Path.Combine(tempDir, "stale_test.grb1");
                string freshPath = Path.Combine(tempDir, "fresh_test.grb1");
                File.WriteAllText(stalePath, "old");
                File.WriteAllText(freshPath, "new");
                File.SetLastWriteTimeUtc(stalePath, DateTime.UtcNow.AddHours(-2));

                int removed = ImgwCosmoService.CleanupOrphanTempFiles(TimeSpan.FromMinutes(30), tempDir);

                Assert.Equal(1, removed);
                Assert.False(File.Exists(stalePath));
                Assert.True(File.Exists(freshPath));
            }
            finally
            {
                if (Directory.Exists(tempDir))
                    Directory.Delete(tempDir, true);
            }
        }

        [Fact]
        public void ChmiOpenDataService_ParseStationsForTest_AutoSwapsGeogr1Geogr2_AndComputesExtremes()
        {
            // Deliberately supply longitude in GEOGR1 and latitude in GEOGR2 (exact ČHMÚ convention!)
            string metaJson = @"{
              ""data"": {
                ""data"": {
                  ""header"": ""WSI,FULL_NAME,GEOGR1,GEOGR2,ELEVATION"",
                  ""values"": [
                    [""0-20000-0-11518"", ""Praha-Ruzyně"", 14.2555, 50.1003, 364.0],
                    [""0-20000-0-11723"", ""Brno-Tuřany"", 16.6888, 49.1531, 241.0],
                    [""0-20000-0-11782"", ""Ostrava-Mošnov"", 18.1128, 49.6919, 253.0],
                    [""0-20000-0-11414"", ""Karlovy Vary"", 12.9139, 50.2016, 603.0]
                  ]
                }
              }
            }";

            string obsJson = @"{
              ""data"": {
                ""data"": {
                  ""header"": ""STATION,ELEMENT,DT,VAL"",
                  ""values"": [
                    [""0-20000-0-11518"", ""T"", ""2026-12-13T10:00:00Z"", 3.2],
                    [""0-20000-0-11518"", ""T"", ""2026-12-13T10:10:00Z"", 3.5],
                    [""0-20000-0-11518"", ""TMA"", ""2026-12-13T10:10:00Z"", 4.8],
                    [""0-20000-0-11518"", ""TMI"", ""2026-12-13T10:00:00Z"", 1.1],
                    [""0-20000-0-11518"", ""H"", ""2026-12-13T10:10:00Z"", 82.0],
                    [""0-20000-0-11518"", ""F"", ""2026-12-13T10:10:00Z"", 4.5],
                    [""0-20000-0-11518"", ""SRA10M"", ""2026-12-13T10:10:00Z"", 0.4]
                  ]
                }
              }
            }";

            var parsed = ChmiOpenDataService.ParseStationsForTest(metaJson, obsJson, CzechWeatherParameter.Temperature2mMax);

            Assert.Equal(4, parsed.Count);
            var praha = parsed.FirstOrDefault(s => s.Wsi == "0-20000-0-11518");
            Assert.NotNull(praha);
            Assert.InRange(praha.Latitude, 50.0, 50.2);
            Assert.InRange(praha.Longitude, 14.1, 14.4);
            Assert.Equal(3.5, praha.CurrentTempC);
            Assert.Equal(3.5, praha.CurrentValue);
            Assert.Equal(4.8, praha.ObservedMax); // TMA extreme
            Assert.Equal(1.1, praha.ObservedMin); // TMI extreme
            Assert.NotEmpty(praha.HourlyValues);
            Assert.Equal(4.8, praha.HourlyValues.Values.First());
        }

        [Fact]
        public void ThermodiagramDataService_ResolveApiModel_MapsProxyModelsCorrectly()
        {
            Assert.Equal(ModelIds.AladinCe, ThermodiagramDataService.ResolveApiModel(ModelIds.AladinCz, out string note1));
            Assert.NotNull(note1);

            Assert.Equal(ModelIds.IconEu, ThermodiagramDataService.ResolveApiModel(ModelIds.ImgwCosmo, out string note2));
            Assert.NotNull(note2);

            Assert.Equal(ModelIds.IconEu, ThermodiagramDataService.ResolveApiModel(ModelIds.BrightSky, out string note3));
            Assert.NotNull(note3);

            Assert.Equal(ModelIds.EcmwfIfs, ThermodiagramDataService.ResolveApiModel(ModelIds.MetNo, out string note4));
            Assert.NotNull(note4);

            Assert.Equal(ModelIds.EcmwfIfs, ThermodiagramDataService.ResolveApiModel(ModelIds.EcmwfIfs, out string note5));
            Assert.Null(note5);
        }

        [Fact]
        public void WeatherService_BuildOpenMeteoForecastUrl_SupportsDefaultCustomUrlAndApiKey()
        {
            string defUrl = WeatherService.BuildOpenMeteoForecastUrl("latitude=50&longitude=14", null);
            Assert.Equal("https://api.open-meteo.com/v1/forecast?latitude=50&longitude=14", defUrl);

            string keyUrl = WeatherService.BuildOpenMeteoForecastUrl("latitude=50&longitude=14", "my_secret_key");
            Assert.Equal("https://customer-api.open-meteo.com/v1/forecast?latitude=50&longitude=14&apikey=my_secret_key", keyUrl);

            string customUrl = WeatherService.BuildOpenMeteoForecastUrl("latitude=50&longitude=14", "https://meteo.internal.cz");
            Assert.Equal("https://meteo.internal.cz/v1/forecast?latitude=50&longitude=14", customUrl);
        }

        [Fact]
        public void EuropeUpperAirData_GetTimeIndexForIso_MatchesExactAndWithin95Minutes()
        {
            var data = new EuropeUpperAirData();
            data.Times.Add("2026-12-13T00:00");
            data.Times.Add("2026-12-13T03:00");
            data.Times.Add("2026-12-13T06:00");

            Assert.Equal(1, data.GetTimeIndexForIso("2026-12-13T03:00"));
            Assert.Equal(1, data.GetTimeIndexForIso("2026-12-13T04:00")); // 60 min <= 95 min
            Assert.Equal(-1, data.GetTimeIndexForIso("2026-12-13T10:00")); // 240 min > 95 min
        }

        // =========================================================================
        // 2. Live Integration Tests (Real Servers & Real Czech Coordinates)
        // =========================================================================

        [Fact]
        [Trait("Category", "Live")]
        public async Task Live_WeatherService_FetchSinglePointAsync_Praha_ReturnsHourlyData()
        {
            var svc = new WeatherService();
            DateTime start = new DateTime(DateTime.Now.Year, DateTime.Now.Month, DateTime.Now.Day, DateTime.Now.Hour, 0, 0).AddHours(1);
            DateTime end = start.AddHours(24);

            ForecastResult res = await svc.FetchSinglePointAsync(
                50.0755,
                14.4378,
                CzechWeatherParameter.Temperature2mMax,
                new List<string> { ModelIds.IconD2, ModelIds.EcmwfIfs },
                start,
                end);

            Assert.NotNull(res);
            Assert.Single(res.GridPoints);
            Assert.Equal(24, res.TimeSteps.Count);

            var gp = res.GridPoints[0];
            Assert.True(gp.ModelValues.ContainsKey(ModelIds.IconD2) || gp.ModelValues.ContainsKey(ModelIds.EcmwfIfs));

            bool anyValidTemp = false;
            foreach (var kv in gp.ModelSeries)
            {
                if (kv.Value != null && kv.Value.Any(v => v.HasValue && v.Value > -45.0 && v.Value < 50.0))
                    anyValidTemp = true;
            }
            Assert.True(anyValidTemp, "Expected at least one valid Czech 2m temperature value from live Open-Meteo.");
            Assert.NotEmpty(res.ModelRunTimes);
        }

        [Fact]
        [Trait("Category", "Live")]
        public async Task Live_ChmiOpenDataService_FetchObservationsAsync_ReturnsCzechStations()
        {
            var stations = await ChmiOpenDataService.FetchObservationsAsync(CzechWeatherParameter.Temperature2mMax);

            Assert.NotNull(stations);
            Assert.True(stations.Count > 0, "ČHMÚ OpenData failed: " + (ChmiOpenDataService.LastErrorSummary ?? "empty result"));
            Assert.False(string.IsNullOrWhiteSpace(ChmiOpenDataService.LastTransportUsed));

            foreach (var st in stations)
            {
                Assert.InRange(st.Latitude, 48.0, 51.5);
                Assert.InRange(st.Longitude, 11.5, 19.5);
                Assert.False(string.IsNullOrWhiteSpace(st.RegionCode));
            }
            Assert.Contains(stations, s => s.CurrentValue.HasValue && s.CurrentValue.Value > -45.0 && s.CurrentValue.Value < 50.0);
        }

        [Fact]
        [Trait("Category", "Live")]
        public async Task Live_EuropeUpperAirService_FetchEuropeAsync_Returns11x15GridWithValidZ500()
        {
            EuropeUpperAirData data = await EuropeUpperAirService.FetchEuropeAsync(ModelIds.EcmwfIfs, forecastDays: 2);

            Assert.NotNull(data);
            Assert.NotEmpty(data.Times);
            Assert.Equal(EuropeUpperAirData.GridRows * EuropeUpperAirData.GridCols, data.Z500.Length);

            double? z500Praha = data.SampleBilinear(data.Z500, 50.0755, 14.4378, 0);
            Assert.True(z500Praha.HasValue, "Expected valid Z500 value over Praha.");
            // Z500 is stored in gpdm (Z * 0.1) per v1.5.0 parity: ~470..610 gpdm (4700..6100 gpm)
            Assert.InRange(z500Praha.Value, 470.0, 610.0);
        }

        [Fact]
        [Trait("Category", "Live")]
        public async Task Live_SynopticChartsService_FetchCatalogAndBulletins_ReturnsChartsAndValidLatin1Text()
        {
            SynopticCatalog catalog = await SynopticChartsService.FetchCatalogAsync();

            Assert.NotNull(catalog);
            Assert.NotEmpty(catalog.Analyses);
            Assert.NotEmpty(catalog.Forecasts);

            // Download one real chart image as raw bytes (zero System.Drawing in Core).
            // Prefer ČHMÚ or UKMO/KNMI/Met Éireann analysis (smaller fast payload) before multi-MB DWD archives.
            var preferredChart = catalog.Analyses.FirstOrDefault(a => a.ServiceId == SynopticChartsService.ChmiId)
                ?? catalog.Analyses.FirstOrDefault(a => a.ServiceId == SynopticChartsService.UkmoId || a.ServiceId == SynopticChartsService.KnmiId || a.ServiceId == SynopticChartsService.MetEireannId)
                ?? catalog.Analyses[catalog.Analyses.Count - 1];
            byte[] imgBytes = await SynopticChartsService.DownloadChartImageBytesAsync(preferredChart.ImageUrl);
            Assert.NotNull(imgBytes);
            Assert.True(imgBytes.Length >= 512);

            // Fetch ČHMÚ Czech text bulletin and DWD Kurzfrist (ISO-8859-1 / Latin1 check)
            SynopticTextBulletin chmiTxt = await SynopticChartsService.FetchTextBulletinAsync(SynopticChartsService.TextChmiId);
            Assert.NotNull(chmiTxt);
            Assert.True(string.IsNullOrEmpty(chmiTxt.Error), "ČHMÚ bulletin error: " + chmiTxt.Error);
            Assert.False(string.IsNullOrWhiteSpace(chmiTxt.BodyText));

            SynopticTextBulletin dwdTxt = await SynopticChartsService.FetchTextBulletinAsync(SynopticChartsService.TextDwdShortId);
            Assert.NotNull(dwdTxt);
            Assert.True(string.IsNullOrEmpty(dwdTxt.Error), "DWD Kurzfrist bulletin error: " + dwdTxt.Error);
            Assert.False(string.IsNullOrWhiteSpace(dwdTxt.BodyText));
            // Latin-1 decoding must not emit U+FFFD replacement characters for German umlauts
            Assert.DoesNotContain('\uFFFD', dwdTxt.BodyText);
        }

        [Fact]
        [Trait("Category", "Live")]
        public async Task Live_ThermodiagramDataService_FetchProfileAsync_Praha_Returns13Levels()
        {
            ModelSoundingData sounding = await ThermodiagramDataService.FetchProfileAsync(
                50.0755,
                14.4378,
                ModelIds.EcmwfIfs,
                forecastDays: 2);

            Assert.NotNull(sounding);
            Assert.True(string.IsNullOrEmpty(sounding.LoadError), "Sounding load error: " + sounding.LoadError);
            Assert.NotEmpty(sounding.Times);
            Assert.Equal(ThermodiagramDataService.Levels.Length, sounding.TempByLevel.Count);

            double? t850 = sounding.GetTemp(850, 0);
            double? t500 = sounding.GetTemp(500, 0);
            Assert.True(t850.HasValue && t850.Value > -40.0 && t850.Value < 35.0);
            Assert.True(t500.HasValue && t500.Value > -60.0 && t500.Value < 5.0);

            int z1000 = sounding.GetAltitudeMeters(1000, 0);
            int z850 = sounding.GetAltitudeMeters(850, 0);
            int z500 = sounding.GetAltitudeMeters(500, 0);
            Assert.True(z500 > z850 && z850 > z1000, $"Expected monotonic GPH: z1000={z1000}, z850={z850}, z500={z500}");
        }

        [Fact]
        [Trait("Category", "Live")]
        public async Task Live_GeoSphereArome1km_PrahaBrnoOstravaKV_AndCombinedSoundingZeroIsotherm_Work()
        {
            // 1. Live GeoSphere Austria AROME 1 km (with 8s fail-fast circuit-breaker if Austrian API has an outage)
            var prahaGeo = await AlternativeWeatherProviders.FetchGeoSphereAromePointAsync(50.0755, 14.4378);
            var ws = new WeatherService();
            DateTime start = new DateTime(DateTime.Now.Year, DateTime.Now.Month, DateTime.Now.Day, DateTime.Now.Hour, 0, 0);

            if (prahaGeo != null)
            {
                Assert.True(prahaGeo.LocalHours.Count >= 24);
                Assert.Contains(prahaGeo.TempC, t => t.HasValue && t.Value > -40.0 && t.Value < 50.0);

                var geoModel = CzechData.AvailableModels.First(m => m.Id == ModelIds.GeoSphereArome1km);
                var czRes = await ws.FetchForecastAsync(
                    new List<WeatherModelInfo> { geoModel },
                    2, start, start.AddHours(24),
                    CzechWeatherParameter.Temperature2mMax,
                    meteologixApiKey: null, log: null,
                    dataSource: DataSourcePreference.AutoMultiSource);
                Assert.NotNull(czRes);
                Assert.Contains(czRes.Models, m => m.Id == ModelIds.GeoSphereArome1km);
                Assert.True(czRes.RegionModelSums["PH"][ModelIds.GeoSphereArome1km].HasValue);
            }
            else
            {
                // When GeoSphere AT API is experiencing an outage, circuit-breaker must trip fast
                // and Bright Sky (DWD) + MET Norway must seamlessly serve all Czech regions.
                Assert.True(AlternativeWeatherProviders.IsGeoSphereTemporarilyUnavailable);
                var altRes = await ws.FetchForecastAsync(
                    AlternativeWeatherProviders.GetDefaultAlternativeModels(),
                    2, start, start.AddHours(24),
                    CzechWeatherParameter.Temperature2mMax,
                    meteologixApiKey: null, log: null,
                    dataSource: DataSourcePreference.AlternativeOpenOnly);
                Assert.NotNull(altRes);
                Assert.NotEmpty(altRes.Models);
                string firstAltId = altRes.Models[0].Id;
                Assert.True(altRes.RegionModelSums["PH"][firstAltId].HasValue);
                Assert.True(altRes.RegionModelSums["JM"][firstAltId].HasValue);
                Assert.True(altRes.RegionModelSums["MS"][firstAltId].HasValue);
                Assert.True(altRes.RegionModelSums["KV"][firstAltId].HasValue);
            }

            // 2. Combined multi-model sounding in 1 HTTP call + instant zero-extra-HTTP ZeroIsotherm cache reuse
            var batchReqs = new List<(string ModelKey, string DisplayName, RgbaColor Color)>
            {
                (ModelIds.IconD2, "ICON-D2", ThermodiagramDataService.ModelColors[0]),
                (ModelIds.EcmwfIfs, "ECMWF IFS", ThermodiagramDataService.ModelColors[1])
            };
            var loaded = await ThermodiagramDataService.FetchMultipleProfilesAsync(50.0755, 14.4378, batchReqs);
            Assert.Equal(2, loaded.Count);
            Assert.All(loaded, s => Assert.True(string.IsNullOrEmpty(s.LoadError) && s.Times.Count > 10));

            // Reuses shared in-memory cache from FetchMultipleProfilesAsync (0 extra Open-Meteo HTTP calls)
            var zeroProfile = await ThermodiagramDataService.FetchZeroIsothermProfileAsync(
                50.0755, 14.4378, ModelIds.EcmwfIfs, forecastDays: 5, displayName: "ECMWF IFS");
            Assert.NotNull(zeroProfile);
            Assert.True(zeroProfile.Times.Count > 10);
            Assert.NotNull(zeroProfile.StepInfo);
        }

        private sealed class FakeStatusHttpHandler : System.Net.Http.HttpMessageHandler
        {
            private readonly System.Net.HttpStatusCode _status;
            private readonly string _body;
            public int RequestCount { get; private set; }

            public FakeStatusHttpHandler(System.Net.HttpStatusCode status, string body)
            {
                _status = status;
                _body = body;
            }

            protected override Task<System.Net.Http.HttpResponseMessage> SendAsync(
                System.Net.Http.HttpRequestMessage request,
                System.Threading.CancellationToken cancellationToken)
            {
                RequestCount++;
                var resp = new System.Net.Http.HttpResponseMessage(_status)
                {
                    Content = new System.Net.Http.StringContent(_body ?? "", System.Text.Encoding.UTF8, "application/json")
                };
                return Task.FromResult(resp);
            }
        }

        [Fact]
        public async Task OpenMeteoRateLimiter_429_TripsFreeHostBreaker_AndSkipsCustomHost()
        {
            OpenMeteoRateLimiter.ResetBreaker();
            try
            {
                // Verify duration mapping by Open-Meteo quota tier
                Assert.Equal(TimeSpan.FromSeconds(65), OpenMeteoRateLimiter.ComputeBreakerDurationForReason("Minutely API request limit exceeded."));
                Assert.Equal(TimeSpan.FromMinutes(5), OpenMeteoRateLimiter.ComputeBreakerDurationForReason("Hourly API request limit exceeded."));
                Assert.Equal(TimeSpan.FromMinutes(15), OpenMeteoRateLimiter.ComputeBreakerDurationForReason("Daily API request limit exceeded."));

                // Hourly 429 skips pointless 2nd retry immediately and trips free-host breaker
                var handler429 = new FakeStatusHttpHandler(
                    (System.Net.HttpStatusCode)429,
                    "{\"error\":true,\"reason\":\"Hourly API request limit exceeded. Please try again in the next hour.\"}");
                using var http429 = new System.Net.Http.HttpClient(handler429);

                var ex1 = await Assert.ThrowsAsync<OpenMeteoRateLimitException>(() =>
                    OpenMeteoRateLimiter.GetStringWithBackoffAsync(
                        http429,
                        "https://api.open-meteo.com/v1/forecast?latitude=50&longitude=14",
                        maxAttempts: 2));
                Assert.False(ex1.IsCooldownSkip);
                Assert.Contains("Hourly", ex1.ProviderReason);
                Assert.Equal(1, handler429.RequestCount);
                Assert.True(OpenMeteoRateLimiter.IsFreeHostRateLimited);

                // Subsequent call to free host must fail fast in 0 ms without touching HTTP!
                var ex2 = await Assert.ThrowsAsync<OpenMeteoRateLimitException>(() =>
                    OpenMeteoRateLimiter.GetStringWithBackoffAsync(
                        http429,
                        "https://api.open-meteo.com/v1/forecast?latitude=49.19&longitude=16.60",
                        maxAttempts: 2));
                Assert.True(ex2.IsCooldownSkip);
                Assert.Equal(1, handler429.RequestCount);

                // Custom customer-api.open-meteo.com host must NOT be blocked by the free-host breaker
                var handlerOk = new FakeStatusHttpHandler(System.Net.HttpStatusCode.OK, "{\"ok\":true}");
                using var httpOk = new System.Net.Http.HttpClient(handlerOk);
                string customResp = await OpenMeteoRateLimiter.GetStringWithBackoffAsync(
                    httpOk,
                    "https://customer-api.open-meteo.com/v1/forecast?latitude=50&longitude=14&apikey=demo");
                Assert.Contains("ok", customResp);
                Assert.Equal(1, handlerOk.RequestCount);
            }
            finally
            {
                OpenMeteoRateLimiter.ResetBreaker();
            }
        }

        [Fact]
        public void AlternativeWeatherProviders_MergeFallback_AlwaysIncludesBrightSkyAndMetNo()
        {
            // Regression test for ČHMÚ Brno workstation log (2026-12-29 22:08):
            // User had GeoSphere AROME selected alongside Open-Meteo models; when Open-Meteo hit 429
            // and GeoSphere timed out, CzechMaps MUST still merge Bright Sky + MET Norway instead of failing!
            var onlyGeo = new List<WeatherModelInfo>
            {
                CzechData.AvailableModels.First(m => m.Id == ModelIds.GeoSphereArome1km)
            };
            var merged = AlternativeWeatherProviders.MergeFallbackAlternativeModels(onlyGeo);

            Assert.Contains(merged, m => m.Id == ModelIds.BrightSky);
            Assert.Contains(merged, m => m.Id == ModelIds.MetNo);
            Assert.Equal(merged.Count, merged.Select(m => m.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count());
            // Bright Sky + MET Norway must come BEFORE GeoSphere so they never starve
            int idxBs = merged.FindIndex(m => m.Id == ModelIds.BrightSky);
            int idxGeo = merged.FindIndex(m => m.Id == ModelIds.GeoSphereArome1km);
            Assert.True(idxBs >= 0 && (idxGeo < 0 || idxBs < idxGeo));
        }

        [Fact]
        public async Task AlternativeWeatherProviders_SinglePointMeteogramFallback_LiveBrnoAndPraha()
        {
            // Live verification on Brno (49.1951, 16.6068) and Praha (50.0755, 14.4378):
            // ensures Point Inspector / Meteogram works cleanly via Bright Sky + MET Norway even when Open-Meteo is 429-limited.
            DateTime start = new DateTime(DateTime.Now.Year, DateTime.Now.Month, DateTime.Now.Day, DateTime.Now.Hour, 0, 0);
            DateTime end = start.AddHours(23);
            var paramInfo = CzechData.GetParameterInfo(CzechWeatherParameter.WindSpeed10m);

            foreach (var (name, lat, lon) in new[] { ("Brno", 49.1951, 16.6068), ("Praha", 50.0755, 14.4378) })
            {
                var res = new ForecastResult
                {
                    FetchedAt = DateTime.Now,
                    ForecastDays = 1,
                    Parameter = CzechWeatherParameter.WindSpeed10m,
                    WindInMs = true,
                    Unit = "m/s",
                    Models = new List<WeatherModelInfo>()
                };
                int added = await AlternativeWeatherProviders.PopulateSinglePointAlternativeModelsAsync(
                    lat, lon, res, start, end, paramInfo, null, System.Threading.CancellationToken.None);

                Assert.True(added >= 1, $"Expected >=1 fallback model for {name} meteogram");
                Assert.Single(res.GridPoints);
                Assert.True(res.TimeSteps.Count >= 12);
                string firstId = res.Models[0].Id;
                Assert.True(res.GridPoints[0].ModelSeries.ContainsKey(firstId));
                Assert.Contains(res.GridPoints[0].ModelSeries[firstId], v => v.HasValue);
            }
        }

        [Fact]
        public void AppLogger_GetRecentLogExportText_ReturnsHeaderAndBoundedTail()
        {
            AppLogger.Info("[Test] Ověření zkráceného exportu do schránky");
            string recent = AppLogger.GetRecentLogExportText(40);
            Assert.Contains("NEDÁVNÝ PROVOZNÍ LOG", recent);
            Assert.Contains("Rozsah:", recent);
            Assert.Contains("Ověření zkráceného exportu do schránky", recent);

            // Header (7 lines) + at most 40 log lines + trailing newline
            int lineCount = recent.Split('\n').Length;
            Assert.True(lineCount <= 52, $"Expected bounded clipboard log <= 52 lines, got {lineCount}");
        }

        // =========================================================================
        // Helpers
        // =========================================================================

        private static byte[] BuildSyntheticGrib1Message(
            int paramId,
            int levelType,
            int levelValue,
            int ni,
            int nj,
            double la1Deg,
            double lo1Deg,
            double diDeg,
            double djDeg,
            double refValue,
            byte[] packedBytes)
        {
            // Section 1: PDS (28 bytes)
            byte[] pds = new byte[28];
            WriteUInt24(pds, 0, pds.Length);
            pds[3] = 2; // Table version
            pds[4] = 78; // Center
            pds[7] = 0x80; // GDS present, no BMS
            pds[8] = (byte)paramId;
            pds[9] = (byte)levelType;
            pds[10] = (byte)((levelValue >> 8) & 0xFF);
            pds[11] = (byte)(levelValue & 0xFF);
            pds[12] = 26; // YY (2026)
            pds[13] = 12; // MM
            pds[14] = 13; // DD
            pds[15] = 6;  // HH
            pds[16] = 0;  // min
            pds[24] = 21; // Century (21 -> 2000 + YY)

            // Section 2: GDS (32 bytes, regular lat/lon type 0)
            byte[] gds = new byte[32];
            WriteUInt24(gds, 0, gds.Length);
            gds[5] = 0; // Regular lat/lon
            gds[6] = (byte)((ni >> 8) & 0xFF);
            gds[7] = (byte)(ni & 0xFF);
            gds[8] = (byte)((nj >> 8) & 0xFF);
            gds[9] = (byte)(nj & 0xFF);
            WriteSigned23(gds, 10, (int)Math.Round(la1Deg * 1000.0));
            WriteSigned23(gds, 13, (int)Math.Round(lo1Deg * 1000.0));
            WriteSigned23(gds, 17, (int)Math.Round((la1Deg + (nj - 1) * djDeg) * 1000.0));
            WriteSigned23(gds, 20, (int)Math.Round((lo1Deg + (ni - 1) * diDeg) * 1000.0));
            int diM = (int)Math.Round(diDeg * 1000.0);
            int djM = (int)Math.Round(djDeg * 1000.0);
            gds[23] = (byte)((diM >> 8) & 0xFF);
            gds[24] = (byte)(diM & 0xFF);
            gds[25] = (byte)((djM >> 8) & 0xFF);
            gds[26] = (byte)(djM & 0xFF);

            // Section 4: BDS (11 header bytes + packedBytes)
            byte[] bds = new byte[11 + packedBytes.Length];
            WriteUInt24(bds, 0, bds.Length);
            bds[3] = 0x00; // Simple grid-point packing
            bds[4] = 0x00; // E = 0
            bds[5] = 0x00;
            WriteIbmFloat32(bds, 6, refValue);
            bds[10] = 8; // 8 bits per value
            Buffer.BlockCopy(packedBytes, 0, bds, 11, packedBytes.Length);

            int totalLen = 8 + pds.Length + gds.Length + bds.Length + 4;
            using var ms = new MemoryStream(totalLen);
            ms.Write(new byte[] { (byte)'G', (byte)'R', (byte)'I', (byte)'B' }, 0, 4);
            byte[] lenHdr = new byte[4];
            WriteUInt24(lenHdr, 0, totalLen);
            lenHdr[3] = 1; // Edition 1
            ms.Write(lenHdr, 0, 4);
            ms.Write(pds, 0, pds.Length);
            ms.Write(gds, 0, gds.Length);
            ms.Write(bds, 0, bds.Length);
            ms.Write(new byte[] { (byte)'7', (byte)'7', (byte)'7', (byte)'7' }, 0, 4);
            return ms.ToArray();
        }

        private static void WriteUInt24(byte[] buf, int offset, int val)
        {
            buf[offset] = (byte)((val >> 16) & 0xFF);
            buf[offset + 1] = (byte)((val >> 8) & 0xFF);
            buf[offset + 2] = (byte)(val & 0xFF);
        }

        private static void WriteSigned23(byte[] buf, int offset, int val)
        {
            bool neg = val < 0;
            int mag = Math.Abs(val);
            buf[offset] = (byte)(((mag >> 16) & 0x7F) | (neg ? 0x80 : 0x00));
            buf[offset + 1] = (byte)((mag >> 8) & 0xFF);
            buf[offset + 2] = (byte)(mag & 0xFF);
        }

        private static void WriteIbmFloat32(byte[] buf, int offset, double value)
        {
            if (value == 0.0)
            {
                buf[offset] = buf[offset + 1] = buf[offset + 2] = buf[offset + 3] = 0;
                return;
            }
            bool neg = value < 0;
            double v = Math.Abs(value);
            int exp = 64;
            while (v >= 1.0)
            {
                v /= 16.0;
                exp++;
            }
            while (v < 1.0 / 16.0)
            {
                v *= 16.0;
                exp--;
            }
            uint mant = (uint)Math.Round(v * 16777216.0);
            buf[offset] = (byte)((exp & 0x7F) | (neg ? 0x80 : 0x00));
            buf[offset + 1] = (byte)((mant >> 16) & 0xFF);
            buf[offset + 2] = (byte)((mant >> 8) & 0xFF);
            buf[offset + 3] = (byte)(mant & 0xFF);
        }
    }
}

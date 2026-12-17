using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using MeteoBarbucha.Core.Geo;
using MeteoBarbucha.Core.Infrastructure;
using MeteoBarbucha.Core.Models;
using MeteoBarbucha.Core.Physics;
using MeteoBarbucha.Core.Services;
using MeteoBarbucha.Desktop.ViewModels;
using Xunit;

namespace MeteoBarbucha.Tests
{
    public class CoreInfrastructureTests
    {
        [Fact]
        public void CzechParameters_HasExact16PureCzechGridParameters_WithoutSynopticOrUpperAirEurope()
        {
            Assert.Equal(16, CzechData.Parameters.Count);
            Assert.Equal(16, CzechData.AvailableParameters.Count);
            Assert.Equal(16, Enum.GetValues(typeof(CzechWeatherParameter)).Length);

            foreach (var p in CzechData.Parameters)
            {
                Assert.DoesNotContain("Synoptic", p.Parameter.ToString(), StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("UpperAir", p.Parameter.ToString(), StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("Synoptick", p.DisplayName, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("Evropa", p.DisplayName, StringComparison.OrdinalIgnoreCase);
            }
        }

        [Fact]
        public void ImgwCosmo_IsExcludedFromHighResAndNeighborCountryPresets()
        {
            Assert.False(CzechData.IsHighResModel("imgw_cosmo"));
            Assert.False(CzechData.IsNeighborCountryModel("imgw_cosmo"));
            Assert.False(CzechData.IsOpenMeteoModel("imgw_cosmo"));

            Assert.False(CzechData.IsHighResModel(ModelIds.ImgwCosmo));
            Assert.False(CzechData.IsNeighborCountryModel(ModelIds.ImgwCosmo));
            Assert.False(CzechData.IsOpenMeteoModel(ModelIds.ImgwCosmo));

            Assert.Equal(17, CzechData.AvailableModels.Count);
            Assert.True(CzechData.IsHighResModel("chmi_aladin_cz_1km"));
            Assert.True(CzechData.IsHighResModel(ModelIds.GeoSphereArome1km));
            Assert.False(CzechData.IsOpenMeteoModel(ModelIds.GeoSphereArome1km));
            Assert.True(CzechData.IsNeighborCountryModel("icon_d2"));
            Assert.True(CzechData.IsGlobalModel("ecmwf_ifs025"));
        }

        [Fact]
        public void GeoData_HasExactPolygonCounts_AndResolvesCzechCities()
        {
            Assert.Equal(14, CzechGeoData.KrajePolygons.Length);
            Assert.Equal(212, CzechGeoData.OrpPolygons.Length);
            Assert.Equal(206, OrpCatalog.GetAllOrps().Count);
            Assert.Equal(59, OrpCatalog.DistrictTowns.Count);
            Assert.Equal(134, OrpCatalog.SecondaryOrpTowns.Count);
            Assert.Equal(62, EuropeGeoData.Coastlines.Length);
            Assert.Equal(98, EuropeGeoData.Borders.Length);
            Assert.Equal(98, EuropeGeoData.CountryBorders.Length);

            Assert.Equal("PH", CzechData.FindRegionCode(50.0755, 14.4378)); // Praha
            Assert.Equal("JM", CzechData.FindRegionCode(49.1951, 16.6068)); // Brno
            Assert.Equal("MS", CzechData.FindRegionCode(49.8209, 18.2625)); // Ostrava
            Assert.Equal("KV", CzechData.FindRegionCode(50.2327, 12.8712)); // Karlovy Vary
        }

        [Fact]
        public void CoreAssembly_HasZeroSystemDrawingOrWinFormsReferences()
        {
            Assembly coreAsm = typeof(GeoPoint).Assembly;
            AssemblyName[] refs = coreAsm.GetReferencedAssemblies();

            Assert.DoesNotContain(refs, r => r.Name.StartsWith("System.Drawing", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(refs, r => r.Name.StartsWith("System.Windows.Forms", StringComparison.OrdinalIgnoreCase));

            var pt = new GeoPoint(14.4378f, 50.0755f);
            Assert.Equal(14.4378f, pt.Lon);
            Assert.Equal(50.0755f, pt.Lat);

            var c = RgbaColor.FromArgb(200, 12, 34, 56);
            Assert.Equal((byte)200, c.A);
            Assert.Equal((byte)12, c.R);
            Assert.Equal((byte)34, c.G);
            Assert.Equal((byte)56, c.B);
        }

        [Fact]
        public void SettingsManager_ImportsLegacyNonDestructively_UsesNamedKeys_AndRoundTripsSecretsOnLinux()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "mb_settings_test_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                string legacyPath = Path.Combine(tempDir, "settings.json");
                string legacyJson =
                    "{\n" +
                    "  \"OutputDir\": \"/tmp/out\",\n" +
                    "  \"AggModeIndex\": 1,\n" +
                    "  \"ForecastDaysIndex\": 2,\n" +
                    "  \"PeriodModeIndex\": 0,\n" +
                    "  \"PresetGroupIndex\": 0,\n" +
                    "  \"PresetItemIndex\": 1,\n" +
                    "  \"ParamIndex\": 0,\n" +
                    "  \"AutoHoursIndex\": 1,\n" +
                    "  \"AutoRunEnabled\": true,\n" +
                    "  \"AutoRefreshChmiObs\": true,\n" +
                    "  \"WindUseKmh\": true,\n" +
                    "  \"DataSourceIndex\": 0,\n" +
                    "  \"UtciWarningThreshold\": 32.0,\n" +
                    "  \"SeasonalThemeAuto\": true,\n" +
                    "  \"FixedThemeIndex\": 0,\n" +
                    "  \"ImgwSparse6hStep\": true,\n" +
                    "  \"MeteologixApiKey\": \"mlx-secret-token-42\",\n" +
                    "  \"OpenMeteoCustomKeyOrUrl\": \"https://customer-api.open-meteo.com/?apikey=om-secret-99\"\n" +
                    "}";
                File.WriteAllText(legacyPath, legacyJson, new UTF8Encoding(false));
                byte[] legacyBytesBefore = File.ReadAllBytes(legacyPath);

                AppSettingsV2 loaded = SettingsManager.Load(tempDir);
                Assert.NotNull(loaded);
                Assert.Equal("TotalPrecipitation", loaded.SelectedParameterKey);
                Assert.Equal(3, loaded.ForecastDays);
                Assert.True(loaded.WindUseKmh);
                Assert.True(loaded.IsDarkTheme);
                Assert.Equal("mlx-secret-token-42", loaded.MeteologixApiKey);
                Assert.Equal("https://customer-api.open-meteo.com/?apikey=om-secret-99", loaded.OpenMeteoCustomKeyOrUrl);

                // Legacy settings.json MUST NOT be modified
                byte[] legacyBytesAfter = File.ReadAllBytes(legacyPath);
                Assert.Equal(legacyBytesBefore, legacyBytesAfter);

                // settings.v2.json uses named keys and does not store plaintext secrets
                string v2Path = Path.Combine(tempDir, "settings.v2.json");
                Assert.True(File.Exists(v2Path));
                string v2Text = File.ReadAllText(v2Path, Encoding.UTF8);
                Assert.Contains("\"TotalPrecipitation\"", v2Text);
                Assert.DoesNotContain("mlx-secret-token-42", v2Text);
                Assert.DoesNotContain("om-secret-99", v2Text);

                if (!OperatingSystem.IsWindows())
                {
                    string secretsPath = Path.Combine(tempDir, "secrets.v2.json");
                    Assert.True(File.Exists(secretsPath));
                    UnixFileMode mode = File.GetUnixFileMode(secretsPath);
                    Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, mode);
                }

                // Round-trip save & reload
                loaded.SelectedParameterKey = nameof(CzechWeatherParameter.Temperature2mMax);
                loaded.RollingWindowHours = 12;
                loaded.CustomPeriodStartLocal = new DateTime(2026, 12, 16, 8, 0, 0);
                loaded.CustomPeriodEndLocal = new DateTime(2026, 12, 17, 8, 0, 0);
                loaded.MeteologixApiKey = "updated-secret-77";
                SettingsManager.Save(loaded, tempDir);

                AppSettingsV2 reloaded = SettingsManager.Load(tempDir);
                Assert.Equal("Temperature2mMax", reloaded.SelectedParameterKey);
                Assert.Equal(12, reloaded.RollingWindowHours);
                Assert.Equal(new DateTime(2026, 12, 16, 8, 0, 0), reloaded.CustomPeriodStartLocal);
                Assert.Equal(new DateTime(2026, 12, 17, 8, 0, 0), reloaded.CustomPeriodEndLocal);
                Assert.Equal("updated-secret-77", reloaded.MeteologixApiKey);
                Assert.Equal("https://customer-api.open-meteo.com/?apikey=om-secret-99", reloaded.OpenMeteoCustomKeyOrUrl);
            }
            finally
            {
                if (Directory.Exists(tempDir))
                    Directory.Delete(tempDir, true);
            }
        }

        [Fact]
        public void UpdateService_RejectsInsecurePortsCredentialsAndLookalikeHosts()
        {
            Assert.True(UpdateService.IsAllowedHttpsUrl(
                "https://github.com/tomkvapil/MeteoBarbucha/releases/latest", null));
            Assert.True(UpdateService.IsAllowedHttpsUrl(
                "https://release-assets.githubusercontent.com/file.exe", null));

            Assert.False(UpdateService.IsAllowedHttpsUrl(
                "http://github.com/tomkvapil/MeteoBarbucha", null));
            Assert.False(UpdateService.IsAllowedHttpsUrl(
                "https://github.com:8443/tomkvapil/MeteoBarbucha", null));
            Assert.False(UpdateService.IsAllowedHttpsUrl(
                "https://user:password@github.com/tomkvapil/MeteoBarbucha", null));
            Assert.False(UpdateService.IsAllowedHttpsUrl(
                "https://evil.github.com/tomkvapil/MeteoBarbucha", null));
            Assert.False(UpdateService.IsAllowedHttpsUrl(
                "https://github.com.evil.example/tomkvapil/MeteoBarbucha", null));
            Assert.True(UpdateService.IsAllowedHttpsUrl(
                "https://updates.example.org/manifest.json", "updates.example.org"));
            Assert.False(UpdateService.IsAllowedHttpsUrl(
                "https://cdn.updates.example.org/manifest.json", "updates.example.org"));
        }

        [Fact]
        public void PeriodSelector_RestoresAndPersistsNamedPeriodPreferences()
        {
            DateTime now = new DateTime(2026, 12, 16, 10, 0, 0);
            var groups = ForecastPeriodPresets.GetGroups(now);
            Assert.NotEmpty(groups);

            var settings = new AppSettingsV2
            {
                PeriodModeKey = "Custom",
                ForecastDays = 5,
                PresetGroupName = groups[0].Name,
                PresetItemIndex = Math.Min(1, groups[0].Items.Count - 1),
                RollingWindowHours = 6,
                CustomPeriodStartLocal = new DateTime(2026, 12, 16, 7, 0, 0),
                CustomPeriodEndLocal = new DateTime(2026, 12, 17, 1, 0, 0)
            };

            var period = new PeriodSelectorViewModel(() => now);
            period.ApplySettings(settings);

            Assert.Equal(PeriodSelectionMode.CustomHours, period.Mode);
            Assert.Equal(5, period.SelectedDays);
            Assert.Equal(6, period.RollingWindowHours);
            Assert.Equal(0, period.SelectedGroupIndex);
            Assert.Equal(settings.PresetItemIndex, period.SelectedPresetIndex);
            Assert.Equal(settings.CustomPeriodStartLocal.Value, period.CustomStartLocal);
            Assert.Equal(settings.CustomPeriodEndLocal.Value, period.CustomEndLocal);

            var saved = new AppSettingsV2();
            period.SaveToSettings(saved);
            Assert.Equal("CustomHours", saved.PeriodModeKey);
            Assert.Equal(5, saved.ForecastDays);
            Assert.Equal(groups[0].Name, saved.PresetGroupName);
            Assert.Equal(settings.PresetItemIndex, saved.PresetItemIndex);
            Assert.Equal(6, saved.RollingWindowHours);
            Assert.Equal(settings.CustomPeriodStartLocal, saved.CustomPeriodStartLocal);
            Assert.Equal(settings.CustomPeriodEndLocal, saved.CustomPeriodEndLocal);
        }

        [Fact]
        public void DiskCache_AndCsvExporter_AndRunHistoryStore_WorkCleanly()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "mb_infra_test_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                // DiskCache
                string cacheDir = Path.Combine(tempDir, "cache");
                DiskCache.Put("unit-test-key", "{\"ok\":true}", cacheDir);
                Assert.Equal("{\"ok\":true}", DiskCache.TryGet("unit-test-key", TimeSpan.FromHours(1), cacheDir));
                DiskCache.GetCacheStats(out int count, out long bytes, cacheDir);
                Assert.Equal(1, count);
                Assert.True(bytes > 0);
                Assert.Equal(1, DiskCache.ClearAll(cacheDir));

                // CsvExporter (Czech decimal commas)
                var result = new ForecastResult
                {
                    Parameter = CzechWeatherParameter.TotalPrecipitation,
                    Unit = "mm",
                    TimeSteps = new List<string> { "2026-12-14T06:00", "2026-12-14T07:00" },
                    Models = new List<WeatherModelInfo>
                    {
                        new WeatherModelInfo { Id = "icon_d2", DisplayName = "ICON-D2", Provider = "DWD" }
                    },
                    ModelRunTimes = new Dictionary<string, string> { { "icon_d2", "14.12.2026 (00Z)" } }
                };
                foreach (var r in CzechData.Regions)
                {
                    result.RegionModelSums[r.Code] = new Dictionary<string, double?> { { "icon_d2", 12.5 } };
                }
                result.GridPoints.Add(new GeoGridPoint
                {
                    Latitude = 50.0755,
                    Longitude = 14.4378,
                    RegionCode = "PH",
                    ModelValues = new Dictionary<string, double?> { { "icon_d2", 12.5 } },
                    ModelSeries = new Dictionary<string, double?[]> { { "icon_d2", new double?[] { 6.0, 6.5 } } }
                });

                string csvPath = Path.Combine(tempDir, "export.csv");
                CsvExporter.ExportToCsv(csvPath, result, RegionAggregationMode.PointValue);
                string csv = File.ReadAllText(csvPath, Encoding.UTF8);
                Assert.Contains("PH;Hlavní město Praha;12,50;", csv);

                // RunHistoryStore: save 00Z then 06Z -> previous run attaches cleanly
                string runsDir = Path.Combine(tempDir, "runs");
                RunHistoryStore.UpdateAndAttachPreviousRuns(result, runsDir);
                Assert.False(result.PreviousModelRunLabels.ContainsKey("icon_d2"));

                result.ModelRunTimes["icon_d2"] = "14.12.2026 (06Z)";
                result.GridPoints[0].ModelSeries["icon_d2"] = new double?[] { 8.0, 8.5 };
                result.GridPoints[0].ModelValues["icon_d2"] = 16.5;
                RunHistoryStore.UpdateAndAttachPreviousRuns(result, runsDir);

                Assert.Equal("14.12.2026 (00Z)", result.PreviousModelRunLabels["icon_d2"]);
                Assert.Equal(12.5, result.GridPoints[0].PrevRunValues["icon_d2"]);
            }
            finally
            {
                if (Directory.Exists(tempDir))
                    Directory.Delete(tempDir, true);
            }
        }
    }
}

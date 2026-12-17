using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using MeteoBarbucha.Core.Geo;
using MeteoBarbucha.Core.Models;
using MeteoBarbucha.Core.Physics;

namespace MeteoBarbucha.Core.Infrastructure
{
    public class AppSettingsV2
    {
        public int SchemaVersion { get; set; } = 2;
        public string OutputDir { get; set; }
        public string SelectedParameterKey { get; set; } = nameof(CzechWeatherParameter.TotalPrecipitation);
        public string RegionAggregationKey { get; set; } = nameof(RegionAggregationMode.RegionAverage);
        public int ForecastDays { get; set; } = 3;
        public string PeriodModeKey { get; set; } = "Presets";
        public string PresetGroupName { get; set; } = "Ranní";
        public int PresetItemIndex { get; set; } = 0;
        public int RollingWindowHours { get; set; } = 0;
        public DateTime? CustomPeriodStartLocal { get; set; }
        public DateTime? CustomPeriodEndLocal { get; set; }
        public int AutoRefreshHours { get; set; } = 3;
        public bool AutoRunEnabled { get; set; }
        public bool AutoRefreshChmiObs { get; set; }
        public bool WindUseKmh { get; set; }
        public string DataSourcePreferenceKey { get; set; } = nameof(DataSourcePreference.AutoMultiSource);
        public string UpdateManifestUrl { get; set; } = AppVersionInfo.DefaultManifestUrl;
        public double UtciWarningThreshold { get; set; } = 30.0;
        public bool IsDarkTheme { get; set; } = true;
        public bool SeasonalThemeAuto { get; set; } = true;
        public bool ImgwSparse6hStep { get; set; } = true;
        public string CuzkBasemapLayerKey { get; set; } = "ZtmGray";
        public string CzechBorderColorHex { get; set; } = "#0F172A";
        public string RegionBorderColorHex { get; set; } = "#475569";
        public bool ShowOrpBorders { get; set; }
        public bool ShowDistrictTowns { get; set; }
        public bool ShowHighways { get; set; }
        public string PreferredHydroBasin { get; set; } = "Všechna povodí";
        public List<string> SelectedModelIds { get; set; }

        // Windows DPAPI protected fields (never populated on Linux; plaintext keys never written to settings.v2.json)
        public string MeteologixApiKeyProtected { get; set; }
        public string OpenMeteoKeyOrUrlProtected { get; set; }

        // In-memory plaintext fields only — never serialized to settings.v2.json
        [JsonIgnore]
        public string MeteologixApiKey { get; set; }

        [JsonIgnore]
        public string OpenMeteoCustomKeyOrUrl { get; set; }

        // If DPAPI decryption fails, preserve the original ciphertext on the next save.
        // These flags are in-memory only and do not prevent an explicit user key removal
        // when decryption succeeded.
        [JsonIgnore]
        public bool PreserveMeteologixApiKeyProtected { get; set; }

        [JsonIgnore]
        public bool PreserveOpenMeteoKeyOrUrlProtected { get; set; }

        public CzechWeatherParameter GetSelectedParameter()
        {
            if (!string.IsNullOrEmpty(SelectedParameterKey) &&
                Enum.TryParse<CzechWeatherParameter>(SelectedParameterKey, true, out var parsed))
            {
                return parsed;
            }
            return CzechWeatherParameter.TotalPrecipitation;
        }

        public RegionAggregationMode GetRegionAggregationMode()
        {
            if (!string.IsNullOrEmpty(RegionAggregationKey) &&
                Enum.TryParse<RegionAggregationMode>(RegionAggregationKey, true, out var parsed))
            {
                return parsed;
            }
            return RegionAggregationMode.RegionAverage;
        }

        public DataSourcePreference GetDataSourcePreference()
        {
            if (!string.IsNullOrEmpty(DataSourcePreferenceKey) &&
                Enum.TryParse<DataSourcePreference>(DataSourcePreferenceKey, true, out var parsed))
            {
                return parsed;
            }
            return DataSourcePreference.AutoMultiSource;
        }
    }

    public static class SettingsManager
    {
        private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("MeteoBarbuchaCZ_DPAPI_v1");

        private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNameCaseInsensitive = true
        };

        private sealed class LegacySettingsV1
        {
            public string OutputDir { get; set; }
            public int AggModeIndex { get; set; }
            public int ForecastDaysIndex { get; set; }
            public int PeriodModeIndex { get; set; }
            public int PresetGroupIndex { get; set; }
            public int PresetItemIndex { get; set; }
            public int ParamIndex { get; set; }
            public int AutoHoursIndex { get; set; }
            public bool AutoRunEnabled { get; set; }
            public bool AutoRefreshChmiObs { get; set; }
            public bool WindUseKmh { get; set; }
            public int DataSourceIndex { get; set; }
            public string UpdateManifestUrl { get; set; }
            public double UtciWarningThreshold { get; set; }
            public bool SeasonalThemeAuto { get; set; }
            public int FixedThemeIndex { get; set; }
            public bool ImgwSparse6hStep { get; set; }
            public string MeteologixApiKeyProtected { get; set; }
            public string OpenMeteoKeyOrUrlProtected { get; set; }
            public string MeteologixApiKey { get; set; }
            public string OpenMeteoCustomKeyOrUrl { get; set; }
        }

        private sealed class LinuxSecretsStore
        {
            public string MeteologixApiKey { get; set; }
            public string OpenMeteoCustomKeyOrUrl { get; set; }
        }

        public static string GetBaseDirectory(string baseDirOverride = null)
        {
            if (!string.IsNullOrEmpty(baseDirOverride))
                return baseDirOverride;

            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            return Path.Combine(appData, "MeteoBarbucha");
        }

        public static string GetSettingsV2Path(string baseDirOverride = null)
        {
            return Path.Combine(GetBaseDirectory(baseDirOverride), "settings.v2.json");
        }

        public static string GetLegacySettingsPath(string baseDirOverride = null)
        {
            return Path.Combine(GetBaseDirectory(baseDirOverride), "settings.json");
        }

        public static string GetLinuxSecretsPath(string baseDirOverride = null)
        {
            return Path.Combine(GetBaseDirectory(baseDirOverride), "secrets.v2.json");
        }

        private static string ProtectSecretWindows(string plainText)
        {
            if (string.IsNullOrEmpty(plainText) || !OperatingSystem.IsWindows())
                return "";

            try
            {
                byte[] raw = Encoding.UTF8.GetBytes(plainText);
                byte[] enc = ProtectedData.Protect(raw, Entropy, DataProtectionScope.CurrentUser);
                return Convert.ToBase64String(enc);
            }
            catch (Exception ex)
            {
                // Do not silently write an empty protected value: that would destroy the
                // previously persisted credential on the next settings save.
                throw new CryptographicException("Nelze zašifrovat uložený API klíč pomocí DPAPI.", ex);
            }
        }

        private static string UnprotectSecretWindows(string base64Protected)
        {
            return UnprotectSecretWindows(base64Protected, out _);
        }

        private static string UnprotectSecretWindows(string base64Protected, out bool success)
        {
            success = false;
            if (string.IsNullOrEmpty(base64Protected) || !OperatingSystem.IsWindows())
                return "";

            try
            {
                byte[] enc = Convert.FromBase64String(base64Protected);
                byte[] raw = ProtectedData.Unprotect(enc, Entropy, DataProtectionScope.CurrentUser);
                success = true;
                return Encoding.UTF8.GetString(raw);
            }
            catch (Exception ex)
            {
                AppLogger.Warn("Nelze dešifrovat uložený API klíč DPAPI; původní šifrovaná hodnota bude zachována: " + ex.Message);
                return "";
            }
        }

        private static void WriteTextAtomically(string destinationPath, string content, bool restrictUnixPermissions = false)
        {
            string directory = Path.GetDirectoryName(destinationPath);
            if (string.IsNullOrWhiteSpace(directory))
                throw new ArgumentException("Cílový soubor nemá adresář.", nameof(destinationPath));

            Directory.CreateDirectory(directory);
            string tempPath = destinationPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                byte[] bytes = new UTF8Encoding(false).GetBytes(content ?? "");
                using (var stream = new FileStream(
                    tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                    bufferSize: 4096, options: FileOptions.WriteThrough))
                {
                    if (restrictUnixPermissions && !OperatingSystem.IsWindows())
                    {
                        // Set mode before writing any secret bytes. If chmod fails, no
                        // plaintext credential is written to a permissive file.
                        File.SetUnixFileMode(tempPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                    }

                    stream.Write(bytes, 0, bytes.Length);
                    stream.Flush(flushToDisk: true);
                }

                // The temp file lives beside the destination, so this is a same-volume
                // rename and readers never see a partially written JSON document.
                File.Move(tempPath, destinationPath, overwrite: true);
            }
            finally
            {
                try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
            }
        }

        private static void SaveLinuxSecrets(string baseDir, string mlxPlain, string omPlain)
        {
            if (OperatingSystem.IsWindows())
                return;

            string secretsPath = GetLinuxSecretsPath(baseDir);
            Directory.CreateDirectory(baseDir);

            var payload = new LinuxSecretsStore
            {
                MeteologixApiKey = mlxPlain ?? "",
                OpenMeteoCustomKeyOrUrl = omPlain ?? ""
            };
            string json = JsonSerializer.Serialize(payload, JsonOptions);

            // The temporary file is chmod'ed to 0600 before any secret bytes are written,
            // then atomically renamed into place.
            WriteTextAtomically(secretsPath, json, restrictUnixPermissions: true);
        }

        private static LinuxSecretsStore LoadLinuxSecrets(string baseDir)
        {
            if (OperatingSystem.IsWindows())
                return null;

            string secretsPath = GetLinuxSecretsPath(baseDir);
            if (!File.Exists(secretsPath))
                return null;

            try
            {
                // Harden older files created by previous versions before reading secrets.
                File.SetUnixFileMode(secretsPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                string json = File.ReadAllText(secretsPath, Encoding.UTF8);
                return JsonSerializer.Deserialize<LinuxSecretsStore>(json, JsonOptions);
            }
            catch (Exception ex)
            {
                AppLogger.Warn("Nelze bezpečně načíst secrets.v2.json: " + ex.Message);
                return null;
            }
        }

        public static AppSettingsV2 Load(string baseDirOverride = null)
        {
            try
            {
                string baseDir = GetBaseDirectory(baseDirOverride);
                string v2Path = GetSettingsV2Path(baseDir);

                if (File.Exists(v2Path))
                {
                    string json = File.ReadAllText(v2Path, Encoding.UTF8);
                    var s = JsonSerializer.Deserialize<AppSettingsV2>(json, JsonOptions);
                    if (s == null)
                        return new AppSettingsV2();

                    LoadSecretsInto(s, baseDir);
                    return s;
                }

                // One-time non-destructive import from legacy v1.5.0 settings.json (never modifies settings.json!)
                string legacyPath = GetLegacySettingsPath(baseDir);
                if (File.Exists(legacyPath))
                {
                    AppSettingsV2 migrated = TryImportLegacyV1(legacyPath);
                    if (migrated != null)
                    {
                        Save(migrated, baseDir);
                        return migrated;
                    }
                }

                return new AppSettingsV2();
            }
            catch (Exception ex)
            {
                AppLogger.Warn("Nepodařilo se načíst settings.v2.json: " + ex.Message);
                return new AppSettingsV2();
            }
        }

        private static void LoadSecretsInto(AppSettingsV2 settings, string baseDir)
        {
            if (OperatingSystem.IsWindows())
            {
                if (!string.IsNullOrEmpty(settings.MeteologixApiKeyProtected))
                {
                    settings.MeteologixApiKey = UnprotectSecretWindows(settings.MeteologixApiKeyProtected, out bool mlxDecrypted);
                    settings.PreserveMeteologixApiKeyProtected = !mlxDecrypted;
                }
                if (!string.IsNullOrEmpty(settings.OpenMeteoKeyOrUrlProtected))
                {
                    settings.OpenMeteoCustomKeyOrUrl = UnprotectSecretWindows(settings.OpenMeteoKeyOrUrlProtected, out bool openMeteoDecrypted);
                    settings.PreserveOpenMeteoKeyOrUrlProtected = !openMeteoDecrypted;
                }
            }
            else
            {
                var linuxSecrets = LoadLinuxSecrets(baseDir);
                if (linuxSecrets != null)
                {
                    settings.MeteologixApiKey = linuxSecrets.MeteologixApiKey;
                    settings.OpenMeteoCustomKeyOrUrl = linuxSecrets.OpenMeteoCustomKeyOrUrl;
                }
            }
        }

        private static AppSettingsV2 TryImportLegacyV1(string legacyPath)
        {
            try
            {
                string json = File.ReadAllText(legacyPath, Encoding.UTF8);
                var v1 = JsonSerializer.Deserialize<LegacySettingsV1>(json, JsonOptions);
                if (v1 == null)
                    return null;

                var v2 = new AppSettingsV2
                {
                    OutputDir = v1.OutputDir,
                    PresetItemIndex = Math.Max(0, v1.PresetItemIndex),
                    AutoRunEnabled = v1.AutoRunEnabled,
                    AutoRefreshChmiObs = v1.AutoRefreshChmiObs,
                    WindUseKmh = v1.WindUseKmh,
                    UpdateManifestUrl = string.IsNullOrWhiteSpace(v1.UpdateManifestUrl)
                        ? AppVersionInfo.DefaultManifestUrl
                        : v1.UpdateManifestUrl,
                    UtciWarningThreshold = v1.UtciWarningThreshold > 0 ? v1.UtciWarningThreshold : 30.0,
                    SeasonalThemeAuto = json.IndexOf("\"SeasonalThemeAuto\"", StringComparison.OrdinalIgnoreCase) < 0 || v1.SeasonalThemeAuto,
                    ImgwSparse6hStep = json.IndexOf("\"ImgwSparse6hStep\"", StringComparison.OrdinalIgnoreCase) < 0 || v1.ImgwSparse6hStep,
                    IsDarkTheme = v1.FixedThemeIndex == 0
                };

                // Named parameter key (never keep positional ParamIndex; map legacy Synoptic/UpperAir >= 16 safely to TotalPrecipitation)
                if (v1.ParamIndex >= 0 && v1.ParamIndex < CzechData.AvailableParameters.Count)
                    v2.SelectedParameterKey = CzechData.AvailableParameters[v1.ParamIndex].Parameter.ToString();
                else
                    v2.SelectedParameterKey = nameof(CzechWeatherParameter.TotalPrecipitation);

                // Region aggregation mode
                RegionAggregationMode[] aggModes =
                {
                    RegionAggregationMode.RegionAverage,
                    RegionAggregationMode.RegionMax,
                    RegionAggregationMode.RegionMin,
                    RegionAggregationMode.PointValue
                };
                if (v1.AggModeIndex >= 0 && v1.AggModeIndex < aggModes.Length)
                    v2.RegionAggregationKey = aggModes[v1.AggModeIndex].ToString();

                // Forecast days index: 0->1, 1->2, 2->3, 3->5, 4->7
                int[] dayOptions = { 1, 2, 3, 5, 7 };
                if (v1.ForecastDaysIndex >= 0 && v1.ForecastDaysIndex < dayOptions.Length)
                    v2.ForecastDays = dayOptions[v1.ForecastDaysIndex];

                // Period mode
                string[] periodModes = { "Presets", "Days", "Custom" };
                if (v1.PeriodModeIndex >= 0 && v1.PeriodModeIndex < periodModes.Length)
                    v2.PeriodModeKey = periodModes[v1.PeriodModeIndex];

                // Preset group name
                var groups = ForecastPeriodPresets.GetGroups(DateTime.Now);
                if (v1.PresetGroupIndex >= 0 && v1.PresetGroupIndex < groups.Count)
                    v2.PresetGroupName = groups[v1.PresetGroupIndex].Name;

                // Auto refresh hours
                int[] hourOptions = { 1, 3, 6, 12 };
                if (v1.AutoHoursIndex >= 0 && v1.AutoHoursIndex < hourOptions.Length)
                    v2.AutoRefreshHours = hourOptions[v1.AutoHoursIndex];

                // Data source preference
                DataSourcePreference[] dsOptions =
                {
                    DataSourcePreference.AutoMultiSource,
                    DataSourcePreference.AlternativeOpenOnly,
                    DataSourcePreference.PreferMeteologix,
                    DataSourcePreference.OpenMeteoOnly,
                    DataSourcePreference.MeteologixOnly
                };
                if (v1.DataSourceIndex >= 0 && v1.DataSourceIndex < dsOptions.Length)
                    v2.DataSourcePreferenceKey = dsOptions[v1.DataSourceIndex].ToString();

                // Import secrets cleanly (Windows DPAPI or legacy plaintext)
                if (OperatingSystem.IsWindows() && !string.IsNullOrEmpty(v1.MeteologixApiKeyProtected))
                    v2.MeteologixApiKey = UnprotectSecretWindows(v1.MeteologixApiKeyProtected);
                else if (!string.IsNullOrEmpty(v1.MeteologixApiKey))
                    v2.MeteologixApiKey = v1.MeteologixApiKey;

                if (OperatingSystem.IsWindows() && !string.IsNullOrEmpty(v1.OpenMeteoKeyOrUrlProtected))
                    v2.OpenMeteoCustomKeyOrUrl = UnprotectSecretWindows(v1.OpenMeteoKeyOrUrlProtected);
                else if (!string.IsNullOrEmpty(v1.OpenMeteoCustomKeyOrUrl))
                    v2.OpenMeteoCustomKeyOrUrl = v1.OpenMeteoCustomKeyOrUrl;

                return v2;
            }
            catch
            {
                return null;
            }
        }

        public static void Save(AppSettingsV2 settings, string baseDirOverride = null)
        {
            if (settings == null) return;
            try
            {
                string baseDir = GetBaseDirectory(baseDirOverride);
                Directory.CreateDirectory(baseDir);

                string mlxPlain = settings.MeteologixApiKey;
                string omPlain = settings.OpenMeteoCustomKeyOrUrl;

                var toSave = new AppSettingsV2
                {
                    SchemaVersion = 2,
                    OutputDir = settings.OutputDir,
                    SelectedParameterKey = settings.SelectedParameterKey,
                    RegionAggregationKey = settings.RegionAggregationKey,
                    ForecastDays = settings.ForecastDays,
                    PeriodModeKey = settings.PeriodModeKey,
                    PresetGroupName = settings.PresetGroupName,
                    PresetItemIndex = settings.PresetItemIndex,
                    RollingWindowHours = settings.RollingWindowHours,
                    CustomPeriodStartLocal = settings.CustomPeriodStartLocal,
                    CustomPeriodEndLocal = settings.CustomPeriodEndLocal,
                    AutoRefreshHours = settings.AutoRefreshHours,
                    AutoRunEnabled = settings.AutoRunEnabled,
                    AutoRefreshChmiObs = settings.AutoRefreshChmiObs,
                    WindUseKmh = settings.WindUseKmh,
                    DataSourcePreferenceKey = settings.DataSourcePreferenceKey,
                    UpdateManifestUrl = settings.UpdateManifestUrl,
                    UtciWarningThreshold = settings.UtciWarningThreshold,
                    IsDarkTheme = settings.IsDarkTheme,
                    SeasonalThemeAuto = settings.SeasonalThemeAuto,
                    ImgwSparse6hStep = settings.ImgwSparse6hStep,
                    CuzkBasemapLayerKey = settings.CuzkBasemapLayerKey,
                    CzechBorderColorHex = string.IsNullOrWhiteSpace(settings.CzechBorderColorHex) ? "#0F172A" : settings.CzechBorderColorHex.Trim(),
                    RegionBorderColorHex = string.IsNullOrWhiteSpace(settings.RegionBorderColorHex) ? "#475569" : settings.RegionBorderColorHex.Trim(),
                    ShowOrpBorders = settings.ShowOrpBorders,
                    ShowDistrictTowns = settings.ShowDistrictTowns,
                    ShowHighways = settings.ShowHighways,
                    PreferredHydroBasin = string.IsNullOrWhiteSpace(settings.PreferredHydroBasin) ? "Všechna povodí" : settings.PreferredHydroBasin.Trim(),
                    SelectedModelIds = settings.SelectedModelIds != null ? new List<string>(settings.SelectedModelIds) : null,
                    MeteologixApiKeyProtected = OperatingSystem.IsWindows()
                        ? (!string.IsNullOrEmpty(mlxPlain)
                            ? ProtectSecretWindows(mlxPlain)
                            : settings.PreserveMeteologixApiKeyProtected
                                ? settings.MeteologixApiKeyProtected
                                : null)
                        : null,
                    OpenMeteoKeyOrUrlProtected = OperatingSystem.IsWindows()
                        ? (!string.IsNullOrEmpty(omPlain)
                            ? ProtectSecretWindows(omPlain)
                            : settings.PreserveOpenMeteoKeyOrUrlProtected
                                ? settings.OpenMeteoKeyOrUrlProtected
                                : null)
                        : null
                };

                string v2Path = GetSettingsV2Path(baseDir);
                string json = JsonSerializer.Serialize(toSave, JsonOptions);
                WriteTextAtomically(v2Path, json);

                if (!OperatingSystem.IsWindows())
                {
                    SaveLinuxSecrets(baseDir, mlxPlain, omPlain);
                }
            }
            catch (Exception ex)
            {
                AppLogger.Warn("Nepodařilo se uložit settings.v2.json: " + ex.Message);
            }
        }
    }
}

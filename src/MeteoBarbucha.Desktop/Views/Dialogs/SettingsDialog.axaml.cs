using System;
using System.Globalization;
using Avalonia.Controls;
using Avalonia.Interactivity;
using MeteoBarbucha.Core.Infrastructure;
using MeteoBarbucha.Core.Models;

namespace MeteoBarbucha.Desktop.Views.Dialogs
{
    public partial class SettingsDialog : Window
    {
        private static readonly CultureInfo CzechCulture = CultureInfo.GetCultureInfo("cs-CZ");
        private static readonly DataSourcePreference[] DataSourceMap =
        {
            DataSourcePreference.AutoMultiSource,
            DataSourcePreference.AlternativeOpenOnly,
            DataSourcePreference.PreferMeteologix,
            DataSourcePreference.OpenMeteoOnly,
            DataSourcePreference.MeteologixOnly
        };

        private static readonly string[] BasemapKeys = { "ZtmGray", "ZtmColor", "Ortofoto" };
        private static readonly int[] AutoHourValues = { 1, 3, 6, 12 };

        private readonly AppSettingsV2 _settings;

        public SettingsDialog()
            : this(new AppSettingsV2())
        {
        }

        public SettingsDialog(AppSettingsV2 settings)
        {
            _settings = settings ?? new AppSettingsV2();
            InitializeComponent();
            PopulateFields();
        }

        private void PopulateFields()
        {
            TxtSecretsNote.Text = OperatingSystem.IsWindows()
                ? "API klíče jsou uloženy šifrovaně pomocí vestavěné ochrany Windows DPAPI (nikoli v prostém textu)."
                : "API klíče na Linuxu jsou uloženy odděleně v secrets.v2.json s oprávněním 0600 (pouze aktuální uživatel).";

            var pref = _settings.GetDataSourcePreference();
            int dsIdx = Array.IndexOf(DataSourceMap, pref);
            CmbDataSource.SelectedIndex = dsIdx >= 0 ? dsIdx : 0;

            TxtOpenMeteoKey.Text = _settings.OpenMeteoCustomKeyOrUrl ?? "";
            TxtMeteologixKey.Text = _settings.MeteologixApiKey ?? "";

            ChkDarkTheme.IsChecked = _settings.IsDarkTheme;
            ChkSeasonalAccent.IsChecked = _settings.SeasonalThemeAuto;

            int bmIdx = Array.FindIndex(BasemapKeys, k =>
                string.Equals(k, _settings.CuzkBasemapLayerKey, StringComparison.OrdinalIgnoreCase));
            CmbCuzkBasemap.SelectedIndex = bmIdx >= 0 ? bmIdx : 0;

            CmbImgwStep.SelectedIndex = _settings.ImgwSparse6hStep ? 0 : 1;
            CmbWindUnit.SelectedIndex = _settings.WindUseKmh ? 1 : 0;
            TxtUtciThreshold.Text = _settings.UtciWarningThreshold.ToString("0.0", CzechCulture);

            ChkAutoRun.IsChecked = _settings.AutoRunEnabled;
            int hrIdx = Array.IndexOf(AutoHourValues, _settings.AutoRefreshHours);
            CmbAutoHours.SelectedIndex = hrIdx >= 0 ? hrIdx : 1;
            ChkAutoChmiObs.IsChecked = _settings.AutoRefreshChmiObs;

            TxtOutputDir.Text = _settings.OutputDir ?? "";
            RefreshCacheStats();
        }

        private void RefreshCacheStats()
        {
            DiskCache.GetCacheStats(out int count, out long bytes);
            double mb = bytes / (1024.0 * 1024.0);
            TxtCacheStats.Text = string.Format(
                CzechCulture,
                "Disková cache: {0} souborů ({1:0.00} MB)",
                count, mb);
        }

        private void OnClearCacheClick(object sender, RoutedEventArgs e)
        {
            int removed = DiskCache.ClearAll();
            RefreshCacheStats();
            TxtStatus.Text = string.Format(CzechCulture, "✓ Odstraněno {0} souborů z mezipaměti.", removed);
        }

        private void OnCancelClick(object sender, RoutedEventArgs e)
        {
            Close(false);
        }

        private void OnSaveClick(object sender, RoutedEventArgs e)
        {
            int dsIdx = Math.Clamp(CmbDataSource.SelectedIndex, 0, DataSourceMap.Length - 1);
            _settings.DataSourcePreferenceKey = DataSourceMap[dsIdx].ToString();

            _settings.OpenMeteoCustomKeyOrUrl = (TxtOpenMeteoKey.Text ?? "").Trim();
            _settings.MeteologixApiKey = (TxtMeteologixKey.Text ?? "").Trim();

            _settings.IsDarkTheme = ChkDarkTheme.IsChecked == true;
            _settings.SeasonalThemeAuto = ChkSeasonalAccent.IsChecked == true;

            int bmIdx = Math.Clamp(CmbCuzkBasemap.SelectedIndex, 0, BasemapKeys.Length - 1);
            _settings.CuzkBasemapLayerKey = BasemapKeys[bmIdx];

            _settings.ImgwSparse6hStep = CmbImgwStep.SelectedIndex != 1;
            _settings.WindUseKmh = CmbWindUnit.SelectedIndex == 1;

            string utciRaw = (TxtUtciThreshold.Text ?? "").Trim();
            if (double.TryParse(utciRaw, NumberStyles.Float, CzechCulture, out double utciVal) ||
                double.TryParse(utciRaw, NumberStyles.Float, CultureInfo.InvariantCulture, out utciVal))
            {
                if (utciVal >= -40.0 && utciVal <= 50.0)
                    _settings.UtciWarningThreshold = utciVal;
            }

            _settings.AutoRunEnabled = ChkAutoRun.IsChecked == true;
            int hrIdx = Math.Clamp(CmbAutoHours.SelectedIndex, 0, AutoHourValues.Length - 1);
            _settings.AutoRefreshHours = AutoHourValues[hrIdx];
            _settings.AutoRefreshChmiObs = ChkAutoChmiObs.IsChecked == true;
            _settings.OutputDir = (TxtOutputDir.Text ?? "").Trim();

            Close(true);
        }
    }
}

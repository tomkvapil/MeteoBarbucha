@echo off
set CSC="C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
%CSC% /nologo /target:winexe /out:MeteoBarbucha.exe /win32icon:MeteoBarbucha.ico /reference:System.Net.Http.dll /reference:System.Web.Extensions.dll /reference:System.Drawing.dll /reference:System.Windows.Forms.dll /reference:System.Security.dll AssemblyInfo.cs Program.cs MainForm.cs SettingsDialog.cs FeedbackDialog.cs Models.cs Regions.cs CzechGeoData.cs OrpCatalog.cs EnsembleStats.cs AppLogger.cs ForecastPeriodPresets.cs WinterRoadCalculator.cs SunshineCalculator.cs SeasonalTheme.cs Grib1Decoder.cs ImgwCosmoService.cs RunHistoryStore.cs ChmiOpenDataService.cs ChmiStationDetailDialog.cs WeatherService.cs AlternativeWeatherProviders.cs MapRenderer.cs CsvExporter.cs ZoomablePictureBox.cs HelpDialog.cs SettingsManager.cs UpdateService.cs UpdateDialog.cs UtciCalculator.cs MeteogramDialog.cs ZeroIsothermControl.cs ForecastOverviewControl.cs EuropeGeoData.cs EuropeUpperAirControl.cs SynopticChartsControl.cs DiskCache.cs ThermodiagramDialog.cs
if %ERRORLEVEL% NEQ 0 (
    echo Build failed!
    exit /b %ERRORLEVEL%
)
echo Build succeeded: MeteoBarbucha.exe

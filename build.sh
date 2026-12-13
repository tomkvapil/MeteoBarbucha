#!/usr/bin/env bash
set -euo pipefail

# Linux obdoba build.bat — kompilace MeteoBarbucha ČR přes Mono (mcs)
# s přísnou kontrolou kompatibility C# 5 (-langversion:5).

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
cd "$SCRIPT_DIR"

OUT="${1:-MeteoBarbucha.exe}"

if ! command -v mcs >/dev/null 2>&1; then
    echo "Chyba: kompilátor 'mcs' (Mono) není nainstalovaný." >&2
    echo "Nainstalujte ho příkazem:" >&2
    echo "  sudo apt update && sudo apt install -y mono-devel" >&2
    exit 1
fi

echo "Kompiluji $OUT (mcs -langversion:5)..."

mcs -nologo \
    -langversion:5 \
    -target:winexe \
    -out:"$OUT" \
    -win32icon:MeteoBarbucha.ico \
    -warn:4 \
    -r:System.Net.Http.dll \
    -r:System.Web.Extensions.dll \
    -r:System.Drawing.dll \
    -r:System.Windows.Forms.dll \
    -r:System.Security.dll \
    AssemblyInfo.cs \
    Program.cs \
    MainForm.cs \
    SettingsDialog.cs \
    FeedbackDialog.cs \
    Models.cs \
    Regions.cs \
    CzechGeoData.cs \
    OrpCatalog.cs \
    EnsembleStats.cs \
    AppLogger.cs \
    ForecastPeriodPresets.cs \
    WinterRoadCalculator.cs \
    SunshineCalculator.cs \
    SeasonalTheme.cs \
    Grib1Decoder.cs \
    ImgwCosmoService.cs \
    RunHistoryStore.cs \
    ChmiOpenDataService.cs \
    ChmiStationDetailDialog.cs \
    WeatherService.cs \
    AlternativeWeatherProviders.cs \
    MapRenderer.cs \
    CsvExporter.cs \
    ZoomablePictureBox.cs \
    HelpDialog.cs \
    SettingsManager.cs \
    UpdateService.cs \
    UpdateDialog.cs \
    UtciCalculator.cs \
    MeteogramDialog.cs \
    ZeroIsothermControl.cs \
    ForecastOverviewControl.cs \
    EuropeGeoData.cs \
    EuropeUpperAirControl.cs \
    SynopticChartsControl.cs \
    DiskCache.cs \
    ThermodiagramDialog.cs

echo "Build succeeded: $OUT"

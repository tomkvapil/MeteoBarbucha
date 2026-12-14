# MeteoBarbucha 2.0 (C# .NET 10 + Avalonia UI + SkiaSharp) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use `superpowers:subagent-driven-development` (recommended) or `superpowers:executing-plans` to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Build **MeteoBarbucha 2.0 („Kokpit prognostika ČHMÚ“)** on the `dev` branch using C# `.NET 10`, Avalonia UI 11, and SkiaSharp, preserving 100% of `v1.5.0` functionality while eliminating the parameter/tab disconnect, integrating official ČÚZK topographic basemap tiles, and adding 4 live-verified operational modules (Central Europe + ČHMÚ Radar, EUMETSAT + ČHMÚ Satellite, ČHMÚ SIVS Alerts + Hydrology SPA, and Live ČHMÚ Radiosondes).

**Architecture:** Clean 3-project solution (`MeteoBarbucha.Core`, `MeteoBarbucha.Rendering`, `MeteoBarbucha.Desktop`) plus `MeteoBarbucha.Tests`. All 24+ meteorological, physics, GRIB1, and ČHMÚ OpenData engines migrate into `Core` with zero UI/GDI+ dependencies; all maps and scientific diagrams render natively via GPU-accelerated `SkiaSharp` with official ČÚZK `ZTM_WM` basemap tiles; Avalonia 11 provides a 9-mode left navigation rail (`1–9`), clean 2-row header/segmented switcher, full 3-mode temporal control, dark night-shift cockpit + light daylight themes, and a spacious detachable Point Inspector for multi-monitor ČHMÚ desks.

**Tech Stack:** C# (`.NET 10`), `Avalonia 11.x`, `CommunityToolkit.Mvvm 8.x`, `SkiaSharp 3.x`, `System.Security.Cryptography.ProtectedData` (Windows DPAPI), `xUnit`.

**Spec:** [2026-12-13-avalonia-chmu-workstation-design.md](file:///home/ubuntu/.gemini/antigravity/scratch/MeteoBarbucha/docs/superpowers/specs/2026-12-13-avalonia-chmu-workstation-design.md)

## Global Constraints
- **Target runtime:** `.NET 10` (`net10.0`); native Linux (Ubuntu 26.04 LTS) and Windows x64 (`MeteoBarbucha.exe` single-file AND `MeteoBarbucha-win-x64-portable.zip` with zero `%TEMP%` extraction for ČHMÚ AppLocker).
- **Zero regressions vs. `v1.5.0`:** preserve all 16 models (`IMGW COSMO` strictly under Alternativní), 16 pure Czech grid parameters (no Synoptic/UpperAirEurope in Czech dropdown), 14 kraje + 206 ORP, all 10 ČHMÚ shift groups (`+1d` exclusively for *Ranní* ≥14:00 and *Silnice — Noční* ≥13:00; *Silnice — Ranní* stays on current day), 1-min sunshine integration (`samples = 60`), half-open `[start, end)` time intervals, ČHMÚ 3-tier corporate proxy fallback & Bias/MAE/RMSE verification.
- **Formatting & Security:** Czech decimal commas (`cs-CZ`) in all UI/charts/tables, `InvariantCulture` for URLs/APIs/GRIB, never `"0.1"` (always `"0.0"`), strict **TLS 1.2+**, zero `.bat` droppers, HTTPS + SHA-256 updater, full `InnerException` diagnostics on network errors.
- **Git & Clean Build:** Work exclusively on `dev` (never touch `main`); **never `git push` or create GitHub Release without explicit user instruction**; `memory.md` remains strictly local/untracked; `dotnet build` must pass with **0 errors and 0 warnings**.
- **Prerequisite:** `.NET 10 SDK` installed locally (`sudo apt install -y dotnet-sdk-10.0` or user-local `~/.dotnet` via Microsoft `dotnet-install.sh --channel 10.0`).

## Review Focus
1. **Offline / ČHMÚ proxy blocks ČÚZK tiles or EUMETSAT WMS:** `CuzkTileService` and `SatelliteService` must fall back cleanly to local `CzechGeoData.cs` / `EuropeGeoData.cs` vector basemaps and ČHMÚ OpenData without freezing or crashing the UI thread.
2. **After-sunset `vis-ir` satellite channel & empty CAP alert days:** `SatelliteService` must handle daytime-only `vis-ir` gracefully (showing latest daylight frame + timestamp notice or defaulting to `24M`/`night-M`), and `ChmiAlertsHydroService` must handle zero active CAP alerts cleanly.
3. **Midnight shift rollover & DST transitions in `ForecastPeriodPresets`:** `Ranní` (`≥14:00` → `+1d`) and `Silnice — Noční` (`≥13:00` → `+1d`) must dynamically recalculate from live `DateTime.Now` without restarting the app, while `Silnice — Ranní` never shifts `+1d`.
4. **Concurrent async switching / rapid tab/timeline scrubbing (`CancellationTokenSource` + `SKBitmap` lifetime):** Rapidly switching modes `1–9` or scrubbing timeline frames must cancel stale HTTP/render jobs and never draw a disposed `SKBitmap`.
5. **Coexistence with `v1.5.0` `settings.json` & cross-platform secret storage:** `SettingsManager` must import legacy `settings.json` non-destructively into `settings.v2.json` using named string keys (never corrupting v1.5.0 positional `ParamIndex`) and never throw `PlatformNotSupportedException` on Linux when saving/loading API keys.

---

### Task 1: Solution Scaffolding & `MeteoBarbucha.Core` (Models, Geo, Infrastructure, Settings v2)

**Files:**
- Create: `MeteoBarbucha.sln`, `Directory.Build.props` (enforces `TreatWarningsAsErrors=false`, `<WarningLevel>5</WarningLevel>`, `Nullable=disable` for clean legacy port), `src/MeteoBarbucha.Core/MeteoBarbucha.Core.csproj`, `src/MeteoBarbucha.Rendering/MeteoBarbucha.Rendering.csproj`, `src/MeteoBarbucha.Desktop/MeteoBarbucha.Desktop.csproj`, `tests/MeteoBarbucha.Tests/MeteoBarbucha.Tests.csproj`
- Create (ported cleanly without `System.Drawing`/`WinForms`): `src/MeteoBarbucha.Core/Models/GeoTypes.cs` (`GeoPoint`, `RgbaColor`), `src/MeteoBarbucha.Core/Models/WeatherModels.cs`, `src/MeteoBarbucha.Core/Geo/Regions.cs`, `src/MeteoBarbucha.Core/Geo/CzechGeoData.cs`, `src/MeteoBarbucha.Core/Geo/OrpCatalog.cs`, `src/MeteoBarbucha.Core/Geo/EuropeGeoData.cs`, `src/MeteoBarbucha.Core/Infrastructure/DiskCache.cs`, `src/MeteoBarbucha.Core/Infrastructure/RunHistoryStore.cs`, `src/MeteoBarbucha.Core/Infrastructure/CsvExporter.cs`, `src/MeteoBarbucha.Core/Infrastructure/AppLogger.cs`, `src/MeteoBarbucha.Core/Infrastructure/SettingsManager.cs`
- Test: `tests/MeteoBarbucha.Tests/CoreInfrastructureTests.cs`

**Interfaces:**
- Produces:
  - `MeteoBarbucha.Core.Models.GeoPoint(float Lon, float Lat)` and `RgbaColor(byte A, byte R, byte G, byte B)`
  - `MeteoBarbucha.Core.Models.CzechWeatherParameter` (exact 16 Czech grid parameters — excludes `Synoptic*` and `UpperAirEurope`)
  - `MeteoBarbucha.Core.Infrastructure.SettingsManager.Load()` / `Save(AppSettingsV2)` (reads `settings.v2.json`, one-time non-destructive import from legacy `settings.json`, Windows DPAPI + Linux `0600` secret storage)
  - `CzechData`, `CzechGeoData`, `OrpCatalog`, `EuropeGeoData`, `DiskCache`, `RunHistoryStore`, `CsvExporter`, `AppLogger`

- [ ] **Step 1: Ensure `.NET 10 SDK` is available and scaffold `MeteoBarbucha.sln` + 4 `.csproj` files**
  - Verify `dotnet --version` outputs `10.x`.
  - Add package references: `System.Security.Cryptography.ProtectedData` (`Core`), `SkiaSharp` + `SkiaSharp.NativeAssets.Linux.NoDependencies` (`Rendering`), `Avalonia` + `Avalonia.Desktop` + `Avalonia.Themes.Fluent` + `Avalonia.Skia` + `CommunityToolkit.Mvvm` (`Desktop`), `xunit` + `Microsoft.NET.Test.Sdk` (`Tests`).
- [ ] **Step 2: Write failing tests in `tests/MeteoBarbucha.Tests/CoreInfrastructureTests.cs`**
  - Assert `CzechData.Parameters.Count == 16` and contains no Synoptic or UpperAirEurope entries.
  - Assert `CzechData.IsHighResModel("imgw_cosmo") == false` and `CzechData.IsNeighborCountryModel("imgw_cosmo") == false`.
  - Assert `SettingsManager` imports a mock legacy `settings.json` into `settings.v2.json` without modifying `settings.json`, stores named parameter keys (`"TotalPrecipitation"`), and round-trips API keys cleanly on Linux (`0600` permissions) without throwing `PlatformNotSupportedException`.
  - Assert `CzechGeoData.KrajePolygons.Length == 14`, `OrpCatalog.DistrictTowns.Count == 59`, `EuropeGeoData.Coastlines.Length == 62`, `EuropeGeoData.Borders.Length == 98`.
- [ ] **Step 3: Run `dotnet test tests/MeteoBarbucha.Tests --filter CoreInfrastructureTests` — verify FAIL**
- [ ] **Step 4: Implement `GeoTypes`, `WeatherModels`, `Geo/*`, and `Infrastructure/*` in `MeteoBarbucha.Core`**
  - Replace all `System.Drawing.PointF` / `System.Drawing.Color` references with `GeoPoint` / `RgbaColor`.
- [ ] **Step 5: Run `dotnet build` (0 errors, 0 warnings) and `dotnet test --filter CoreInfrastructureTests` — verify PASS**
- [ ] **Step 6: Commit Task 1 locally on `dev`**

---

### Task 2: `MeteoBarbucha.Core` — Physics & Time Engines

**Files:**
- Create: `src/MeteoBarbucha.Core/Physics/ForecastPeriodPresets.cs`, `src/MeteoBarbucha.Core/Physics/SunshineCalculator.cs`, `src/MeteoBarbucha.Core/Physics/WinterRoadCalculator.cs`, `src/MeteoBarbucha.Core/Physics/UtciCalculator.cs`, `src/MeteoBarbucha.Core/Physics/EnsembleStats.cs`, `src/MeteoBarbucha.Core/Physics/ZeroIsothermPhysics.cs`
- Test: `tests/MeteoBarbucha.Tests/PhysicsAndTimeTests.cs`

**Interfaces:**
- Consumes: `MeteoBarbucha.Core.Models.*`, `CzechData`
- Produces:
  - `ForecastPeriodPresets.GetGroups(DateTime nowLocal)` (10 ČHMÚ groups; `+1d` exclusively for `Ranní` ≥14:00 and `Silnice — Noční` ≥13:00; `Silnice — Ranní` never shifted)
  - `SunshineCalculator.GetPrecedingHourDaylightFraction(double lat, double lon, DateTime utcEnd)` (`samples = 60`)
  - `EnsembleStats.ComputeMaxSlidingWindow(...)`, `ComputeChmiVerification(...)`, `FormatShortModelRun(...)`
  - `ZeroIsothermPhysics.ComputeWetBulbTemperature(double tempC, double rhPct, double pressureHpa)`, `ComputeCcl(...)`

- [ ] **Step 1: Write failing tests in `tests/MeteoBarbucha.Tests/PhysicsAndTimeTests.cs`**
  - Test `ForecastPeriodPresets.GetGroups(new DateTime(2026, 12, 13, 21, 0, 0))`: `Ranní` and `Silnice — Noční` target `14.12.` (`[+1d]`), `Silnice — Ranní` targets `13.12.` (no `[+1d]`).
  - Test `ForecastPeriodPresets.GetGroups(new DateTime(2026, 12, 14, 1, 30, 0))`: all three target `14.12.` (no `[+1d]`).
  - Test half-open interval `[06:00, 22:00)` produces exactly `16` hourly steps (no `+1h` overlap).
  - Test `SunshineCalculator` 1-min integration for Praha (`50.08, 14.44`) on `2026-12-19` equals `8.07 ± 0.05 h`.
  - Test `EnsembleStats.ComputeMaxSlidingWindow` on sparse 3h/6h `TimeSteps` returns valid non-null window values.
  - Test `ZeroIsothermPhysics`: saturated air (`RH=100%`) has `Tw == T` within `0.05 °C`; unsaturated air (`T=10°C, RH=50%, 1000 hPa`) has `Tw < T` (~`5.2 °C`).
- [ ] **Step 2: Run `dotnet test --filter PhysicsAndTimeTests` — verify FAIL**
- [ ] **Step 3: Port all 6 physics modules into `src/MeteoBarbucha.Core/Physics/`**
- [ ] **Step 4: Run `dotnet test --filter PhysicsAndTimeTests` — verify PASS (0 warnings)**
- [ ] **Step 5: Commit Task 2 locally on `dev`**

---

### Task 3: `MeteoBarbucha.Core` — Migrated Network & Forecast Services

**Files:**
- Create: `src/MeteoBarbucha.Core/Services/HttpNetworkHelper.cs` (centralized TLS 1.2+ `HttpClientHandler`, 3-tier proxy fallback, `FormatDetailedError(Exception)` including `InnerException`), `src/MeteoBarbucha.Core/Services/WeatherService.cs`, `src/MeteoBarbucha.Core/Services/AlternativeWeatherProviders.cs`, `src/MeteoBarbucha.Core/Services/ChmiOpenDataService.cs`, `src/MeteoBarbucha.Core/Services/Grib1Decoder.cs`, `src/MeteoBarbucha.Core/Services/ImgwCosmoService.cs`, `src/MeteoBarbucha.Core/Services/ForecastOverviewService.cs`, `src/MeteoBarbucha.Core/Services/EuropeUpperAirService.cs`, `src/MeteoBarbucha.Core/Services/SynopticChartsService.cs`, `src/MeteoBarbucha.Core/Services/ThermodiagramDataService.cs`, `src/MeteoBarbucha.Core/Services/UpdateService.cs`
- Test: `tests/MeteoBarbucha.Tests/MigratedServicesTests.cs`

**Interfaces:**
- Consumes: `Core.Models`, `Core.Geo`, `Core.Physics`, `Core.Infrastructure`
- Produces:
  - `WeatherService.FetchForecastAsync(...)` AND `WeatherService.FetchSinglePointAsync(double lat, double lon, CzechWeatherParameter param, List<string> modelIds, DateTime startLocal, DateTime endLocal, CancellationToken ct)` (for standalone Mode 5 Meteogram)
  - `ChmiOpenDataService.FetchObservationsAsync(...)` (`LastTransportUsed`, `LastErrorSummary`)
  - `ForecastOverviewService.FetchOverviewAsync(...)`
  - `EuropeUpperAirService.FetchEuropeAsync(string modelId, CancellationToken ct)`
  - `SynopticChartsService.FetchCatalogAsync(...)` + `FetchTextBulletinAsync(SynopticTextSource src, CancellationToken ct)` (5 chart services + 6 text bulletins)
  - `ThermodiagramDataService.FetchProfileAsync(double lat, double lon, string modelId, CancellationToken ct)` (geopotential heights + up to 240 h)
  - `UpdateService.CheckForUpdateAsync(...)` + `DownloadVerifiedAssetAsync(...)` (strict HTTPS + SHA-256, supports Windows `.exe` / `.zip`, zero `.bat` droppers)

- [ ] **Step 1: Write unit + live verification tests in `tests/MeteoBarbucha.Tests/MigratedServicesTests.cs`**
  - Unit test `HttpNetworkHelper.FormatDetailedError` includes nested `InnerException` message.
  - Unit test `UpdateService.IsTrustedDownloadUrl` rejects HTTP and non-GitHub hosts, accepts `https://github.com/tomkvapil/MeteoBarbucha/releases/download/...`.
  - Unit test `Grib1Decoder` parses synthetic/cached record without error and `ImgwCosmoService.CleanupOrphanTempFiles` removes stale `.grb1`.
  - Live integration tests (`[Trait("Category","Live")]`): `WeatherService.FetchSinglePointAsync` for Praha, `ChmiOpenDataService` returns live stations, `EuropeUpperAirService` returns `11×15` ECMWF grid with `Z500` in `[4800, 6000]`, `SynopticChartsService` loads ČHMÚ/DWD/UKMO/KNMI/Met Éireann charts & 6/6 text bulletins.
- [ ] **Step 2: Run `dotnet test --filter MigratedServicesTests` — verify FAIL**
- [ ] **Step 3: Port all 11 services cleanly into `src/MeteoBarbucha.Core/Services/` (zero WinForms/GDI+ references)**
- [ ] **Step 4: Run `dotnet test --filter MigratedServicesTests` — verify PASS on live data (0 warnings)**
- [ ] **Step 5: Commit Task 3 locally on `dev`**

---

### Task 4: `MeteoBarbucha.Core` — New Live Operational Services (ČÚZK, Radar CE/ČHMÚ, Satellite EUMETSAT/ČHMÚ, Alerts SIVS/Hydro, Live Radiosondes)

**Files:**
- Create: `src/MeteoBarbucha.Core/Services/CuzkTileService.cs`, `src/MeteoBarbucha.Core/Services/RadarService.cs`, `src/MeteoBarbucha.Core/Services/SatelliteService.cs`, `src/MeteoBarbucha.Core/Services/ChmiAlertsHydroService.cs`, `src/MeteoBarbucha.Core/Services/ChmiRadiosondeService.cs`
- Test: `tests/MeteoBarbucha.Tests/NewOperationalServicesTests.cs`

**Interfaces:**
- Consumes: `HttpNetworkHelper`, `DiskCache`, `OrpCatalog`, `AppLogger`
- Produces:
  - `CuzkTileService.GetTilePngAsync(CuzkBasemapLayer layer, int z, int x, int y, CancellationToken ct)` (`ZtmWm`, `OrtofotoWm`, 30-day disk cache in `tiles_cuzk`, returns `null` gracefully offline)
  - `RadarService.FetchCentralEuropeCatalogAsync(CancellationToken ct)` (RainViewer 13 frames + XYZ tile URLs) & `FetchChmiRadarFramesAsync(ChmiRadarProduct product, int maxFrames, CancellationToken ct)` (`MaxZ`, `PseudoCappi2km`, `EchoTop`, `Merge1h`, `ForecastMaxZ`)
  - `SatelliteService.FetchEumetViewEuropeAsync(EumetSatLayer layer, int width, int height, CancellationToken ct)` (`MtgGeoColour`, `MsgAirmass`, `MsgMicrophysics`, `MsgIr108`, `MsgNatural` in `EPSG:3857` `[-2226389,4163881,4452779,8859142]` with DWD fallback) & `FetchChmiSatelliteFramesAsync(ChmiSatChannel ch, string domain, int maxFrames, CancellationToken ct)` (handles daytime-only `vis-ir` cleanly)
  - `ChmiAlertsHydroService.FetchActiveAlertsAsync(CancellationToken ct)` (CAP XML mapped to ORP codes; handles 0 active alerts cleanly) & `FetchHydroStationsAsync(CancellationToken ct)` (SPA 1–3)
  - `ChmiRadiosondeService.FetchLatestSoundingAsync(string stationCode, CancellationToken ct)` (`11520` Praha-Libuš, `11747` Prostějov → vertical `PressureHpa`, `AltitudeM`, `TempC`, `DewPointC`, `WindSpeedMs`, `WindDirDeg`)

- [ ] **Step 1: Write unit + live tests in `tests/MeteoBarbucha.Tests/NewOperationalServicesTests.cs`**
  - Unit test CAP XML parser handles both active multi-ORP alert XML and zero-alert empty feed cleanly.
  - Unit test `SatelliteService` handles night-time `vis-ir` gracefully without throwing.
  - Live tests (`[Trait("Category","Live")]`): `CuzkTileService` fetches valid PNG tile `(z=8, x=138, y=87)`, `RadarService` returns ≥6 RainViewer frames + ≥6 ČHMÚ `MaxZ` frames, `SatelliteService` returns live JPEG from EUMETSAT `mtg_fd:rgb_geocolour` + `msg_fes:rgb_airmass` + ČHMÚ `night-M`, `ChmiAlertsHydroService` fetches CAP & hydrology JSON, `ChmiRadiosondeService` returns valid Praha-Libuš profile with `T850` & `T500`.
- [ ] **Step 2: Run `dotnet test --filter NewOperationalServicesTests` — verify FAIL**
- [ ] **Step 3: Implement all 5 operational services in `src/MeteoBarbucha.Core/Services/`**
- [ ] **Step 4: Run `dotnet test --filter NewOperationalServicesTests` — verify PASS against live endpoints (0 warnings)**
- [ ] **Step 5: Commit Task 4 locally on `dev`**

---

### Task 5: `MeteoBarbucha.Rendering` — SkiaSharp GPU Map & Scientific Chart Renderers

**Files:**
- Create: `src/MeteoBarbucha.Rendering/CzechMapSkiaRenderer.cs`, `src/MeteoBarbucha.Rendering/EuropeUpperAirSkiaRenderer.cs`, `src/MeteoBarbucha.Rendering/MeteogramSkiaRenderer.cs`, `src/MeteoBarbucha.Rendering/ZeroIsothermSkiaRenderer.cs`, `src/MeteoBarbucha.Rendering/ThermodiagramSkiaRenderer.cs`, `src/MeteoBarbucha.Rendering/RadarSatelliteSkiaRenderer.cs`
- Test: `tests/MeteoBarbucha.Tests/SkiaRenderersTests.cs`

**Interfaces:**
- Consumes: `Core.Models`, `Core.Geo`, `Core.Physics`, `SkiaSharp`
- Produces:
  - `CzechMapSkiaRenderer.Render(SKCanvas canvas, SKRect bounds, CzechMapRenderRequest req)` (renders real ČÚZK `ZTM_WM` tiles with `ČÚZK Šedá` desaturation `SKColorFilter` / `ČÚZK ZTM` / `Ortofoto` + offline fallback, Natural Earth neighboring countries DE/PL/SK/AT borders & labels, translucent `SKBlendMode.Multiply` smooth field, 14 kraje + progressive zoom layers: 59 district towns `≥1.35×`, 206 ORP borders `≥1.6×`, 134 ORP towns `≥2.25×`, ČHMÚ stations, calibrated colorbar, `cs-CZ` decimal commas)
  - `EuropeUpperAirSkiaRenderer.Render(SKCanvas canvas, SKRect bounds, EuropeUpperAirRenderRequest req)` (Web Mercator `35°N–62°N, 20°W–40°E`, Catmull-Rom 2D bicubic with RH700 clamped `[0, 100]`, Gaussian smoothing, `StitchSegments` round-join contours, Natural Earth 1:50m + red Czechia, wind barbs, collision-free `H`/`L` & labels)
  - `MeteogramSkiaRenderer.Render(...)` (dual-panel Temp+Ensemble+ČHMÚ dots + Precip bars, full labeled X/Y axes, `cs-CZ`)
  - `ZeroIsothermSkiaRenderer.Render(...)` (1000–500 hPa thermal shading, `T=0°C`, `Tw=0°C`, `CCL`, elevated warm-layer highlight, left hPa + right geopotential m n. m. + bottom time axes)
  - `ThermodiagramSkiaRenderer.Render(...)` (Skew-T tilted isotherms + `0°C` highlight + dry adiabats, up to 8 model `T`/`Td` profiles + bold live ČHMÚ radiosonde profile, left hPa + right m n. m. + bottom °C axes)
  - `RadarSatelliteSkiaRenderer.RenderCentralEuropeRadar(...)`, `RenderEuropeSatellite(...)`, `RenderSivsAlertsMap(...)`

- [ ] **Step 1: Write headless Skia rendering tests in `tests/MeteoBarbucha.Tests/SkiaRenderersTests.cs`**
  - Render each of the 6 renderers into `SKBitmap(900, 560)` (including ČÚZK offline fallback AND with a real ČÚZK tile, RH700 overshoot clamping `[0,100]`, Czech decimal comma formatting) and assert valid non-uniform PNG output saved to temp test artifacts.
- [ ] **Step 2: Run `dotnet test --filter SkiaRenderersTests` — verify FAIL**
- [ ] **Step 3: Implement all 6 SkiaSharp renderers in `src/MeteoBarbucha.Rendering/`**
- [ ] **Step 4: Run `dotnet test --filter SkiaRenderersTests` — verify PASS (0 warnings) and visually inspect generated PNGs with `read_file`**
- [ ] **Step 5: Commit Task 5 locally on `dev`**

---

### Task 6: `MeteoBarbucha.Desktop` — Avalonia Cockpit Shell, Themes, Viewport Control & Dialogs

**Files:**
- Create: `src/MeteoBarbucha.Desktop/Program.cs`, `src/MeteoBarbucha.Desktop/App.axaml`, `src/MeteoBarbucha.Desktop/App.axaml.cs`, `src/MeteoBarbucha.Desktop/Themes/DarkCockpit.axaml`, `src/MeteoBarbucha.Desktop/Themes/LightDaylight.axaml`, `src/MeteoBarbucha.Desktop/Themes/SharedStyles.axaml`, `src/MeteoBarbucha.Desktop/Controls/SkiaViewportControl.cs`, `src/MeteoBarbucha.Desktop/Controls/TimelineFooterBar.axaml`, `src/MeteoBarbucha.Desktop/ViewModels/MainWindowViewModel.cs`, `src/MeteoBarbucha.Desktop/Views/MainWindow.axaml`, `src/MeteoBarbucha.Desktop/Views/Dialogs/SettingsDialog.axaml`, `src/MeteoBarbucha.Desktop/Views/Dialogs/UpdateDialog.axaml`, `src/MeteoBarbucha.Desktop/Views/Dialogs/HelpDialog.axaml`, `src/MeteoBarbucha.Desktop/Views/Dialogs/FeedbackDialog.axaml`
- Test: `tests/MeteoBarbucha.Tests/ViewModelNavigationTests.cs`

**Interfaces:**
- Consumes: `Core.Infrastructure`, `Core.Services.UpdateService`, `Rendering.*`
- Produces:
  - `SkiaViewportControl` (60fps pan/zoom/cursor/click Avalonia control backed by `ICustomDrawOperation` / `SKCanvas`, safe cancellation & disposal)
  - `MainWindowViewModel` (9 workspace enum `WorkspaceMode`, `IsDarkTheme`, `IsFilterDrawerVisible`, keyboard shortcut commands `1–9`, `T`, `Ctrl+B`, `F5`, `Space`, `←/→`, `Esc`)
  - Clean 2-row header (`46px` global bar + workspace-owned segmented sub-bar with zero horizontal scrollbar)

- [ ] **Step 1: Write ViewModel tests in `tests/MeteoBarbucha.Tests/ViewModelNavigationTests.cs`**
  - Assert switching `WorkspaceMode` automatically shows left filter drawer ONLY in `CzechMaps` and `ShiftOverview` and hides it in `EuropeUpperAir`, `Synoptic`, `Soundings`, `StationsDiagnostics`, `Radar`, `Satellite`, `AlertsHydro`.
  - Assert `ToggleThemeCommand` flips `IsDarkTheme` and persists to `SettingsManager`.
  - Assert rapid concurrent workspace refresh cancels prior `CancellationTokenSource` cleanly.
- [ ] **Step 2: Run `dotnet test --filter ViewModelNavigationTests` — verify FAIL**
- [ ] **Step 3: Implement Avalonia shell, themes, `SkiaViewportControl`, `TimelineFooterBar`, `MainWindow`, and 4 dialogs**
- [ ] **Step 4: Run `dotnet build` (0 errors, 0 warnings) & `dotnet test --filter ViewModelNavigationTests` — verify PASS**
- [ ] **Step 5: Commit Task 6 locally on `dev`**

---

### Task 7: `MeteoBarbucha.Desktop` — Modes 1 & 2 (`Mapy ČR` + `Přehled směny 6 param.`)

**Files:**
- Create: `src/MeteoBarbucha.Desktop/ViewModels/PeriodSelectorViewModel.cs` (3-mode switcher: `Předpovědi` all 10 groups | `Dny 1–7` | `Vlastní Od–Do` + 6 rolling windows), `src/MeteoBarbucha.Desktop/Controls/PeriodSelectorControl.axaml`, `src/MeteoBarbucha.Desktop/ViewModels/CzechMapsViewModel.cs`, `src/MeteoBarbucha.Desktop/Views/CzechMapsView.axaml`, `src/MeteoBarbucha.Desktop/ViewModels/ShiftOverviewViewModel.cs`, `src/MeteoBarbucha.Desktop/Views/ShiftOverviewView.axaml`
- Test: `tests/MeteoBarbucha.Tests/CzechMapsViewModelTests.cs`

**Interfaces:**
- Consumes: `WeatherService`, `ChmiOpenDataService`, `ForecastOverviewService`, `CuzkTileService`, `CzechMapSkiaRenderer`, `SkiaViewportControl`
- Produces:
  - `CzechMapsViewModel` (16 Czech parameters, `Multi-view | Detail | Oblast | Kraje (14) | ORP (206)` segmented switcher, `ČÚZK Šedá | ČÚZK ZTM | Ortofoto` basemap toggle, `Hi-Res/Okolní/Globální/Alternativní` presets, ČHMÚ Bias/MAE/RMSE verification rows, `PointClicked` event opening Point Inspector)
  - `ShiftOverviewViewModel` (6-param table + 6-map Multi-view + CSV export)

- [ ] **Step 1: Write ViewModel tests in `tests/MeteoBarbucha.Tests/CzechMapsViewModelTests.cs`**
  - Assert `PeriodSelectorViewModel` switches cleanly between `Předpovědi` (10 groups), `Dny` (1/2/3/5/7), and `Vlastní` (`Od–Do` half-open hours) and formats orange `[+1d]` indicator exclusively for shifted presets.
  - Assert `CzechMapsViewModel` exposes exactly 16 Czech parameters, `Hi-Res` preset excludes `imgw_cosmo`, and switching rolling window resets timeline to summary (`-1`).
- [ ] **Step 2: Run `dotnet test --filter CzechMapsViewModelTests` — verify FAIL**
- [ ] **Step 3: Implement `PeriodSelectorControl`, `CzechMapsView`, and `ShiftOverviewView`**
- [ ] **Step 4: Run `dotnet build` & `dotnet test` — verify PASS (0 warnings)**
- [ ] **Step 5: Commit Task 7 locally on `dev`**

---

### Task 8: `MeteoBarbucha.Desktop` — Spacious Floating/Detachable Point Inspector & Mode 5 (`Sondáže & Profily`)

**Files:**
- Create: `src/MeteoBarbucha.Desktop/ViewModels/PointInspectorViewModel.cs`, `src/MeteoBarbucha.Desktop/Views/PointInspectorView.axaml`, `src/MeteoBarbucha.Desktop/Views/PointInspectorWindow.axaml` (standalone detachable window for 2nd monitor), `src/MeteoBarbucha.Desktop/Views/SoundingsView.axaml`
- Test: `tests/MeteoBarbucha.Tests/PointInspectorViewModelTests.cs`

**Interfaces:**
- Consumes: `WeatherService.FetchSinglePointAsync`, `ThermodiagramDataService`, `ChmiRadiosondeService`, `ZeroIsothermPhysics`, `MeteogramSkiaRenderer`, `ZeroIsothermSkiaRenderer`, `ThermodiagramSkiaRenderer`
- Produces:
  - `PointInspectorViewModel` (shared cleanly between map-click modal, detached 2nd-monitor window, and standalone Mode 5 `Sondáže`; runs standalone single-point fetch when Mode 1 grid hasn't been fetched; overlays live ČHMÚ radiosonde on Termodiagram)

- [ ] **Step 1: Write ViewModel tests in `tests/MeteoBarbucha.Tests/PointInspectorViewModelTests.cs`**
  - Assert opening Mode 5 without prior Mode 1 fetch triggers single-point Meteogram fetch (not full Czech grid).
  - Assert multi-model Termodiagram supports toggling up to 8 models + live ČHMÚ radiosonde overlay with aligned time index.
- [ ] **Step 2: Run `dotnet test --filter PointInspectorViewModelTests` — verify FAIL**
- [ ] **Step 3: Implement `PointInspectorView` (940×610 floating modal + `Esc` + `↗ 2. monitor` pop-out) and `SoundingsView`**
- [ ] **Step 4: Run `dotnet build` & `dotnet test` — verify PASS (0 warnings)**
- [ ] **Step 5: Commit Task 8 locally on `dev`**

---

### Task 9: `MeteoBarbucha.Desktop` — Modes 3, 4, 6, 7, 8, 9 (`Výšková Evropa`, `Synoptika`, `ČHMÚ/Log`, `Radar`, `Družice`, `Výstrahy & Hydro`)

**Files:**
- Create:
  - `src/MeteoBarbucha.Desktop/ViewModels/EuropeUpperAirViewModel.cs`, `src/MeteoBarbucha.Desktop/Views/EuropeUpperAirView.axaml`
  - `src/MeteoBarbucha.Desktop/ViewModels/SynopticViewModel.cs`, `src/MeteoBarbucha.Desktop/Views/SynopticView.axaml`
  - `src/MeteoBarbucha.Desktop/ViewModels/StationsDiagnosticsViewModel.cs`, `src/MeteoBarbucha.Desktop/Views/StationsDiagnosticsView.axaml`
  - `src/MeteoBarbucha.Desktop/ViewModels/RadarViewModel.cs`, `src/MeteoBarbucha.Desktop/Views/RadarView.axaml`
  - `src/MeteoBarbucha.Desktop/ViewModels/SatelliteViewModel.cs`, `src/MeteoBarbucha.Desktop/Views/SatelliteView.axaml`
  - `src/MeteoBarbucha.Desktop/ViewModels/AlertsHydroViewModel.cs`, `src/MeteoBarbucha.Desktop/Views/AlertsHydroView.axaml`
- Test: `tests/MeteoBarbucha.Tests/OperationalViewModelsTests.cs`

**Interfaces:**
- Consumes: `EuropeUpperAirService`, `SynopticChartsService`, `ChmiOpenDataService`, `RadarService`, `SatelliteService`, `ChmiAlertsHydroService`, `EuropeUpperAirSkiaRenderer`, `RadarSatelliteSkiaRenderer`, `SkiaViewportControl`
- Produces: All remaining 6 operational workspaces wired into `MainWindow.axaml`.

- [ ] **Step 1: Write ViewModel tests in `tests/MeteoBarbucha.Tests/OperationalViewModelsTests.cs`**
  - Test `EuropeUpperAirViewModel` 1-model stacked vs. 2–5 model side-by-side matrix state & synchronized timeline step.
  - Test `SynopticViewModel` mode switch (`Analýza`/`Předpověď`), 5 service toggles, and 6 text bulletins panel toggle.
  - Test `RadarViewModel` switch (`Střední Evropa RainViewer` vs. `ČR Detail ČHMÚ CZRAD`) and `SatelliteViewModel` switch (`EUMETSAT Evropa` vs. `ČHMÚ 7 kanálů`).
- [ ] **Step 2: Run `dotnet test --filter OperationalViewModelsTests` — verify FAIL**
- [ ] **Step 3: Implement all 6 ViewModels and Views and wire them into `MainWindow`**
- [ ] **Step 4: Run `dotnet build` & `dotnet test` — verify PASS (0 warnings)**
- [ ] **Step 5: Commit Task 9 locally on `dev`**

---

### Task 10: End-to-End Verification (`verify.sh`), Dual Windows Packaging (`release-build.yml`), Clean `dev` Cutover & Docs

**Files:**
- Modify: `verify.sh`, `build.sh`, `.github/workflows/release-build.yml`, `version.json` (`2.0.0-dev.1`), `README.md`, `CHANGELOG.md`
- Remove (on `dev` only — `main` retains `v1.5.0` LTS): legacy root WinForms `.cs` files and legacy `MeteoBarbucha.csproj` / `build.bat` once 100% parity is verified by `./verify.sh`

- [ ] **Step 1: Update `build.sh` and `verify.sh` for `.NET 10` Avalonia**
  - `build.sh`: `dotnet build MeteoBarbucha.sln -c Release` (0 errors, 0 warnings).
  - `verify.sh`: runs `dotnet build` (`0` errors/`0` warnings), static checks (no `"0.1"` format bug, no `.bat` droppers, no TLS 1.0/1.1), `dotnet test` (all unit + live tests across Open-Meteo, ČHMÚ, IMGW, ČÚZK, RainViewer, EUMETSAT, Synoptika, Alerts/Hydro, Radiosondes), headless Skia render check, and confirms `memory.md` is NOT tracked by Git.
- [ ] **Step 2: Update `.github/workflows/release-build.yml` on `dev`**
  - Add `win-x64` dual publishing (`MeteoBarbucha.exe` single-file AND `MeteoBarbucha-win-x64-portable.zip` side-by-side without `%TEMP%` extraction) + `SHA256SUMS.txt` + optional Linux smoke-build job.
- [ ] **Step 3: Remove legacy root WinForms `.cs` files on `dev`, run full `./verify.sh` + native Linux desktop launch smoke test**
  - Expected: `dotnet build` 0 errors / 0 warnings, all unit & live tests PASS, `git ls-files memory.md` empty.
- [ ] **Step 4: Commit Task 10 locally on `dev` (DO NOT PUSH without explicit user instruction!)**

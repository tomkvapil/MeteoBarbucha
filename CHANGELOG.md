# Changelog

All notable changes to **MeteoBarbucha ČR** will be documented in this file.

## [2.0.0-dev.4] - 2026-12-17 (větev `dev`)
### Added / Changed / Fixed
- **Automatická aktualizace map při změně časového období (`PeriodSelectorViewModel`, `CzechMapsViewModel`, `ShiftOverviewViewModel`, `WorkspaceHostCoordinator`):**
  - Přepnutí směnové předvolby, počtu dnů i vlastního rozmezí Od–Do automaticky aktualizuje náhledové mapy v aktivní sekci (**Mapy ČR** i **Přehled směny**) s `280 ms` debouncem.
- **12,4× rychlejší a plynulé posouvání v Synoptice Evropy (`SkiaViewportControl`, `SynopticViewModel`, `SynopticView`):**
  - `SkiaViewportControl` jednou vytvoří a drží immutable `SKImage` (konec kopírování ~140 MB pixelů a přepočtu mipmap při každém snímku posuvu); přidán režim `RequireCtrlForWheelZoom` (kolečko posouvá stránku, `Ctrl+kolečko` zoomuje konkrétní mapu).
  - Obří synoptické PNG (např. DWD `3308×2339`) se jednou při dekódování zmenší na ostrých max `1800 px`, `SynopticView` drží stabilní `ScrollViewer` (přepnutí bulletinu neresetuje scroll) a opraven výchozí výběr DWD Evropa (`dwd_na`).
  - Naměřený CPU benchmark 6 velkých synoptických karet: **`69,9 ms` (`14,3 FPS`) → `5,62 ms` (`178 FPS`, `12,4×` zrychlení)**.
- **Odstranění `HTTP 429 (Too Many Requests)` v Bodovém inspektoru i napříč aplikací (`OpenMeteoRateLimiter`, `ThermodiagramDataService`, `PointInspectorViewModel`, `WeatherService`, `ForecastOverviewService`, `EuropeUpperAirService`):**
  - Globální `OpenMeteoRateLimiter` (max 2 souběžné dotazy, rozestup `180 ms`, respektuje `Retry-After` / exponenciální backoff + sdílený cooldown).
  - Termodiagram stahuje všechny vybrané modely v **1 dávkovém HTTP dotazu** (`FetchMultipleProfilesAsync`) a ukládá výsledek do 20min sdílené paměťové cache, kterou **Nulová izoterma** okamžitě přebírá s **0 extra dotazy na Open-Meteo**. Při nedostupnosti Open-Meteo má Nulová izoterma živý fallback na **GeoSphere AROME 1 km**.
- **Nový nezávislý otevřený zdroj mimo Open-Meteo — GeoSphere Austria AROME 1 km (`AlternativeWeatherProviders`, `WeatherModels`, `Regions`, `SettingsDialog`):**
  - Přidán 17. model **`GeoSphere AROME (1 km přímý)`** (`dataset.api.hub.geosphere.at/v1/timeseries/forecast/nwp-v2-1h-1km`, 100 % pokrytí ČR, dávkování 24 bodů/GET, 15 ze 16 parametrů vč. CAPE a hladiny sněžení `snowlmt`, nulová zátěž na Open-Meteo) — zapojený i do *Alternativních zdrojů* a automatické 429 zálohy (rozložení zátěže mezi 4 nezávislé servery).
- **CI workflow (`.github/workflows/release-build.yml`):**
  - Aktualizovány GitHub Actions na nativní **Node.js 24** (`checkout@v7`, `setup-dotnet@v6`, `upload-artifact@v7`, `download-artifact@v8`) — nulová deprecation varování v GitHub Actions.
- **Oprava pádu při přepínání Předpovědí, nové vrstvy map, živý kurzor, Výškovky/Sondáže & zvětšovací detail:**
  - Opraven pád aplikace při přepínání předpovědí (Ranní / Odpolední) v `PeriodSelectorControl` a `PeriodSelectorViewModel` (trvalý `ComboBox` bez ničení v `SelectionChanged`, žádné `PresetGroupNames.Clear()` → spolehlivá automatická aktualizace Map ČR i Přehledu směny).
  - Doplněna zatržítka **`Okresní města`** a **`Dálnice`** (`CzechHighwaysGeoData`, D0–D56) vedle `Kraje + ORP` v Mapách ČR i Přehledu směny (včetně uložení v `settings.v2.json`).
  - Obnoven **interaktivní živý kurzor** zobrazující přesnou hodnotu pod myší přímo na mapě i ve spodní liště v **Mapách ČR** (s kliknutím na Bodový inspektor), v **Přehledu směny** (bez inspektoru) i ve **Výškovkách** (850/700/500 hPa bez inspektoru).
  - Zkráceno čekání v `OpenMeteoRateLimiter` na rychlé přepnutí (~0,8 s) a doplněn automatický 429 fallback v **`ForecastOverviewService`** (Přehled směny automaticky přepíná na GeoSphere AROME 1 km + Bright Sky + MET Norway).
  - Přejmenovány sekce **Evropa → Výškovky** (synchronizace pohybu map, živý kurzor, tlačítko *Zrušit výběr*, kliknutí otevře zvětšovací miniokno `MapZoomDialog`), **Sondy → Sondáže**, přidáno *Zrušit výběr* + klikací zvětšovací miniokno do **Synoptiky Evropy** a nahrazena ikonka **Radaru** čistou vektorovou radarovou ikonkou.

## [2.0.0-dev.3] - 2026-12-17 (větev `dev`)
### Added / Changed / Fixed
- **Jednotná čistá mapa ČR bez artefaktů a s přesnými 1:10m hranicemi sousedů (`CzechMapSkiaRenderer`, `CentralEuropeBordersGeoData`, `RadarSatelliteSkiaRenderer`):**
  - Opraven numerický kolaps `SKPath.Op(Union)` v radiánech (škálování `×10 000` + `KeepLargestContour`) a maska barevného pole přímo ze všech 14 krajů — vybarvení pokrývá 100 % celé ČR bez artefaktů přes Středočeský kraj a JMK.
  - Přidány přesné Natural Earth 1:10m hranice střední Evropy (`CentralEuropeBordersGeoData`) napojené přímo do všech 4 trojmezí ČR (bez duplicitních hrubých linií ČR) napříč Mapami ČR, Přehledem směny, Radarem Detail ČR, Výstrahami i Družicemi ČHMÚ.
  - Přidán přepínač **`Kraje + ORP`** vpravo nahoře nad mapami (výchozí čisté kraje; ukládá se v `settings.v2.json`).
- **Mapy ČR & Přehled směny (`EnsembleStats`, `CzechMapsView`, `ShiftOverviewView`):**
  - Opraven prázdný **Ansámbl — Medián** (`EnsembleStats.GetEffectiveGridPointValue` dopočítává souhrnné klíče) a doplněny regionální štítky na 6 mapách směny.
  - Vedle nadpisu `MODELY ČR` přidáno tlačítko **„Zrušit výběr“**; změna parametru i přidání/odebrání modelu automaticky aktualizuje Multi-view.
- **Termodiagram, Bodový inspektor & sjednocená 1h časová osa (`PointInspectorView`, `TimelineFooterBar`, `MainWindowViewModel`):**
  - Srovnávací tabulka indexů přesunuta do pravého panelu vedle grafu (plná svislá výška termodiagramu) a opravena velikost (`1100×700`) a ořez (`ClipToBounds`) plovoucího inspektoru proti překrývání ovládacích prvků.
  - Sjednocena časová osa Sond/Termodiagramu do spodní lišty s rozbalovacím výběrem času vedle posuvníku, 1h kroky, funkčním přehráváním a novým přepínačem rychlosti **`1× / 2× / 4×`**.
- **ČHMÚ, Živý provozní log & Hydrologie dle povodí (`StationsDiagnosticsView`, `LiveLogView`, `ChmiAlertsHydroService`, `AlertsHydroView`):**
  - Sekce ČHMÚ obsahuje čistě verifikaci a všechny stanice s automatickým načítáním; **Živý provozní log** přesunut do nové 10. položky levé lišty pod Výstrahy (`📋 Log`, zkratka `0`).
  - Hydrologie načítá všech ~550 profilů ČHMÚ a umožňuje výběr dle oficiálních povodí (`HLGP4` — Labe, Vltava, Ohře, Morava, Dyje, Odra, Jen SPA) i textové vyhledávání (vybrané povodí se ukládá do nastavení).
- **Barvy obrysů ČR a krajů, automatické první načítání sekcí, export PNG & distribuce (`MapBorderTheme`, `SettingsDialog`, `MainWindow`, `build.sh`, `release-build.yml`):**
  - V hlavním Nastavení lze měnit barvu obrysu ČR (výchozí černá `#0F172A`) a hranic 14 krajů (výchozí `#475569`, okolní státy automaticky světlejší) s okamžitým překreslením map i družic ČHMÚ.
  - Zbývající provozní sekce se při prvním otevření automaticky načtou, přidán 1klikový export **`📷 PNG`** a distribuce zjednodušena na samostatný single-file `MeteoBarbucha.exe` + `SHA256SUMS.txt`.

## [2.0.0-dev.2] - 2026-12-15 (větev `dev`)
### Added / Changed / Fixed
- **Záhlaví aplikace:** Zkrácen titulek okna na čisté `MeteoBarbucha ČR 2.0` (odstraněn podtitul „Kokpit prognostika ČHMÚ“).
- **Jednotný čistý mapový vzor ve stylu ČHMÚ napříč celou aplikací (`CzechMapSkiaRenderer`, `CzechRiversGeoData`, `RadarSatelliteSkiaRenderer`):**
  - Zrušen přepínač `ČÚZK Šedá / ČÚZK ZTM / Ortofoto` a rasterové dlaždice ČÚZK/ArcGIS.
  - Nový 100% vektorový podklad s čistou světlou plochou ČR, jemnými modrými hlavními řekami (Labe, Vltava, Morava, Dyje, Odra, Ohře, Berounka, Sázava aj.), ostrými hranicemi sousedních států bez dvojitého překryvu, výraznou státní hranicí ČR, 14 kraji a postupnými 206 ORP + okresními městy.
  - Sjednoceno v **Mapách ČR**, **Přehledu směny (6×)**, **Radaru (ČHMÚ CZRAD i Střední Evropa RainViewer)** a **Výstrahách SIVS & Hydro**.
- **Zjednodušení Map ČR a synchronizace pohybu (`CzechMapsView`, `SkiaViewportControl`):**
  - Odstraněny záložky **Detail** a **Oblast** — ponechány pouze **Multi-view**, **Kraje (14)** a **ORP (206)**.
  - Zoom kolečkem, tažení myší i dvojklik-reset se v reálném čase synchronizují napříč všemi zobrazenými modely v Multi-view (i v 6mapovém Přehledu směny).
- **Automatické stahování při změně parametru & oprava konektoru stanic ČHMÚ (`MainWindowViewModel`, `CzechMapsViewModel`, `StationsDiagnosticsViewModel`, `ChmiOpenDataService`):**
  - Odstraněno `.ConfigureAwait(false)` ze všech Desktop ViewModelů a doplněno bezpečné UI-vláknové marshallování `LogLines` / `Stations` (`Call from invalid thread` zcela vyřešeno).
  - Překliknutí parametru v Mapách ČR nyní automaticky stáhne a překreslí data bez klikání na *Načíst*; `ChmiOpenDataService` spolehlivě vybírá nejnovější `meta1-YYYYMMDD.json`.
- **Termodiagram (`ThermodiagramSkiaRenderer`, `PointInspectorView`):** Obnoven přepínač mezi **Skew-T log-P** a **Emagramem (rovné izotermy)**.
- **Družice ČHMÚ (`RadarSatelliteSkiaRenderer`, `SatelliteView`):** Nakalibrována projekce pro domény `cz`, `ce` i `eu` (`1160 × 800`) s vykreslením pobřeží, hranic a **červené hranice ČR** stejně jako v EUMETSATu.

## [2.0.0-dev.1] - 2026-12-14 (větev `dev`)
### Added / Changed
- **Přechod na C# `.NET 10` + Avalonia UI 11 + GPU SkiaSharp** (víceprojektová architektura `Core`, `Rendering`, `Desktop`, `Tests` se 100 % zachováním veškeré funkčnosti v1.5.0).
- **Nová 9režimová levá ikonová navigace (klávesy `1`–`9`)** odstraňující rozkol mezi parametry předpovědí a specializovanými obrazovkami:
  1. **Mapy ČR** (16 čistě českých parametrů, oficiální dlaždice **ČÚZK ZTM / Šedá / Ortofoto**, vektorové okresní/ORP podrobování při zoomu, 3režimové časové období `Předpovědi / Dny / Vlastní`, živé stanice ČHMÚ + verifikace Bias/MAE/RMSE),
  2. **Přehled směny (6×)** (`Tmin, Tmax, Srážky, Sníh, Vítr, Převládající počasí` v tabulce i 6mapovém Multi-view),
  3. **Výšková Evropa (`850 / 700 / 500 hPa`)** přes 100 % šířky obrazovky až pro 5 modelů vedle sebe,
  4. **Synoptika Evropy** (6 služeb ČHMÚ/DWD/UKMO/KNMI/Met Éireann + sbalitelný panel 6 živých textových rozborů),
  5. **Sondáže & Profily** (samostatný bodový rozbor: Meteogram, Nulová izoterma `T=0°C / Tw=0°C / CCL`, více-modelový Skew-T Termodiagram + **živé radiosondáže ČHMÚ Praha-Libuš `11520` / Prostějov `11747`**),
  6. **ČHMÚ & Log** (diagnostika 3stupňové firemní proxy, žebříček verifikace, aktuální stanice a živý filtrovatelný `AppLogger`),
  7. **Radar** (**Střední Evropa RainViewer** + **Detail ČR ČHMÚ CZRAD** vč. nowcastingu `FCT`),
  8. **Družice** (**EUMETSAT Evropa MTG-I1/MSG** s přesnými hranicemi + **ČHMÚ 7 GEO kanálů**),
  9. **Výstrahy & Hydro** (**ČHMÚ SIVS CAP XML** na mapě ČR nad ČÚZK + **Hydrologie ČHMÚ 1.–3. SPA**).
- **Tmavý noční kokpit + Světlý denní režim (`T`)**, plovoucí i na 2. monitor odpojitelný **Bodový inspektor**, izolované nastavení `settings.v2.json` s nedestruktivním importem v1.5.0 a duální Windows distribuce (`MeteoBarbucha.exe` + AppLocker-safe `MeteoBarbucha-win-x64-portable.zip` + `SHA256SUMS.txt`).

## [1.5.0] - 2026-12-13
### Added
- **Synoptická analýza a předpověď Evropy + živé textové rozbory (`SynopticChartsControl.cs`, `Models.cs`, `Regions.cs`, `MainForm.cs`)**:
  - Přidány nové parametry **Synoptická analýza — Evropa** a **Synoptická předpověď — Evropa** a záložka **`Synoptika (Evropa)`** se srovnáním 1–5 evropských meteorologických služeb vedle sebe, synchronizovanou časovou osou (UTC + místní čas), zoomem a exportem PNG:
    - **ČHMÚ (`data-provider.chmi.cz`)**: ranní synoptická analýza (`06 UTC` s družicovým podkladem a frontami) + 3 předpovědní synoptické mapy (`12 UTC`, IBL VisualWeather).
    - **DWD OpenData (`opendata.dwd.de`)**: ruční barevné synoptické analýzy Evropy & Atlantiku (6 h) i detailu Střední Evropy (12 h) a frontální předpovědi ICON (`+36/+60/+84/+108 h`).
    - **UK Met Office**, **KNMI (NL)** a **Met Éireann (IE)**: živé frontální analýzy a předpovědi (až do `+84 h`).
  - Přidán sbalitelný panel **`📄 Textová synoptika`** se 6 živými oficiálními textovými rozbory (**ČHMÚ CZ**, **DWD Kurzfrist DE**, **DWD Mittelfrist DE**, **KNMI Guidance NL**, **UK Met Office EN**, **Met Éireann EN**) a tlačítkem Kopírovat.
- **Výšková analýza Evropy 850 / 700 / 500 hPa s porovnáním modelů vedle sebe (`EuropeUpperAirControl.cs`, `EuropeGeoData.cs`)**:
  - Přidána záložka **`Výšková analýza (Evropa)`** a parametr **`Výšková analýza — Evropa (850 / 700 / 500 hPa)`** pro celoevropské modely (**ECMWF IFS, GFS, ICON-EU, GEM, ARPEGE**) v konformní **Web Mercator projekci (`1,42 : 1`)** s přesnými pobřežími a hranicemi Natural Earth 1:50m, červeně zvýrazněnou ČR, hladkými bikubickými izohypsami (`gpdm`), centry `H`/`L`, praporky větru a živým odečtem pod kurzorem.
  - Podporuje souběžné srovnání více modelů vedle sebe (matice `hladiny × modely`) na jedné synchronizované časové ose a kliknutí na velký ostrý detail (`1140 × 780`).
- **Přehled předpovědi — 6 parametrů najednou (`ForecastOverviewControl.cs`, `MainForm.cs`)**:
  - Nová záložka **`Přehled předpovědi (6 param.)`** zobrazuje z jednoho dávkového dotazu současně **Tmin, Tmax, Srážky, Sníh, Vítr (+ nárazy + směr) a Převládající počasí** pro všech 14 krajů v přehledové tabulce (s exportem CSV) i v 6mapovém Multi-view.
- **Nulová izoterma (`T = 0 °C`, `Tw = 0 °C`, `CCL`) v okně meteogramu (`ZeroIsothermControl.cs`, `MeteogramDialog.cs`)**:
  - Po kliknutí do mapy lze přímo přepínat mezi záložkou **Meteogram** a novou záložkou **Nulová izoterma (`1000–500 hPa`)** s barevnou teplou/mrazovou vrstvou, konturou `T = 0 °C`, psychrometricky řešenou izobarickou vlhkou teplotou `Tw = 0 °C`, konvekčně kondenzační hladinou `CCL` (`Tc`), levou osou tlaku a pravou osou reálných geopotenciálních výšek (`m n. m.`).
- **Více-modelové porovnání a reálné nadmořské výšky v Termodiagramu (`ThermodiagramDialog.cs`)**:
  - Přidán přepínač primárního modelu a barevně odlišené překrytí až 8 modelů současně (`T` plná, `Td` čárkovaná) se sjednocenou časovou osou, srovnávací tabulkou `T850 | T500 | 0 °C | CAPE`, reálnými geopotenciálními výškami (`m n. m.`) a prodlouženou platností až na 10 dní (240 h).
- **Detailní vrstva 59 okresních měst a 134 dalších ORP při přiblížení map ČR (`ZoomablePictureBox.cs`, `OrpCatalog.cs`, `MapRenderer.cs`)**:
  - Ostré vektorové podrobování při přiblížení map ČR: od `1,35×` okresní města (s ochranou proti překryvu popisků), od `1,6×` ostré hranice ORP, od `2,25×` dalších 134 měst ORP.
- **Živá verifikace modelů vůči stanicím ČHMÚ (`EnsembleStats.cs`, `MainForm.cs`, `CsvExporter.cs`)**:
  - Automatický výpočet řádků **Bias (Model − Měření)**, **MAE** a **RMSE** se zvýrazněním nejpřesnějšího modelu (`★`) v tabulce Krajů i v CSV exportu.
- **Štítek běhu u názvu modelu a rozsah platnosti dat u časové osy (`MainForm.cs`, `EnsembleStats.cs`)**:
  - Kompaktní štítek běhu (např. `[13.12. 06Z]`) zobrazen přímo u názvu modelu v mapách, tabulkách i grafech; u časové osy přibyl přesný rozsah vypočtených dat od–do.
- **Dynamické dny předvoleb pro noční směnu (`ForecastPeriodPresets.cs`, `MainForm.cs`)**:
  - Všechny předvolby zobrazují den v týdnu a datum (`po 14.12.`); předpůlnoční automatický posun `+1 den` (`[+1d]`) platí pro **Ranní** a **Silnice — Noční**, zatímco **Silnice — Ranní** zůstávají na aktuálním dni.
- **Linux / Mono build a GitHub Actions release workflow (`build.sh`, `verify.sh`, `.github/workflows/release-build.yml`)**.
### Changed & Security
- **Bezpečné aktualizace a odstranění antivirových falešných hlášení (`UpdateService.cs`, `UpdateDialog.cs`, `Program.cs`)**:
  - Kompletně odstraněn samomazací `.bat` dropper; aktualizace nově ověřují důvěryhodnou HTTPS adresu GitHubu, hlavičku `MZ` a kryptografický otisk **SHA-256** (`SHA256SUMS.txt`) s bezpečným uložením přes `SaveFileDialog`.
  - Všichni síťoví klienti přepnuti výhradně na **TLS 1.2**; přidán automatický úklid osiřelých `.grb1` souborů při startu.
- **Spolehlivé připojení k `opendata.chmi.cz` ve firemní síti ČHMÚ (`ChmiOpenDataService.cs`, `Program.cs`)**:
  - 3stupňový automatický proxy/přímý fallback s `DefaultNetworkCredentials`, GZIP, `DefaultConnectionLimit = 16`, retry a detailním logováním.
- **Vyřazení `IMGW COSMO` z předvoleb `Hi-Res` a `Okolní` (`Regions.cs`)**: ponechán výhradně pod **`Alternativní zdroje`** (kvůli datové náročnosti GRIB1).
### Fixed
- **Formátování desetinných čísel (`MeteogramDialog.cs`, `MainForm.cs`, `ImgwCosmoService.cs`)**: opraven chybný C# formát `"0.1"` → `"0.0"` a sjednoceny české desetinné čárky (`cs-CZ`).
- **Výpočet relativního slunečního svitu (`SunshineCalculator.cs`, `AlternativeWeatherProviders.cs`, `WeatherService.cs`, `EnsembleStats.cs`)**: nahrazena hrubá 10min integrace přesnou 1minutovou integrací, sjednocena konvence předchozí hodiny `[T-1h .. T]` a normalizace krokování po hodinách.
- **Časové úseky a klouzavé okno (`WeatherService.cs`, `EnsembleStats.cs`)**: opraven `+1 h` přesah polootevřených intervalů, opraven výpočet klouzavého průměru podle skutečných časových razítek `TimeSteps` (i pro 3h/6h řady) a reset časové osy při změně klouzavého okna.

## [1.4.6] - 2026-12-04
### Added
- **Direct Polish IMGW-PIB COSMO 2k8 GRIB1 Integration (`Grib1Decoder.cs`, `ImgwCosmoService.cs`)**:
  - Built a pure C# streaming GRIB1 decoder (`Grib1Decoder.cs`) supporting simple grid-point packing (`BDS 0x08/0x00`), rotated geographical coordinates (`415 × 460`, `0.0625°` ≈ 7 km), and automatic skipping of 3D hybrid-level records.
  - Added **`IMGW COSMO (Polsko, 7 km)`** (`imgw_cosmo_pl`) under `Okolní státy` / `Hi-Res`, defaulting to a **sparse 6-hour step** (`po 6 hodinách` with interpolated hourly timeline steps) and offering an optional **1-hour step** in `⚙ Nastavení` with an explicit data/CPU warning.
  - Raw ~154 MB GRIB1 files are streamed to `%TEMP%` and **deleted immediately** after decoding **all 8 surface GRIB1 fields in a single pass** for Czechia points (`imgw_rawsurf_v1` cache); switching between any supported parameter (Temperature, Precipitation, Snowfall, Cloud Cover, Sunshine, Wind, Gusts, Dew Point, UTCI, Winter Road Index) is now instantaneous with zero re-downloading.
  - Fixed GRIB1 GDS rotated-grid byte offsets and automatic `Di`/`Dj` step derivation from `(La2, Lo2)` (`0.025°` on IMGW's operational `380 × 405` grid) when `Di = Dj = 0`.
- **Downloaded Model Data Submenu (`MainForm.cs`, `SettingsDialog.cs`)**:
  - Replaced the redundant bottom-left settings link with a live **Model Data Status panel** (`Data stažených modelů`) displaying active model run timestamps, live download progress & transfer speed (`MB/s`), and a **`↻ Vynutit aktualizaci dat`** button.
  - Integrated the full model-run summary, IMGW step selector, and **`↻ Vynutit aktualizaci`** action into `⚙ Nastavení` as well.
- **Feedback Dialog (`FeedbackDialog.cs`)**:
  - Replaced the broken `mailto:` link on **`Návrh na změnu`** with a dedicated feedback form supporting one-click **Gmail Web**, **Outlook Web**, and **Copy to Clipboard** delivery to `tom.kvapil89@gmail.com` with automatic version/OS metadata.
### Removed
- Removed the **`Web Meteologix`** button from the top header bar (`MainForm.cs`).

## [1.4.5] - 2026-12-04
### Added
- **Relative Sunshine Duration Parameter (`SunshineCalculator.cs`, `WeatherParameter.SunshineDuration`)**:
  - Added **`Sluneční svit (%)`** computing relative sunshine duration (`0–100 %`) over any forecast horizon, custom window, or `Předpovědi` preset normalized by astronomical daylight hours (`solar elevation > -0.833°` with EU CET/CEST handling; `0 %` at night) across Open-Meteo (`sunshine_duration`), Bright Sky DWD (`sunshine` / cloud fallback), and MET Norway.
  - Added a dedicated slate-to-solar-gold map palette, meteorological sky glyphs (**radiant sun `☀`, partly sunny, overcast**) across the map, `☀ %` regional badges, warning presets (`50 / 75 / 90 %`), and exact sunshine hours vs. daylight hours (`X.X h ze Y.Y h dne`) in map hover tooltips.
- **Seasonal Application Theme (`SeasonalTheme.cs`, `SettingsDialog.cs`, `SettingsManager.cs`)**:
  - Automatic seasonal styling of the top gradient banner (with subtle seasonal vector motifs and badge) and workspace/accent palette for **Jaro** (Mar–May), **Léto** (Jun–Aug), **Podzim** (Sep–Nov), and **Zima** (Dec–Feb).
  - Added settings in `⚙ Nastavení` to disable automatic seasonal switching and lock **Default Classic** dark navy appearance (or any fixed season).
- **Neighboring-Country Open-Data Models & `Okolní státy` Preset (`Regions.cs`, `MainForm.cs`)**:
  - Added **`C-LAEF Rakousko (1 km)`** (`geosphere_claef_austria`, GeoSphere Austria — successor to discontinued AROME Austria), **`ALADIN Stř. Evropa (2 km)`** (`chmi_aladin_central_europe_2km`, LACE domain covering CZ/SK/PL/AT/DE), and **`HARMONIE-AROME Evropa`** (`knmi_harmonie_arome_europe`, 5.5 km) alongside German **DWD `ICON-D2` / `ICON-D2 RUC` / `ICON-EU`**, plus a new **`Okolní státy`** quick-selection link.
### Fixed
- **CancellationTokenSource `ObjectDisposedException` Fix (`MainForm.cs`)**: Eliminated premature `_fetchCts.Dispose()` when cancelling an in-flight download during rapid parameter/preset switching and guarded `finally` UI cleanup with run-token ownership.
- **Tab-Switch `PictureBox` `ArgumentException` Crash Fix (`MainForm.cs`)**: Prevented premature `Bitmap.Dispose()` on active `PictureBox` images during re-entrant async `PopulateMultiView()` renders via render-generation tracking (`_multiViewRenderVersion`), live-control bitmap scanning (`CollectLiveDisplayedBitmaps()`), and synchronized in-place `SetView` updates on `Výběr oblast` cards.
- **Smooth Map Grid Scrolling Without Row Skipping (`MainForm.cs`, `ZoomablePictureBox.cs`)**: Overrode `BufferedFlowLayoutPanel.ScrollToControl` (preventing focus-induced scroll jumps) and implemented uniform `96 px` wheel-step scrolling across both `Mapy ČR` and `Výběr oblast` (with `Ctrl + MouseWheel` or `Lupa + / −` for synchronized area zooming), fixing page-skipping on Windows 10.
- **Responsive Non-Maximized Header Layout (`MainForm.cs`)**: Replaced fixed-offset header placement with dynamic right-to-left button layout and auto-ellipsized subtitle sizing so top-left titles never overlap `⚙ Nastavení` at smaller window widths or 125%+ Windows DPI scaling.
### Removed
- **Netatmo Integration Removed (`SettingsDialog.cs`, `SettingsManager.cs`, `MainForm.cs`, `MapRenderer.cs`)**: Completely removed `Stanice Netatmo`, Netatmo OAuth2 token fields in settings, and `NetatmoService.cs`, restoring a compact 2-row timeline toolbar.

## [1.4.4] - 2026-12-03
### Added
- **Preset Envelope Prefetch & Instant Auto-Switch (`ForecastPeriodPresets.cs`, `WeatherService.cs`, `MainForm.cs`)**: When fetching in `Předpovědi` mode, a single continuous master download now slices and populates all operational forecast preset windows (`Ranní`, `Odpolední`, `Střednědobá`, `Večerní`, `Ikonky`, `Silnice`) into the in-memory cache (`48`-entry capacity). Switching groups or sub-items inside `Předpovědi` automatically refreshes all tables, maps, and timelines immediately with zero extra API requests.
- **UTCI Minimum (`WeatherParameter.UtciMin`)**: Added **`UTCI — Min. tepelná zátěž (°C)`** (minimum cold stress evaluation) across Open-Meteo, MET Norway, Bright Sky, and ČHMÚ stations with `≤` warning evaluation, default `-13 °C` cold-stress threshold, and UTCI cold-stress warning presets (`+9 / 0 / −13 / −27 / −40 °C`).
- **ČHMÚ Station Detail Dialog, Fixes & Auto-Refresh (`ChmiStationDetailDialog.cs`, `ChmiOpenDataService.cs`, `MapRenderer.cs`, `MainForm.cs`)**: Clicking any station pin opens a detail window showing **current value & timestamp**, **measured Min/Max**, a continuous **10-minute observation chart** (including full 10-min series for `UtciMax`, `UtciMin`, and `WinterRoadIndex` with zero tail gap + raw `T2m` clarity), and a shortcut to the model meteogram; added **`Auto 10 min`** refresh, smart station badge placement so major cities (`Praha`, `Brno`, `Plzeň`, etc.) are never hidden behind regional pills, and `ChmiStations` propagation across all cached preset views.
- **Netatmo Weathermap Stations Integration (`NetatmoService.cs`, `SettingsDialog.cs`, `SettingsManager.cs`)**: Added **Stanice Netatmo (Weathermap)** map overlay (tiled Czechia `/api/getpublicdata`, violet station markers, click-for-detail chart, **`Auto 10 min`** refresh timer, and DPAPI-encrypted OAuth2 token + automatic refresh token rotation in `⚙ Nastavení`).
### Changed
- **Taller Kraje Table Column Headers (`MainForm.cs`)**: Increased the Kraje DataGridView header height (`42 px` → `68 px` with `WrapMode = True`) so full model names and units fit cleanly without vertical clipping.
- **Winter & Road Weather Warning Preset Wording (`Regions.cs`)**: Replaced unclear level-3 threshold wording with `Zimní jevy — sněžení, náledí nebo ledovka (≥ 3)`.
- Updated the built-in **User Guide (`HelpDialog.cs`)** and Windows executable version metadata (`1.4.4.0`) for v1.4.4.

## [1.4.3] - 2026-12-02
### Added
- **Winter & Road Weather Index (`WinterRoadCalculator.cs`, `WeatherParameter.WinterRoadIndex`)**:
  - Derived 0–5 operational road-weather classification (`0 Bez jevů`, `1 Déšť`, `2 Déšť se sněhem`, `3 Sněžení`, `4 Náledí / namrzání`, `5 Mrznoucí déšť / ledovka`) combining `T2m`, `Td2m`, precipitation, snowfall, `0 °C` isotherm, `T850`, WMO freezing codes, and wet-pavement freezing memory across Open-Meteo, MET Norway, and Bright Sky, with dedicated ČHMÚ warning presets.
- **Enhanced Convective, Shear & Inversion Sounding (`ThermodiagramDialog.cs`)**:
  - Added full parcel ascent trajectory on Skew-T / Emagram, **CAPE & CIN**, **LCL / LFC / EL** level markers, **vectorial vertical wind shear (`0–1 km` and `0–6 km` bulk shear in `m/s`)** with upper-air wind barbs, and automatic **temperature inversion detection (`1000–700 hPa`)** highlighted with amber bands and `+ΔT` strength/altitude readouts.
  - Added one-click **`🌡 Termodiagram`** launch directly from any parameter's `MeteogramDialog`.
- **Ensemble Comparison Modes — Reference Model Anomaly & Run-to-Run Trend (`RunHistoryStore.cs`, `ComparisonMode`)**:
  - Added GZIP-compressed history of distinct model runs (`%AppData%\MeteoBarbucha\runs\`) aligned by valid forecast timestamp.
  - Added instant toolbar switcher between **`Standardní hodnoty`**, **`Δ Odchylka od ref. modelu`** (`Model − Ref. model`, e.g. ALADIN / ICON-D2), and **`Δ Změna oproti min. běhu`** (`Aktuální − Minulý běh`) with diverging blue–white–red anomaly palettes across maps, Kraje & ORP tables, and meteograms.
- **Live ČHMÚ OpenData Station Observations (`ChmiOpenDataService.cs`)**:
  - Integrated real-time 10-minute station measurements from `opendata.chmi.cz/meteorology/climate/now/` with 10-minute disk caching, map station pins & model-minus-observation bias (`Δ`) in hover readouts, and observed station curve overlay + interactive hover crosshair in `MeteogramDialog.cs`.
### Fixed
- **ČHMÚ Station Map Badge Legibility & Decimal Parsing (`MapRenderer.cs`, `ChmiOpenDataService.cs`)**: Increased ČHMÚ station badge font size (`8 pt` → `10 pt` Bold) and formatted values with a clear decimal comma (`cs-CZ`) so decimals remain clearly legible in scaled Multi-view cards; hardened numeric parsing against locale-comma thousands-separator misinterpretation (`NumberStyles.Float`).
### Changed
- **UI Layout & Model Label Polish (`MainForm.cs`, `Regions.cs`)**: Fixed `TrackBar` auto-height overlap with the comparison toolbar row (`Porovnání` / `Ref. model`) and shortened `ALADIN CZ (1 km, ČHMÚ)` to `ALADIN CZ` so the Kraje table column header displays cleanly without truncation.
- Updated the built-in **User Guide (`HelpDialog.cs`)** and Windows executable version metadata (`1.4.3.0`) for v1.4.3.

## [1.4.2] - 2026-12-02
### Added
- **Predefined Operational Forecast Periods (`Předpovědi`, `ForecastPeriodPresets.cs`)**: Added a third period selection mode alongside Horizon and Custom Hours (with persisted selection in `SettingsManager.cs` and dynamic collapsing of custom `Od / Do` date pickers when inactive):
  - **Ranní**: Today `06:00–22:00`, Night `22:00–07:00`, Tomorrow `07:00–00:00`.
  - **Odpolední**: Afternoon `12:00–22:00`, Night `22:00–07:00`, Tomorrow `07:00–00:00`.
  - **Střednědobá**: Day 1 (`D+2`), Day 2 (`D+3`), Day 3 (`D+4`).
  - **Večerní**: Evening/Night `18:00–07:00`, Tomorrow `07:00–00:00`.
  - **Ikonky**: Morning `05:00–08:00` and Afternoon `12:00–16:00` (`17:00` during April–September) for Today, Tomorrow, and Day After Tomorrow.
  - **Silnice**: Večerní (`22–01`, `01–04`, `04–07`), Noční (`04–07`, `07–10`, `10–13`), Ranní (`10–13`, `13–16`, `16–19`), Odpolední (`16–19`, `19–22`, `22–01`), and Střednědobé (`Noc`, `Zítra`, `Pozítří`, `Popozítří`).
- **Playback Speed Control (`0.5× / 1× / 2×`)**: Added animation speed selector next to `▶ Přehrát` on the timeline bar.
- **Application Icon & Windows File Version Metadata (`MeteoBarbucha.ico`, `AssemblyInfo.cs`)**: Embedded a multi-resolution Windows `.ico` (16–256 px) into `MeteoBarbucha.exe` and `MainForm`, and added assembly version metadata (`FileVersion 1.4.2.0`, `ProductVersion 1.4.2`) visible in Windows File Properties → Details.
### Changed
- **Smooth Multi-view Playback (`MainForm.cs`)**: Replaced per-frame control reconstruction (`Controls.Clear()`) with double-buffered in-place image swapping, `Parallel.For` multi-core map rendering, and background 2-step lookahead frame pre-caching for flicker-free timeline animation.
- Updated the built-in **User Guide (`HelpDialog.cs`)** for v1.4.2.

## [1.4.1] - 2026-11-30
### Added
- **Wind Units (`m/s` / `km/h`) & Wind Barbs (`praporky větru`)**:
  - Defaulted wind speed and wind gust units to **`m/s`** with an instant **`m/s` / `km/h`** switcher next to the parameter dropdown (with 0 extra network calls and automatic ČHMÚ wind warning threshold scaling, e.g., `18 / 25 / 30 m/s`).
  - Added `wind_direction_10m` fetching (Open-Meteo, MET Norway, Bright Sky), standard meteorological **wind barbs** rendered on wind maps, and cardinal + degree wind direction in hover tooltips.
- **`Minimum` Regional/ORP Aggregation**: Added **`Minimum v oblasti (ze sítě ČR)`** (`RegionAggregationMode.RegionMin`) to the regional/ORP aggregation selector.
### Changed
- **Larger Multi-view Cards**: Increased Multi-view and *Výběr oblast* map card size from `400×278` to `550×376` for clearer readability.
- **Model & Summary Ordering + Gray Summary Frames**: Grouped local/regional models before global/alternative models in the model list, placed individual weather models **first** and calculated ensemble quantities (`Medián`, `P10`, `P90`, `Průměr`, `Extrém`, `Rozptyl`, `Shoda modelů`) **at the end**, and styled calculated summary cards/headers with a distinct **gray** frame.
- **2-Letter Czech Region Codes**: Simplified 3-letter region codes to 2-letter codes (`PH, SC, JC, PL, KV, UL, LB, HK, PA, VY, JM, OL, ZL, MS`).
- **Warning Toggle Rules**: Warning overlay now auto-enables **only** for **UTCI** and is disabled for **Cloud Cover** (`Oblačnost`).
- Updated the built-in **User Guide (`HelpDialog.cs`)** for v1.4.1.
### Fixed
- **Timeline Arrow Key Focus**: Pressing `←` / `→` when the timeline slider is active/focused now steps through forecast time steps instead of panning the map.
- **Hover Tooltip Positioning (`ZoomablePictureBox.cs`)**: Flips the hover badge above/left of the cursor near eastern/bottom map edges (e.g., `ZL`, `MS`) so the mouse cursor no longer obscures the displayed value.
- **ICON-D2 / ICON-D2 RUC `400 Bad Request` Fix (`WeatherService.cs`)**: Automatically caps the eastern Open-Meteo grid boundary at `18.50° E` when `icon_d2` or `dwd_icon_d2_ruc_native` is selected so edge points near `18.85° E` no longer exceed DWD ICON-D2's domain and fail the batch request.

## [1.4.0] - 2026-11-24
### Added
- **Ensemble Threshold Agreement & Percentiles (`EnsembleStats.cs`)**:
  - Added **Model Agreement map & table column (`Shoda modelů nad prahem %`)** showing the exact share and count of models exceeding the active threshold (supporting both `≥` and frost `≤` thresholds).
  - Added **Median (`P50`)** and **10th / 90th Percentiles (`P10` / `P90`)** across summary maps, Kraje & ORP tables, CSV exports, and as a shaded uncertainty band in `MeteogramDialog.cs`.
- **Sliding Accumulation / Intensity Windows (`1h`, `3h`, `6h`, `12h`, `24h`)**: Instant in-memory calculation of maximum short-duration precipitation/snowfall accumulations and parameter extrema within the selected forecast period.
- **ORP Municipality Table (`OrpCatalog.cs`)**: Dedicated **`Tabulka ORP (206 obcí)`** tab evaluating all 206 Czech administrative municipalities from the smoothed 4-NN IDW spatial field, with live search, `≥ 50 %` agreement filter, sortable numeric columns, CSV export, and double-click meteogram/sounding drill-down.
- **Convective & Winter Parameters**: Added **CAPE (`J/kg`)**, **Freezing Level Height (`0 °C` isotherm, `m`)**, and **2m Dew Point (`°C`)**, plus **ČHMÚ warning threshold presets (`Prahy ČHMÚ ▾`)**.
- **Enhanced Forecast Thermodiagram (`ThermodiagramDialog.cs`)**: Expanded vertical profile to **13 pressure levels (`1000–200 hPa`)** with dry adiabats, explicit proxy-model attribution banner, and real-time convective indices (**LCL, K-Index, Total Totals, Lifted Index, CAPE, Freezing Level**).
- **Stale Model Run Detection**: Automatic orange warning badges (`⚠ >12h`) in table headers, map headers, and logs whenever a model initialization timestamp is older than 12 hours.
- **Settings Dialog (`SettingsDialog.cs`), Security & Reliability**:
  - Moved data source, API keys, output directory, background timer, cache management, and diagnostics into a dedicated **`⚙ Nastavení`** dialog so the main sidebar fits cleanly without scrolling.
  - Added **Windows DPAPI encryption (`ProtectedData`)** for API keys in `settings.json` with automatic migration from legacy plaintext keys.
  - Added **72-hour offline cache fallback** (`OFFLINE ZÁLOHA` banner when offline), **rotating file logger (`AppLogger.cs`)** with one-click **Diagnostics dialog**, determinate download progress with **`✕ Zrušit` cancel button**, **model group presets** (`Hi-Res`, `Globální`, `Alt. zdroje`), **timeline keyboard shortcuts** (`Space`, `←`/`→`), **live data-age indicator**, and **random `+1..12 min` time jitter** on scheduled background downloads.
### Changed
- **Zero-request startup**: No weather models are pre-selected or auto-downloaded on startup; automatic parameter-switch fetching activates only after the user selects models and initiates the first run.
- **Unified forecast window**: Horizon mode now evaluates the exact same future hourly window (`nowHour` to `+N × 24h`) across Open-Meteo, MET Norway, Bright Sky, and Meteologix, eliminating day-1 partial-day discrepancies.
- **Transparent provenance & regional cartography**: Derived parameters from alternative sources are explicitly tagged (`*` / `Pozn.`), and 14-point Meteologix data renders discrete Kraje polygons instead of misleading point interpolation.
- Updated the built-in **User Guide (`HelpDialog.cs`)** for v1.4.0.

## [1.3.3] - 2026-11-24
### Added
- **Multi-source open weather providers (`AlternativeWeatherProviders.cs`)** to eliminate single-provider rate-limit bottlenecks:
  - Integrated **MET Norway (`api.met.no` Locationforecast 2.0 / YR.no ECMWF blend)** and **Bright Sky (`api.brightsky.dev` DWD Open Data / MOSMIX-ICON)** — both free and requiring no API key.
  - Added **`Automaticky (více zdrojů + záloha při 429)`** mode with automatic failover to MET Norway + Bright Sky whenever Open-Meteo returns HTTP `429 Too Many Requests`, plus a dedicated **`Alternativní zdroje (MET Norway + Bright Sky)`** mode making zero Open-Meteo requests.
- **Timeline Play / Pause animation (`▶ Přehrát` / `⏸ Pauza`)** next to the timeline slider to animate hourly/daily forecast steps across the table, Multi-view, Detail view, and synchronized *Výběr oblast* tab.
- **Optional Open-Meteo API key / custom server URL** input (`customer-api.open-meteo.com` or self-hosted Open-Meteo instance) persisted in `SettingsManager.cs`.
- **Clear Cache button (`Vymazat mezipaměť (cache)`)** to purge both in-memory and 12h GZIP disk caches on demand, plus 30-minute disk caching for Open-Meteo `/static/meta.json` model run timestamps.
### Changed
- **~22% Open-Meteo API location reduction** (from 234 to 182 locations) with zero loss of spatial resolution inside Czechia: kept the full `0.25° × 0.35°` grid across Czechia and a `0.26°` cross-border interpolation buffer while skipping distant foreign points.
- Updated `MapRenderer` grid cache keying with coordinate hashing so switching between full and alternative grids recomputes exact 4-NN IDW weights cleanly.
- Updated the built-in **User Guide (`HelpDialog.cs`)** for v1.3.3.
### Fixed
- Fixed **Meteologix / Kachelmannwetter API v02** endpoints in `WeatherService.cs` (`404 Not Found` caused by invalid `/trend/{model}` path):
  - Key verification now checks `/v02/tools/astronomy/{lat}/{lon}` (token validity) and `/v02/forecast/{lat}/{lon}/3day` (location permissions).
  - Forecast fetcher updated to `/v02/forecast/{lat}/{lon}/advanced/1h` and `/3day`, and now skips non-whitelisted regions returning HTTP `403` (`continue` instead of aborting) so Hobby-tier whitelisted locations still load.

## [1.3.2] - 2026-11-24
### Added
- **Data source selector (`Zdroj dat`)** allowing users to choose between `Prefer Meteologix API + Open-Meteo`, `Open-Meteo only`, or `Meteologix / Kachelmann API only` (ideal for shared networks such as ČHMÚ to avoid Open-Meteo 429 rate limits).
- **API Key Verification button (`Ověřit`)** with live status feedback (`✓ valid` / `✗ invalid` HTTP status) for Meteologix `X-API-Key`.
- Active data source label displayed in the status bar after each fetch.
### Changed
- Renamed and updated the background timer to **`Automaticky stahovat každých`** (auto-fetches fresh data into the UI without auto-saving files to disk).
- Updated the built-in **User Guide (`HelpDialog.cs`)** for v1.3.2.

## [1.3.1] - 2026-11-23
### Added
- **Emagram mode toggle** (`Emagram (rovné izotermy)`) in `ThermodiagramDialog.cs` to switch between Skew-T and straight-isotherm Emagram vertical profiles.
- Prominent **red crossed-circle indicator** (`⊘`) on model maps when a model does not provide data for the selected parameter (e.g., `ALADIN CZ 1 km` for 850 hPa temperature).
### Fixed
- Ensured models without data for a given parameter are strictly excluded from multi-model summary calculations (Average, Maximum, Spread).
### Changed
- Updated the built-in **User Guide (`HelpDialog.cs`)** for v1.3.1.

## [1.3.0] - 2026-11-23
### Added
- **Forecast Thermodiagram (Skew-T / Log-P)** (`ThermodiagramDialog.cs`) for the **Significant Weather** parameter:
  - Displays vertical atmospheric profiles of temperature ($T$), dew point ($T_d$), $0\,^\circ\text{C}$ isotherm, and wind speed (`km/h`) across `1000–200 hPa` pressure levels with an interactive time slider.
  - Opens on click only for individual weather models (disabled on multi-model summary maps: Average, Maximum, Spread).
  - Automatically maps `ALADIN CZ 1 km` (surface-only) to `ALADIN Central Europe 2 km` for upper-air pressure levels.
- Updated the built-in **User Guide (`HelpDialog.cs`)** to reflect all features through v1.3.0.

## [1.2.2] - 2026-11-23
### Added
- **Model run initialization time** (`Běh modelu: dd.MM.yyyy HH:mm (XXZ)`) fetched from Open-Meteo `/static/meta.json` and displayed in every map header.
- **12-hour GZIP-compressed disk cache** (`DiskCache.cs`) in `%AppData%\MeteoBarbucha\cache\` with automatic pruning (max 30 files).
- **Smooth RGB 4-neighbor IDW color blending** for **Significant Weather** maps.
### Changed
- Merged the 14 regional points and 220 spatial grid points into a **single combined HTTP batch request** (234 locations) to reduce API rate-limit pressure.
- Added automatic **HTTP 429 retry** respecting `Retry-After` headers with a clear user-facing error message if limits persist.
- Added **500 ms debounce** on parameter selection changes.

## [1.2.1] - 2026-11-23
### Added
- **Timeline slider (`Časová osa`)** above tabs to step through individual forecast hours/days across both tables and maps.
- **Spaghetti Meteogram (`MeteogramDialog.cs`)** on map click showing all selected models' time series for that location.
- **Universal warning threshold (`Výstraha ≥`)** with red diagonal hatch overlay and `⚠` region badges for any parameter.
### Changed
- **10× faster map rendering** via precomputed Czechia mask and **4-nearest-neighbor IDW** lookup tables (`MapRenderer.cs`) for smooth spatial gradients without boxy artifacts.
- Background multi-view rendering via `Task.Run`, `CancellationToken` support for rapid parameter switching, and 6-entry LRU memory cache limit.

## [1.2.0] - 2026-11-23
### Added
- **Significant Weather (WMO weather codes 0–99)** parameter with Czech category labels and custom legend.
- Default GitHub Releases manifest URL (`https://api.github.com/repos/tomkvapil/MeteoBarbucha/releases/latest`) with automatic startup update checks.

## [1.1.0] - 2026-11-23
### Added
- **UTCI (Universal Thermal Climate Index)** calculation (`UtciCalculator.cs`, Bröde et al. 2012) across ALADIN CZ and all Open-Meteo models, with configurable heat-stress warning threshold (`≥ 32 °C`) and hover warning badges.
- Visible **version number and release date** in the bottom status bar.

## [1.0.0] - 2026-11-21
### Added
- Initial portable Windows release (`MeteoBarbucha.exe`) with 10 open models (including `ALADIN CZ 1 km` and `ICON-D2 RUC`), optional Meteologix API support, 220-point spatial grid, real Czechia/Kraje/ORP borders, regional capital markers, Multi-view & synchronized **Výběr oblast** zoomable maps, hover tooltips, CSV export, auto-scheduler, settings persistence, and built-in auto-updater.

# MeteoBarbucha ČR 2.0 — Kokpit prognostika ČHMÚ (`dev`)

Moderní multiplatformní desktopová aplikace (**C# .NET 10 + Avalonia UI 11 + SkiaSharp**) navržená pro operativní předpovědní oddělení ČHMÚ. Plně zachovává výpočetní a datové jádro stabilní větve `main` (`v1.5.0` WinForms LTS) a rozšiřuje jej o čistou 9režimovou navigaci, GPU-akcelerovanou kartografii nad oficiálními dlaždicemi **ČÚZK**, středoevropský radar, celoevropské družice **EUMETSAT MTG/MSG**, výstrahy **SIVS CAP XML**, hydrologii **SPA 1–3** a živé radiosondáže **ČHMÚ (Praha-Libuš / Prostějov)**.

---

## 9 provozních režimů (klávesy `1`–`9`)

| Klávesa | Režim | Obsah a zdroje |
| :---: | :--- | :--- |
| `1` | **Mapy ČR** | 16 čistě českých parametrů, 16 numerických modelů (ALADIN, C-LAEF, ICON-D2/EU, HARMONIE, ARPEGE, ECMWF, GFS, UKMO, GEM, JMA, IMGW COSMO GRIB1, MET Norway, Bright Sky), oficiální podklady **ČÚZK ZTM / Šedá / Ortofoto**, vektorové podrobování při přiblížení (`59` okresních měst od `1,35×`, `206` ORP od `1,6×`, `134` měst ORP od `2,25×`), 3režimové časové období (`Předpovědi`, `Dny`, `Vlastní`), klouzavá okna, živé stanice ČHMÚ a verifikace **Bias / MAE / RMSE**. |
| `2` | **Přehled směny (6×)** | Jedním dávkovým dotazem současně `Tmin`, `Tmax`, `Srážky`, `Sníh`, `Vítr / nárazy` a `Převládající počasí` (tabulka 14 krajů + CSV export i 6mapové Multi-view). |
| `3` | **Výšková Evropa** | Plnošířkové pan-evropské výškové analýzy (`850 / 700 / 500 hPa`: geopotenciál, teplota, RH700, praporky větru, `H`/`L`) v konformní projekci Web Mercator (`35°N–62°N, 20°W–40°E`) až pro 5 modelů vedle sebe. |
| `4` | **Synoptika** | Analýza a předpověď z 6 evropských služeb (**ČHMÚ, DWD Evropa, DWD Stř. Evropa, UK Met Office, KNMI, Met Éireann**) + sbalitelný panel **6 živých textových synoptických rozborů**. |
| `5` | **Sondáže & Profily** | Samostatný bodový rozbor pro libovolné místo ČR: **Meteogram**, **Nulová izoterma (`1000–500 hPa` | `T=0 °C`, `Tw=0 °C`, `CCL`)** a více-modelový **Skew-T Termodiagram** s překryvem živé radiosondáže **ČHMÚ Praha-Libuš (`11520`) / Prostějov (`11747`)**. |
| `6` | **ČHMÚ & Log** | Diagnostika sítě a 3stupňového firemního proxy fallbacku ČHMÚ, žebříček verifikace modelů, aktuální seznam stanic a živý filtrovatelný provozní log (`AppLogger`). |
| `7` | **Radar** | **Střední Evropa** (RainViewer kompozit + nowcasting) i **Detail ČR** (**ČHMÚ CZRAD** `MAXZ`, `PseudoCAPPI 2 km`, `Merge 1h`, `EchoTop` + `FCT` nowcasting). |
| `8` | **Družice** | **EUMETSAT Evropa** (MTG-I1 GeoColour, MSG Airmass, Microphysics, IR 10.8, Natural RGB + DWD fallback) s přesnými hranicemi Evropy a červenou ČR + **ČHMÚ 7 GEO kanálů**. |
| `9` | **Výstrahy & Hydro** | Platné výstrahy **ČHMÚ SIVS (CAP XML)** vykreslené na mapě ČR nad ČÚZK + živé profily **Hydrologie ČHMÚ (1.–3. SPA)**. |

**Klávesové zkratky:** `1`–`9` přepínání režimů • `T` Tmavý noční kokpit / Světlý denní režim • `F5` obnovit data • `Ctrl+B` sbalit/rozbalit panel filtrů • `Esc` zavřít Bodový inspektor (lze také odpojit tlačítkem `↗ Odpojit okno` na 2. monitor).

---

## Architektura řešení (`MeteoBarbucha.sln`)

- `src/MeteoBarbucha.Core` — čistá .NET 10 knihovna (modely, geodata ČR/ORP/Evropa, fyzikální moduly, infrastruktura, nastavení `settings.v2.json` s nedestruktivním importem v1.5, 16 síťových služeb bez UI závislostí).
- `src/MeteoBarbucha.Rendering` — GPU-akcelerované `SkiaSharp` renderery map, izohyps, praporků větru, meteogramů, nulové izotermy, Skew-T termodiagramů, radaru, družic a SIVS výstrah.
- `src/MeteoBarbucha.Desktop` — Avalonia UI 11 desktopová aplikace (MVVM přes `CommunityToolkit.Mvvm`).
- `tests/MeteoBarbucha.Tests` — xUnit unit testy + živé ověřovací testy proti reálným serverům.

---

## Sestavení, ověření a distribuce

### Linux / Windows (`.NET 10 SDK`)
```bash
./build.sh               # sestavení Release (0 chyb, 0 varování)
./verify.sh              # kompletní build + statické kontroly + unit a živé testy
./build.sh --publish-win # vytvoří dist/MeteoBarbucha.exe + dist/MeteoBarbucha-win-x64-portable.zip + SHA256SUMS.txt
./build.sh --run         # spuštění desktopové aplikace
```

### Dva distribuční balíčky pro Windows (CI na `windows-latest`)
- `MeteoBarbucha.exe` — jeden samostatný přenosný soubor (self-contained `.NET 10`, bez nutnosti instalace).
- `MeteoBarbucha-win-x64-portable.zip` — přenosná složka bez rozbalování do `%TEMP%` (vhodné pro přísné firemní stanice s AppLockerem v ČHMÚ).
- Veškerá síťová komunikace používá přísně **TLS 1.2+**, aktualizace probíhají přes HTTPS s kryptografickou kontrolou **SHA-256** (`SHA256SUMS.txt`).

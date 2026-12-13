# MeteoBarbucha ČR

Přenositelná desktopová aplikace pro Windows (C# 5 / .NET Framework 4.7.2, WinForms) určená k operativnímu stahování, porovnávání a vizualizaci numerických předpovědních modelů a živých měření stanic ČHMÚ pro všech **14 krajů** a **206 ORP** České republiky.

---

## Hlavní funkce

### 1. Multi-modelová analýza (16 otevřených modelů zdarma)
- **Lokální modely ČR a okolních států (Hi-Res / předvolba `Okolní státy`):**
  - **ČHMÚ:** `ALADIN CZ` (1 km), `ALADIN Stř. Evropa (2 km)` (LACE)
  - **GeoSphere Austria:** `C-LAEF Rakousko (1 km)`
  - **DWD (Německo):** `ICON-D2 (2.2 km)`, `ICON-D2 RUC`, `ICON-EU`
  - **Další evropské:** `HARMONIE-AROME Evropa` (KNMI), `ARPEGE Europe` (Météo-France)
- **Globální modely a alternativní zdroje:**
  - `ECMWF IFS 0.25°`, `GFS Global` (NOAA), `GEM Global` (CMC), `UKMO Seamless` (Met Office), `JMA Seamless` (JMA)
  - **IMGW-PIB (Polsko, v `Alternativních zdrojích`):** `IMGW COSMO (7 km)` — přímý streamovací GRIB1 dekodér v čistém C# (jednoprůchodové dekódování všech 8 přízemních polí s okamžitým mazáním surového GRIB1 souboru; výchozí krok `6 h`, volitelně `1 h`)
  - `MET Norway (YR.no / ECMWF)`, `Bright Sky (DWD Open Data)`
- **Volitelná podpora Meteologix / Kachelmannwetter API (`X-API-Key`):**
  - Možnost připojit modely Meteologix ECMWF, Europe Swiss 4×4 a Europe Swiss Nowcast HD (klíče jsou ukládány zašifrovaně přes Windows DPAPI).

### 2. 19 meteorologických prvků, evropská synoptika a 3 režimy časových oken
- **Parametry:**
  - Celkové srážky (`mm`), Sníh / Sněžení (`cm`)
  - Teplota 2 m — Maximum a Minimum (`°C`), Teplota v 850 hPa (`°C`), Rosný bod 2 m (`°C`)
  - Oblačnost (`%`), **Sluneční svit (`%`)** vůči přesné 1minutové astronomické délce dne
  - Nárazy a rychlost větru v 10 m (přepínatelné **`m/s` / `km/h`** + meteorologické praporky větru)
  - CAPE (`J/kg`), Výška nulové izotermy (`m n. m.`)
  - **UTCI** — Max. tepelná a Min. chladová zátěž (`°C`)
  - **Zimní a silniční jevy** (index `0–5`: déšť, déšť se sněhem, sněžení, náledí/namrzání, mrznoucí déšť/ledovka)
  - **Significant Weather** (WMO)
  - **Výšková analýza — Evropa (`850 / 700 / 500 hPa`)** — konformní Web Mercator mapa Evropy s hladkými bikubickými izohypsami, praporky větru, centry `H`/`L` a porovnáním více modelů vedle sebe
  - **Synoptická analýza a Synoptická předpověď — Evropa** — živé frontální mapy **ČHMÚ, DWD, UK Met Office, KNMI a Met Éireann** vedle sebe + **6 živých oficiálních textových synoptických rozborů** (ČHMÚ, DWD Kurzfrist/Mittelfrist, KNMI Guidance, UKMO, Met Éireann)
  - **Přehled předpovědi (6 parametrů najednou)** — samostatná záložka s tabulkou 14 krajů i 6mapovým Multi-view pro `Tmin, Tmax, Srážky, Sníh, Vítr, Převládající počasí`
- **Režimy období:**
  - **Po dnech** (`1–7 dní`)
  - **Vlastní úsek v hodinách** (`Od – Do`)
  - **`Předpovědi`** — operativní směnové a silniční předvolby s konkrétním dnem a datem a nočně-směnovým předpůlnočním posunem `[+1d]` pro **Ranní** a **Silnice — Noční**.
- **Agregace nad 14 kraji a 206 ORP:** `Minimum`, `Průměr`, `Maximum` ze sítě ČR nebo `Krajské město (1 bod)`.

### 3. Mapy ČR, ansámblové statistiky, stanice ČHMÚ, Nulová izoterma a více-modelové sondáže
- **Přesné mapy ČR s vektorovým podrobováním při přiblížení:** Reálné hranice ČR, 14 krajů a 206 ORP, plynulé přehrávání časové osy (`0.5× / 1× / 2×`), zobrazení **59 okresních měst** (od `1,35×`), ostrých hranic ORP (od `1,6×`) a **134 dalších měst ORP** (od `2,25×`), režim **Multi-view**, **Detail** i synchronizovaná záložka **Výběr oblast**.
- **Ansámbl a porovnání běhů:** Automatické souhrnné mapy (`Medián`, `P10`, `P90`, `Průměr`, `Extrém`, `Rozptyl`, `Shoda modelů` dle prahů výstrah ČHMÚ), štítek běhu `[DD.MM. HHZ]` přímo u názvu modelu a přepínání režimů **`Δ Odchylka od ref. modelu`** a **`Δ Změna oproti min. běhu`**.
- **Živá 10minutová měření ČHMÚ OpenData a verifikace modelů:** Zobrazení stanic přímo v mapách s automatickou obnovou (`Auto 10 min`), odchylkou modelu od reality (`Δ`), klikatelným detailem stanice, překryvem měření v meteogramech a automatickými verifikačními řádky **Bias / MAE / RMSE** se zvýrazněním nejpřesnějšího modelu (`★`). Podporuje firemní proxy (třístupňový automatický fallback pro interní síť ČHMÚ).
- **Interaktivní meteogramy, Nulová izoterma (`Tw 0 °C` / `CCL`) a více-modelové termodiagramy:** Přepínání mezi meteogramem a 2D profilem nulové izotermy (`1000–500 hPa`), více-modelový Skew-T / Emagram až pro 8 modelů v jednom grafu s reálnými geopotenciálními výškami (`m n. m.`) a platností až 10 dní.

### 4. Export, vzhled, bezpečnost a aktualizace
- **Export a archivace:** Hromadné ukládání PNG map a CSV tabulek (14 krajů + 206 ORP, UTF-8 s BOM, oddělovač `;` pro český Excel), volitelný automatický časovač (`1 / 3 / 6 / 12 h`).
- **Uživatelské prostředí:** Automatický sezónní motiv (Jaro / Léto / Podzim / Zima s možností zamknutí klasického tmavého vzhledu), živý panel **Data stažených modelů** (časy běhů, rychlost stahování, vynucení aktualizace), integrovaný návod a dialog **Návrh na změnu**.
- **Bezpečnost a aktualizace:** Veškerá síťová komunikace používá čisté **TLS 1.2**. Modul aktualizací ověřuje nová vydání z GitHub Releases přes HTTPS, kontroluje integritu staženého `.exe` pomocí **SHA-256** (`SHA256SUMS.txt`) a ukládá soubor čistě přes dialog bez samomazacích skriptů.

---

## Stažení a spuštění (Portable — Windows)

Aplikace je plně přenositelná jako jediný soubor `MeteoBarbucha.exe` (nevyžaduje instalaci ani externí knihovny).

- **Požadavky:** Windows 10 / 11 (s vestavěným .NET Framework 4.7.2+) a připojení k internetu.
- **Spuštění:** Stáhněte `MeteoBarbucha.exe` (a volitelně `SHA256SUMS.txt`) ze sekce [Releases](https://github.com/tomkvapil/MeteoBarbucha/releases) a spusťte jej.

---

## Sestavení a ověření ze zdrojových kódů

### Windows (`.NET Framework 4.x`, `csc.exe`)
```bat
build.bat
```
Skript využívá standardní systémový kompilátor `csc.exe` (přísná kompatibilita s **C# 5**) bez nutnosti instalovat Visual Studio.

### Linux (Mono `mcs` — kompilace a živé testy)
```bash
sudo apt update && sudo apt install -y mono-devel
./build.sh        # zkompiluje MeteoBarbucha.exe s kontrolou -langversion:5
./verify.sh       # čistý build (0 chyb/varování) + testy na živých datech ČR
```
*(Pro kompletní stažení a dekódování reálného ~154 MB GRIB1 kroku IMGW COSMO použijte `./verify.sh --full-imgw`.)*

### Automatické sestavení na GitHub Actions
Repozitář obsahuje workflow [release-build.yml](.github/workflows/release-build.yml) (čistý Windows build přes `build.bat`, generování `SHA256SUMS.txt` a publikace Release při tagu `v*`) a [codeql.yml](.github/workflows/codeql.yml) pro statickou bezpečnostní analýzu C#.

---

## Zdroje dat a licence

- **Numerické modely:** [Open-Meteo API](https://open-meteo.com/) (ČHMÚ ALADIN, GeoSphere C-LAEF, DWD ICON, KNMI HARMONIE, Météo-France ARPEGE, ECMWF, NOAA GFS aj.), [IMGW-PIB Open Data](https://danepubliczne.imgw.pl/) (COSMO 2k8 GRIB1), [MET Norway](https://api.met.no/), [Bright Sky / DWD](https://brightsky.dev/).
- **Živá měření stanic:** [ČHMÚ OpenData](https://opendata.chmi.cz/) (`meteorology/climate/now/`).
- **Mapové podklady krajů a ORP:** Otevřené vektorové geometrie ČR.
- **Licence:** Viz [LICENSE](LICENSE).

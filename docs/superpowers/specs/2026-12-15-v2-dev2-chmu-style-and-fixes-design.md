# MeteoBarbucha ČR `2.0.0-dev.2` — Návrh úprav (jednotný styl ČHMÚ, opravy vláken a družic)

**Datum:** 2026-12-15  
**Větev:** `dev` (`2.0.0-dev.1` → `2.0.0-dev.2`)  
**Schválený rozsah (9 bodů):**

1. **Záhlaví okna:** Odstranit „Kokpit prognostika ČHMÚ“ z titulku `MainWindow.axaml` → čisté `MeteoBarbucha ČR 2.0`.
2. **Jednotný čistý mapový vzor ve stylu ČHMÚ (Mapy ČR):**
   - Odstranit přepínač `ČÚZK Šedá / ČÚZK ZTM / Ortofoto` a dlaždicový podklad ČÚZK.
   - 100% vektorový kartografický podklad ve stylu provozních map ČHMÚ: jemný neutrální podklad okolních států (`#E6EBF0`), čistá světlá plocha ČR (`#F8FAFC`), jemné modré hlavní řeky ČR (Labe, Vltava, Morava, Odra, Dyje, Ohře, Berounka, Sázava), ostré kontrastní hranice sousedních států (oříznuté mimo polygon ČR, bez dvojité hranice), výrazná státní hranice ČR (`#0F172A`), ostré hranice 14 krajů (`#1E293B`), při přiblížení 206 ORP (`>= 1,6×`) a postupné odkrývání 59 okresních (`>= 1,35×`) + 134 ORP (`>= 2,25×`) měst.
   - Při zachování výkonového SLA `< 20 ms / snímek` (cíl `< 10 ms` na CPU).
3. **Zjednodušení pohledů v Mapách ČR:** Odebrat záložky **Detail** a **Oblast** z `CzechMapsView` / `CzechMapsViewModel`, ponechat pouze **Multi-view**, **Kraje (14)** a **ORP (206)**.
4. **Synchronizovaný zoom a posun v Multi-view:** Přidat `ViewTransformChanged` + `SetViewTransform` do `SkiaViewportControl` (normalizované vůči rozměru viewportu) a v reálném čase synchronizovat zoom, posun i dvojklik-reset mezi všemi kartami v Multi-view (i v 6-mapovém Přehledu směny).
5. **Automatická aktualizace Map ČR při změně parametru + oprava vláknové bezpečnosti:**
   - Odstranit `.ConfigureAwait(false)` ze všech ViewModelů v `MeteoBarbucha.Desktop` (ponechat pouze v `MeteoBarbucha.Core`), aby dokončení `AsyncRelayCommand` a úpravy `ObservableCollection` / `[ObservableProperty]` vždy probíhaly na UI vlákně Avalonie 11.
   - Změna parametru v `CzechFilterDrawerView` automaticky spustí zrušitelný `RefreshAsync` přes `MainWindowViewModel`.
6. **Oprava konektoru stanic ČHMÚ:**
   - Marshalovat `AppLogger.LogEntryWritten`, `Stations`, `VerificationLeaderboard` a `LogLines` v `StationsDiagnosticsViewModel` bezpečně na `Dispatcher.UIThread`.
   - V `ChmiOpenDataService.LoadRepresentativeStationsAsync` vybírat **nejnovější** soubor `meta1-YYYYMMDD.json` z výpisu (ne první nalezený).
7. **Termodiagram — dva režimy (`Skew-T` | `Emagram`):**
   - Obnovit přepínač režimu mezi skloněnými izotermami (**Skew-T log-P**) a rovnými svislými izotermami (**Emagram**) v `ThermodiagramSkiaRenderer`, `PointInspectorViewModel` a `PointInspectorView` (platí pro plovoucí inspektor, odpojené okno i Režim 5).
8. **Sjednocení map napříč celou aplikací:**
   - Tentýž čistý vektorový styl ČHMÚ použít jednotně v Režimu 1 (*Mapy ČR*), Režimu 2 (*Přehled směny 6×*), Režimu 7 (*Radar — Detail ČR ČHMÚ CZRAD i Střední Evropa RainViewer*, bez rasterových dlaždic ČÚZK/ArcGIS) a Režimu 9 (*Výstrahy SIVS & Hydro*).
9. **Družice ČHMÚ — červená hranice ČR:**
   - Nakalibrovat projekci pro domény ČHMÚ (`cz`, `ce`, `eu`) proti živým denním `vis-ir` snímkům (`1160 × 800`), doplnit volbu `ce` do `SatelliteView` a vykreslovat jemné bílé hranice/pobřeží + **výraznou červenou hranici ČR** stejně jako v EUMETSATu.

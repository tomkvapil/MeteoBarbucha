# MeteoBarbucha 2.0 — Design Specifikace (C# .NET 10 + Avalonia UI)

**Datum:** 2026-12-13  
**Větev:** `dev`  
**Cílový uživatel:** Prognostici předpovědního oddělení ČHMÚ (denní i noční směny, často na více monitorech, interní firemní síť s proxy a omezenými právy na Windows 10/11 bez možnosti instalace).

---

## 1. Záměr a hlavní problém, který řešíme

Současná verze `v1.5.0` (WinForms / `.NET Framework 4.7.2`) obsahuje 38 ověřených modulů (27 092 řádků kódu) s bohatou meteorologickou funkcionalitou, ale po postupném rozšiřování trpí architektonickým a UX „rozkolem“:
- **Rozkol parametrů vs. záložek:** Položky jako *Synoptická analýza*, *Synoptická předpověď*, *Výšková analýza Evropy* a *Přehled 6 parametrů* existují souběžně v levém výběru `Parametr předpovědi` i jako samostatné záložky vpravo. Levý panel zobrazuje české modely a česká období i ve chvíli, kdy prognostik pracuje se synoptickými mapami Evropy.
- **Vizuální přehlcení a rychlost na směně:** 8 plochých WinForms záložek, pevné GDI+ vykreslování, horší čitelnost na HiDPI/4K monitorech a chybějící plnohodnotný tmavý kokpit vhodný pro noční směny.

**Cíl verze 2.0 na větvi `dev`:**
Vytvořit **maximálně přehledné, rychlé a funkční profesionální rozhraní pro prognostiky ČHMÚ** na moderním **C# (.NET 10) + Avalonia UI + SkiaSharp**, které:
1. **Zcela odstraní rozkol** mezi parametry předpovědi a samostatnými pohledy pomocí 6 čistých kontextových pracovních režimů.
2. **Zachová 100 % všech funkcí z `v1.5.0`** díky přímému převzetí a čistému oddělení stávajícího C# datového, síťového a fyzikálního jádra.
3. **Zrychlí každodenní práci na směně** — klávesové zkratky (`1–6`, `F5`, `Space`, `←/→`, `Ctrl+B`, `T`), sbalitelný levý panel, tmavý noční kokpit i čistý denní režim, 60fps vektorový zoom (Skia) a možnost odpojit bodový inspektor (Meteogram / Nulová izoterma / Termodiagram) na druhý monitor.

---

## 2. Cíle, Necíle a Anticíle

### Cíle
- **100% parita funkcí s `v1.5.0`:** všech 16 modelů (Hi-Res, Okolní, Globální, Alternativní včetně IMGW COSMO GRIB1), 16 českých parametrů, 14 krajů + 206 ORP, směnové předvolby ČHMÚ (včetně `+1d` výhradně pro *Ranní* a *Silnice — Noční*, nikoli *Silnice — Ranní*), ČHMÚ OpenData stanice s 3-stupňovým proxy fallbackem a živou verifikací Bias/MAE/RMSE, detailní vektorové okresní/ORP vrstvy při přiblížení, Přehled 6 parametrů, Výšková analýza Evropy (850/700/500 hPa, 1–5 modelů vedle sebe, Web Mercator + Natural Earth 1:50m), Synoptika Evropy (5 služeb + 6 živých textových bulletinů), Meteogram + Nulová izoterma (`T=0°C`, `Tw=0°C`, `CCL`) + více-modelový Termodiagram (až 8 modelů, 10 dní), Sluneční svit (1min integrace), UTCI, Zima na silnicích, CSV/PNG export, HTTPS+SHA-256 aktualizace.
- **Jednoznačná informační architektura:** Každá funkce má právě jedno přirozené místo a každý pracovní režim ukazuje pouze ovládací prvky, které mu skutečně patří.
- **Nativní běh na Linuxu i Windows:** Na vývojovém Ubuntu běží 1:1 nativní Avalonia okno (bez Mono WinForms kompromisů); pro Windows se vydává jediný přenosný soubor `MeteoBarbucha.exe` bez nutnosti instalace.

### Necíle
- Žádný webový server / Electron / prohlížečové jádro (čistá nativní desktopová aplikace s nízkou spotřebou RAM a nulovým rizikem bezpečnostních omezení v interní síti ČHMÚ).
- Žádné změny na stabilní větvi `main` (`v1.5.0` zůstává nedotčená jako LTS záloha); veškerý vývoj probíhá výhradně na větvi `dev`.
- Žádné zásahy do obchodní/fyzikální logiky mimo nezbytnou migraci z `System.Drawing` na `SkiaSharp` a sjednocení čisté diagnostiky síťových chyb (včetně `InnerException`).

### Anticíle (co by znamenalo selhání)
- Ztráta jakékoliv funkce nebo numerické přesnosti oproti `v1.5.0` (např. porušení `cs-CZ` desetinných čárek, posun hodinového intervalu `[start, end)`, rozbití ČHMÚ proxy nebo IMGW GRIB1).
- Opětovné smíchání synoptiky / evropské výškové analýzy do seznamu parametrů českých map.
- Vyžadování instalace `.NET Runtime` nebo administrátorských práv na počítačích v ČHMÚ.
- Návrat antivirových spouštěčů (žádné `.bat` droppery, žádné TLS 1.0/1.1).

---

## 3. Technické omezení a zvolený přístup

### Zvažované přístupy
1. **C# (.NET 10) + Avalonia UI + SkiaSharp *(zvoleno uživatelem)*** — 100% znovupoužití 24+ C# datových/fyzikálních modulů, GPU vykreslování Skia, dokonalé HiDPI, nativní Linux + Windows single-file `.exe` (`~45–55 MB`, self-contained, bez instalace).
2. **C# WinForms (`.NET Framework 4.7.2`) redesign** — zachoval by `~1,2 MB` binárku, ale zůstal by uvězněný v limitech GDI+, horším HiDPI a retro vzhledu na Linuxu.
3. **Nativní Rust (`egui`/`Slint`)** — malá nativní binárka (`~10–15 MB`), ale vyžadoval by přepis všech 27 000 řádků C# (vč. GRIB1 a Windows NTLM/SSPI proxy pro ČHMÚ) s vysokým rizikem regresí.

### Klíčová technická omezení
- **Toolchain (Linux vývoj):** `dotnet-sdk-10.0` (dostupný přímo v repozitáři Ubuntu 26.04 LTS).
- **Windows distribuce (oba formáty pro 100% průchodnost v ČHMÚ — náš návrh):**
  - `.NET 10` + Avalonia + SkiaSharp v režimu `PublishSingleFile` rozbaluje nativní DLL (`coreclr.dll`, `libSkiaSharp.dll`) do `%TEMP%\.net\...`, což některé přísné firemní politiky (AppLocker/WDAC) mohou blokovat.
  - Proto GitHub Actions (`windows-latest`) sestaví **oba přenosné balíky** + společný `SHA256SUMS.txt`:
    1. **`MeteoBarbucha.exe`** (self-contained single-file, 1 soubor bez instalace — ideální pro domácí i běžná Windows PC),
    2. **`MeteoBarbucha-win-x64-portable.zip`** (přenosná složka se soubory vedle sebe — **nulové rozbalování do `%TEMP%`**, jistota pro přísně zabezpečené stanice v ČHMÚ).
- **Konfigurace & koexistence s `v1.5.0` (náš návrh):**
  - Verze `2.0` používá samostatný `settings.v2.json` s **pojmenovanými řetězcovými klíči** (nikoli pozičním `ParamIndex`) a jednorázovým nedestruktivním importem ze starého `settings.json`, takže `v1.5.0` (LTS na `main`) a `v2.0` (`dev`) mohou běžet vedle sebe bez vzájemného přepisování nastavení.
  - **Ukládání API klíčů napříč OS:** Na Windows zůstává nativní **DPAPI** (`System.Security.Cryptography.ProtectedData`), na Linuxu lokální soubor v adresáři uživatele s právy `0600` (bez křehké závislosti na `libsecret`/D-Bus).
- **Aktualizační kanál (`UpdateService` — náš návrh):**
  - Během testování na větvi `dev` (případné prerelease `v2.0.0-beta.*`) zůstávají uživatelé `v1.5.0` nerušeni (GitHub `releases/latest` prerelease ignoruje až do ostrého přechodu na `v2.0.0`).
  - Na Windows `UpdateDialog` stahuje a ověřuje přes SHA-256 (`MeteoBarbucha.exe` nebo přenosný `.zip` podle toho, jak je aplikace spuštěna); na Linuxu ověřuje verzi a otevírá GitHub Releases v prohlížeči.
- **Síť & bezpečnost:** Striktně **TLS 1.2+**, zachování 3-stupňového ČHMÚ proxy fallbacku (`DefaultNetworkCredentials` → proxy zjištěná z `api.open-meteo.com` → přímé spojení), bezpečný `UpdateService` s HTTPS + SHA-256 + `SaveFileDialog`, detailní zobrazení `InnerException` při síťových chybách.
- **Jazyk UI & formátování:** Plně české rozhraní, `cs-CZ` desetinné čárky všude v UI, `InvariantCulture` pro URL/API/GRIB, striktně `"0.0"` (nikdy `"0.1"`), polootevřený časový interval `[start, end)`.
- **Živý verifikační skript (`verify.sh`):** Převést na `dotnet build` (0 chyb, 0 varování) + `dotnet test` (unit testy fyziky, časových předvoleb, GRIB1, slunečního svitu) + živý smoke-test proti Open-Meteo, ČHMÚ OpenData, IMGW a 5 synoptickým službám na reálných souřadnicích ČR.

---

## 4. Informační architektura — „Kokpit prognostika ČHMÚ“

Nové rozhraní kompletně ruší dosavadní konflikt mezi levým seznamem parametrů a 8 nesourodými záložkami. Struktura okna má **4 čisté zóny**:

1. **Úzký levý navigační pruh (`64 px`, klávesy `1–6`):** Přepíná **6 jasně oddělených pracovních režimů**. Dole pevné systémové ikony: přepínač motivu (`T`: Tmavý noční kokpit / Světlý denní), `Nastavení`, `Nápověda`, `Aktualizace`, `Zpětná vazba`.
2. **Čistá horní lišta (`46 px`) + samostatný segmentový přepínač pohledů (`40 px`):**
   - Horní lišta obsahuje výhradně tlačítko sbalení filtrů (`☰ Filtry`, `Ctrl+B`), jasný název aktivního režimu, stav ČHMÚ stanic a tlačítko `↻ Načíst (F5)` — **žádné namačkané barevné štítky ani vodorovný posuvník**.
   - Přímo nad pracovním plátnem je samostatná vzdušná podlišta s **čistým segmentovým přepínačem** (`Multi-view | Detail | Oblast | Kraje (14) | ORP (206)`) vlevo a čitelným oranžovým štítkem aktivního termínu směny (`📅 Směna: Ranní • po 14.12. (zítra +1 den)`) + krokováním zoomu (`− / 1,00× / +`) vpravo, bez jakýchkoli vodorovných scrollbarů.
3. **Kontextový sbalitelný levý panel (`270 px`, pouze tam, kde dává smysl):**
   - V režimu **Mapy ČR** zobrazuje 3 čisté sekce:
     1. *Parametr ČR* (pouze 16 českých grid parametrů v kategoriích),
     2. *Plné časové období (3-režimový přepínač + klouzavé okno)* — žádná omezení oproti v1.5.0:
        - **`Předpovědi` (všech 10 skupin ČHMÚ z `ForecastPeriodPresets.cs`)**: *Ranní* (`+1d`), *Odpolední*, *Střednědobá*, *Večerní*, *Ikonky*, *Silnice — Večerní*, *Silnice — Noční* (`+1d`), *Silnice — Ranní* (vždy dnešní den), *Silnice — Odpolední*, *Silnice — Střednědobé*,
        - **`Dny (1–7)`**: `1 den (24 h)`, `2 dny (48 h)`, `3 dny (72 h)`, `5 dní (120 h)`, `7 dní (168 h)`,
        - **`Vlastní čas`**: přesný výběr **`Od` (datum + hodina)** a **`Do` (polootevřený konec `[start, end)`)** + rychlé předvolby délky (`+6 h`, `+12 h`, `+24 h`, `+48 h`),
        - **`Klouzavé okno / agregace` (všech 6 režimů)**: *Celé období (souhrn)*, *Max. 1h*, *3h*, *6h*, *12h*, *24h* (přes reálná časová razítka `TimeSteps`, funguje i na řídkých 3h/6h řadách IMGW/ECMWF).
     3. *Modely ČR* (rychlé pilulky `Hi-Res` / `Okolní` / `Globální` / `Alternativní` vč. `IMGW COSMO`, štítky běhů `[06Z]`, režim porovnání `Hodnoty / Rozdíl / Trend běhů`, přepínač stanic ČHMÚ).
   - V režimu **Přehled směny** má naprosto stejný plný 3-režimový výběr časového období (`Předpovědi` všech 10 skupin | `Dny 1–7` | `Vlastní Od–Do`) + výběr zdroje (`Ansámbl medián` vs. konkrétní model).
   - V režimech **Výšková Evropa**, **Synoptika**, **Sondáže** a **Stanice & Diagnostika** se levý panel **automaticky skryje**, takže mapy a grafy dostanou **100 % šířky monitoru**!
4. **Hlavní pracovní plátno + jednotná spodní lišta časové osy (`40 px`):**
   - Plátno renderuje GPU-akcelerované mapy/grafy přes `SkiaSharp` nebo čisté datové tabulky.
   - Spodní lišta (v režimech s časem) zobrazuje `◀` `▶ Přehrát` `▶`, posuvník času, přesný rozsah platnosti (`Data: po 14.12. 06:00 – 22:00 (16 h)`) a vpravo živý odečet pod kurzorem + stav ČHMÚ stanic.

### Mapa 6 pracovních režimů (100% pokrytí v1.5.0 bez duplicit)

| # | Režim (zkratka) | Co obsahuje | Kontextové pohledy / ovládání |
|---|---|---|---|
| **1** | **Mapy ČR** (`1`) | Všech 16 českých parametrů (Srážky, Sníh, Tmax, Tmin, T850, Rosný bod, Oblačnost, Sluneční svit, Vítr, Nárazy, CAPE, Nulová izoterma, UTCI Max/Min, Zimní silnice, Významné počasí). **Bez Synoptiky a bez Výškové Evropy.** | Segmentový přepínač nad plátnem: `Multi-view` \| `Detail mapy` \| `Výběr oblast` \| `Tabulka krajů (14)` \| `Tabulka ORP (206)`. Klik do mapy otevírá **Bodový inspektor**. |
| **2** | **Přehled směny** (`2`) | 6 klíčových parametrů najednou (`Tmin`, `Tmax`, `Srážky`, `Sníh`, `Vítr + nárazy + směr`, `Převládající počasí`) jedním dávkovým dotazem. | Přepínač `Tabulka 14 krajů` \| `Multi-view 6 map`, volba `Ansámbl (Medián)` nebo konkrétní model `[06Z]`, `Export CSV`, klik na mapu → detail. |
| **3** | **Výšková Evropa** (`3`) | Geopotenciál, teplota, RH a vítr pro `850 / 700 / 500 hPa` nad celou Evropou (konformní Web Mercator `35°N–62°N, 20°W–40°E`, Natural Earth 1:50m, bikubická Catmull-Rom + hladké kontury). | Horní lišta jen s 5 evropskými modely (`ECMWF`, `GFS`, `ICON-EU`, `GEM`, `ARPEGE`). 1 model = 3 velké mapy pod sebou; 2+ modely = srovnávací matice vedle sebe. Klik → zoomovatelný detail. |
| **4** | **Synoptika** (`4`) | **Jediné místo pro synoptické mapy a texty.** Žádný rozkol s levým výběrem parametrů. | Horní lišta: `Analýza` \| `Předpověď`, 5 pilulek služeb (**ČHMÚ**, **DWD**, **UK Met Office**, **KNMI**, **Met Éireann**), tlačítko `📄 Textová synoptika` pro pravý panel se 6 živými bulletiny (vč. Kopírovat), synchronizovaná UTC/CET osa, plynulý zoom & PNG export. |
| **5** | **Sondáže & Profily** (`5`) | Přímý přístup k vertikálním a bodovým profilům bez nutnosti nejdřív stahovat mapu ČR (synchronizováno i s posledním klikem z mapy). **Samostatný 1-bodový dotaz pro Meteogram (náš návrh):** pokud ještě neproběhlo stažení map ČR, záložka `Meteogram` v Režimu 5 si sama rychle stáhne jen tento 1 vybraný bod (podle aktuálně zvoleného parametru/modelů/období z Režimu 1 s kompaktním inline přepínačem parametru přímo v liště). | Výběr stanice ČHMÚ / města / souřadnic + záložky: `📈 Meteogram (ansámbl + ČHMÚ)` \| `❄ Nulová izoterma (1000–500 hPa, Tw0, CCL)` \| `🌡️ Termodiagram (až 8 modelů, 10 dní)`. Tlačítko `↗ Otevřít v samostatném okně` pro 2. monitor. |
| **6** | **Stanice & Diagnostika** (`6`) | Živý přehled stanic ČHMÚ, kvalita sítě/proxy a provozní log. | Karta stavu sítě (`LastTransportUsed`, latence, případná přesná `InnerException`), tabulka živé verifikace modelů (`Bias / MAE / RMSE / ★`), seznam stanic ČHMÚ s detailem a filtrovatelný log průběhu. |

### Bodový inspektor po kliknutí do mapy ČR (prostorné plovoucí / odpojitelné okno)
Kliknutí na libovolný bod na mapě ČR **nesmršťuje** mřížku map úzkým bočním panelem — místo toho otevře **prostorné čisté plovoucí okno (`~960×640 px`, zavření `Esc` nebo klikem mimo)** s tlačítkem **`↗ Otevřít na 2. monitoru`** (odpojení do plnohodnotného samostatného okna pro více-monitorové pracoviště ČHMÚ). Obsahuje čistý segmentový přepínač **3 plnohodnotných vědeckých grafů na celé šířce okna**:
1. `📈 Meteogram (ansámbl + ČHMÚ)` — dvoupanelový graf (nahoře křivky modelů s běhy + stínované rozpětí ansámblu + body živého měření nejbližší stanice ČHMÚ + linie `0 °C`; dole sloupcový graf hodinových srážek v mm, půlnoční děliče dní, české desetinné čárky `cs-CZ`).
2. `❄ Nulová izoterma (1000–500 hPa | Tw0 | CCL)` — plný 2D vertikálně-časový řez s plynulým teplotním stínováním (teplá vrstva `> 0 °C` vs. mráz `≤ 0 °C` včetně zvýraznění vyvýšených teplých vrstev/inverzí při riziku ledovky), ostré kontury `T = 0 °C`, `Tw = 0 °C` a `CCL`/`Tc`, osy tlak (`hPa`) vlevo a skutečná geopotenciální nadmořská výška (`m n. m.`) vpravo.
3. `🌡️ Termodiagram (více modelů + živá radiosonda)` — široký Skew-T diagram (skloněné izotermy s vyznačenou `0 °C`, suché adiabaty, izobary `1000–200 hPa` vlevo, reálné výšky `m n. m.` vpravo, až 8 barevně odlišených modelů `T`/`Td` na až 10 dní + černá/bílá křivka **živé radiosondáže ČHMÚ** Praha-Libuš / Prostějov) + přehledná srovnávací tabulka `T850 | T500 | 0 °C | LCL | CCL | Tw0 | CAPE` vpravo.

### Vizuální styl („Tmavý noční kokpit“ & „Světlý denní“)
- **Vizuální styl map (oficiální topografický podklad ČÚZK + realistická kartografie):**
  - **Oficiální mapové dlaždice ČÚZK (živě ověřeno HTTP 200, zdarma bez API klíče):**
    - `https://ags.cuzk.gov.cz/arcgis1/rest/services/ZTM_WM/MapServer/tile/{z}/{y}/{x}` (**Základní topografická mapa ČR — Web Mercator**, automaticky přechází od přehledové mapy až po detailní `ZTM250 / ZTM100 / ZTM50` s řekami, silnicemi, lesy, pohořími a všemi městy i obcemi při přiblížení!),
    - `ORTOFOTO_WM` (volitelné letecké ortofoto ČÚZK),
    - lokální disková mezipaměť dlaždic (`%APPDATA%/MeteoBarbucha/tiles_cuzk`, dlouhé TTL 30 dní + offline vektorový fallback `CzechGeoData.cs` při výpadku sítě).
  - **Přepínač podkladu přímo nad mapou:** **`ČÚZK Šedá`** *(výchozí — jemně desaturovaná ZTM pro maximální kontrast meteorologických polí s plně čitelným terénem a městy)* | **`ČÚZK ZTM (barevná)`** | **`ČÚZK Ortofoto`**.
  - **Poloprůhledná (`multiply`/alfa) meteorologická vrstva** nad podkladem ČÚZK, aby pod srážkami či teplotami zůstaly ostré řeky, pohoří a sídla.
  - **Okolní státy v záběru:** Z `EuropeGeoData.cs` (Natural Earth 1:50m) jsou mimo obrys ČR na čistém světlém podkladu vykresleny hranice a popisky **Německa, Polska, Slovenska a Rakouska** + blízká příhraniční města (*Drážďany, Vídeň, Bratislava, Vratislav, Linec*).
  - **Progresivní vektorové podrobování při zoomu:** kromě nativního detailu dlaždic ČÚZK se zobrazují hranice krajů, při `≥ 1,6×` vektorové hranice **206 ORP** a vrstva živých stanic ČHMÚ s naměřenými hodnotami.

### Návrh nových operativních modulů do levé lišty (vše živě ověřeno bez API klíče)
1. **📶 Radar — Střední Evropa + Detail ČR (`7`)**:
   - **Celá Střední Evropa (CZ + DE + PL + SK + AT + HU + CH + IT + FR):** živé Web Mercator dlaždice **RainViewer API** (`api.rainviewer.com/public/weather-maps.json`, 13 časových kroků po 10 min) s hranicemi `Natural Earth 1:50m` a červeně zvýrazněnou ČR.
   - **Detail ČR & Nowcasting (ČHMÚ `CZRAD`):** živé 5minutové snímky `opendata.chmi.cz/meteorology/weather/radar/composite/` (`MaxZ`, `PseudoCAPPI 2 km`, `EchoTop`, **`MERGE 1h`** a **`Nowcasting`** `fct_maxz`/`fct_pseudocappi2km`) přímo nad podkladem ČÚZK.
2. **🛰️ Družice — Celá Evropa (`EUMETSAT MTG-I1 & MSG`) + ČHMÚ (`8`)**:
   - **Celá Evropa (`35°N–62°N, 20°W–40°E`, přesná projekce `EPSG:3857` s hranicemi států a ČR!):** oficiální veřejný **EUMETSAT EUMETView WMS** (`view.eumetsat.int/geoserver/wms`, zdarma bez klíče, živě ověřeno HTTP 200): **`mtg_fd:rgb_geocolour`** (nová generace Meteosat-12 MTG-I1!), **`msg_fes:rgb_airmass`** (Airmass RGB), **`msg_fes:rgb_microphysics`** (24h/Night Microphysics), **`msg_fes:ir108`** (IR 10,8 µm) a **`msg_fes:rgb_natural`** + záložní **DWD GeoServer WMS** (`maps.dwd.de`).
   - **ČHMÚ OpenData (`opendata.chmi.cz/meteorology/weather/satellite/geo/`):** všech 7 živých kanálů (`24M`, `night-M`, `airmass`, `ir108BT`, `ir108`, `wv062`, `vis-ir` za dne) v doménách `_cz`, `_ce`, `_eu` (`1160×800`, 15 min) pro srovnání detailu ČR a noční detekci mlh/nízké oblačnosti.
3. **⚠️ Výstrahy ČHMÚ (SIVS — 206 ORP) & Hydrologie (SPA 1–3) (`9`)** (`alerts/cap/` + `hydrology/now/data/`): živá mapa platných výstrah po ORP nad ČÚZK + přehled hlásných profilů se stupni povodňové aktivity.
4. **🎈 Živé Radiosondáže ČHMÚ v Termodiagramu** (`radiosounding/Praha/`, `Prostejov/` + `wind_profiles/`): vykreslení skutečného naměřeného profilu sondáže přímo přes předpovědní křivky numerických modelů (`ALADIN`, `ICON-D2`, `ECMWF`).
- **Tmavý noční kokpit (výchozí pro rám aplikace):** hluboká břidlice (`#0B1220` pozadí, `#121B2E` karty, `#1E2A42` jemné linky), vysoce čitelný text (`#E8EEF8`), meteorologické akcenty (azurová pro aktivní prvky, smaragdová pro nejlepší model / OK stav, jantarová pro výstrahy / `[+1d]` posun). Šetří oči při 12hodinových nočních směnách.
- **Světlý denní režim (přepnutí 1 kliknutím / klávesou `T`):** čisté neutrální pozadí (`#F4F7FB`, bílé karty `#FFFFFF`, ostrý tmavý text `#0F172A`), ideální na přesvětlené pracoviště.
- **Sezónní akcent:** zachován jako volitelný jemný barevný akcent (nebo vypnutý) v Nastavení.
- **Typografie:** moderní bezpatkové písmo (`Inter` / systémové `Segoe UI`), všechna čísla (teploty, srážky, časy, Bias/MAE) v `tabular-nums`, striktně české desetinné čárky.

---

## 5. Architektura kódu (Solution na větvi `dev`)

```text
MeteoBarbucha.sln
├── src/
│   ├── MeteoBarbucha.Core/          # net10.0 — 100% čisté datové, síťové, geo a fyzikální jádro (bez UI)
│   │   ├── Models/                  # Models, RegionInfo, WeatherParameter (čisté ČR + sdílené DTO)
│   │   ├── Geo/                     # Regions, CzechGeoData, OrpCatalog, EuropeGeoData (Natural Earth 1:50m)
│   │   ├── Services/                # WeatherService, AlternativeWeatherProviders, ChmiOpenDataService,
│   │   │                            # ImgwCosmoService, Grib1Decoder, EuropeUpperAirService,
│   │   │                            # SynopticChartsService (+6 textů), ForecastOverviewService,
│   │   │                            # ThermodiagramDataService, UpdateService
│   │   ├── Physics/                 # EnsembleStats (+ČHMÚ verifikace), ZeroIsothermPhysics,
│   │   │                            # SunshineCalculator, WinterRoadCalculator, UtciCalculator,
│   │   │                            # ForecastPeriodPresets
│   │   └── Infrastructure/          # DiskCache, RunHistoryStore, CsvExporter, SettingsManager, AppLogger
│   ├── MeteoBarbucha.Rendering/     # net10.0 + SkiaSharp — GPU/vektorové vykreslování map a grafů
│   │   ├── CzechMapSkiaRenderer.cs  # Mapy ČR + vektorové okresní/ORP vrstvy při zoomu + stanice ČHMÚ
│   │   ├── EuropeUpperAirSkiaRenderer.cs # Web Mercator + Catmull-Rom + StitchSegments + praporky + H/L
│   │   ├── MeteogramSkiaRenderer.cs
│   │   ├── ZeroIsothermSkiaRenderer.cs
│   │   └── ThermodiagramSkiaRenderer.cs
│   └── MeteoBarbucha.Desktop/       # net10.0 + Avalonia 11 + CommunityToolkit.Mvvm
│       ├── Controls/                # SkiaViewportControl (60fps pan/zoom/cursor), TimelineBar, etc.
│       ├── Themes/                  # DarkCockpit.axaml, LightDaylight.axaml, SharedStyles.axaml
│       ├── ViewModels/              # MainWindowViewModel + 6 workspace ViewModels + PointInspectorVM
│       └── Views/                   # MainWindow + 6 workspace Views + PointInspector + Dialogy
└── tests/
    └── MeteoBarbucha.Tests/         # xUnit — deterministické testy fyziky/časů + volitelné živé testy
```

### Rozhodnutí ponechaná na implementaci (Builder)
- Přesné verze NuGet balíčků (`Avalonia 11.x`, `SkiaSharp 3.x`, `CommunityToolkit.Mvvm 8.x`, `xUnit`).
- Přesné oddělení a vyčištění typů `PointF`/`Color` z `System.Drawing` na vlastní lehké struktury (`GeoPoint`, `RgbaColor`) v `MeteoBarbucha.Core`.
- Způsob postupného překlopení `dev` větve: na začátku migrace vybudujeme `src/` vedle stávajících souborů tak, aby šlo 1:1 porovnávat výstupy `v1.5.0` a `v2.0`, a po dosažení 100% parity a průchodu `./verify.sh` odebereme staré WinForms zdroje z kořene větve `dev` (`main` nadále drží původní `v1.5.0`).
- Upravený `.github/workflows/release-build.yml` na větvi `dev` tak, aby sestavoval a ověřoval `.NET 10` Avalonia single-file `MeteoBarbucha.exe` pro Windows x64 + `SHA256SUMS.txt`.
- Rozšíření chybových hlášek při selhání sítě o přesnou `InnerException` (např. blokace firewallem / proxy / DNS), aby diagnostika na Windows 11 byla okamžitá.

---

## 6. Fáze realizace (vysokoúrovňový rámec pro plánování)

1. **Základ & Core:** Instalace `dotnet-sdk-10.0`, založení `MeteoBarbucha.sln`, migrace všech 24+ čistých datových/fyzikálních/geo modulů do `MeteoBarbucha.Core`, zelené unit testy + živý test dat.
2. **Aplikační kostra (Avalonia Cockpit Shell):** `MainWindow`, 6-režimový levý navigační rail, kontextová horní lišta, Tmavý/Světlý motiv, klávesové zkratky, `Settings`, `Help`, `UpdateDialog (SHA-256)`, `Feedback`.
3. **Režim 1 (Mapy ČR) + SkiaRenderer:** `CzechMapSkiaRenderer` + `SkiaViewportControl` (60fps zoom s okresními městy/ORP), `Multi-view`, `Detail`, `Výběr oblast`, `Tabulka krajů (14)` s verifikací ČHMÚ, `Tabulka ORP (206)`.
4. **Režim 2 (Přehled směny) + Režim 5 (Bodový inspektor & Sondáže):** 6-parametrový přehled + Skia renderery pro `Meteogram`, `Nulovou izotermu` a `Více-modelový termodiagram` (vč. odpojitelného okna pro 2. monitor).
5. **Režim 3 (Výšková Evropa) + Režim 4 (Synoptika Evropa) + Režim 6 (Stanice & Diagnostika):** `EuropeUpperAirSkiaRenderer` (1–5 modelů vedle sebe), `SynopticChartsView` (5 služeb + 6 živých textů), živý monitoring stanic & log.
6. **Kompletní verifikace & úklid `dev`:** Nový `verify.sh` (build + testy + živá data + vizuální render check), odebrání starých WinForms souborů z kořene `dev`, příprava `release-build.yml` pro single-file Windows `.exe`.

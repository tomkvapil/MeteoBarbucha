---
description: Povinné ověření nových funkcí, parserů a UI změn na reálných datech před dokončením úkolu.
---

# Pravidla ověřování nových funkcí (MeteoBarbucha ČR)

1. **Testování na reálných živých datech (nejen syntetické testy):**
   - Každý nový datový zdroj, API klient nebo binární dekodér (GRIB1, GRIB2, JSON/CSV OpenData) musí být před odevzdáním otestován proti **skutečnému staženému souboru / živé odpovědi serveru**, včetně kontroly reálných souřadnic ČR (Praha, Brno, Ostrava, Karlovy Vary).
   - Nikdy nepovažuj synteticky sestavený testovací vstup za důkaz správné funkce na reálných datech.

2. **Ověření uživatelského rozhraní a životního cyklu zdrojů:**
   - Při úpravách UI karet, grafů, bitmap nebo asynchronního stahování ověř:
     - opakované/souběžné spuštění (`CancellationTokenSource`, async re-entrancy),
     - přepínání všech záložek (`TabControl`) bez pádu na uvolněné GDI+ bitmapy,
     - zobrazení při nemaximalizovaném okně (`1340 px`) a při zvětšeném DPI.

3. **Kompilace a čistý stav před odpovědí:**
   - Každá změna kódu musí projít čistým sestavením s **0 chybami a 0 varováními** (`./verify.sh` na Linuxu přes `build.sh` s `-langversion:5`, resp. `build.bat` / GitHub Actions na Windows).
   - Každý nově přidaný `.cs` soubor musí být zapsán souběžně v `build.bat` i `build.sh`.
   - Dodržuj přísnou kompatibilitu s **C# 5** (`.NET Framework 4.x`, `csc.exe`).

4. **Žádný push ani vydání na GitHub bez výslovného pokynu:**
   - Dokud probíhají úpravy na programu, **nikdy nepushuj na GitHub (`git push`) ani nevydávej nové verze/tagy (GitHub Release)**.
   - Push na GitHub a vydání nové verze prováděj výhradně až ve chvíli, kdy k tomu uživatel dá přímý pokyn.

5. **Soubor `memory.md` zůstává výhradně lokální:**
   - Soubor `memory.md` (pracovní paměť a poznámky ke konverzaci) **nikdy nepřidávej do Gitu (`git add`), necommituj ani nepushuj na GitHub**. Musí zůstat ignorovaný v `.git/info/exclude` (případně `.gitignore`).

6. **Antivirová hygiena a bezpečnost síťového provozu:**
   - Nikdy negeneruj samomazací `.bat` droppery ani skryté procesy (`CreateNoWindow`, `ping 127.0.0.1`, `move /Y`, `del "%~f0"`). Aktualizace musí používat výhradně ověřené HTTPS adresy GitHubu, kontrolu SHA-256 a uživatelský `SaveFileDialog`.
   - Používej pouze **TLS 1.2** (nikdy `SecurityProtocolType.Tls` ani `Tls11`).

7. **Formátování čísel, časové úseky a směnové předvolby ČHMÚ:**
   - Nikdy nepoužívej chybný C# formát `"0.1"` / `:0.1}` (`1` je doslovný znak) — vždy `"0.0"`. V českém UI (grafy, tabulky, tooltipy) používej české desetinné čárky (`cs-CZ`), pro URL/API `InvariantCulture`.
   - Hodinové časové rozsahy `[start, end)` řež jako polootevřený interval (`cleanEnd = exclusiveEnd.AddHours(-1)`), aby sousední úseky neměly `+1 h` přesah.
   - V `ForecastPeriodPresets.cs` platí předpůlnoční posun `+1 den` **výhradně** pro **Ranní** (14:00–23:59) a **Silnice — Noční** (13:00–23:59) — **Silnice — Ranní** zůstávají vždy na aktuálním dni.

8. **Práce v režimu brainstormingu:**
   - Když uživatel požádá o brainstorming/nadiktování seznamu předem, nejprve zapiš všechny body a teprve po potvrzení přejdi k analýze kódu a implementaci.

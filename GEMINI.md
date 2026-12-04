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
   - Každá změna kódu musí projít čistým sestavením (`build.bat`) bez chyb a varování a následným během ověřovacího skriptu nad zkompilovaným `.exe`.
   - Dodržuj přísnou kompatibilitu s **C# 5** (`.NET Framework 4.x`, `csc.exe`).

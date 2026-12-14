#!/usr/bin/env bash
set -euo pipefail

# Ověřovací skript pro MeteoBarbucha ČR 2.0 (.NET 10 + Avalonia UI 11 + SkiaSharp)
# Ověřuje:
#   1) Čisté sestavení celé solution s 0 chybami a 0 varováními
#   2) Statickou kontrolu AV hygieny (žádné .bat droppery, žádný TLS 1.0/1.1, žádný chybný formát "0.1")
#   3) Ochranu soukromého memory.md (nikdy nesmí být v git indexu)
#   4) Konzistenci verzí (version.json == AppVersionInfo.CurrentVersion == Directory.Build.props)
#   5) Kompletní xUnit sadu včetně živých testů (Open-Meteo, ČHMÚ OpenData, ČÚZK, RainViewer,
#      EUMETSAT, Synoptika, SIVS CAP XML, Hydrologie, Radiosondáže, SkiaSharp renderery)

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
cd "$SCRIPT_DIR"

RUN_LIVE=1
for arg in "$@"; do
    case "$arg" in
        --unit-only) RUN_LIVE=0 ;;
        -h|--help)
            echo "Použití: $0 [--unit-only]"
            exit 0
            ;;
        *)
            echo "Neznámý argument: $arg" >&2
            exit 2
            ;;
    esac
done

for tool in dotnet python3 git; do
    if ! command -v "$tool" >/dev/null 2>&1; then
        echo "Chyba: chybí nástroj '$tool'." >&2
        exit 1
    fi
done

TMP_LOG="$(mktemp /tmp/meteobarbucha_v2_build.XXXXXX.log)"
trap 'rm -f "$TMP_LOG"' EXIT

echo "=== 1. Čisté sestavení .NET 10 solution (0 chyb, 0 varování) ==="
if ! dotnet build MeteoBarbucha.sln -c Release --disable-build-servers >"$TMP_LOG" 2>&1; then
    cat "$TMP_LOG" >&2
    exit 1
fi
cat "$TMP_LOG"
if grep -qE "warning CS[0-9]+|warning AVLN[0-9]+" "$TMP_LOG"; then
    echo "CHYBA: Sestavení obsahovalo varování kompilátoru (vyžadováno 0 varování)!" >&2
    exit 1
fi
echo "[OK] Sestavení prošlo s 0 chybami a 0 varováními."

echo "=== 2. Statická kontrola AV hygieny, TLS 1.2+ a formátu desetinných čísel ==="
if grep -rnE --include='*.cs' --include='*.axaml' --exclude-dir=bin --exclude-dir=obj 'CreateNoWindow|ping 127|del "%~f0"|SecurityProtocolType\.Tls11|SecurityProtocolType\.Tls([^123]|$)|SslProtocols\.Tls([^123]|$)|SslProtocols\.Tls11' src/; then
    echo "CHYBA: Nalezen nepovolený řetězec nebo zastaralý TLS protokol v src/!" >&2
    exit 1
fi
if grep -rnE --include='*.cs' --include='*.axaml' --exclude-dir=bin --exclude-dir=obj '"0\.1"|:0\.1\}' src/; then
    echo "CHYBA: Nalezen chybný C# formát '0.1' (místo '0.0') v src/!" >&2
    exit 1
fi
echo "[OK] Žádné dropper vzory, TLS 1.0/1.1 ani chybný formát '0.1'."

echo "=== 3. Kontrola vyloučení lokálních souborů memory.md a GEMINI.md z Gitu ==="
if [ -n "$(git ls-files memory.md GEMINI.md)" ]; then
    echo "CHYBA: Soubory memory.md ani GEMINI.md nesmí být sledovány v Gitu!" >&2
    exit 1
fi
echo "[OK] memory.md i GEMINI.md jsou výhradně lokální (mimo Git)."

echo "=== 4. Kontrola sjednocení verzí ==="
VJSON_VER="$(python3 -c "import json; d=json.load(open('version.json', encoding='utf-8')); print(d['version'])")"
CORE_VER="$(python3 -c "import re; s=open('src/MeteoBarbucha.Core/Models/WeatherModels.cs', encoding='utf-8').read(); print(re.search(r'CurrentVersion\s*=\s*\"([^\"]+)\"', s).group(1))")"
PROPS_VER="$(python3 -c "import re; s=open('Directory.Build.props', encoding='utf-8').read(); print(re.search(r'<Version>([^<]+)</Version>', s).group(1))")"
echo "version.json=$VJSON_VER | Core=$CORE_VER | Directory.Build.props=$PROPS_VER"
if [ "$VJSON_VER" != "$CORE_VER" ] || [ "$VJSON_VER" != "$PROPS_VER" ]; then
    echo "CHYBA: Nesoulad verzí mezi version.json, Core a Directory.Build.props!" >&2
    exit 1
fi
echo "[OK] Všechny verze jsou sjednocené na $VJSON_VER."

echo "=== 5. Spouštím xUnit sadu (unit + živé provozní testy + audit všech 9 sekcí) ==="
if [ "$RUN_LIVE" -eq 1 ]; then
    dotnet test MeteoBarbucha.sln -c Release --no-build --logger "console;verbosity=normal"
else
    dotnet test MeteoBarbucha.sln -c Release --no-build --filter "Category!=Live" --logger "console;verbosity=normal"
fi

echo "=== 6. Výkonový benchmark map (FPS / ms) a konformních projekcí ==="
dotnet test MeteoBarbucha.sln -c Release --no-build --filter "FullyQualifiedName~PerformanceAndSectionAuditTests" --logger "console;verbosity=detailed" | grep -E "\[PERF\]|Úspěšné|Neúspěšné|Celkový počet" || true

echo "=== VŠECHNY KONTROLY METEOBARBUCHA 2.0 ÚSPĚŠNĚ PROŠLY ==="

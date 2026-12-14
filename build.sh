#!/usr/bin/env bash
set -euo pipefail

# Build & optional Windows packaging script for MeteoBarbucha 2.0 (.NET 10 + Avalonia UI 11 + SkiaSharp)

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
cd "$SCRIPT_DIR"

if ! command -v dotnet >/dev/null 2>&1; then
    echo "Chyba: .NET SDK ('dotnet') není nainstalované." >&2
    exit 1
fi

MODE="${1:-build}"

case "$MODE" in
    build)
        echo "Sestavuji MeteoBarbucha 2.0 (Release, .NET 10)..."
        dotnet build MeteoBarbucha.sln -c Release --disable-build-servers
        ;;
    --publish-win|publish-win)
        echo "Publikuji Windows x64 single-file EXE + portable ZIP..."
        rm -rf publish/win-x64-single publish/win-x64-portable dist
        mkdir -p dist

        dotnet publish src/MeteoBarbucha.Desktop/MeteoBarbucha.Desktop.csproj \
            -c Release -r win-x64 --self-contained true \
            -p:PublishSingleFile=true \
            -p:IncludeNativeLibrariesForSelfExtract=true \
            -p:EnableCompressionInSingleFile=true \
            -p:DebugType=none -p:DebugSymbols=false \
            --disable-build-servers \
            -o publish/win-x64-single

        cp -f publish/win-x64-single/MeteoBarbucha.Desktop.exe dist/MeteoBarbucha.exe

        dotnet publish src/MeteoBarbucha.Desktop/MeteoBarbucha.Desktop.csproj \
            -c Release -r win-x64 --self-contained true \
            -p:PublishSingleFile=false \
            -p:DebugType=none -p:DebugSymbols=false \
            --disable-build-servers \
            -o publish/win-x64-portable

        (cd publish/win-x64-portable && zip -qr "$SCRIPT_DIR/dist/MeteoBarbucha-win-x64-portable.zip" .)
        (cd dist && sha256sum MeteoBarbucha.exe MeteoBarbucha-win-x64-portable.zip > SHA256SUMS.txt)
        echo "Hotovo:"
        ls -lh dist/
        cat dist/SHA256SUMS.txt
        ;;
    --run|run)
        dotnet run --project src/MeteoBarbucha.Desktop/MeteoBarbucha.Desktop.csproj -c Release
        ;;
    *)
        echo "Použití: $0 [build | --publish-win | --run]" >&2
        exit 2
        ;;
esac

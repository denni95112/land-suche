#!/bin/bash
# Builds the pages and packs the program for Windows and the Raspberry Pi into dist/.
# Needs the .NET SDK (see global.json) and Node 22 or newer.
set -euo pipefail
cd "$(dirname "$0")/.."
VERSION=$(sed -nE 's#.*<Version>(.*)</Version>.*#\1#p' Directory.Build.props)
rm -rf dist
mkdir dist

(cd web && npm ci --no-audit --no-fund && npm run build)

pack() { # target, folder with the files for this system
    local name="landsuche-$VERSION-$1"
    dotnet publish src/LandSearch.Server -c Release -r "$1" --self-contained -p:PublishSingleFile=true -p:DebugType=none -o "dist/$name"
    rm -f "dist/$name"/*.pdb "dist/$name/appsettings.Development.json" "dist/$name/web.config" "dist/$name"/*.staticwebassets.endpoints.json
    cp "packaging/$2"/* packaging/LIZENZEN.txt LICENSE "dist/$name/"
    cp "$(dirname "$(readlink -f "$(command -v dotnet)")")/ThirdPartyNotices.txt" "dist/$name/DOTNET-HINWEISE.txt"
    echo "$VERSION" > "dist/$name/VERSION"
}

pack win-x64 windows
sed -i 's/\r*$/\r/' "dist/landsuche-$VERSION-win-x64"/*.bat "dist/landsuche-$VERSION-win-x64"/*.txt
python3 - "dist" "landsuche-$VERSION-win-x64" <<'PYTHON'
import shutil, sys
folder, name = sys.argv[1:]
shutil.make_archive(f"{folder}/{name}", "zip", folder, name)
PYTHON

# The same files for the Raspberry Pi and for a usual PC with Linux
for target in linux-arm64 linux-x64; do
    pack "$target" raspberry-pi
    chmod 755 "dist/landsuche-$VERSION-$target/Landsuche" "dist/landsuche-$VERSION-$target/install.sh"
    tar -C dist --owner=0 --group=0 -czf "dist/landsuche-$VERSION-$target.tar.gz" "landsuche-$VERSION-$target"
done

(cd dist && sha256sum -- *.zip *.tar.gz > SHA256SUMS.txt && cat SHA256SUMS.txt && ls -l)

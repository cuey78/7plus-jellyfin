#!/usr/bin/env bash
# Build the plugin and emit a Jellyfin plugin-repository feed: a versioned zip
# plus a repo.json referencing it (v12 format: PackageInfo[] with camelCase keys
# and MD5 checksums — verified against Jellyfin's InstallationManager).
#
# Usage: packaging/build-release.sh <base-url> [out-dir]
#   <base-url>  where the out-dir contents will be hosted, e.g.
#               https://raw.githubusercontent.com/<you>/<repo>/<branch>/dist
#               https://example.com/jellyfin
set -euo pipefail

BASE_URL="${1:?usage: build-release.sh <base-url> [out-dir]}"
BASE_URL="${BASE_URL%/}"
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
OUT="${2:-$ROOT/dist}"
CSPROJ="$ROOT/Jellyfin.Plugin.SevenPlus/Jellyfin.Plugin.SevenPlus.csproj"
DOTNET="${DOTNET:-$HOME/.dotnet/dotnet}"

VERSION=$(grep -oPm1 '(?<=<Version>)[^<]+' "$CSPROJ")
TARGET_ABI=$(grep -oPm1 '(?<=PackageReference Include="Jellyfin.Controller" Version=")[^"]+' "$CSPROJ")
PLUGIN_NAME="Seven Network (7plus)"
GUID="57932b81-ca27-4477-9205-9a4967ec9558"
ZIP="seven-network_${VERSION}.zip"

"$DOTNET" build -c Release "$ROOT/Jellyfin.Plugin.SevenPlus" --nologo -v q
DLL="$ROOT/Jellyfin.Plugin.SevenPlus/bin/Release/net10.0/Jellyfin.Plugin.SevenPlus.dll"
test -f "$DLL"

mkdir -p "$OUT"
STAGE=$(mktemp -d)
trap 'rm -rf "$STAGE"' EXIT
# v12 extracts the zip into plugins/<package.Name>_<version>/; only the dll goes in.
cp "$DLL" "$STAGE/"
(cd "$STAGE" && zip -q "$OUT/$ZIP" "$(basename "$DLL")")

CHECKSUM=$(md5sum "$OUT/$ZIP" | cut -d' ' -f1)
TIMESTAMP=$(date -u +%Y-%m-%dT%H:%M:%SZ)

python3 - "$OUT/repo.json" <<EOF
import json, sys

repo = [{
    "name": "$PLUGIN_NAME",
    "description": "Seven Network live TV for Jellyfin. Pulls channels, stream URLs, EPG and artwork live from the 7plus service, served to Jellyfin via its built-in M3U tuner and XmlTV provider. One-click tuner + guide registration on the plugin settings page. Australian viewers only.",
    "overview": "Seven Network (Seven, 7mate, 7Bravo, 7two, 7flix, Racing.com + 24/7 FAST channels) live in the Jellyfin UI with guide data, logos and show cards.",
    "owner": "cuey",
    "category": "General",
    "guid": "$GUID",
    "versions": [{
        "version": "$VERSION",
        "changelog": "-",
        "timestamp": "$TIMESTAMP",
        "targetAbi": "$TARGET_ABI.0",
        "sourceUrl": "$BASE_URL/$ZIP",
        "checksum": "$CHECKSUM"
    }]
}]
json.dump(repo, open(sys.argv[1], "w"), indent=2)
EOF

echo "built $PLUGIN_NAME $VERSION (abi $TARGET_ABI.0)"
echo "  zip    : $OUT/$ZIP  (md5 $CHECKSUM)"
echo "  feed   : $OUT/repo.json -> $BASE_URL/$ZIP"
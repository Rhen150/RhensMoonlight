#!/usr/bin/env bash
#
# Builds Moonlight and installs it into KSA's user mods folder.
#
#   ./tools/deploy.sh            # build and copy; the game's manifest is left as it is
#   ./tools/deploy.sh --enable   # also switch the mod on in the manifest
#   ./tools/deploy.sh --disable  # switch it off in the manifest (the files stay)
#
set -euo pipefail

REPO="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
USERDIR="${KSA_USER_DIR:-$USERPROFILE/Documents/My Games/Kitten Space Agency}"
MANIFEST="$USERDIR/manifest.toml"
export PATH="$USERPROFILE/.dotnet:$PATH"

if ps -W 2>/dev/null | grep -qiE '[\/](KSA|StarMap)(\.exe)?$'; then
    echo "error: KSA is running; it locks the mod DLL and rewrites its manifest. Close it first." >&2
    exit 1
fi

if ! BUILD_LOG="$(dotnet build "$REPO/src/Moonlight.csproj" -c Release -v quiet -nologo 2>&1)"; then
    echo "$BUILD_LOG" | grep -E " error " | sort -u >&2
    echo "error: build failed; nothing deployed" >&2
    exit 1
fi
OUT="$REPO/src/bin/Release/net10.0"
DEST="$USERDIR/mods/Moonlight"
rm -rf "$DEST"
mkdir -p "$DEST"
cp "$OUT/Moonlight.dll" "$OUT/mod.toml" "$DEST/"
echo "deployed to $DEST"

# The manifest holds one block per mod: [[mods]] / id = "..." / enabled = true|false.
set_enabled() {
    if grep -q 'id = "Moonlight"' "$MANIFEST"; then
        # the "enabled" line is the one right after the id line
        sed -i -e '/id = "Moonlight"/{n;s/enabled = .*/enabled = '"$1"'/}' "$MANIFEST"
    else
        printf '\n[[mods]]\nid = "Moonlight"\nenabled = %s\n' "$1" >> "$MANIFEST"
    fi
    echo "Moonlight enabled = $1 in $MANIFEST"
}
for a in "$@"; do
    [[ "$a" == "--enable" ]] && set_enabled true
    [[ "$a" == "--disable" ]] && set_enabled false
done
exit 0

#!/usr/bin/env bash
# Builds dist/YargPluginManager-<version>-linux-x64.zip and -win-x64.zip: one self-contained executable each (no .NET
# needed on the player's machine), with the README, license and notices.
set -euo pipefail
cd "$(dirname "$0")"
export AVALONIA_TELEMETRY_OPTOUT=1   # Avalonia's build otherwise reports usage to its own server
version="$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' Directory.Build.props | head -n 1)"
mkdir -p dist
for rid in linux-x64 win-x64; do
    out="$(mktemp -d)"
    dotnet publish src/App -c Release -r "$rid" --self-contained true -p:PublishSingleFile=true -o "$out/bin" >/dev/null
    name="YargPluginManager-$version-$rid"
    mkdir -p "$out/$name"
    cp "$out/bin/YargPluginManager"* "$out/$name/" 2>/dev/null || true
    rm -f "$out/$name/"*.pdb
    cp LICENSE "$out/$name/LICENSE.txt"
    cp THIRD_PARTY_NOTICES.md "$out/$name/THIRD_PARTY_NOTICES.txt"
    cp docs/README-release.txt "$out/$name/README.txt"
    [ "$rid" = win-x64 ] && sed -i 's/$/\r/' "$out/$name/README.txt"
    rm -f "dist/$name.zip"
    python3 - "$out" "$name" "dist/$name.zip" <<'PY'
import os, sys, zipfile
stage, name, out = sys.argv[1], sys.argv[2], sys.argv[3]
with zipfile.ZipFile(out, "w", zipfile.ZIP_DEFLATED) as z:
    for f in sorted(os.listdir(os.path.join(stage, name))):
        path = os.path.join(stage, name, f)
        info = zipfile.ZipInfo.from_file(path, f"{name}/{f}")
        # The Linux executable keeps its execute bit through unzip.
        info.external_attr = (0o755 if f == "YargPluginManager" else 0o644) << 16
        info.compress_type = zipfile.ZIP_DEFLATED
        with open(path, "rb") as src:
            z.writestr(info, src.read())
PY
    rm -rf "$out"
    echo "Wrote dist/$name.zip"
done

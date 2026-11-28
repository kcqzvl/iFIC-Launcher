#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."
rid=${1:?Pass osx-x64 or osx-arm64}
case "$rid" in
  osx-x64|osx-arm64) ;;
  *) echo "Unsupported RID $rid" >&2; exit 2 ;;
esac
app=src/iFIC.Launcher.App/iFIC.Launcher.App.csproj
icon=src/iFIC.Launcher.App/Assets/ific-launcher.png
out=artifacts/publish/"$rid"
dotnet publish "$app" -c Release -r "$rid" --self-contained true -o "$out"
case "$rid" in
  osx-x64|osx-arm64)
    staging=artifacts/dmg-"$rid"
    bundle="$staging/iFIC Launcher.app/Contents"
    mkdir -p "$bundle/MacOS" "$bundle/Resources"
    cp -R "$out/." "$bundle/MacOS"
    cp packaging/macos-info.plist "$bundle/Info.plist"
    iconset="artifacts/iFIC-$rid.iconset"
    mkdir -p "$iconset"
    for size in 16 32 128 256 512; do
      sips -z "$size" "$size" "$icon" --out "$iconset/icon_${size}x${size}.png" >/dev/null
      sips -z "$((size * 2))" "$((size * 2))" "$icon" --out "$iconset/icon_${size}x${size}@2x.png" >/dev/null
    done
    iconutil -c icns "$iconset" -o "$bundle/Resources/iFIC.icns"
    ln -sfn /Applications "$staging/Applications"
    hdiutil create -ov -format UDZO -volname "iFIC Launcher" -srcfolder "$staging" "artifacts/iFIC-Launcher-$rid.dmg"
    (cd artifacts && shasum -a 256 "iFIC-Launcher-$rid.dmg" > "SHA256SUMS-$rid.txt")
    ;;
esac

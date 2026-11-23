#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."
rid=${1:?Pass osx-x64, osx-arm64 or linux-x64}
app=src/iFIC.Launcher.App/iFIC.Launcher.App.csproj
out=artifacts/publish/"$rid"
dotnet publish "$app" -c Release -r "$rid" --self-contained true -o "$out"
case "$rid" in
  osx-x64|osx-arm64)
    staging=artifacts/dmg-"$rid"
    bundle="$staging/iFIC Launcher.app/Contents"
    mkdir -p "$bundle/MacOS" "$bundle/Resources"
    cp -R "$out/." "$bundle/MacOS"
    cp packaging/macos-info.plist "$bundle/Info.plist"
    if command -v iconutil >/dev/null && command -v sips >/dev/null && command -v rsvg-convert >/dev/null; then
      iconset="$staging/iFIC.iconset"
      mkdir -p "$iconset"
      for size in 16 32 128 256 512; do
        rsvg-convert -w "$size" -h "$size" packaging/ific-launcher.svg -o "$iconset/icon_${size}x${size}.png"
        rsvg-convert -w "$((size * 2))" -h "$((size * 2))" packaging/ific-launcher.svg -o "$iconset/icon_${size}x${size}@2x.png"
      done
      iconutil -c icns "$iconset" -o "$bundle/Resources/iFIC.icns"
      /usr/libexec/PlistBuddy -c 'Add :CFBundleIconFile string iFIC.icns' "$bundle/Info.plist"
      mv "$iconset" artifacts/
    fi
    ln -sfn /Applications "$staging/Applications"
    hdiutil create -ov -format UDZO -volname "iFIC Launcher" -srcfolder "$staging" "artifacts/iFIC-Launcher-$rid.dmg"
    (cd artifacts && shasum -a 256 "iFIC-Launcher-$rid.dmg" > "SHA256SUMS-$rid.txt")
    ;;
  linux-x64)
    staging=artifacts/iFIC.AppDir
    mkdir -p "$staging/usr/bin"
    cp -a "$out/." "$staging/usr/bin/"
    cp packaging/ific-launcher.desktop packaging/ific-launcher.svg "$staging/"
    cp packaging/AppRun "$staging/"
    chmod +x "$staging/AppRun"
    cp packaging/ific-launcher.desktop "$out/"
    cp packaging/ific-launcher.svg "$out/"
    tar -C "$out" -czf "artifacts/iFIC-Launcher-$rid.tar.gz" .
    appimage=${APPIMAGE_TOOL:-appimagetool}
    ARCH=x86_64 APPIMAGE_EXTRACT_AND_RUN=1 "$appimage" "$staging" "artifacts/iFIC-Launcher-$rid.AppImage"
    (cd artifacts && sha256sum "iFIC-Launcher-$rid.tar.gz" "iFIC-Launcher-$rid.AppImage" > "SHA256SUMS-$rid.txt")
    ;;
  *) echo "Unsupported RID $rid" >&2; exit 2 ;;
esac

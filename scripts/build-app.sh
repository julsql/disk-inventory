#!/usr/bin/env bash
# Construit dist/Inventaire.app ; avec --install, la copie dans ~/Applications.
set -euo pipefail
cd "$(dirname "$0")/.."

# Variables : VERSION, UNIVERSAL=1 (Apple Silicon + Intel), SIGN_IDENTITY (Developer ID).
version="${VERSION:-$(git describe --tags --abbrev=0 2>/dev/null || true)}"
version="${version:-1.0.0}"
arch=()
if [[ "${UNIVERSAL:-}" == "1" ]]; then arch=(--arch arm64 --arch x86_64); fi
swift build -c release ${arch[@]+"${arch[@]}"}
bin="$(swift build -c release ${arch[@]+"${arch[@]}"} --show-bin-path)"
app="dist/Inventaire.app"
rm -rf "$app"
mkdir -p "$app/Contents/MacOS" "$app/Contents/Resources"
cp assets/AppIcon.icns "$app/Contents/Resources/"
# Anglais sur un Mac en anglais, sinon français (langue de développement).
mkdir "$app/Contents/Resources/fr.lproj"
printf 'CFBundleName = "Inventaire";\n' > "$app/Contents/Resources/fr.lproj/InfoPlist.strings"
cp -R assets/en.lproj "$app/Contents/Resources/"
cp "$bin/DiskInventory" "$app/Contents/MacOS/Inventaire"
cat > "$app/Contents/Info.plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0"><dict>
  <key>CFBundleExecutable</key><string>Inventaire</string>
  <key>CFBundleDevelopmentRegion</key><string>fr</string>
  <key>CFBundleLocalizations</key><array><string>fr</string><string>en</string></array>
  <key>CFBundleIdentifier</key><string>fr.julsql.disk-inventory</string>
  <key>CFBundleIconFile</key><string>AppIcon</string>
  <key>CFBundleName</key><string>Inventaire</string>
  <key>CFBundlePackageType</key><string>APPL</string>
  <key>CFBundleShortVersionString</key><string>$version</string>
  <key>CFBundleVersion</key><string>$version</string>
  <key>LSMinimumSystemVersion</key><string>14.0</string>
  <key>NSHighResolutionCapable</key><true/>
  <key>UTExportedTypeDeclarations</key>
  <array><dict>
    <key>UTTypeIdentifier</key><string>fr.julsql.disk-inventory.inventory</string>
    <key>UTTypeDescription</key><string>Inventaire de disques</string>
    <key>UTTypeConformsTo</key><array><string>public.data</string></array>
    <key>UTTypeTagSpecification</key>
    <dict><key>public.filename-extension</key><array><string>inventaire</string></array></dict>
  </dict></array>
  <key>CFBundleDocumentTypes</key>
  <array><dict>
    <key>CFBundleTypeName</key><string>Inventaire de disques</string>
    <key>CFBundleTypeRole</key><string>Viewer</string>
    <key>LSHandlerRank</key><string>Owner</string>
    <key>LSItemContentTypes</key>
    <array><string>fr.julsql.disk-inventory.inventory</string></array>
  </dict></array>
  <key>NSRemovableVolumesUsageDescription</key>
  <string>Lecture des fichiers des disques externes pour les inventorier.</string>
</dict></plist>
PLIST
if [[ -n "${SIGN_IDENTITY:-}" ]]; then
  codesign --force --options runtime --timestamp --sign "$SIGN_IDENTITY" "$app"
else
  codesign --force --sign - "$app"
fi

if [[ "${1:-}" == "--install" ]]; then
  mkdir -p "$HOME/Applications"
  rm -rf "$HOME/Applications/Inventaire.app"
  cp -R "$app" "$HOME/Applications/"
  echo "Installée dans ~/Applications/Inventaire.app"
else
  echo "Construite : $app"
fi

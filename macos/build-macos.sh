#!/usr/bin/env bash
set -euo pipefail

VERSION="${1:-1.0.0}"
SCRIPT_DIR="$(cd "$(dirname "$0")" && pwd)"
REPO_DIR="$(cd "$SCRIPT_DIR/.." && pwd)"
OUT_DIR="$REPO_DIR/release-mac"
APP_NAME="AgyDeck"
BUNDLE="$OUT_DIR/${APP_NAME}.app"

rm -rf "$OUT_DIR"
mkdir -p "$OUT_DIR/build" "$BUNDLE/Contents/MacOS" "$BUNDLE/Contents/Resources"

echo "=== Compiling universal Swift binary (arm64 + x86_64) ==="
swiftc -O -target arm64-apple-macos13.0 \
  "$SCRIPT_DIR/AgyDeck.swift" \
  -framework AppKit -framework Foundation -framework Carbon \
  -o "$OUT_DIR/build/${APP_NAME}-arm64"

swiftc -O -target x86_64-apple-macos13.0 \
  "$SCRIPT_DIR/AgyDeck.swift" \
  -framework AppKit -framework Foundation -framework Carbon \
  -o "$OUT_DIR/build/${APP_NAME}-x86_64"

lipo -create \
  "$OUT_DIR/build/${APP_NAME}-arm64" \
  "$OUT_DIR/build/${APP_NAME}-x86_64" \
  -output "$BUNDLE/Contents/MacOS/${APP_NAME}"
chmod +x "$BUNDLE/Contents/MacOS/${APP_NAME}"
lipo -info "$BUNDLE/Contents/MacOS/${APP_NAME}"

echo "=== Generating Retina .icns ==="
if [ -f "$REPO_DIR/agydeck-512.png" ]; then
  ICONSET="$OUT_DIR/build/AppIcon.iconset"
  mkdir -p "$ICONSET"
  for sz in 16 32 128 256 512; do
    sips -z "$sz" "$sz" "$REPO_DIR/agydeck-512.png" --out "$ICONSET/icon_${sz}x${sz}.png" >/dev/null
    sz2=$((sz * 2))
    if [ "$sz2" -le 1024 ]; then
      sips -z "$sz2" "$sz2" "$REPO_DIR/agydeck-512.png" --out "$ICONSET/icon_${sz}x${sz}@2x.png" >/dev/null
    fi
  done
  iconutil -c icns "$ICONSET" -o "$BUNDLE/Contents/Resources/AppIcon.icns"
fi

cat > "$BUNDLE/Contents/Info.plist" <<EOF
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleName</key><string>AgyDeck</string>
  <key>CFBundleDisplayName</key><string>AgyDeck</string>
  <key>CFBundleIdentifier</key><string>com.turantoprak.agydeck</string>
  <key>CFBundleVersion</key><string>${VERSION}</string>
  <key>CFBundleShortVersionString</key><string>${VERSION}</string>
  <key>CFBundleExecutable</key><string>${APP_NAME}</string>
  <key>CFBundlePackageType</key><string>APPL</string>
  <key>CFBundleIconFile</key><string>AppIcon</string>
  <key>LSMinimumSystemVersion</key><string>13.0</string>
  <key>LSUIElement</key><true/>
  <key>NSHighResolutionCapable</key><true/>
</dict>
</plist>
EOF

echo "=== Ad-hoc codesign & verify ==="
codesign --force --deep --sign - "$BUNDLE"
codesign --verify --deep --strict "$BUNDLE"

echo "=== Smoke test ==="
"$BUNDLE/Contents/MacOS/${APP_NAME}" --smoke-test

echo "=== Packaging DMG & ZIP ==="
STAGE="$OUT_DIR/dmg-stage"
mkdir -p "$STAGE"
cp -R "$BUNDLE" "$STAGE/"
ln -s /Applications "$STAGE/Applications"

DMG="$OUT_DIR/AgyDeck-v${VERSION}-mac-universal.dmg"
ZIP="$OUT_DIR/AgyDeck-v${VERSION}-mac-universal.zip"
hdiutil create -volname "AgyDeck ${VERSION}" -srcfolder "$STAGE" -ov -format UDZO "$DMG" >/dev/null
(cd "$OUT_DIR" && ditto -c -k --sequesterRsrc --keepParent "${APP_NAME}.app" "$(basename "$ZIP")")
(cd "$OUT_DIR" && shasum -a 256 "$(basename "$DMG")" "$(basename "$ZIP")" > AgyDeck-mac-SHA256SUMS.txt)
cat "$OUT_DIR/AgyDeck-mac-SHA256SUMS.txt"

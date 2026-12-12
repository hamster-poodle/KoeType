#!/bin/bash
set -euo pipefail
cd "$(dirname "$0")"
out=$(mktemp -d)
trap 'rm -rf "$out"' EXIT
id="local.koetype.tests.$(uuidgen)"
app="$out/SettingsTests.app"
mkdir -p "$app/Contents/"{Resources/ui,MacOS}
cp ../Info.plist "$app/Contents/"
if [[ -n "${KOETYPE_TEST_APP:-}" ]]; then
    cp "$KOETYPE_TEST_APP/Contents/MacOS/Engine" "$app/Contents/MacOS/"
    mkdir -p "$app/Contents/Resources/models"
    cp "$KOETYPE_TEST_APP/Contents/Resources/models/"{mmbert.onnx,mmbert.bpe,kana.bin} "$app/Contents/Resources/models/"
fi
/usr/libexec/PlistBuddy -c "Set :CFBundleIdentifier $id" "$app/Contents/Info.plist"
if [[ -d ../../preview/mac ]]; then cp ../../preview/mac/*.html "$app/Contents/Resources/ui/"; else cp "${KOETYPE_UI_DIR:?}"/*.html "$app/Contents/Resources/ui/"; fi
xcrun clang -arch arm64 -fobjc-arc -fblocks SettingsTests.m -framework Cocoa -framework Carbon \
    -framework AVFoundation -framework ApplicationServices -framework CoreAudio -framework ServiceManagement -framework WebKit \
    -o "$app/Contents/MacOS/KoeType"
codesign -fs - "$app"
trap 'defaults delete "$id" 2>/dev/null || :; rm -rf "$out"' EXIT
"$app/Contents/MacOS/KoeType"

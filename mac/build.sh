#!/bin/bash
# Apple Silicon Mac: Xcode Command Line Tools and .NET 10 SDK.
set -euo pipefail
cd "$(dirname "$0")"
version=$(/usr/libexec/PlistBuddy -c "Print :CFBundleShortVersionString" Info.plist)
release="KoeType-${version}-Apple-Silicon.zip"
identity=${KOETYPE_SIGN_IDENTITY:-}
if [[ ${1:-} == --adhoc ]]; then
  identity=-
  build=$(/usr/libexec/PlistBuddy -c "Print :CFBundleVersion" Info.plist)
  release="KoeType-${version}-build${build}-development-Apple-Silicon.zip"
elif [[ -z "$identity" || "$identity" == "-" ]]; then
  echo "Set KOETYPE_SIGN_IDENTITY to the release Developer ID Application identity, or use --adhoc for local testing." >&2
  exit 2
fi
# Earlier releases stay as they are; raise the version in Info.plist for a new archive.
[[ ! -e "$release" ]] || { echo "$release already exists" >&2; exit 1; }
tmp=$(mktemp -d)
trap 'rm -rf "$tmp"' EXIT
app="$tmp/KoeType.app"
contents="$app/Contents"
bin="$contents/MacOS"
res="$contents/Resources"
mkdir -p "$bin" "$res/native" "$res/licenses"
cp Info.plist "$contents/"
xcrun clang -arch arm64 -mmacosx-version-min=14.0 -fobjc-arc -fblocks -O2 main.m \
  -framework AppKit -framework Foundation -framework CoreFoundation -framework Carbon \
  -framework AVFoundation -framework ApplicationServices -framework CoreAudio \
  -framework WebKit -framework ServiceManagement -o "$bin/KoeType"
dotnet publish engine/Engine.csproj -c Release -r osx-arm64 --self-contained \
  -p:RuntimeFrameworkVersion=10.0.16 \
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o "$tmp/engine"
cp "$tmp/engine/Engine" "$bin/"
mkdir -p "$res/models" "$res/ui"
python3 model-assets.py "$res"
python3 ../spelling/prepare.py "$res"
python3 ../spelling/prepare_kana.py "$res"
cp ../preview/mac/index.html "$res/ui/"
python3 menu-locales.py "$res/menu.json"
cp ../THIRD_PARTY.md "$res/licenses/"
cp ../LICENSE "$res/licenses/KoeType-LICENSE.txt"
runtime=$(python3 - <<'PY'
import json
from pathlib import Path
deps = json.load(open("engine/bin/Release/net10.0/osx-arm64/Engine.deps.json"))
pack = next(k.lower()[12:] for k in deps["libraries"] if k.startswith("runtimepack.Microsoft.NETCore.App.Runtime.osx-arm64/"))
roots = json.load(open("engine/obj/project.assets.json"))["packageFolders"]
print(next(Path(root)/pack for root in roots if (Path(root)/pack/"LICENSE.TXT").is_file()))
PY
)
cp "$runtime"/{LICENSE,THIRD-PARTY-NOTICES}.TXT "$res/licenses/"
ort=$(python3 - <<'PY'
import json
from pathlib import Path
roots = json.load(open("engine/obj/project.assets.json"))["packageFolders"]
print(next(p for root in roots if (p := Path(root)/"microsoft.ml.onnxruntime/1.31.0").is_dir()))
PY
)
for notice in LICENSE ThirdPartyNotices.txt; do cp "$ort/$notice" "$res/licenses/onnxruntime-$notice"; done
archive=transcribe-native-0.6.0-macos-arm64-metal.tar.gz
curl -fL "https://github.com/handy-computer/transcribe.cpp/releases/download/v0.6.0/$archive" -o "$tmp/$archive"
(cd "$tmp"; echo "fd0449374270bf29e38669dbb503d9ab646b0ee6f04a6fff208f2e76c41bde2a  $archive" | shasum -a 256 -c -)
tar -xf "$tmp/$archive" -C "$res/native" --strip-components=1
for f in "$res/native/"*.dylib "$bin/Engine" "$app"; do codesign --force --sign "$identity" "$f"; done
codesign --verify --deep --strict "$app"
if [[ "$identity" != "-" ]]; then
  codesign --verify --strict -R='anchor apple generic and identifier "local.koetype.dictation" and certificate leaf[field.1.2.840.113635.100.6.1.13] exists' "$app"
fi
ditto -c -k --keepParent "$app" "$tmp/KoeType.zip"
mv "$tmp/KoeType.zip" "$release"
shasum -a 256 "$release" > "$release.sha256"

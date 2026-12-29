#!/bin/bash
set -euo pipefail
cd "$(dirname "$0")/.."
mkdir -p artifacts
work=$(mktemp -d "$PWD/artifacts/.build-XXXXXXXX")
trap 'rm -rf "$work"' EXIT
publish() {
  dotnet publish LuaSTGTimeline.csproj -c Release -r "$1" --self-contained true \
    -p:PublishTrimmed=false --artifacts-path "$work/obj-$1" -o "$2"
}
if [[ ${1:-both} != windows ]]; then
    app="$work/LuaSTG Timeline.app"
    publish osx-arm64 "$app/Contents/MacOS"
    mkdir -p "$app/Contents/Resources" "$work/timeline.iconset"
    mv "$app/Contents/MacOS/Notices" "$app/Contents/Resources/"
    cp packaging/Info.plist "$app/Contents"
    for size in 16 32 128 256 512; do
        sips -z "$size" "$size" packaging/timeline.png --out "$work/timeline.iconset/icon_${size}x${size}.png" >/dev/null
        sips -z "$((size*2))" "$((size*2))" packaging/timeline.png --out "$work/timeline.iconset/icon_${size}x${size}@2x.png" >/dev/null
    done
    iconutil -c icns "$work/timeline.iconset" -o "$app/Contents/Resources/timeline.icns"
    chmod +x "$app/Contents/MacOS/Runtime/luajit"
    codesign --force --sign - "$app/Contents/MacOS/Runtime/liblstgtimeline.dylib"
    codesign --force --sign - "$app/Contents/MacOS/Runtime/luajit"
    codesign --force --deep --sign - "$app"
    codesign --verify --deep --strict "$app"
    mac=LuaSTG-Timeline-osx-arm64.zip
    ditto -c -k --keepParent --sequesterRsrc "$app" "$work/$mac"
    ditto -xk "$work/$mac" "$work/check"
    codesign --verify --deep --strict "$work/check/LuaSTG Timeline.app"
    if [[ -d "artifacts/LuaSTG Timeline.app" ]]; then mv "artifacts/LuaSTG Timeline.app" "$work/previous.app"; fi
    mv "$app" artifacts/
    mv "$work/$mac" artifacts/
fi
if [[ ${1:-both} != macos ]]; then
    name=LuaSTG-Timeline-win-x64
    publish win-x64 "$work/$name"
    (cd "$work" && /usr/bin/zip -q -X -r "$name.zip" "$name")
    mv "$work/$name.zip" artifacts/
fi
ls -lh artifacts/*.zip

#!/bin/bash
# Optional rebuild of the bundled codec from the pinned upstream source.
set -euo pipefail
cd "$(dirname "$0")/.."
root="$PWD"
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
if [[ -n ${1:-} ]]; then
    cp "$1" "$work/src.tar.gz"
else
    curl -fLsS https://github.com/meta/zstd/releases/download/v1.6.0/zstd-1.6.0.tar.gz -o "$work/src.tar.gz"
fi
cd "$work"
echo '2ba599ae2a257976278e7e71e998433a387bfd18aa7b78678229fd5d84f5e9b8  src.tar.gz' | shasum -a 256 -c -
tar -xzf src.tar.gz
cd zstd-1.6.0
cp "$root/native/timeline.c" .
src=(timeline.c lib/common/*.c lib/compress/*.c lib/decompress/*.c)
flags=(-Ilib -O3 -DNDEBUG -DZSTD_DISABLE_ASM=1 -DZSTD_LEGACY_SUPPORT=0 -DZSTD_TRACE=0)
clang -dynamiclib -arch arm64 -mmacosx-version-min=15.0 -install_name @rpath/liblstgtimeline.dylib \
    -fvisibility=hidden "${flags[@]}" "${src[@]}" -o liblstgtimeline.dylib
x86_64-w64-mingw32-gcc -shared -static-libgcc -Wl,--no-insert-timestamp -s \
    "${flags[@]}" "${src[@]}" -o lstgtimeline.dll
cp liblstgtimeline.dylib "$root/runtimes/osx-arm64/"
cp lstgtimeline.dll "$root/runtimes/win-x64/"
for arch in osx-arm64 win-x64; do cp LICENSE "$root/runtimes/$arch/Zstandard.txt"; done

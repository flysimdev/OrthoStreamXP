#!/usr/bin/env bash
set -euo pipefail

[[ "$(uname -s)" == Darwin && "$(uname -m)" == arm64 ]] || {
    echo "Rebuild the universal encoder on Apple Silicon macOS." >&2
    exit 1
}
sdkroot="${SDKROOT:-$(xcrun --show-sdk-path)}"
[[ -d "$sdkroot" ]] || { echo "Apple SDK not found (install Xcode Command Line Tools or set SDKROOT)." >&2; exit 1; }
for tool in ispc curl unzip tar shasum file lipo nm otool /usr/bin/codesign; do
    command -v "$tool" >/dev/null || { echo "Missing tool: $tool" >&2; exit 1; }
done

dest="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd -P)"
work="$(mktemp -d)"
stage=
trap 'rm -rf "$work"; if [[ -n "$stage" ]]; then rm -rf "$stage"; fi' EXIT
work="$(cd "$work" && pwd -P)"
stage="$(mktemp -d "$dest/.build-macos.XXXXXXXX")"

commit=79ddbc90334fc31edd438e68ccb0fe99b4e15aab
release=ispc-v1.31.0-macOS.universal
curl -fLsS --retry 3 "https://codeload.github.com/GameTechDev/ISPCTextureCompressor/zip/$commit" -o "$work/source.zip"
curl -fLsS --retry 3 "https://github.com/ispc/ispc/releases/download/v1.31.0/$release.tar.gz" -o "$work/ispc.tar.gz"
(
    cd "$work"
    shasum -a 256 -c - <<'SUMS'
507733b7a9d61669df2bf87ad6e8c7698047e40e08bc6519a9be02e6818526b0  source.zip
98c47aa9543f9f99f2c6778181d5c2f247c01c82653dd62f0c83e1fba923800e  ispc.tar.gz
SUMS
    unzip -q source.zip "ISPCTextureCompressor-$commit/ispc_texcomp/*"
    tar -xzf ispc.tar.gz "$release/bin/ispc"
)
src="$work/ISPCTextureCompressor-$commit/ispc_texcomp"
arm_ispc="$(command -v ispc)"
intel_ispc="$work/$release/bin/ispc"
if [[ -n "${NIX_CC:-}" && -f "$NIX_CC/nix-support/orig-cc" ]]; then
    cxx="$(cat "$NIX_CC/nix-support/orig-cc")/bin/clang++"
else
    cxx="$(xcrun --find clang++ 2>/dev/null || command -v clang++)"
fi
lib=libispc_texcomp.dylib
install_id="@loader_path/$lib"

require_version() {
    local version
    version="$("$1" --version)"
    printf '%s\n' "$version"
    [[ "$version" == *"), $2 (build "* ]] || {
        echo "Expected ISPC $2 from $1" >&2
        exit 1
    }
}
require_version "$arm_ispc" 1.32.0
require_version "$intel_ispc" 1.31.0
"$cxx" --version

cat > "$work/abi.cpp" <<'CPP'
#include <stddef.h>
#include "ispc_texcomp.h"

static_assert(sizeof(rgba_surface) == 24, "rgba_surface size");
static_assert(offsetof(rgba_surface, ptr) == 0, "rgba_surface pointer");
static_assert(offsetof(rgba_surface, width) == 8, "rgba_surface width");
static_assert(offsetof(rgba_surface, height) == 12, "rgba_surface height");
static_assert(offsetof(rgba_surface, stride) == 16, "rgba_surface stride");
CPP

build_slice() (
    arch=$1 compiler=$2 isa=$3 targets=$4
    mkdir "$work/$arch"
    cd "$work/$arch"
    "$cxx" -target "$arch-apple-macos11" -isysroot "$sdkroot" -I"$src" -fsyntax-only "$work/abi.cpp"
    "$compiler" -O2 "$src/kernel.ispc" --target-os=macos --arch="$isa" \
        --target="$targets" --pic --opt=fast-math --woff -h kernel_ispc.h -o kernel.o
    objects=(kernel*.o)
    if [[ "$arch" == x86_64 ]]; then
        [[ ${#objects[@]} == 6 && -f kernel.o ]]
        for variant in sse2 sse4 avx avx2 avx512skx; do
            test -f "kernel_$variant.o"
        done
    else
        [[ ${#objects[@]} == 1 && -f kernel.o ]]
    fi
    printf '%s\n' _CompressBlocksBC1 > exports
    "$cxx" -target "$arch-apple-macos11" -isysroot "$sdkroot" -O2 -dynamiclib \
        -I. "$src/ispc_texcomp.cpp" "${objects[@]}" -nostdlib -lSystem \
        -Wl,-dead_strip,-exported_symbols_list,exports,-install_name,"$install_id" -o "$lib"
)
build_slice arm64 "$arm_ispc" aarch64 neon-i32x4
build_slice x86_64 "$intel_ispc" x86-64 sse2,sse4,avx,avx2,avx512skx-x16
nm "$work/x86_64/$lib" > "$work/intel-symbols"
for variant in sse2 sse4 avx avx2 avx512skx; do
    grep -E " t .*CompressBlocksBC1_ispc_$variant$" "$work/intel-symbols"
done

binary="$stage/$lib"
lipo -create "$work/arm64/$lib" "$work/x86_64/$lib" -output "$binary"
file "$binary"
archs="$(lipo -archs "$binary")"
[[ "$archs" == "x86_64 arm64" || "$archs" == "arm64 x86_64" ]]
lipo "$binary" -verify_arch arm64
lipo "$binary" -verify_arch x86_64
for arch in arm64 x86_64; do
    id="$(otool -arch "$arch" -D "$binary")"
    printf '%s\n' "$id"
    [[ "$(printf '%s\n' "$id" | sed '1d')" == "$install_id" ]]
    deps="$(otool -arch "$arch" -L "$binary")"
    printf '%s\n' "$deps"
    [[ "$(printf '%s\n' "$deps" | awk 'NR > 1 {print $1}')" == "$(printf '%s\n' "$install_id" /usr/lib/libSystem.B.dylib)" ]]
    commands="$(otool -arch "$arch" -l "$binary" | sed '1d')"
    [[ "$(printf '%s\n' "$commands" | awk '$1 == "minos" {print $2}')" == 11.0 ]]
    if [[ "$commands" =~ LC_RPATH|/nix/store|/opt/homebrew ]] || [[ "$commands" == *"$work"* || "$commands" == *"$stage"* ]]; then
        echo "Unexpected runtime load paths in $arch slice" >&2
        exit 1
    fi
    printf '%s\n' "$commands" | grep 'minos'
    nm -arch "$arch" -gU "$binary"
    [[ "$(nm -arch "$arch" -gUj "$binary")" == _CompressBlocksBC1 ]]
done
/usr/bin/codesign --force --sign - --timestamp=none "$binary"
/usr/bin/codesign --verify --strict --all-architectures --verbose=2 "$binary"
mv -f "$binary" "$dest/$lib"

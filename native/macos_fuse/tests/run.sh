#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")"
sdkroot=${SDKROOT:-$(xcrun --show-sdk-path)}
[[ -d $sdkroot ]] || { printf 'Apple SDK not found (install Xcode Command Line Tools or set SDKROOT)\n' >&2; exit 1; }
tmp=$(mktemp -d "${TMPDIR:-/tmp}/osxp-fuse.XXXXXX")
trap 'rm -rf "$tmp"' EXIT
flags=(-std=gnu11 -Wall -Wextra -Werror -D_FILE_OFFSET_BITS=64 -DFUSE_USE_VERSION=29
    -isysroot "$sdkroot")
clang "${flags[@]}" -DOSXP_FUSE_TEST ../fuse_shim.c shim_fixture.c -o "$tmp/check"
clang "${flags[@]}" -dynamiclib fake_fuse.c -o "$tmp/fuse-t.dylib"
clang "${flags[@]}" -DTEST_MACFUSE -dynamiclib fake_fuse.c -o "$tmp/macfuse.dylib"
clang "${flags[@]}" -DWRONG_API -dynamiclib fake_fuse.c -o "$tmp/wrong-api.dylib"
clang "${flags[@]}" -DMISSING_LOOP -dynamiclib fake_fuse.c -o "$tmp/missing-loop.dylib"
ORTHOSTREAMXP_FUSE_LIB=relative "$tmp/check" 'must be an absolute' 0
ORTHOSTREAMXP_FUSE_LIB="$tmp/missing-path" "$tmp/check" 'No such file' 0
ORTHOSTREAMXP_FUSE_LIB="$tmp/wrong-api.dylib" "$tmp/check" 'requires libfuse API 29' 0
ORTHOSTREAMXP_FUSE_LIB="$tmp/missing-loop.dylib" "$tmp/check" 'missing or foreign symbol fuse_loop_mt' 0
ORTHOSTREAMXP_FUSE_LIB="$tmp/fuse-t.dylib" "$tmp/check" "$tmp" 1
ORTHOSTREAMXP_FUSE_LIB="$tmp/fuse-t.dylib" OSXP_TEST_SMB=1 "$tmp/check" "$tmp" 1
ORTHOSTREAMXP_FUSE_LIB="$tmp/macfuse.dylib" "$tmp/check" "$tmp" 2

#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")"
sdkroot=${SDKROOT:-$(xcrun --show-sdk-path)}
[[ -d $sdkroot ]] || { printf 'Apple SDK not found (install Xcode Command Line Tools or set SDKROOT)\n' >&2; exit 1; }
out=liborthostreamxp_fuse.dylib
profile=0
destination=$PWD
if [[ $# == 2 && $1 == --smb && $2 == /* && -d $2 && $2 != "$PWD" ]]; then
  profile=1
  destination=$2
elif [[ $# != 0 ]]; then
  printf 'Usage: %s [--smb ABSOLUTE_OUTPUT_DIRECTORY]\n' "$0" >&2
  exit 2
fi
tmp=$(mktemp -d "$PWD/.fuse-build.XXXXXX")
trap 'rm -rf "$tmp"' EXIT
clang -std=gnu11 -O2 -fvisibility=hidden -Wall -Wextra -Werror \
  -DOSXP_FUSE_QUALIFICATION_SMB="$profile" -D_FILE_OFFSET_BITS=64 -DFUSE_USE_VERSION=29 \
  -mmacosx-version-min=14.0 -isysroot "$sdkroot" \
  -arch arm64 -arch x86_64 -dynamiclib -nostdlib -lSystem \
  -Wl,-fatal_warnings -Wl,-install_name,@rpath/"$out" \
  fuse_shim.c -o "$tmp/$out"
/usr/bin/lipo "$tmp/$out" -verify_arch arm64
/usr/bin/lipo "$tmp/$out" -verify_arch x86_64
/usr/bin/codesign --force --sign - "$tmp/$out"
/usr/bin/codesign --verify --strict --all-architectures "$tmp/$out"
/usr/bin/otool -arch all -L "$tmp/$out"
mv -f "$tmp/$out" "$destination/$out"

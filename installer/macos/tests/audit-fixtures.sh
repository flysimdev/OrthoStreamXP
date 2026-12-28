#!/usr/bin/env bash
set -euo pipefail
here=$(cd "$(dirname "$0")/.." && pwd -P)
source_app=$1
rid=$2
stage=$3
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
app="$work/Fixture.app"
payload="$app/Contents/MacOS"
arch=arm64
if [[ $rid == osx-x64 ]]; then arch=x86_64; fi

reset() {
  rm -rf "$app"
  /usr/bin/ditto "$source_app" "$app"
}

reject() {
  if "$here/verify-bundle.sh" "$app" "$rid" "$stage" >"$work/audit.log" 2>&1; then
    printf 'Audit accepted invalid fixture: %s\n' "$1" >&2
    exit 1
  fi
  grep -F "$1" "$work/audit.log"
}

reset
ln -s ../../.. "$payload/escaped"
reject 'Escaping symlink'

reset
/usr/bin/lipo "$payload/libispc_texcomp.dylib" -thin "$arch" -output "$work/thin"
mv "$work/thin" "$payload/libispc_texcomp.dylib"
reject 'Missing slice'

reset
/usr/bin/install_name_tool -add_rpath /usr/local/lib "$payload/orthostreamxp"
reject 'External load path'

reset
printf 'int main(void) { return 0; }\n' | clang -arch "$arch" -mmacosx-version-min=15.0 -x c - -o "$work/new-minimum"
mv "$work/new-minimum" "$payload/orthostreamxp"
reject 'Unsupported minimum macOS version'

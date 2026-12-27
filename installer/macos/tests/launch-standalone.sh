#!/usr/bin/env bash
set -euo pipefail
app=$(cd "$1" && pwd -P)
case "${2:-}" in
  '') driver_pattern= ;;
  FUSE-T) driver_pattern='(libfuse-t[^/]*\.dylib|/fuse_t\.framework/)' ;;
  macFUSE) driver_pattern='(libfuse([.0-9]*|_osxfuse)\.dylib|/macFUSE\.framework/)' ;;
  *) printf 'Unknown expected driver: %s\n' "$2" >&2; exit 2 ;;
esac
work=$(mktemp -d /tmp/orthostream-standalone.XXXXXX)
trap 'rm -rf "$work"' EXIT
mkdir "$work/home" "$work/tmp"
(
  cd /tmp
  exec env -i HOME="$work/home" USER="$USER" PATH=/usr/bin:/bin:/usr/sbin:/sbin TMPDIR="$work/tmp/" \
    "$app/Contents/MacOS/orthostreamxp"
) >"$work/app.log" 2>&1 &
pid=$!
cleanup() {
  kill -TERM "$pid" 2>/dev/null || true
  rm -rf "$work"
}
trap cleanup EXIT
ready=0
for ((attempt=0; attempt<25; attempt++)); do
  sleep 1
  if ! kill -0 "$pid" 2>/dev/null; then cat "$work/app.log"; exit 1; fi
  /usr/sbin/lsof -p "$pid" >"$work/images.log"
  if grep -q libAvaloniaNative "$work/images.log" &&
     { [[ -z $driver_pattern ]] || grep -Eq "$driver_pattern" "$work/images.log"; }; then
    # Avalonia can map its native libraries before the desktop installs SIGTERM handling.
    (( ++ready < 3 )) || break
  else
    ready=0
  fi
done
(( ready >= 3 )) || { cat "$work/app.log"; exit 1; }
grep -E 'lib(coreclr|AvaloniaNative|SkiaSharp)|orthostreamxp.dll' "$work/images.log"
grep -q libAvaloniaNative "$work/images.log"
if [[ -n $driver_pattern ]]; then grep -E "$driver_pattern" "$work/images.log"; fi
kill -TERM "$pid"
for ((attempt=0; attempt<15; attempt++)); do
  if ! kill -0 "$pid" 2>/dev/null; then break; fi
  sleep 1
done
if kill -0 "$pid" 2>/dev/null; then
  printf 'Standalone process did not exit after SIGTERM
' >&2
  exit 1
fi
wait "$pid"
trap 'rm -rf "$work"' EXIT
cat "$work/app.log"
printf 'Clean process exit\n'

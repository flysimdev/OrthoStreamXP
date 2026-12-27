#!/usr/bin/env bash
set -euo pipefail
source_image=$1
output=$2
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
iconset="$work/OrthoStreamXP.iconset"
mkdir "$iconset"

check_png() {
  local file=$1 pixels=$2 info
  info=$(/usr/bin/sips -g pixelWidth -g pixelHeight -g hasAlpha "$file")
  grep -Fxq "  pixelWidth: $pixels" <<<"$info"
  grep -Fxq "  pixelHeight: $pixels" <<<"$info"
  grep -Fxq '  hasAlpha: yes' <<<"$info"
}

check_png "$source_image" 248
/usr/bin/shasum -a 256 "$source_image"
/usr/bin/sips --version
for points in 16 32 128 256 512; do
  for scale in 1 2; do
    suffix=
    if [[ $scale == 2 ]]; then suffix=@2x; fi
    pixels=$((points * scale))
    name="icon_${points}x${points}$suffix.png"
    /usr/bin/sips -z "$pixels" "$pixels" "$source_image" --out "$iconset/$name" >/dev/null
    check_png "$iconset/$name" "$pixels"
  done
done

/usr/bin/iconutil -c icns "$iconset" -o "$output"
/usr/bin/iconutil -c iconset "$output" -o "$work/roundtrip.iconset"
for points in 16 32 128 256 512; do
  check_png "$work/roundtrip.iconset/icon_${points}x${points}.png" "$points"
  check_png "$work/roundtrip.iconset/icon_${points}x${points}@2x.png" "$((points * 2))"
done

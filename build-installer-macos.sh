#!/usr/bin/env bash
set -euo pipefail
root=$(cd "$(dirname "$0")" && pwd -P)
cd "$root"

fail() { printf '%s\n' "$*" >&2; exit 1; }
rid= version= build_number= mode=
while [[ $# -gt 0 ]]; do
  [[ $# -ge 2 && -n $2 && $2 != --* ]] || fail "Missing value for $1"
  case "$1" in
    --rid) [[ -z $rid ]] || fail 'Duplicate --rid'; rid=$2 ;;
    --version) [[ -z $version ]] || fail 'Duplicate --version'; version=$2 ;;
    --build-number) [[ -z $build_number ]] || fail 'Duplicate --build-number'; build_number=$2 ;;
    --sign) [[ -z $mode ]] || fail 'Duplicate --sign'; mode=$2 ;;
    *) fail "Unknown option: $1" ;;
  esac
  shift 2
done
case "$rid" in osx-arm64|osx-x64) ;; *) fail 'Use --rid osx-arm64 or --rid osx-x64' ;; esac
build_number=${build_number:-1}
mode=${mode:-adhoc}
[[ $build_number =~ ^[1-9][0-9]{0,7}$ && $build_number -lt 99990000 ]] || fail 'Invalid build number'
case "$mode" in adhoc|developer-id) ;; *) fail 'Use --sign adhoc or --sign developer-id' ;; esac

validate_version() {
  local number='(0|[1-9][0-9]*)'
  local identifier='(0|[1-9][0-9]*|[0-9]*[A-Za-z-][0-9A-Za-z-]*)'
  [[ $1 =~ ^$number\.$number\.$number(-$identifier(\.$identifier)*)?$ ]] || fail "Invalid version: $1"
}
if [[ -n $version ]]; then validate_version "$version"; fi
[[ $(uname -s) == Darwin ]] || fail 'The macOS installer requires Darwin'
sdkroot=${SDKROOT:-$(xcrun --show-sdk-path 2>/dev/null || true)}
[[ -d $sdkroot ]] || fail 'Apple SDK not found (install Xcode Command Line Tools or set SDKROOT)'
for tool in dotnet clang otool lipo install_name_tool codesign file nm python3 jq; do
  xcrun --find "$tool" >/dev/null 2>&1 || command -v "$tool" >/dev/null || fail "Missing tool: $tool"
done
dotnet_root=${DOTNET_ROOT:-}
if [[ -z $dotnet_root || ! -d $dotnet_root/packs ]]; then
  base_path=$(dotnet --info | awk -F': *' '/Base Path:/{print $2; exit}')
  if [[ -n $base_path ]]; then
    dotnet_root=$(cd "$base_path/../.." 2>/dev/null && pwd -P || true)
  fi
fi
[[ -d $dotnet_root/packs ]] || fail 'Could not locate the .NET SDK packs directory'

identity=-
nested_sign=(--timestamp=none)
signing_args=()
if [[ $mode == developer-id ]]; then
  set +x
  for key in MAC_APP_IDENTITY MAC_INSTALLER_IDENTITY MAC_NOTARY_PROFILE MAC_KEYCHAIN; do
    [[ -n ${!key:-} ]] || fail "Missing signing credential $key"
  done
  [[ $MAC_KEYCHAIN == /* && -f $MAC_KEYCHAIN ]] || fail 'MAC_KEYCHAIN must name the unlocked signing keychain'
  [[ $MAC_APP_IDENTITY =~ ^Developer\ ID\ Application:\ .+\ \(([A-Z0-9]{10})\)$ ]] ||
    fail 'Expected a Developer ID Application identity'
  team=${BASH_REMATCH[1]}
  [[ $MAC_INSTALLER_IDENTITY =~ ^Developer\ ID\ Installer:\ .+\ \($team\)$ ]] ||
    fail 'Expected a Developer ID Installer identity from the same team'
  keychains=$(/usr/bin/security list-keychains -d user)
  [[ $keychains == *"\"$MAC_KEYCHAIN\""* ]] || fail 'The signing keychain must be in the user search list'
  app_ids=$(/usr/bin/security find-identity -v -p codesigning "$MAC_KEYCHAIN")
  installer_ids=$(/usr/bin/security find-identity -v "$MAC_KEYCHAIN")
  [[ $app_ids == *"\"$MAC_APP_IDENTITY\""* ]] || fail 'Valid Developer ID Application private key was not found'
  [[ $installer_ids == *"\"$MAC_INSTALLER_IDENTITY\""* ]] || fail 'Valid Developer ID Installer private key was not found'
  identity=$MAC_APP_IDENTITY
  nested_sign=(--options runtime --timestamp --keychain "$MAC_KEYCHAIN")
  signing_args=(--signInstallIdentity "$MAC_INSTALLER_IDENTITY"
                --notaryProfile "$MAC_NOTARY_PROFILE" --keychain "$MAC_KEYCHAIN")
fi

project=src/OrthoStreamXP/OrthoStreamXP.csproj
if [[ -z $version ]]; then
  version=$(dotnet msbuild "$project" -getProperty:Version)
  validate_version "$version"
fi

mkdir -p artifacts
lock="$root/artifacts/.macos-build-lock"
for ((attempt=0; ; attempt++)); do
  if mkdir "$lock" 2>/dev/null; then break; fi
  (( attempt < 180 )) || fail "Timed out waiting for $lock"
  sleep 1
done
work=
cleanup() {
  if [[ -n $work ]]; then rm -rf "$work"; fi
  rmdir "$lock"
}
trap cleanup EXIT
trap 'exit 130' INT
trap 'exit 143' TERM
work=$(mktemp -d "$root/artifacts/.macos.XXXXXX")
packs="$work/packs"
app="$work/OrthoStreamXP.app"
payload="$app/Contents/MacOS"
resources="$app/Contents/Resources"
mkdir -p "$packs" "$payload" "$resources"
for pack in "$dotnet_root"/packs/*; do
  case "${pack##*/}" in *.Runtime.*) continue ;; esac
  ln -s "$pack" "$packs/"
done

dotnet tool restore
bash native/macos_fuse/build-macos.sh
dotnet publish "$project" -c Release -r "$rid" --self-contained true \
  -p:Version="$version" -p:NetCoreTargetingPackRoot="$packs" \
  -p:PublishSingleFile=false -p:IncludeNativeLibrariesForSelfExtract=false \
  -p:PublishReadyToRun=false -o "$payload"

runtime_version=$(jq -er '.runtimeOptions.includedFrameworks[] | select(.name == "Microsoft.NETCore.App").version' \
  "$payload/orthostreamxp.runtimeconfig.json")
runtime_id="Microsoft.NETCore.App.Runtime.$rid"
assets=src/OrthoStreamXP/obj/project.assets.json
jq -e --arg id "$runtime_id" --arg expected "[$runtime_version, $runtime_version]" '
  [.project.frameworks[].downloadDependencies[]? | select(.name == $id and .version == $expected)] | length == 1
' "$assets" >/dev/null
package_root=$(jq -er '.project.restore.packagesPath' "$assets")
runtime_pack="$package_root/microsoft.netcore.app.runtime.$rid/$runtime_version"
for library in libcoreclr.dylib libhostfxr.dylib libhostpolicy.dylib libSystem.IO.Compression.Native.dylib; do
  cmp "$payload/$library" "$runtime_pack/runtimes/$rid/native/$library"
done
printf 'Verified NuGet runtime %s %s with SDK %s\n' "$runtime_id" "$runtime_version" "$(dotnet --version)"

# Avalonia's upstream install ID is an absolute build-machine path.
python3 installer/macos/audit-macho.py normalize "$payload/libAvaloniaNative.dylib" "$app"
cp LICENSE installer/license-notice.md "$resources/"
cp installer/macos/Info.plist "$app/Contents/Info.plist"
short_version=${version%%-*}
build_version="$((1 + build_number / 10000)).$((build_number / 100 % 100)).$((build_number % 100))"
/usr/bin/plutil -replace CFBundleShortVersionString -string "$short_version" "$app/Contents/Info.plist"
/usr/bin/plutil -replace CFBundleVersion -string "$build_version" "$app/Contents/Info.plist"
/usr/bin/plutil -lint "$app/Contents/Info.plist"
installer/macos/build-icon.sh src/OrthoStreamXP/orthostreamxp.png "$resources/OrthoStreamXP.icns"
chmod 0755 "$payload/orthostreamxp"
python3 installer/macos/bundle-metadata.py relocate "$app"
python3 installer/macos/bundle-metadata.py check "$app" "$short_version" "$build_version" staging
installer/macos/verify-bundle.sh "$app" "$rid" staging
if [[ ${ORTHOSTREAMXP_TEST_PACKAGING:-} == 1 ]]; then
  installer/macos/tests/audit-fixtures.sh "$app" "$rid" staging
fi

while IFS= read -r -d '' binary; do
  [[ $binary != "$payload/orthostreamxp" ]] || continue
  if /usr/bin/file -b "$binary" | grep -q Mach-O; then
    /usr/bin/codesign --remove-signature "$binary" 2>/dev/null || true
    /usr/bin/codesign --force --sign "$identity" "${nested_sign[@]}" "$binary"
  fi
done < <(/usr/bin/find "$app" -depth -type f -print0)

id="OrthoStreamXP.App.$rid"
out="$work/out"
cp installer/macos/entitlements.plist "$work/OrthoStreamXP.entitlements"
args=(pack --packId "$id" --packVersion "$version" --packTitle OrthoStreamXP
      --packAuthors OrthoStreamXP --packDir "$app" --mainExe orthostreamxp
      --runtime "$rid" --channel "$rid" --delta None --outputDir "$out"
      --signAppIdentity "$identity" --signDisableDeep
      --signEntitlements "$work/OrthoStreamXP.entitlements")
if [[ $mode == developer-id ]]; then args+=("${signing_args[@]}"); fi
notes="release-notes/v$version.md"
if [[ -f $notes ]]; then args+=(--releaseNotes "$notes"); fi
# The explicit signing mode owns these options even if a developer's shell sets vpk defaults.
unset VPK_SIGN_INSTALL_IDENTITY VPK_NOTARY_PROFILE VPK_KEYCHAIN
dotnet vpk "${args[@]}"

full="$id-$version-$rid-full.nupkg"
pkg="$id-$rid-Setup.pkg"
zip="$id-$rid-Portable.zip"
for name in "$full" "$pkg" "$zip" "releases.$rid.json" "RELEASES-$rid" "assets.$rid.json"; do
  [[ -s $out/$name ]] || fail "Missing Velopack output: $name"
done
for item in "$out"/*; do
  case "${item##*/}" in
    "$full"|"$pkg"|"$zip"|"releases.$rid.json"|"RELEASES-$rid"|"assets.$rid.json") ;;
    *) fail "Unexpected Velopack output: $item" ;;
  esac
done
python3 installer/verify_feed.py "$out" "$rid" "$version"

verify_app() {
  /usr/bin/codesign --verify --deep --strict --all-architectures --verbose=2 "$1"
  python3 installer/macos/bundle-metadata.py check "$1" "$short_version" "$build_version" packed
  installer/macos/verify-bundle.sh "$1" "$rid" packed
  python3 installer/verify_feed.py "$out" "$rid" "$version" "$1"
  if [[ $mode == developer-id ]]; then
    /usr/sbin/spctl --assess --type execute -vv "$1"
    xcrun stapler validate "$1"
    /usr/bin/codesign -d --entitlements :- "$1/Contents/MacOS/orthostreamxp" > "$work/host-entitlements.plist"
    python3 - "$work/host-entitlements.plist" <<'PYCODE'
import plistlib
import sys
with open(sys.argv[1], "rb") as stream:
    if plistlib.load(stream) != {"com.apple.security.cs.allow-jit": True}:
        sys.exit("Unexpected apphost entitlements")
PYCODE
    /usr/bin/codesign -d --entitlements :- "$1/Contents/MacOS/UpdateMac"
  fi
}

mv "$out/$pkg" "$out/OrthoStreamXP-$rid-Setup.pkg"
mv "$out/$zip" "$out/OrthoStreamXP-$rid.zip"
if [[ $mode == developer-id ]]; then
  /usr/sbin/pkgutil --check-signature "$out/OrthoStreamXP-$rid-Setup.pkg"
  /usr/sbin/spctl --assess --type install -vv "$out/OrthoStreamXP-$rid-Setup.pkg"
  xcrun stapler validate "$out/OrthoStreamXP-$rid-Setup.pkg"
fi
mkdir "$work/unzip"
/usr/bin/ditto -x -k "$out/OrthoStreamXP-$rid.zip" "$work/unzip"
verified_app="$work/unzip/OrthoStreamXP.app"
verify_app "$verified_app"

/usr/sbin/pkgutil --expand-full "$out/OrthoStreamXP-$rid-Setup.pkg" "$work/expanded"
pkg_apps=()
while IFS= read -r -d '' expanded_app; do pkg_apps+=("$expanded_app"); done \
  < <(/usr/bin/find "$work/expanded" -type d -name OrthoStreamXP.app -print0)
[[ ${#pkg_apps[@]} == 1 ]] || fail 'Expected one OrthoStreamXP.app in the installer payload'
verify_app "${pkg_apps[0]}"

mv "$verified_app" "$out/"
mkdir "$out/internal"
mv "$out/assets.$rid.json" "$out/internal/"
mkdir -p "$root/artifacts/releases"
destination="$root/artifacts/releases/$rid"
if [[ -e $destination ]]; then mv "$destination" "$work/previous"; fi
if ! mv "$out" "$destination"; then
  if [[ -d $work/previous ]]; then mv "$work/previous" "$destination"; fi
  fail "Could not publish $destination"
fi
printf 'Verified %s %s outputs in %s\n' "$mode" "$rid" "$destination"

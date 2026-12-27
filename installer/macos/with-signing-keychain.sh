#!/usr/bin/env bash
# Run one trusted packaging command with an isolated Developer ID keychain.
set +x
set -euo pipefail
umask 077
[[ $# -gt 0 ]] || { printf 'A packaging command is required\n' >&2; exit 2; }
for key in MAC_APP_P12 MAC_APP_P12_PASSWORD MAC_INSTALLER_P12 MAC_INSTALLER_P12_PASSWORD \
  MAC_NOTARY_KEY MAC_NOTARY_KEY_ID MAC_NOTARY_ISSUER MAC_APP_IDENTITY MAC_INSTALLER_IDENTITY; do
  [[ -n ${!key:-} ]] || { printf 'Missing signing credential %s\n' "$key" >&2; exit 2; }
done

work=$(mktemp -d "${RUNNER_TEMP:-${TMPDIR:-/tmp}}/orthostream-signing.XXXXXX")
export MAC_KEYCHAIN="$work/signing.keychain-db"
export MAC_NOTARY_PROFILE=orthostreamxp-release
search_changed=false
keychain_created=false
cleanup_signing() {
  local status=$?
  trap - EXIT
  if [[ $search_changed == true ]]; then
    security list-keychains -d user -s ${original_search[@]+"${original_search[@]}"} || status=1
  fi
  if [[ $keychain_created == true ]]; then security delete-keychain "$MAC_KEYCHAIN" || status=1; fi
  rm -rf "$work" || status=1
  exit "$status"
}
trap cleanup_signing EXIT
trap 'exit 130' INT
trap 'exit 143' TERM
security list-keychains -d user > "$work/search-list"
python3 -c 'import shlex, sys; print("\n".join(shlex.split(sys.stdin.read())))' < "$work/search-list" > "$work/search-paths"
original_search=()
while IFS= read -r path; do
  if [[ -n $path ]]; then original_search+=("$path"); fi
done < "$work/search-paths"

password=$(openssl rand -hex 32)
security create-keychain -p "$password" "$MAC_KEYCHAIN"
keychain_created=true
security set-keychain-settings -lut 14400 "$MAC_KEYCHAIN"
security unlock-keychain -p "$password" "$MAC_KEYCHAIN"
printf '%s' "$MAC_APP_P12" | /usr/bin/base64 -D > "$work/app.p12"
printf '%s' "$MAC_INSTALLER_P12" | /usr/bin/base64 -D > "$work/installer.p12"
printf '%s' "$MAC_NOTARY_KEY" | /usr/bin/base64 -D > "$work/notary.p8"
security import "$work/app.p12" -k "$MAC_KEYCHAIN" -P "$MAC_APP_P12_PASSWORD" -T /usr/bin/codesign
security import "$work/installer.p12" -k "$MAC_KEYCHAIN" -P "$MAC_INSTALLER_P12_PASSWORD" -T /usr/bin/productbuild
security set-key-partition-list -S apple-tool:,apple:,codesign: -s -k "$password" "$MAC_KEYCHAIN" >/dev/null
search_changed=true
security list-keychains -d user -s "$MAC_KEYCHAIN" ${original_search[@]+"${original_search[@]}"}
xcrun notarytool store-credentials "$MAC_NOTARY_PROFILE" --keychain "$MAC_KEYCHAIN" \
  --key "$work/notary.p8" --key-id "$MAC_NOTARY_KEY_ID" --issuer "$MAC_NOTARY_ISSUER"
rm -f "$work/app.p12" "$work/installer.p12" "$work/notary.p8"
unset MAC_APP_P12 MAC_APP_P12_PASSWORD MAC_INSTALLER_P12 MAC_INSTALLER_P12_PASSWORD \
  MAC_NOTARY_KEY MAC_NOTARY_KEY_ID MAC_NOTARY_ISSUER password
"$@"

#!/usr/bin/env bash
set -euo pipefail
root=$(cd "$(dirname "$0")/../../.." && pwd -P)
wrapper="$root/installer/macos/with-signing-keychain.sh"
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
export RUNNER_TEMP="$work"
export RECORD="$work/record"
if env -i PATH="$PATH" "$wrapper" false >"$work/missing" 2>&1; then exit 1; fi
grep -F 'Missing signing credential MAC_APP_P12' "$work/missing"

mkdir "$work/tools"
cat > "$work/tools/security" <<'SH'
#!/usr/bin/env bash
case "$*" in
  'list-keychains -d user') printf '    "/path with spaces/login.keychain-db"\n' ;;
  'list-keychains -d user -s /path with spaces/login.keychain-db') echo search-restored >>"$RECORD" ;;
  'delete-keychain '*) echo keychain-deleted >>"$RECORD" ;;
esac
SH
cat > "$work/tools/xcrun" <<'SH'
#!/usr/bin/env bash
exit 73
SH
chmod +x "$work/tools/"*
export PATH="$work/tools:$PATH"
export MAC_APP_P12=YQ== MAC_INSTALLER_P12=YQ== MAC_NOTARY_KEY=YQ==
export MAC_APP_P12_PASSWORD=fixture MAC_INSTALLER_P12_PASSWORD=fixture
export MAC_APP_IDENTITY=fixture MAC_INSTALLER_IDENTITY=fixture MAC_NOTARY_KEY_ID=fixture MAC_NOTARY_ISSUER=fixture
status=0
"$wrapper" true || status=$?
[[ $status == 73 ]]
grep -Fxq search-restored "$RECORD"
grep -Fxq keychain-deleted "$RECORD"
[[ -z $(find "$work" -maxdepth 1 -name 'orthostream-signing.*' -print) ]]
printf 'Signing wrapper refused partial credentials and restored state after a notary setup failure\n'

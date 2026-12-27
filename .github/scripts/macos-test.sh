#!/usr/bin/env bash
set -euo pipefail
profile=$1
test_args=()
build_args=()
case "$profile" in
  hosted-mac) test_args=(--filter-not-class OrthoStreamXP.Tests.MountSmokeTests) ;;
  live-mount)
    test_args=(--filter-class OrthoStreamXP.Tests.MountSmokeTests)
    if [[ -n ${QUALIFICATION_SHIM:-} ]]; then build_args+=("-p:MacFuseShim=$QUALIFICATION_SHIM"); fi
    ;;
  live-full) ;;
  *) printf 'Unknown macOS test profile: %s\n' "$profile" >&2; exit 2 ;;
esac

dotnet --info
clang --version
dotnet build OrthoStreamXP.slnx -c Release ${build_args[@]+"${build_args[@]}"} 2>&1 | tee "$EVIDENCE/build.log"
args=(--solution OrthoStreamXP.slnx -c Release --no-build)
dotnet test "${args[@]}" --list-tests | tee "$EVIDENCE/discovered.log"
if (( ${#test_args[@]} )); then
  dotnet test "${args[@]}" --list-tests -- "${test_args[@]}" | tee "$EVIDENCE/selected.log"
  dotnet test "${args[@]}" --minimum-expected-tests 1 -- "${test_args[@]}" | tee "$EVIDENCE/tests.log"
else
  dotnet test "${args[@]}" --minimum-expected-tests 1 | tee "$EVIDENCE/tests.log"
fi
python3 .github/scripts/check-tests.py "$EVIDENCE" "$profile"

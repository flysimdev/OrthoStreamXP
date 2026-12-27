#!/usr/bin/env bash
set -euo pipefail

: "${TAG:?}" "${REVISION:?}" "${BUILD_NUMBER:?}" "${VERSION:?}" "${PRERELEASE:?}"
: "${VALIDATED:?}" "${GITHUB_RUN_ID:?}" "${GITHUB_RUN_ATTEMPT:?}"
repo="/repos/$GITHUB_REPOSITORY"
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
fail() { printf '%s\n' "$*" >&2; exit 1; }

# Resolve the tag again after the release environment approval.
git ls-remote --tags origin "refs/tags/$TAG" "refs/tags/$TAG^{}" > "$work/tag"
remote_revision=$(awk -v ref="refs/tags/$TAG" '
  $2 == ref { tag = $1 }
  $2 == ref "^{}" { commit = $1 }
  END { print commit ? commit : tag }
' "$work/tag")
[[ $remote_revision == "$REVISION" ]] || fail 'The tag no longer identifies the validated revision'

qualification_name="Qualify $TAG (release $GITHUB_RUN_ID.$GITHUB_RUN_ATTEMPT)"
qualification=$(gh api --paginate --slurp "$repo/actions/workflows/macos-mount-qualification.yml/runs?event=workflow_dispatch&status=success&per_page=100" |
  jq -er --arg name "$qualification_name" '
    [.[].workflow_runs[] | select(.display_title == $name and .conclusion == "success")][0] |
    [.id, .run_attempt] | @tsv')
read -r qualification_id qualification_attempt <<< "$qualification"
for rid in osx-arm64 osx-x64; do
  gh run download "$qualification_id" --name "full-$rid-$REVISION-$qualification_attempt" --dir "$work/$rid"
  jq -e --arg revision "$REVISION" --arg rid "$rid" --arg run "$GITHUB_RUN_ID" --arg attempt "$GITHUB_RUN_ATTEMPT" '
    .revision == $revision and .rid == $rid and .releaseRun == $run and .releaseAttempt == $attempt
    and (.cdhash | test("^[0-9a-f]{40}$"))
  ' "$work/$rid/signed-installation.json"
done
printf 'Live and signed qualification checked for %s in run %s\n' "$REVISION" "$qualification_id"

title="OrthoStreamXP $VERSION"
build_marker="<!-- orthostreamxp-build-number: $BUILD_NUMBER -->"
revision_marker="<!-- orthostreamxp-revision: $REVISION -->"
gh api --paginate --slurp "$repo/releases?per_page=100" > "$work/releases"
existing=$(jq -r --arg tag "$TAG" '[.[][] | select(.tag_name == $tag)] |
  if length == 0 then "none" elif length == 1 then .[0].id else error("Multiple releases for tag") end' "$work/releases")
if [[ $existing != none ]]; then
  jq -e --argjson id "$existing" --arg title "$title" --arg build "$build_marker" --arg revision "$revision_marker" \
    --argjson prerelease "$PRERELEASE" '
    .[][] | select(.id == $id) | .draft and .name == $title and .prerelease == $prerelease and
    (.body | contains($build) and contains($revision))
  ' "$work/releases" >/dev/null || fail 'The tag has a published release or a different draft'
fi

previous=$(jq -r '
  [ .[][] | select(.draft == false) | (.body // "") |
    capture("<!-- orthostreamxp-build-number: (?<number>[0-9]+) -->").number | tonumber ] | max // 0
' "$work/releases")
(( BUILD_NUMBER > previous )) || fail 'Build number must increase past every published Mac release'

# Create the draft only after the complete validated file list and qualification are available.
if [[ $existing == none ]]; then
  python3 installer/release_assets.py list "$VALIDATED" > "$work/files"
  files=()
  while IFS= read -r file; do files+=("$file"); done < "$work/files"
  notes="$work/notes"
  : > "$notes"
  if [[ -n ${NOTES_FILE:-} ]]; then cat "$NOTES_FILE" >> "$notes"; fi
  printf '\n\n%s\n%s\n' "$build_marker" "$revision_marker" >> "$notes"
  flags=(--draft --verify-tag --target "$REVISION" --title "$title" --notes-file "$notes" --generate-notes)
  if [[ $PRERELEASE == true ]]; then flags+=(--prerelease); fi
  gh release create "$TAG" "${files[@]}" "${flags[@]}"
else
  gh api "$repo/releases/$existing" > "$work/draft"
  python3 installer/release_assets.py missing "$VALIDATED" "$work/draft" > "$work/files"
  files=()
  while IFS= read -r file; do files+=("$file"); done < "$work/files"
  if (( ${#files[@]} )); then gh release upload "$TAG" "${files[@]}"; fi
fi

listing=$(gh api --paginate --slurp "$repo/releases?per_page=100")
draft_id=$(jq -er --arg tag "$TAG" '.[][] | select(.tag_name == $tag and .draft) | .id' <<< "$listing")
gh api "$repo/releases/$draft_id" > "$work/draft"
jq -e --argjson pre "$PRERELEASE" --arg revision "$revision_marker" --arg build "$build_marker" '
  .draft and .prerelease == $pre and (.body | contains($revision) and contains($build))
' "$work/draft" >/dev/null
python3 installer/release_assets.py compare "$VALIDATED" "$work/draft"
gh release edit "$TAG" --draft=false --prerelease="$PRERELEASE"

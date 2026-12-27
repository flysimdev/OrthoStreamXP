# Release notes

One Markdown file per release, named after its tag: `v1.2.0.md` for the tag `v1.2.0`.

The [release workflow](../.github/workflows/release.yml) puts the authored text above GitHub's generated list of changes. The Windows and macOS packagers include the same notes in their update feeds. The app displays headings, bullets, paragraphs and bold text before it applies an update. When a package has no notes, the app looks for them in the GitHub release.

## Releasing

1. Include `release-notes/vX.Y.Z.md` and rebuild the public user-guide PDF for the release using `build-user-guide.ps1 -Version X.Y.Z` on Windows.
2. Tag the approved revision on the default branch. Use a new tag if you need to fix the candidate.
3. Use the manual release workflow for an ad hoc dry run against the tag, or push the production tag to start the signed builds.
4. Install and qualify the signed artifacts on the dedicated Mac hosts using the release run and attempt. When the other host checks are also complete, approve publication in the protected environment. The workflow compares every uploaded asset before publishing one release.

Stable tags require nonempty notes. A `v0.x` tag or a tag with a SemVer prerelease suffix may omit the notes and use the generated list. See [the release workflow in CLAUDE.md](../CLAUDE.md#packaging-and-release).

## Writing the notes

The notes are for people who fly with OrthoStreamXP, not for developers: say what changed for them, in plain words.
GitHub already lists the pull requests below, so there is no need to repeat them.

```markdown
## What's new

- **Feature name.** What it does and where to find it.

## Fixes

- What no longer goes wrong.

## Good to know

- Anything to do after updating, or a change of behaviour people should expect.
```

Leave out the sections that have nothing in them. The page title ("OrthoStreamXP 1.2.0") is set by the workflow,
so the file needs no title of its own.

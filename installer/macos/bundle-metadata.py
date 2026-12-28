"""Move managed app files into Resources and verify the final bundle metadata."""
import os
from pathlib import Path
import plistlib
import re
import stat
import sys

DATA_TYPES = {".dll", ".json", ".ini", ".txt"}
FIXED = {
    "CFBundleIdentifier": "com.flysimdev.orthostreamxp",
    "CFBundleExecutable": "orthostreamxp",
    "CFBundleName": "OrthoStreamXP",
    "CFBundleDisplayName": "OrthoStreamXP",
    "CFBundlePackageType": "APPL",
    "CFBundleInfoDictionaryVersion": "6.0",
    "CFBundleIconFile": "OrthoStreamXP.icns",
    "LSMinimumSystemVersion": "14.0",
    "NSHighResolutionCapable": True,
    "LSApplicationCategoryType": "public.app-category.utilities",
    "NSPrincipalClass": "NSApplication",
}
FORBIDDEN = {"NSRequiresAquaSystemAppearance", "LSUIElement", "LSBackgroundOnly",
             "LSMultipleInstancesProhibited", "NSAppTransportSecurity"}


def relocate(contents):
    payload = contents / "MacOS"
    resources = contents / "Resources"
    for source in sorted(payload.rglob("*")):
        if source.is_symlink():
            raise ValueError(f"Unexpected symlink in the publish directory: {source}")
        if not source.is_file():
            continue
        target = resources / source.relative_to(payload)
        if source.suffix not in DATA_TYPES | {".dylib"}:
            continue
        if target.exists() or target.is_symlink():
            raise ValueError(f"Resource already exists: {target}")
        target.parent.mkdir(parents=True, exist_ok=True)
        if source.suffix == ".dylib":
            # The apphost resolves the managed DLL's symlink before probing its private runtime.
            target.symlink_to(os.path.relpath(source, target.parent))
        else:
            source.rename(target)
            source.symlink_to(os.path.relpath(target, source.parent))


def check(contents, short_version, build_version, stage):
    with (contents / "Info.plist").open("rb") as propfile:
        metadata = plistlib.load(propfile)
    if not re.fullmatch(r"[0-9]+\.[0-9]+\.[0-9]+", short_version):
        raise ValueError(f"Invalid short version {short_version}")
    if not re.fullmatch(r"[1-9][0-9]{0,3}\.(0|[1-9][0-9]?)\.(0|[1-9][0-9]?)", build_version):
        raise ValueError(f"Invalid build version {build_version}")
    expected = FIXED | {"CFBundleShortVersionString": short_version, "CFBundleVersion": build_version}
    for key, value in expected.items():
        if metadata.get(key) != value or type(metadata[key]) is not type(value):
            raise ValueError(f"Unexpected value/type for {key}: {metadata.get(key)!r}")
    if present := FORBIDDEN & metadata.keys():
        raise ValueError(f"Unexpected Info.plist keys: {present}")
    payload = contents / "MacOS"
    resources = contents / "Resources"
    if stat.S_IMODE((payload / "orthostreamxp").stat().st_mode) != 0o755:
        raise ValueError("orthostreamxp must have mode 0755")
    with (resources / FIXED["CFBundleIconFile"]).open("rb") as icon:
        if icon.read(4) != b"icns":
            raise ValueError("Missing ICNS artwork")
    for source in payload.rglob("*"):
        if source.is_file() and (source.suffix in DATA_TYPES or source.name == "sq.version"):
            target = resources / source.relative_to(payload)
            if not source.is_symlink() or os.readlink(source) != os.path.relpath(target, source.parent) or not target.is_file():
                raise ValueError(f"Unexpected resource link: {source}")
    for library in payload.rglob("*.dylib"):
        link = resources / library.relative_to(payload)
        if not link.is_symlink() or os.readlink(link) != os.path.relpath(library, link.parent):
            raise ValueError(f"Private runtime link missing: {link}")
    if stage == "packed" and not (payload / "sq.version").is_symlink():
        raise ValueError("Update metadata link is missing")
    print(f"Verified bundle metadata, icon and resource links ({short_version}, build {build_version})")


if __name__ == "__main__":
    try:
        action, app, *args = sys.argv[1:]
        contents = Path(app) / "Contents"
        if action == "relocate":
            relocate(contents)
        elif action == "check":
            check(contents, *args)
        else:
            raise ValueError(f"Unknown action {action}")
    except (OSError, ValueError) as error:
        sys.exit(f"Bundle metadata failed: {error}")

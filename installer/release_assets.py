"""Prepare and verify a single multi-platform release without publishing it."""
import json
import os
from pathlib import Path
import plistlib
import re
import shutil
import subprocess
import sys
import xml.etree.ElementTree as ET
import zipfile

from verify_feed import CHANNELS, digest, identity, manifest, verify, verify_executable

NUMBER = r"(?:0|[1-9][0-9]*)"
IDENTIFIER = r"(?:0|[1-9][0-9]*|[0-9]*[a-zA-Z-][0-9a-zA-Z-]*)"
TAG = re.compile(rf"v{NUMBER}\.{NUMBER}\.{NUMBER}(?:-{IDENTIFIER}(?:\.{IDENTIFIER})*)?")
GUIDE = "OrthoStreamXP-UserGuide.pdf"


def preflight(tag, run_number, offset):
    if not TAG.fullmatch(tag):
        raise ValueError(f"Invalid release tag {tag!r}")
    if not re.fullmatch(NUMBER, offset) or not re.fullmatch(r"[1-9][0-9]*", run_number):
        raise ValueError("Invalid build number input")
    build_number = int(run_number) + int(offset)
    if not 0 < build_number < 99990000:
        raise ValueError("The build number exceeds Apple's supported 4/2/2 digit bounds")
    version = tag[1:]
    prerelease = version.startswith("0.") or "-" in version
    revision = subprocess.check_output(
        ["git", "rev-parse", "--verify", f"refs/tags/{tag}^{{commit}}"], text=True
    ).strip()
    notes = Path("release-notes") / f"{tag}.md"
    if notes.exists() and not notes.read_text(encoding="utf-8-sig").strip():
        raise ValueError(f"Empty release notes: {notes}")
    if not notes.is_file() and not prerelease:
        raise ValueError(f"Stable release requires {notes}")
    check_magic(Path("docs") / GUIDE, b"%PDF-")
    return {
        "tag": tag, "version": version, "prerelease": str(prerelease).lower(),
        "notes": notes.as_posix() if notes.is_file() else "", "revision": revision,
        "build_number": str(build_number),
    }


def check_magic(path, magic):
    with path.open("rb") as stream:
        if stream.read(len(magic)) != magic:
            raise ValueError(f"Unexpected format: {path}")


def allowlist(rid, version):
    channel, _, package = identity(rid, version)
    required = {f"releases.{channel}.json", package}
    if rid == "win-x64":
        required.update({"RELEASES", "OrthoStreamXP-Setup.msi"})
    else:
        required.update({f"RELEASES-{channel}", f"OrthoStreamXP-{rid}-Setup.pkg", f"OrthoStreamXP-{rid}.zip"})
    optional = {"RELEASES-win"} if rid == "win-x64" else set()
    return required, optional


def verify_mac_archives(path, rid, version, build_number):
    check_magic(path / f"OrthoStreamXP-{rid}-Setup.pkg", b"xar!")
    _, package_id, nupkg = identity(rid, version)
    with zipfile.ZipFile(path / f"OrthoStreamXP-{rid}.zip") as portable, zipfile.ZipFile(path / nupkg) as package:
        verify_executable(portable, rid)
        root = "OrthoStreamXP.app/Contents/"
        plist = portable.read(root + "Info.plist")
        info = plistlib.loads(plist)
        build_version = f"{1 + build_number // 10000}.{build_number // 100 % 100}.{build_number % 100}"
        if (info["CFBundleIdentifier"], info["CFBundleShortVersionString"], info["CFBundleVersion"]) != (
            "com.flysimdev.orthostreamxp", version.split("-", 1)[0], build_version,
        ):
            raise ValueError(f"Unexpected {rid} ZIP bundle version or identity")
        spec = portable.read(root + "Resources/sq.version")
        if manifest(spec) != manifest(package.read(f"{package_id}.nuspec")):
            raise ValueError(f"Unexpected {rid} ZIP update manifest")
        for name, expected in (("Info.plist", plist), ("Resources/sq.version", spec)):
            entries = [entry for entry in package.namelist() if entry.endswith("/Contents/" + name)]
            if len(entries) != 1 or package.read(entries[0]) != expected:
                raise ValueError(f"{rid} ZIP and full package disagree on {name}")


def assemble(inputs, output, version, build_number, guide):
    inventory = {}
    casefolded = set()
    if set(path.name for path in inputs.iterdir()) != CHANNELS.keys():
        raise ValueError("Expected exactly one artifact directory per RID")
    for rid in CHANNELS:
        required, optional = allowlist(rid, version)
        files = list((inputs / rid).iterdir())
        for file in files:
            if file.name.casefold() in casefolded:
                raise ValueError(f"Duplicate release filename: {file.name}")
            casefolded.add(file.name.casefold())
            if file.is_symlink() or not file.is_file() or file.stat().st_size == 0:
                raise ValueError(f"Expected a nonempty regular release file: {file}")
            inventory[file.name] = file
        actual = {file.name for file in files}
        if not required <= actual <= required | optional:
            raise ValueError(f"{rid} release files do not match allowlist; missing {required - actual}, extra {actual - required - optional}")
        verify(inputs / rid, rid, version)
        if rid == "win-x64":
            check_magic(inputs / rid / "OrthoStreamXP-Setup.msi", bytes.fromhex("D0CF11E0A1B11AE1"))
        else:
            verify_mac_archives(inputs / rid, rid, version, build_number)

    check_magic(guide, b"%PDF-")
    inventory[GUIDE] = guide
    payload = output / "payload"
    payload.mkdir(parents=True)
    assets = {}
    for name, source in sorted(inventory.items()):
        shutil.copyfile(source, payload / name)
        assets[name] = record(payload / name)
    sums = payload / "SHA256SUMS"
    sums.write_text("".join(f"{asset['digest'][7:]}  {name}\n" for name, asset in assets.items()), encoding="ascii")
    assets[sums.name] = record(sums)
    (output / "inventory.json").write_text(json.dumps(assets, indent=2) + "\n", encoding="utf-8")
    print(f"Validated {len(assets)} release files, including SHA256SUMS")


def record(path):
    return {"size": path.stat().st_size, "digest": "sha256:" + digest(path, "sha256")}


def verify_upload(output, remote, allow_missing):
    inventory = json.loads((output / "inventory.json").read_text(encoding="utf-8"))
    payload = output / "payload"
    actual = {path.name: record(path) for path in payload.iterdir()}
    if inventory != actual or not inventory:
        raise ValueError("Validated payload changed")
    uploaded = set()
    if remote is not None:
        for asset in json.loads(remote.read_text(encoding="utf-8"))["assets"]:
            name = asset["name"]
            if name in uploaded or name not in inventory or asset["state"] != "uploaded":
                raise ValueError(f"Unexpected uploaded asset: {name}")
            if inventory[name] != {"size": asset["size"], "digest": asset["digest"]}:
                raise ValueError(f"Uploaded size or digest differs: {name}")
            uploaded.add(name)
        if not allow_missing and uploaded != inventory.keys():
            raise ValueError(f"Missing uploaded files: {sorted(inventory.keys() - uploaded)}")
    for name in sorted(inventory.keys() - uploaded):
        print(payload / name)


if __name__ == "__main__":
    try:
        command, *args = sys.argv[1:]
        if command == "preflight":
            for key, value in preflight(os.environ["TAG"], os.environ["RUN_NUMBER"],
                                        os.environ.get("BUILD_NUMBER_OFFSET") or "0").items():
                print(f"{key}={value}")
        elif command == "assemble":
            inputs, output, version, build = args
            assemble(Path(inputs), Path(output), version, int(build), Path("docs") / GUIDE)
        elif command in {"list", "missing", "compare"}:
            output, *other = args
            verify_upload(Path(output), Path(other[0]) if other else None, command != "compare")
        else:
            raise ValueError(f"Unknown release asset command: {command}")
    except (OSError, ValueError, KeyError, StopIteration, zipfile.BadZipFile, ET.ParseError, subprocess.CalledProcessError) as error:
        sys.exit(f"Release validation failed: {error}")

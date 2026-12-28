"""Verify the exact full package referenced by a Velopack feed."""
import hashlib
import json
from pathlib import Path
import struct
import sys
import xml.etree.ElementTree as ET
import zipfile

CHANNELS = {"win-x64": "win", "osx-arm64": "osx-arm64", "osx-x64": "osx-x64"}


def identity(rid, version):
    channel = CHANNELS[rid]
    package_id = "OrthoStreamXP.App" if channel == "win" else f"OrthoStreamXP.App.{channel}"
    suffix = "" if channel == "win" else f"-{channel}"
    return channel, package_id, f"{package_id}-{version}{suffix}-full.nupkg"


def digest(path, algorithm):
    result = hashlib.new(algorithm)
    with path.open("rb") as stream:
        for block in iter(lambda: stream.read(1024 * 1024), b""):
            result.update(block)
    return result.hexdigest()


def manifest(xml):
    metadata = ET.fromstring(xml).find("{*}metadata")
    if metadata is None:
        raise ValueError("Missing package manifest")
    return {element.tag.split("}")[-1]: element.text for element in metadata}


def verify_executable(archive, rid):
    suffix = "/orthostreamxp.exe" if rid == "win-x64" else "/Contents/MacOS/orthostreamxp"
    entries = [name for name in archive.namelist() if name.endswith(suffix)]
    if len(entries) != 1:
        raise ValueError(f"Expected one {rid} apphost in {archive.filename}")
    with archive.open(entries[0]) as executable:
        if rid == "win-x64":
            header = executable.read(64)
            if len(header) != 64 or header[:2] != b"MZ":
                raise ValueError("Missing PE apphost header")
            offset, = struct.unpack_from("<I", header, 60)
            executable.seek(offset)
            if executable.read(6) != b"PE\0\0\x64\x86":
                raise ValueError("Expected x64 PE apphost")
        else:
            header = executable.read(8)
            cpu = 0x0100000C if rid == "osx-arm64" else 0x01000007
            if header != struct.pack("<II", 0xFEEDFACF, cpu):
                raise ValueError(f"Expected thin Mach-O apphost for {rid}")

def verify(directory, rid, version, app=None):
    channel, package_id, filename = identity(rid, version)
    feed = directory / f"releases.{channel}.json"
    assets = json.loads(feed.read_text(encoding="utf-8-sig"))["Assets"]
    if not isinstance(assets, list) or len(assets) != 1:
        raise ValueError(f"{feed} must contain one full package")
    asset = assets[0]
    package = directory / filename
    expected = {
        "PackageId": package_id,
        "Version": version,
        "Type": "Full",
        "FileName": filename,
        "Size": package.stat().st_size,
    }
    for key, value in expected.items():
        if asset.get(key) != value or type(asset[key]) is not type(value):
            raise ValueError(f"{feed}: unexpected {key}: {asset.get(key)!r}")
    for algorithm in ("SHA256", "SHA1"):
        if asset[algorithm].lower() != digest(package, algorithm):
            raise ValueError(f"{feed}: {algorithm} mismatch for {filename}")

    legacy = directory / ("RELEASES" if channel == "win" else f"RELEASES-{channel}")
    legacy_fields = [asset["SHA1"].lower(), filename, str(asset["Size"])]
    for index in [legacy] + ([directory / "RELEASES-win"] if channel == "win" and (directory / "RELEASES-win").exists() else []):
        fields = index.read_text(encoding="utf-8-sig").split()
        if len(fields) != 3 or [fields[0].lower(), *fields[1:]] != legacy_fields:
            raise ValueError(f"Unexpected legacy index: {index}")

    with zipfile.ZipFile(package) as archive:
        names = archive.namelist()
        if len(names) != len({name.casefold() for name in names}):
            raise ValueError(f"Duplicate archive entry in {package}")
        verify_executable(archive, rid)
        entry = f"{package_id}.nuspec"
        data = manifest(archive.read(entry))
        expected_metadata = {
            "id": package_id, "version": version, "channel": channel, "rid": rid,
            "machineArchitecture": "arm64" if rid.endswith("arm64") else "x64",
        }
        if any(data.get(key) != value for key, value in expected_metadata.items()):
            raise ValueError(f"Unexpected internal package metadata: {data}")
        if channel == "win":
            for name in ("sq.version", "winfsp-msil.dll", "ispc_texcomp.dll", "orthostreamxp.example.ini"):
                if not archive.getinfo(f"lib/app/{name}").file_size:
                    raise ValueError(f"Missing Windows package payload: {name}")
            if manifest(archive.read("lib/app/sq.version")) != data:
                raise ValueError(f"Windows sq.version does not match {entry}")
        else:
            metadata_path = next(name for name in names if name.endswith("/Contents/Resources/sq.version"))
            packed_metadata = archive.read(metadata_path)
            if manifest(packed_metadata) != data:
                raise ValueError(f"sq.version does not match {entry}")
            link = metadata_path.replace("/Resources/", "/MacOS/") + ".__symlink"
            if app is not None and (app / "Contents/Resources/sq.version").read_bytes() != packed_metadata:
                raise ValueError("Installer metadata does not match the full package")
            if link not in names:
                raise ValueError("Missing Velopack sq.version symlink entry")
    print(f"Verified {feed.name}: {filename}, {asset['Size']} bytes, SHA256 {asset['SHA256']}")
    return asset


if __name__ == "__main__":
    try:
        directory, rid, version, *app = sys.argv[1:]
        verify(Path(directory), rid, version, Path(app[0]) if app else None)
    except (OSError, ValueError, KeyError, StopIteration, zipfile.BadZipFile, ET.ParseError) as error:
        sys.exit(f"Feed verification failed: {error}")

"""Negative aggregation and draft checks using already-built candidate artifacts."""
import contextlib
import io
import json
from pathlib import Path
import shutil
import sys
import tempfile

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from release_assets import GUIDE, TAG, assemble, verify_upload  # noqa: E402


def rejected(operation, message):
    try:
        with contextlib.redirect_stdout(io.StringIO()):
            operation()
    except (ValueError, OSError) as error:
        if message not in str(error):
            raise AssertionError(f"Expected {message!r}, got {error}") from error
        return
    raise AssertionError(f"Invalid fixture passed: {message}")


def main(candidate, version, build):
    for invalid in ("v01.2.3", "v1.2.3-01", "v1.2.3+x", "refs/tags/v1.2.3", "v1.2.3\n", "v1.2.3/.."):
        assert TAG.fullmatch(invalid) is None, invalid
    for valid in ("v0.2.3", "v1.2.3", "v1.2.3-rc.1", "v1.2.3-01a"):
        assert TAG.fullmatch(valid), valid

    with tempfile.TemporaryDirectory(prefix="orthostream-release-") as temp:
        work = Path(temp)
        inputs = work / "inputs"
        shutil.copytree(candidate, inputs)
        destination = work / "verified"
        guide = Path("docs") / GUIDE

        def validate():
            assemble(inputs, destination, version, build, guide)

        with contextlib.redirect_stdout(io.StringIO()):
            validate()
        inventory = json.loads((destination / "inventory.json").read_text(encoding="utf-8"))
        uploaded = [{"name": name, "state": "uploaded", **asset} for name, asset in sorted(inventory.items())]
        remote = work / "draft.json"
        remote.write_text(json.dumps({"assets": uploaded[:-1]}), encoding="utf-8")
        listing = io.StringIO()
        with contextlib.redirect_stdout(listing):
            verify_upload(destination, remote, allow_missing=True)
        assert listing.getvalue().splitlines() == [str(destination / "payload" / uploaded[-1]["name"])]
        rejected(lambda: verify_upload(destination, remote, allow_missing=False), "Missing uploaded files")
        remote.write_text(json.dumps({"assets": uploaded}), encoding="utf-8")
        verify_upload(destination, remote, allow_missing=False)
        uploaded[-1]["digest"] = "sha256:" + "0" * 64
        remote.write_text(json.dumps({"assets": uploaded}), encoding="utf-8")
        rejected(lambda: verify_upload(destination, remote, allow_missing=True), "Uploaded size or digest differs")
        shutil.rmtree(destination)

        a = inputs / "osx-arm64" / "releases.osx-arm64.json"
        x = inputs / "osx-x64" / "releases.osx-x64.json"
        original_a, original_x = a.read_bytes(), x.read_bytes()
        a.write_bytes(original_x)
        x.write_bytes(original_a)
        rejected(validate, "unexpected PackageId")
        a.write_bytes(original_a)
        x.write_bytes(original_x)

        archive = next(a.parent.glob("*-full.nupkg"))
        backup = work / archive.name
        archive.rename(backup)
        rejected(validate, "missing")
        backup.rename(archive)
        with archive.open("r+b") as stream:
            first = stream.read(1)
            stream.seek(0)
            stream.write(b"X")
        rejected(validate, "SHA256 mismatch")
        with archive.open("r+b") as stream:
            stream.write(first)

        duplicate = x.parent / a.name.upper()
        shutil.copyfile(a, duplicate)
        rejected(validate, "Duplicate release filename")
    print("Release fixtures rejected swapped feeds, a missing package, corrupted bytes and case-insensitive duplicates")
    print("Draft recovery accepted a matching subset and rejected missing or changed assets at publication")


if __name__ == "__main__":
    source, version_arg, build_arg = sys.argv[1:]
    main(Path(source), version_arg, int(build_arg))

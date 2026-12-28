"""Read-only Mach-O dependency audit, plus staging-only Avalonia install ID normalization."""
import os
from pathlib import Path
import re
import subprocess
import sys

ARCH = {"osx-arm64": "arm64", "osx-x64": "x86_64"}
LOADS = {"LC_LOAD_DYLIB", "LC_LOAD_WEAK_DYLIB", "LC_REEXPORT_DYLIB",
         "LC_LOAD_UPWARD_DYLIB", "LC_LAZY_LOAD_DYLIB", "LC_LOAD_DYLINKER"}
EXPORTS = {
    "libispc_texcomp.dylib": {"_CompressBlocksBC1"},
    "liborthostreamxp_fuse.dylib": {"_osxp_fuse_detect", "_osxp_fuse_mount", "_osxp_fuse_unmount"},
}
RUNTIME = {"orthostreamxp", "libcoreclr.dylib", "libhostfxr.dylib", "libhostpolicy.dylib",
           "libAvaloniaNative.dylib", "libSkiaSharp.dylib", "libHarfBuzzSharp.dylib", *EXPORTS}
DATA = {"orthostreamxp.dll", "OrthoGlobalXP.Core.dll", "orthostreamxp.deps.json",
        "orthostreamxp.runtimeconfig.json", "orthostreamxp.example.ini", "ispc_texcomp.LICENSE.txt"}


def apple(tool, *args):
    return subprocess.check_output([f"/usr/bin/{tool}", *args], text=True)


def inside(path, root):
    return path == root or root in path.parents


def inventory(root):
    natives = {}
    paths = subprocess.check_output(["/usr/bin/find", root, "-print0"]).split(b"\0")
    for name in filter(None, paths):
        path = Path(os.fsdecode(name))
        if path.is_symlink():
            if os.path.isabs(os.readlink(path)) or not inside(path.resolve(strict=True), root):
                raise ValueError(f"Escaping symlink: {path}")
        elif path.is_file():
            kind = apple("file", "-b", path)
            if "Mach-O" in kind:
                natives[path] = apple("lipo", "-archs", path).split()
    return natives


def commands(path, arch):
    output = apple("otool", "-arch", arch, "-l", path)
    for part in re.split(r"^Load command \d+\s*$", output, flags=re.M)[1:]:
        entries = dict(re.findall(r"^\s*(\w+)\s+(.+?)\s*$", part, flags=re.M))
        yield entries.pop("cmd"), entries


def location(entries, field):
    return re.sub(r" \(offset \d+\)$", "", entries[field])


def normalize(library, root):
    for path, slices in inventory(root.resolve(strict=True)).items():
        for arch in slices:
            if any(cmd in LOADS and location(entries, "name") == "/usr/local/lib/libAvalonia.Native.OSX.dylib"
                   for cmd, entries in commands(path, arch)):
                raise ValueError(f"Unexpected consumer of Avalonia's old install ID: {path}")
    apple("install_name_tool", "-id", "@rpath/libAvaloniaNative.dylib", library)


def system(path):
    return path.startswith(("/usr/lib/", "/System/Library/")) and str(Path(path)) == path and ".." not in Path(path).parts


def minimum(value):
    return tuple(int(number) for number in (value + ".0.0").split(".")[:3])


def verify(root, rid, stage):
    root = root.resolve(strict=True)
    payload = root / "Contents/MacOS"
    if root.suffix != ".app" or stage not in {"staging", "packed"}:
        raise ValueError("Usage: verify-bundle.sh BUNDLE.app osx-arm64|osx-x64 staging|packed")
    arch = ARCH[rid]
    natives = inventory(root)
    required = RUNTIME | ({"UpdateMac"} if stage == "packed" else set())
    for name in required:
        if payload / name not in natives:
            raise ValueError(f"Missing native payload {name}")
    for name in DATA | ({"sq.version"} if stage == "packed" else set()):
        if not (payload / name).is_file():
            raise ValueError(f"Missing payload {name}")
    for name in ("LICENSE", "license-notice.md"):
        if not (root / "Contents/Resources" / name).is_file():
            raise ValueError(f"Missing distribution notice {name}")
    forbidden = {"orthostreamxp.ini", "winfsp-msil.dll", "libfuse.dylib", "libfuse.2.dylib",
                 "libfuse-t.dylib", "winfsp-x64.dll", "fuse.h"}
    for path in root.rglob("*"):
        if path.name.lower() in forbidden or path.suffix == ".h":
            raise ValueError(f"Unexpected distribution payload: {path}")

    nodes = {}
    for path, slices in sorted(natives.items()):
        needed = set(ARCH.values()) if path.name in EXPORTS else {arch}
        if not needed.issubset(slices):
            raise ValueError(f"Missing slice {sorted(needed - set(slices))}: {path}")
        if path.name in EXPORTS:
            for cpu in sorted(needed):
                symbols = set(apple("nm", "-arch", cpu, "-gUj", path).split())
                if symbols != EXPORTS[path.name]:
                    raise ValueError(f"Unexpected exports for {path} ({cpu}): {symbols}")

        for cpu in slices:
            print(apple("otool", "-arch", cpu, "-L", path), end="")
            loads, rpaths = [], []
            version = None
            executable = "EXECUTE" in apple("otool", "-arch", cpu, "-hv", path)
            for cmd, data in commands(path, cpu):
                if cmd == "LC_BUILD_VERSION":
                    if data["platform"].lower() not in {"1", "macos"}:
                        raise ValueError(f"Non-macOS build platform: {path} ({cpu})")
                    version = data["minos"]
                elif cmd == "LC_VERSION_MIN_MACOSX":
                    version = data["version"]
                elif cmd == "LC_RPATH":
                    rpaths.append(location(data, "path"))
                elif cmd in LOADS:
                    loads.append(location(data, "name"))
                elif cmd == "LC_ID_DYLIB":
                    print(apple("otool", "-arch", cpu, "-D", path), end="")
                    name = location(data, "name")
                    if not (system(name) or name.startswith(("@loader_path/", "@executable_path/", "@rpath/"))) or ".." in Path(name).parts:
                        raise ValueError(f"External install ID: {path} ({cpu}): {name}")
                elif cmd == "LC_DYLD_ENVIRONMENT":
                    raise ValueError(f"Embedded dyld environment: {path} ({cpu})")
            if version is None or minimum(version) > (14, 0, 0):
                raise ValueError(f"Unsupported minimum macOS version {version}: {path} ({cpu})")
            print(f"{path.relative_to(root)} [{cpu}] macOS {version}, rpaths {rpaths}")
            nodes[path, cpu] = (executable, loads, rpaths)

    def expand(value, loader, executable):
        if system(value):
            return Path(value)
        kind, _, tail = value.partition("/")
        base = {"@loader_path": loader.parent, "@executable_path": executable.parent}.get(kind)
        if base is None:
            raise ValueError(f"External load path: {loader}: {value}")
        resolved = (base / tail).resolve()
        if not inside(resolved, root):
            raise ValueError(f"Escaping load path: {loader}: {value}")
        return resolved

    visited, reached = set(), set()

    def walk(loader, cpu, executable, inherited):
        _, loads, paths = nodes[loader, cpu]
        own = tuple(expand(path, loader, executable) for path in paths)
        if any(inside(path, root) and not path.is_dir() for path in own):
            raise ValueError(f"Unresolvable rpath: {loader}: {paths}")
        search = tuple(dict.fromkeys(own + inherited))
        key = (loader, cpu, executable, frozenset(search))
        if key in visited:
            return
        visited.add(key)
        reached.add((loader, cpu))
        for name in loads:
            if system(name):
                continue
            if name.startswith("@rpath/"):
                tail = name[len("@rpath/"):]
                candidates = [(path / tail).resolve() for path in search]
                if any(not inside(path, root) and not system(str(path)) for path in candidates):
                    raise ValueError(f"Escaping rpath load: {loader}: {name}")
            else:
                candidates = [expand(name, loader, executable)]
            target = next((path for path in candidates if (path, cpu) in nodes), None)
            if target is None:
                raise ValueError(f"Unresolved load {name}: {loader} ({cpu})")
            walk(target, cpu, executable, search)

    for (path, cpu), (executable, _, _) in nodes.items():
        if executable:
            walk(path, cpu, path, ())
    apphost = payload / "orthostreamxp"
    for path, cpu in nodes:
        if (path, cpu) not in reached:
            # .NET also opens runtime and P/Invoke libraries directly from the apphost.
            main_rpaths = tuple(expand(value, apphost, apphost) for value in nodes.get((apphost, cpu), (False, [], []))[2])
            walk(path, cpu, apphost, main_rpaths)
    print(f"Verified {stage} {rid} bundle ({len(natives)} Mach-O files): {root}")


if __name__ == "__main__":
    try:
        action, *args = sys.argv[1:]
        if action == "normalize":
            normalize(Path(args[0]), Path(args[1]))
        elif action == "verify":
            verify(Path(args[0]), args[1], args[2])
        else:
            raise ValueError(f"Unknown action {action}")
    except (OSError, ValueError, KeyError, IndexError, RuntimeError, subprocess.CalledProcessError) as error:
        sys.exit(f"Bundle audit failed: {error}")

"""Check MTP discovery and account for explicit platform skips."""
from collections import Counter
from pathlib import Path
import re
import sys

PREFIX = "OrthoStreamXP.Tests."
MOUNT = PREFIX + "MountSmokeTests."
MAC_SKIPS = {
    "AddonsTests.A_plugin_in_use_is_left_as_it_was",
    "SceneryPacksTests.Custom_Scenery_on_another_drive_is_outside_the_chosen_X_Plane",
}
WIN_SKIPS = {
    "AtomicFileTests.A_live_reader_keeps_the_old_bytes_until_it_reopens",
    "AtomicFileTests.Cancelling_an_open_reader_does_not_prevent_replacement",
    "AtomicFileTests.Concurrent_readers_see_only_complete_generations",
    "AtomicFileTests.Log_rotation_preserves_live_readers_and_reopens_a_new_file",
    "DarwinLayoutTests.Mach_resources_are_released_on_invalid_replies_and_samples_rebaseline",
    "DesktopTests.Discovery_uses_install_records_first_and_requires_a_directory_bundle",
    "DesktopTests.Process_fallback_checks_bundle_executables_and_preserves_ids_and_start_times",
    "DesktopTests.Launch_open_and_reveal_keep_the_selected_paths_in_separate_arguments",
    "InstanceTests.Mac_rejects_unsafe_roots_lock_links_and_non_socket_endpoints",
    "InstanceTests.Mac_long_multibyte_paths_use_a_private_short_endpoint_and_allow_cancellation",
    "InstanceTests.Mac_leaves_a_replaced_endpoint_alone_when_the_primary_closes",
    "MacOsPlatformTests.Live_cpu_memory_storage_and_Skia_return_real_readings",
    "MacOsPlatformTests.Repeated_cpu_sampling_does_not_grow_host_port_references_or_virtual_memory",
    "MacOsPlatformTests.Live_Metal_device_reports_a_positive_graphics_working_set_budget",
    "MeshPackagesTests.An_archive_cannot_write_through_a_link_in_the_extraction_folder",
    "PlatformPathsTests.Darwin_resolves_symlinks_missing_descendants_and_existing_unicode_aliases",
}


def read(path):
    return re.sub(r"\x1b\[[0-?]*[ -/]*[@-~]", "", path.read_text(encoding="utf-8-sig"))


def listed(path):
    output = read(path)
    counts = Counter(line.strip() for line in output.splitlines() if line.strip().startswith(PREFIX))
    reported = re.search(r"^Discovered (\d+) tests?\.$", output, re.M)
    if not counts or reported is None or int(reported[1]) != counts.total():
        raise ValueError(f"Discovery count disagrees with the test list in {path}")
    return counts


def check(directory, profile):
    discovered = listed(directory / "discovered.log")
    mounts = Counter({test: count for test, count in discovered.items() if test.startswith(MOUNT)})
    if not mounts:
        raise ValueError("Live mount suite is missing from discovery")
    expected = discovered
    if profile in {"hosted-mac", "live-mount"}:
        expected = discovered - mounts if profile == "hosted-mac" else mounts
        if listed(directory / "selected.log") != expected:
            raise ValueError(f"Unexpected discovery for {profile}")
        print(f"{profile}: {mounts.total()} live cases in full discovery")
    skip_allowlist = {
        "hosted-mac": MAC_SKIPS, "live-full": MAC_SKIPS, "live-mount": set(),
        "windows": WIN_SKIPS, "local-mac": MAC_SKIPS | {test.removeprefix(PREFIX).split("(")[0] for test in mounts},
    }[profile]
    results = read(directory / "tests.log")
    skip_matches = re.findall(r"^skipped " + re.escape(PREFIX) + r"([\w.]+)", results, re.M)
    unexpected = set(skip_matches) - skip_allowlist
    if unexpected:
        raise ValueError(f"Unexpected skipped tests: {sorted(unexpected)}")
    match = re.search(r"total:\s+(\d+)\s+failed:\s+(\d+)\s+succeeded:\s+(\d+)\s+skipped:\s+(\d+)", results)
    if match is None:
        raise ValueError("MTP test summary is missing")
    total, failed, succeeded, skipped = map(int, match.groups())
    if total != expected.total() or failed or not succeeded or succeeded + skipped != total or skipped != len(skip_matches):
        raise ValueError("MTP test totals disagree with discovery or accounted skips")
    print(f"{profile}: {total} discovered, {succeeded} passed, {skipped} platform skips, {failed} failed")


if __name__ == "__main__":
    try:
        directory, profile = sys.argv[1:]
        check(Path(directory), profile)
    except (ValueError, OSError, KeyError) as error:
        sys.exit(f"Test evidence failed: {error}")

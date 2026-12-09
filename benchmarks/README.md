# Texture pipeline benchmarks

Offline timings of every stage that turns source tiles into a DDS texture, on deterministic synthetic imagery encoded as
JPEG (no network, no X-Plane, no WinFsp). Each stage runs once to warm up, then 9 times (3 with `--quick`). It prints the
median and the fastest time, the bytes it allocated per run, and the first 16 hex digits of the SHA-256 of its output.

**The hashes matter as much as the times.** If two builds print the same hash for a stage, that stage produced the same
bytes in both. That is how the optimizations are shown to keep the textures exactly as they were.

## Run

From the repository root, in PowerShell:

```powershell
dotnet build benchmarks\OrthoStreamXP.Benchmarks -c Release
.\benchmarks\OrthoStreamXP.Benchmarks\bin\Release\net10.0-windows\win-x64\OrthoStreamXP.Benchmarks.exe --out benchmarks\results\mine.csv
```

Close X-Plane and other heavy programs first; the numbers move by 5-10 % with background load. The last line is the
sustained test: 20 full 4096 px builds, two at a time (as `dds-build-workers = 2`), with the allocation, garbage
collections, peak memory and GC pause time over all of them.

**Windows path length:** inside a very deep folder, the test runner and git can fail with "filename too long". A junction
to a short path fixes it, for example
`New-Item -ItemType Junction -Path C:\osx -Target <this repository>`, then build and run from `C:\osx`.

## Comparing with the original code

```powershell
git worktree add ..\osx-base main
Copy-Item -Recurse benchmarks\OrthoStreamXP.Benchmarks ..\osx-base\benchmarks\OrthoStreamXP.Benchmarks
# In ..\osx-base\src\OrthoStreamXP\OrthoStreamXP.csproj, add next to the Tests one:
#   <InternalsVisibleTo Include="OrthoStreamXP.Benchmarks" />
dotnet build ..\osx-base\benchmarks\OrthoStreamXP.Benchmarks -c Release
```

Run the two executables in turn, more than once, and compare the medians. `results\` holds the runs behind
`OPTIMIZATION-REPORT.md` (original-1/2 and optimized-1/2, alternated on the same machine).

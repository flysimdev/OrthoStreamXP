using System.Diagnostics;
using System.Globalization;
using Microsoft.Win32.SafeHandles;
using OrthoStreamXP.Scenery;
using OrthoStreamXP.Textures;

namespace OrthoStreamXP.Tests;

/// <summary>Exercises the real mount selected by the application with synthetic imagery.</summary>
public sealed class MountSmokeTests : IDisposable
{
    private const string Stem = "21904_35824_BI16";
    internal const string ReadProbePath = "OSXP_MOUNT_READ_PROBE";

    private readonly TempTree _tree = new();

    public void Dispose() => _tree.Dispose();

    private static IMountDriver RequireDriver()
    {
        IMountDriver driver = MountDrivers.Current;
        DriverInfo info = driver.Detect();
        if (Environment.GetEnvironmentVariable("CI") is null &&
            Environment.GetEnvironmentVariable("ORTHOSTREAMXP_FUSE_LIB") is null && info.Problem is null)
            Assert.SkipUnless(info.Installed, $"{info.Name} is not installed");
        Assert.True(info.Installed, info.Problem ?? $"Install {info.Name} to run live mount tests.");
        if (Environment.GetEnvironmentVariable("ORTHOSTREAMXP_EXPECTED_FUSE_BACKEND") is { } expected)
            Assert.Equal(expected, info.Name);
        TestContext.Current.TestOutputHelper?.WriteLine($"Mounted-path tests use {info.Name}.");
        return driver;
    }

    [Fact]
    public void A_real_mount_serves_a_texture_and_a_terrain_definition_then_unmounts()
    {
        IMountDriver driver = RequireDriver();
        string backing = _tree.WriteText("source/Earth nav data/café.dsf", "scenery");
        string terrain = _tree.WriteText($"source/terrain/{Stem}.ter",
            $"A\n800\nTERRAIN\nBASE_TEX_NOWRAP ../textures/{Stem}.dds\nDECAL_LIB lib/g10/decals/maquify_2_green_key.dcl\n");
        string authoredTerrain = File.ReadAllText(terrain);
        _tree.WritePngHeader("source/_textures/21904_35824_ZL16.png", 1024);
        _tree.WriteText("source/.DS_Store", "Finder metadata");
        string xplane = _tree.PathOf("xplane");
        Directory.CreateDirectory(Path.Join(xplane, "Custom Scenery"));
        _tree.WriteText("xplane/Resources/default scenery/1000 decals/library.txt",
            "A\n800\nLIBRARY\nEXPORT lib/g10/decals/maquify_2_green_key.dcl maquify_2_green_key.dcl\n");
        _tree.WriteText("xplane/Resources/default scenery/1000 decals/maquify_2_green_key.dcl",
            "A\n800\nDECAL\nDECAL_PARAMS_PROJ 25 25 0.8 0 0 0 0 0 0 0 0 0 0 0 1.5 shrub_dirt.png\n");
        using (var decalBitmap = new SkiaSharp.SKBitmap(new SkiaSharp.SKImageInfo(2, 1, SkiaSharp.SKColorType.Rgba8888, SkiaSharp.SKAlphaType.Unpremul)))
        {
            System.Runtime.InteropServices.Marshal.Copy(new byte[] { 0, 0, 0, 0, 255, 128, 64, 255 }, 0, decalBitmap.GetPixels(), 8);
            using SkiaSharp.SKData decalPng = decalBitmap.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
            _tree.WriteBytes("xplane/Resources/default scenery/1000 decals/shrub_dirt.png", decalPng.ToArray());
        }
        string mount = Path.Join(xplane, "Custom Scenery", "source");
        MountSettings settings = MountSettings.FromValues(TestSettings.Of(
            $"xplane = {xplane}", $"source = {_tree.PathOf("source")}", $"cache = {_tree.PathOf("cache")}",
            "texture-provider = synthetic", "level-change = -2", "track-aircraft = off", "night-lights = on"));
        Assert.True(settings.NightLights);

        var roots = new SceneryRoots(_tree.PathOf("source"), settings.Packages[0].Cache, null, settings.Textures);
        var cachedTexture = VirtualPath.Parse("/textures/21904_35840_BI16.dds");
        string cached = roots.CachePath(cachedTexture);
        DdsLayout cachedLayout = DdsLayout.For(settings.Textures.SizeFor(cachedTexture.Name)!.Value);
        byte[] raw = new byte[cachedLayout.Length];
        Dds.WriteHeader(raw, cachedLayout.Size, cachedLayout.Size, cachedLayout.Levels);
        Dds.FlatBlocks((int)(cachedLayout.Length - Dds.HeaderSize), 96, 132, 74).CopyTo(raw, Dds.HeaderSize);
        Directory.CreateDirectory(Path.GetDirectoryName(cached)!);
        File.WriteAllBytes(cached, raw);

        // Dispose stops without saving flight summaries to the user's history.
        using (MountSession.Start(settings, driver, TestContext.Current.CancellationToken))
        {
            if (OperatingSystem.IsMacOS()) Assert.True(MacOsStorage.HasMountAt(mount));
            byte[] dds = File.ReadAllBytes(Path.Join(mount, "textures", Stem + ".dds"));
            Assert.Equal("DDS "u8.ToArray(), dds[..4]);
            Assert.Equal(DdsLayout.For(2048).Length, dds.Length);

            string definition = Path.Join(mount, "terrain", Stem + ".ter");
            byte[] definitionBytes = File.ReadAllBytes(definition);
            Assert.Contains($"BASE_TEX_NOWRAP ../textures/{Stem}.dds", System.Text.Encoding.UTF8.GetString(definitionBytes), StringComparison.Ordinal);
            Assert.Equal(definitionBytes.Length, new FileInfo(definition).Length);
            Assert.Contains("LOAD_CENTER", System.Text.Encoding.UTF8.GetString(definitionBytes), StringComparison.Ordinal);
            Assert.Contains($"../{TerrainDecals.Folder}/shrub_dirt.png", System.Text.Encoding.UTF8.GetString(definitionBytes), StringComparison.Ordinal);
            byte[] decal = File.ReadAllBytes(Path.Join(mount, "terrain", "..", TerrainDecals.Folder, "shrub_dirt.png"));
            Assert.Equal([0x89, (byte)'P', (byte)'N', (byte)'G'], decal[..4]);
            string generated = File.ReadAllText(Path.Join(mount, "terrain", "21904_35840_BI16.ter"));
            Assert.Contains("BASE_TEX_NOWRAP ../textures/21904_35840_BI16.dds", generated, StringComparison.Ordinal);

            byte[] recoloured = (byte[])raw.Clone();
            PhotoColours.Apply(recoloured, 0, 8, PhotoColours.TableFor(SeasonState.Summer, settings.Exposure));
            Assert.False(raw.AsSpan().SequenceEqual(recoloured));
            Assert.Equal(recoloured, File.ReadAllBytes(Path.Join(mount, "textures", cachedTexture.Name)));

            using SafeFileHandle night = OpenMounted(Path.Join(mount, NightTextures.Folder, Stem + "_LIT.dds"));
            long length = RandomAccess.GetLength(night);
            Assert.Equal("DDS "u8.ToArray(), ReadExactly(night, 0, 4));
            Assert.Equal(new byte[8], ReadExactly(night, length - 8, 8));
            string mountedBacking = Assert.Single(Directory.GetFiles(Path.Join(mount, "Earth nav data")));
            Assert.Equal("café.dsf", Path.GetFileName(mountedBacking).Normalize());
            Assert.Equal("scenery", File.ReadAllText(mountedBacking));
            Assert.False(File.Exists(Path.Join(mount, "textures", "21904_35824_ZL16.dds")));
            Assert.False(File.Exists(Path.Join(mount, "absent")));
            if (OperatingSystem.IsMacOS()) Assert.False(File.Exists(Path.Join(mount, ".DS_Store")));

            Denied(() => File.OpenHandle(mountedBacking, FileMode.Open, FileAccess.Write).Dispose());
            Denied(() => File.OpenHandle(mountedBacking, FileMode.Truncate, FileAccess.Write).Dispose());
            Denied(() => File.AppendAllText(mountedBacking, "write"));
            Denied(() => File.WriteAllText(Path.Join(mount, "new-file"), ""));
            Denied(() => File.Move(mountedBacking, Path.Join(mount, "renamed")));
            Denied(() => File.Delete(mountedBacking));
            Denied(() => Directory.CreateDirectory(Path.Join(mount, "new-folder")));
            Denied(() => File.SetLastWriteTimeUtc(mountedBacking, DateTime.UnixEpoch));
            Assert.Equal("scenery", File.ReadAllText(mountedBacking));
        }

        Assert.Equal("scenery", File.ReadAllText(backing));
        Assert.Equal(authoredTerrain, File.ReadAllText(terrain));
        Assert.Equal(raw, File.ReadAllBytes(cached));
        Detached(mount);
    }

    [Fact]
    public async Task Reopen_reads_upgraded_bytes_immediately_and_an_open_handle_keeps_its_mip()
    {
        IMountDriver driver = RequireDriver();
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var disposables = new List<IDisposable>();
        ReadLog log = ReadLog.Start(_tree.PathOf("trace"));
        string mount = _tree.PathOf("mount");
        VirtualPath texture = VirtualPath.Of("textures", Stem + ".dds");
        long offset = 0;
        int half = 0;
        try
        {
            StreamingFixture setup = StreamingFixture.Create(_tree, disposables, hold: _ => held.Task, readLog: log);
            var overlay = new SceneryOverlay(setup.Roots, null, false, streamer: setup.Streamer);
            var files = new SceneryFileOperations(overlay, log, "live", null, null, null, null);
            StreamedTexture t = setup.Streamer.Get(texture)!;
            setup.FlyPast(t);
            int mip = t.BaseMip;
            half = t.Layout.LengthOf(mip) / 2;
            offset = t.Layout.Offset(mip);
            byte[] oldLevel = Dds.FlatLevel(t.Layout.SizeOf(mip), 96, 102, 80);
            DateTime before = TextureStreamer.VersionOf(t);
            string name = Path.Join(mount, "textures", texture.Name);
            using ISceneryMountHost host = driver.Create(files, "OrthoStreamXP");
            try
            {
                host.Mount(mount, 8);
                if (OperatingSystem.IsMacOS()) Assert.True(MacOsStorage.HasMountAt(mount));
                DateTime mountedBefore;
                using (SafeFileHandle first = OpenMounted(name))
                {
                    Assert.Equal(t.Layout.Length, RandomAccess.GetLength(first));
                    byte[] initial = ReadExactly(first, offset, half);
                    Assert.Equal(oldLevel[..half], initial);
                    mountedBefore = File.GetLastWriteTimeUtc(first);
                    Assert.True(setup.Streamer.RealFrom(t) > mip);
                    held.TrySetResult();
                    await Until(() => setup.Streamer.RealFrom(t) <= mip && TextureStreamer.VersionOf(t) > before);
                    Assert.Equal(oldLevel[half..], ReadExactly(first, offset + half, half));
                }

                byte[] expected = new byte[half];
                ReadAnswer reference = setup.Streamer.Read(t, new ReadCursor(), offset, expected);
                Assert.Equal(Served.Real, reference.Served);
                Assert.False(expected.AsSpan().SequenceEqual(oldLevel.AsSpan(0, half)));
                using (SafeFileHandle reopened = OpenMounted(name))
                {
                    Assert.Equal(expected, ReadExactly(reopened, offset, half));
                    Assert.Equal(t.Layout.Length, RandomAccess.GetLength(reopened));
                    DateTime written = File.GetLastWriteTimeUtc(reopened);
                    Assert.True(written >= mountedBefore);
                    Assert.InRange((written - TextureStreamer.VersionOf(t)).Duration(), TimeSpan.Zero, TimeSpan.FromSeconds(1));
                }
                await CheckAnotherProcessAsync(name, offset, expected);
            }
            finally
            {
                held.TrySetResult();
            }
            host.Unmount();
            await host.Completion.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        }
        finally
        {
            held.TrySetResult();
            foreach (IDisposable item in disposables.AsEnumerable().Reverse()) item.Dispose();
            log.Dispose();
        }

        string[][] events = File.ReadLines(log.ReadsPath).Skip(1).Select(row => row.Split(','))
            .Where(fields => fields[1] == "live" && fields[3] == texture.Display).ToArray();
        Assert.True(events.Count(fields => fields[2] == "open") >= 2, "The backend must open a new shared handle for the reload.");
        Assert.Contains(events, fields => Covers(fields, offset, half, "flat"));
        Assert.Contains(events, fields => Covers(fields, offset, half, "real"));
        Detached(mount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Unmounting_either_package_leaves_the_other_readable(bool reverse)
    {
        IMountDriver driver = RequireDriver();
        var first = Package("first");
        var second = Package("second");
        using var hostA = first.Host;
        using var hostB = second.Host;
        hostA.Mount(first.Mount, 4);
        hostB.Mount(second.Mount, 4);
        CancellationToken token = TestContext.Current.CancellationToken;
        Assert.Equal(["first", "second"], await Task.WhenAll(File.ReadAllTextAsync(first.MountedFile, token), File.ReadAllTextAsync(second.MountedFile, token)));
        if (reverse) (first, second) = (second, first);
        first.Host.Unmount();
        Detached(first.Mount);
        Assert.Equal(second.Name, await File.ReadAllTextAsync(second.MountedFile, token));
        string updated = second.Name.ToUpperInvariant();
        string replacement = _tree.WriteText($"{second.Name}/replacement", updated);
        using (SafeFileHandle original = OpenMounted(second.MountedFile))
        {
            byte[] expected = System.Text.Encoding.UTF8.GetBytes(second.Name);
            Assert.Equal(expected, ReadExactly(original, 0, expected.Length));
            if (!OperatingSystem.IsWindows())
            {
                File.Move(replacement, second.CachedFile, overwrite: true);
                Assert.Equal(expected, ReadExactly(original, 0, expected.Length));
            }
        }
        if (OperatingSystem.IsWindows())
        {
            // WinFsp dispatches the backing handle Close asynchronously after CloseHandle returns.
            DateTime deadline = DateTime.UtcNow + TimeSpan.FromSeconds(2);
            while (true)
            {
                try
                {
                    File.Move(replacement, second.CachedFile, overwrite: true);
                    break;
                }
                catch (Exception ex) when ((ex is UnauthorizedAccessException or IOException) && DateTime.UtcNow < deadline)
                {
                    await Task.Delay(20, token);
                }
            }
        }
        Assert.Equal(updated, await File.ReadAllTextAsync(second.MountedFile, token));
        second.Host.Unmount();
        Detached(second.Mount);

        (string Name, string Mount, string MountedFile, string CachedFile, ISceneryMountHost Host) Package(string name)
        {
            _tree.WriteText($"{name}/source/Earth nav data/data.dsf", "source");
            string cache = _tree.WriteText($"{name}/cache/Earth nav data/data.dsf", name);
            var roots = new SceneryRoots(_tree.PathOf($"{name}/source"), _tree.PathOf($"{name}/cache"), null, new TexturePlan(-2));
            var overlay = new SceneryOverlay(roots, null, false);
            string mount = _tree.PathOf($"{name}/mount");
            return (name, mount, Path.Join(mount, "Earth nav data", "data.dsf"), cache,
                driver.Create(new SceneryFileOperations(overlay, null, name, null, null, null, null), "OrthoStreamXP"));
        }
    }

    private async Task CheckAnotherProcessAsync(string path, long offset, byte[] expected)
    {
        string result = _tree.PathOf("child-read");
        var start = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            ArgumentList =
            {
                typeof(MountSmokeTests).Assembly.Location,
                "-method", "OrthoStreamXP.Tests.MountedReadProbeTests.Read_mounted_file_in_child",
            },
        };
        start.Environment[ReadProbePath] = path;
        start.Environment["OSXP_MOUNT_READ_OFFSET"] = offset.ToString(CultureInfo.InvariantCulture);
        start.Environment["OSXP_MOUNT_READ_LENGTH"] = expected.Length.ToString(CultureInfo.InvariantCulture);
        start.Environment["OSXP_MOUNT_READ_RESULT"] = result;
        using Process child = Process.Start(start)!;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        Task<string> stdout = child.StandardOutput.ReadToEndAsync(deadline.Token);
        Task<string> stderr = child.StandardError.ReadToEndAsync(deadline.Token);
        try
        {
            await child.WaitForExitAsync(deadline.Token);
            Assert.True(child.ExitCode == 0, await stdout + await stderr);
            Assert.Equal(expected, File.ReadAllBytes(result));
        }
        finally
        {
            if (!child.HasExited)
            {
                child.Kill();
                await child.WaitForExitAsync(CancellationToken.None);
            }
        }
    }

    private static void Denied(Action mutate)
    {
        Exception? error = Record.Exception(mutate);
        Assert.True(error is IOException or UnauthorizedAccessException, $"Expected a read-only filesystem error, got {error}.");
    }

    private static void Detached(string path)
    {
        if (OperatingSystem.IsMacOS()) Assert.False(MacOsStorage.HasMountAt(path));
        Assert.False(Directory.Exists(path));
    }

    internal static SafeFileHandle OpenMounted(string path) =>
        File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, FileOptions.RandomAccess);

    internal static byte[] ReadExactly(SafeFileHandle handle, long offset, int length)
    {
        byte[] bytes = new byte[length];
        Assert.Equal(length, RandomAccess.Read(handle, bytes, offset));
        return bytes;
    }

    private static bool Covers(string[] fields, long offset, int length, string served) =>
        fields[2] == "read" && fields[9] == served &&
        long.TryParse(fields[4], CultureInfo.InvariantCulture, out long start) && start <= offset &&
        int.TryParse(fields[5], CultureInfo.InvariantCulture, out int count) && start + count >= offset + length;

    private static async Task Until(Func<bool> condition)
    {
        var elapsed = Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(elapsed.Elapsed < TimeSpan.FromSeconds(20), "Timed out waiting for the real mip to be published.");
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }
    }
}

public sealed class MountedReadProbeTests
{
    [Fact]
    public void Read_mounted_file_in_child()
    {
        if (Environment.GetEnvironmentVariable(MountSmokeTests.ReadProbePath) is not { } path) return;
        long offset = long.Parse(Environment.GetEnvironmentVariable("OSXP_MOUNT_READ_OFFSET")!, CultureInfo.InvariantCulture);
        int length = int.Parse(Environment.GetEnvironmentVariable("OSXP_MOUNT_READ_LENGTH")!, CultureInfo.InvariantCulture);
        using SafeFileHandle handle = MountSmokeTests.OpenMounted(path);
        File.WriteAllBytes(Environment.GetEnvironmentVariable("OSXP_MOUNT_READ_RESULT")!, MountSmokeTests.ReadExactly(handle, offset, length));
    }
}

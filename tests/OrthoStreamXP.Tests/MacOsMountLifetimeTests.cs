using System.Diagnostics;
using OrthoStreamXP.Scenery;

namespace OrthoStreamXP.Tests;

public sealed class MacOsMountLifetimeTests
{
    private const string ChildRoot = "OSXP_MOUNT_LIFETIME_CHILD";

    [Theory]
    [InlineData("TERM")]
    [InlineData("INT")]
    public async Task A_signal_cancels_startup_and_waits_for_the_mount_to_be_removed(string signal)
    {
        if (!OperatingSystem.IsMacOS()) return;
        using var tree = new TempTree();
        string root = tree.PathOf("");
        var start = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            ArgumentList =
            {
                typeof(MacOsMountLifetimeTests).Assembly.Location,
                "-method", "OrthoStreamXP.Tests.MacOsMountLifetimeTests.Signal_child_exercises_startup_rollback",
            },
        };
        start.Environment[ChildRoot] = root;
        using Process child = Process.Start(start)!;
        CancellationToken token = TestContext.Current.CancellationToken;
        Task<string> stdout = child.StandardOutput.ReadToEndAsync(token);
        Task<string> stderr = child.StandardError.ReadToEndAsync(token);
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
            limit.CancelAfter(TimeSpan.FromSeconds(15));
            while (!File.Exists(Path.Join(root, "ready")) && !child.HasExited)
                await Task.Delay(20, limit.Token);
            Assert.True(File.Exists(Path.Join(root, "ready")), child.HasExited ? await stdout + await stderr : "");
            using Process send = Process.Start(new ProcessStartInfo("/bin/kill")
            {
                UseShellExecute = false,
                ArgumentList = { $"-{signal}", child.Id.ToString(System.Globalization.CultureInfo.InvariantCulture) },
            })!;
            await send.WaitForExitAsync(limit.Token);
            Assert.Equal(0, send.ExitCode);
            await child.WaitForExitAsync(limit.Token);
            // xUnit itself reports cancellation when it also receives SIGINT.
            Assert.True(File.Exists(Path.Join(root, "done")), await stdout + await stderr);
            if (signal == "TERM") Assert.Equal(0, child.ExitCode);
            Assert.False(Directory.Exists(Path.Join(root, "mount")));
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

    [Fact]
    public async Task Signal_child_exercises_startup_rollback()
    {
        if (!OperatingSystem.IsMacOS() || Environment.GetEnvironmentVariable(ChildRoot) is not { } root) return;
        Directory.CreateDirectory(Path.Join(root, "source", "Earth nav data"));
        MountSettings settings = MountSettings.FromValues(TestSettings.Of(
            $"source = {Path.Join(root, "source")}", $"cache = {Path.Join(root, "cache")}",
            $"mountpoint = {Path.Join(root, "mount")}", "track-aircraft = off"));
        await using var lifetime = new MacOsMountLifetime();
        var driver = new SignalDriver(Path.Join(root, "ready"), lifetime.StartupCancellation);
        Task<MountSession> start = lifetime.StartAsync(settings, driver);
        // The standalone xUnit child cancels its own test token on SIGINT too.
        await lifetime.Shutdown.WaitAsync(TimeSpan.FromSeconds(15), CancellationToken.None);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => start);
        File.WriteAllText(Path.Join(root, "done"), "");
    }

    private sealed class SignalDriver(string ready, CancellationToken cancellationToken) : IMountDriver
    {
        public DriverInfo Detect() => new("Signal test", true, new Uri("https://example.com"), null);
        public ISceneryMountHost Create(SceneryFileOperations files, string volumeLabel) => new Host(ready, cancellationToken);
    }

    private sealed class Host(string ready, CancellationToken cancellationToken) : ISceneryMountHost
    {
        private readonly TaskCompletionSource _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private string? _mountpoint;

        public Task Completion => _completion.Task;

        public void Mount(string mountpoint, int threads)
        {
            _mountpoint = mountpoint;
            Directory.CreateDirectory(mountpoint);
            File.WriteAllText(ready, "");
            if (!cancellationToken.WaitHandle.WaitOne(TimeSpan.FromSeconds(15)))
                throw new TimeoutException("Signal did not cancel mount startup.");
        }

        public void Unmount()
        {
            if (_mountpoint is { } path && Directory.Exists(path)) Directory.Delete(path);
            _completion.TrySetResult();
        }

        public void Dispose() => Unmount();
    }
}

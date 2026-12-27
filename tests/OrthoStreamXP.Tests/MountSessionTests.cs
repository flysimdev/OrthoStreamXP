using System.Collections.Concurrent;
using OrthoStreamXP.Scenery;

namespace OrthoStreamXP.Tests;

public sealed class MountSessionTests : IDisposable
{
    private readonly TempTree _tree = new();

    public void Dispose() => _tree.Dispose();

    private MountSettings Settings()
    {
        foreach (string name in new[] { "One", "Two", "Three" })
            Directory.CreateDirectory(_tree.PathOf($"packages/{name}/Earth nav data"));
        _tree.WriteText("simulator/Custom Scenery/scenery_packs.ini", "I\n1000 Version\nSCENERY\n\nSCENERY_PACK_DISABLED Custom Scenery/Unrelated/\n");
        return MountSettings.FromValues(TestSettings.Of(
            $"base-packages = {_tree.PathOf("packages")}", $"cache = {_tree.PathOf("cache")}",
            $"xplane = {_tree.PathOf("simulator")}", "track-aircraft = off"));
    }

    [Fact]
    public void Startup_rollback_unmounts_in_reverse_and_preserves_existing_scenery_entries()
    {
        var driver = new Driver();
        driver.OnMount = host => { if (host.Index == 1) throw new IOException("second mount failed"); };
        string ini = _tree.PathOf("simulator/Custom Scenery/scenery_packs.ini");
        MountSettings settings = Settings();
        var failure = Assert.Throws<IOException>(() => MountSession.Start(settings, driver, TestContext.Current.CancellationToken));
        Assert.Equal("second mount failed", failure.Message);
        Assert.Equal([2, 1, 0], driver.Detached);
        Assert.All(driver.Hosts, host => Assert.True(host.Disposed));
        Assert.Contains("SCENERY_PACK_DISABLED Custom Scenery/Unrelated/", File.ReadAllText(ini), StringComparison.Ordinal);
        Assert.DoesNotContain("Custom Scenery/One/", File.ReadAllText(ini), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Concurrent_stop_callers_share_teardown_and_a_failed_unmount_can_be_retried()
    {
        var driver = new Driver();
        using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken token = TestContext.Current.CancellationToken;
        using MountSession session = MountSession.Start(Settings(), driver, TestContext.Current.CancellationToken);
        driver.OnStop = host =>
        {
            if (host.Index != 1) return;
            entered.TrySetResult();
            Assert.True(release.Wait(TimeSpan.FromSeconds(10), token));
            throw new IOException("busy");
        };
        Task stop = session.StopAsync(hurry: true);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), token);
            Assert.Same(stop, session.StopAsync());
            Assert.False(stop.IsCompleted);
        }
        finally
        {
            release.Set();
        }

        Assert.Equal("busy", (await Assert.ThrowsAsync<IOException>(() => stop)).Message);
        Assert.Equal([0, 2], driver.Detached.Order());
        Assert.All(driver.Hosts, host => Assert.False(host.Disposed));
        driver.OnStop = null;

        session.Dispose();
        await session.Completion.WaitAsync(TimeSpan.FromSeconds(10), token);
        Assert.Equal([0, 1, 2], driver.Detached.Order());
        Assert.All(driver.Hosts, host => Assert.True(host.Disposed));
        Assert.Null(session.Report);
    }

    [Fact]
    public async Task Unexpected_detach_faults_session_completion_and_stops_other_packages()
    {
        var driver = new Driver();
        using MountSession session = MountSession.Start(Settings(), driver, TestContext.Current.CancellationToken);
        driver.Hosts[1].CompletionSource.SetException(new IOException("ejected"));
        var failure = await Assert.ThrowsAsync<IOException>(() =>
            session.Completion.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        Assert.Contains("ejected", failure.InnerException!.Message, StringComparison.Ordinal);
        await session.StopAsync();
        Assert.Equal([0, 1, 2], driver.Detached.Order());
    }

    internal sealed class Driver : IMountDriver
    {
        public List<Host> Hosts { get; } = [];
        public ConcurrentQueue<int> Detached { get; } = new();
        public Action<Host>? OnMount { get; set; }
        public Action<Host>? OnStop { get; set; }
        public DriverInfo Detect() => new("Test", true, new Uri("https://example.com"), null);
        public ISceneryMountHost Create(SceneryFileOperations files, string volumeLabel)
        {
            var host = new Host(this, Hosts.Count);
            Hosts.Add(host);
            return host;
        }
    }

    internal sealed class Host(Driver driver, int index) : ISceneryMountHost
    {
        public int Index { get; } = index;
        public bool Disposed { get; private set; }
        public TaskCompletionSource CompletionSource { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task Completion => CompletionSource.Task;

        public void Mount(string mountpoint, int threads) => driver.OnMount?.Invoke(this);

        public void Unmount()
        {
            driver.OnStop?.Invoke(this);
            driver.Detached.Enqueue(Index);
            CompletionSource.TrySetResult();
        }

        public void Dispose() => Disposed = true;
    }
}

using System.Diagnostics;
using System.Net.Sockets;
using System.Text;

namespace OrthoStreamXP.Tests;

public sealed class InstanceTests(ITestOutputHelper output) : IDisposable
{
    private static readonly TimeSpan TestWait = TimeSpan.FromSeconds(8);
    private readonly TempTree _tree = new();
    private readonly string _name = $@"Local\OrthoStreamXP.Tests.{Guid.NewGuid():N}";
    private readonly HashSet<string> _fallbacks = new(StringComparer.Ordinal);

    [Fact]
    public async Task Delayed_watcher_receives_a_signal_and_can_restore_again()
    {
        string root = _tree.PathOf("data");
        IInstanceFactory factory = Factory();
        CancellationToken token = TestContext.Current.CancellationToken;
        await using (IInstance primary = await factory.AcquireOrSignalAsync(root, token))
        {
            Assert.True(primary.IsPrimary);
            await using IInstance second = await factory.AcquireOrSignalAsync(root, token);
            Assert.False(second.IsPrimary);

            using var watchCancel = CancellationTokenSource.CreateLinkedTokenSource(token);
            var firstRestore = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var secondRestore = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            int restores = 0;
            Task watch = primary.WatchAsync(() =>
            {
                if (Interlocked.Increment(ref restores) == 1) firstRestore.TrySetResult();
                else secondRestore.TrySetResult();
            }, watchCancel.Token);
            try
            {
                await firstRestore.Task.WaitAsync(TestWait, token);
                await using IInstance third = await factory.AcquireOrSignalAsync(root, token);
                Assert.False(third.IsPrimary);
                await secondRestore.Task.WaitAsync(TestWait, token);
                Assert.Equal(2, restores);
            }
            finally
            {
                await watchCancel.CancelAsync();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => watch);
            }
        }

        await using IInstance reopened = await factory.AcquireOrSignalAsync(root, token);
        Assert.True(reopened.IsPrimary);
        TrackEndpoint(root);
    }

    [Fact]
    public async Task Concurrent_starts_elect_exactly_one_owner()
    {
        string root = _tree.PathOf("concurrent");
        IInstanceFactory factory = Factory();
        CancellationToken token = TestContext.Current.CancellationToken;
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<IInstance>[] contenders = Enumerable.Range(0, 6).Select(async _ =>
        {
            await start.Task.WaitAsync(token);
            return await factory.AcquireOrSignalAsync(root, token);
        }).ToArray();
        start.SetResult();

        try
        {
            var instances = await Task.WhenAll(contenders).WaitAsync(TestWait, token);
            Assert.Single(instances, instance => instance.IsPrimary);
            TrackEndpoint(root);
        }
        finally
        {
            foreach (Task<IInstance> contender in contenders)
                if (contender.IsCompletedSuccessfully) await (await contender).DisposeAsync();
        }
    }

    [Fact]
    public async Task A_real_child_accepts_activation_and_the_parent_recovers_ownership_after_a_kill()
    {
        string root = _tree.PathOf("child root");
        CancellationToken token = TestContext.Current.CancellationToken;
        using Process child = StartProbe("instance", root, _name);
        try
        {
            Assert.Equal("READY", await ReadLine(child, token));
            string? endpoint = TrackEndpoint(root);
            IInstanceFactory factory = Factory();
            await using IInstance secondary = await factory.AcquireOrSignalAsync(root, token);
            Assert.False(secondary.IsPrimary);
            Assert.Equal("ACTIVATED", await ReadLine(child, token));
            child.Kill();
            await child.WaitForExitAsync(token).WaitAsync(TestWait, token);

            if (OperatingSystem.IsMacOS())
                Assert.Equal(DarwinNative.SocketKind, MacOsInstanceFactory.ReadPath(endpoint!)?.Kind);

            await using (IInstance replacement = await factory.AcquireOrSignalAsync(root, token))
            {
                Assert.True(replacement.IsPrimary);
                if (OperatingSystem.IsMacOS())
                {
                    Assert.True(File.Exists(Path.Join(root, ".instance.lock")));
                    Assert.Equal(DarwinNative.SocketKind, MacOsInstanceFactory.ReadPath(endpoint!)?.Kind);
                }
            }

            if (OperatingSystem.IsMacOS())
                Assert.Null(MacOsInstanceFactory.ReadPath(endpoint!));
            output.WriteLine("InstanceProbe reached READY, acknowledged activation, was killed, and released election for a new primary.");
        }
        finally
        {
            if (!child.HasExited)
            {
                child.Kill();
                await child.WaitForExitAsync(token).WaitAsync(TestWait, token);
            }
        }
    }

    [Fact(Skip = "Requires Unix domain sockets and Darwin permissions", SkipUnless = nameof(IsMac))]
    public async Task Mac_rejects_unsafe_roots_lock_links_and_non_socket_endpoints()
    {
        if (!OperatingSystem.IsMacOS()) return;
        CancellationToken token = TestContext.Current.CancellationToken;
        IInstanceFactory factory = Factory();
        string root = _tree.PathOf("private");
        Directory.CreateDirectory(root, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        await Assert.ThrowsAsync<IOException>(() => factory.AcquireOrSignalAsync(root, token).AsTask());
        File.SetUnixFileMode(root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        string rootLink = _tree.PathOf("root-link");
        Directory.CreateSymbolicLink(rootLink, root);
        await Assert.ThrowsAsync<IOException>(() => factory.AcquireOrSignalAsync(rootLink, token).AsTask());

        string important = _tree.WriteText("important", "keep me");
        string lockPath = Path.Join(root, ".instance.lock");
        File.CreateSymbolicLink(lockPath, important);
        await Assert.ThrowsAsync<IOException>(() => factory.AcquireOrSignalAsync(root, token).AsTask());
        File.Delete(lockPath);

        string endpoint = TrackEndpoint(root)!;
        File.WriteAllText(endpoint, "regular file");
        await Assert.ThrowsAsync<IOException>(() => factory.AcquireOrSignalAsync(root, token).AsTask());
        Assert.Equal("regular file", File.ReadAllText(endpoint));
        File.Delete(endpoint);
        File.CreateSymbolicLink(endpoint, important);
        await Assert.ThrowsAsync<IOException>(() => factory.AcquireOrSignalAsync(root, token).AsTask());
        Assert.Equal("keep me", File.ReadAllText(important));
        File.Delete(endpoint);
    }

    [Fact(Skip = "Requires Unix domain sockets", SkipUnless = nameof(IsMac))]
    public async Task Mac_long_multibyte_paths_use_a_private_short_endpoint_and_allow_cancellation()
    {
        if (!OperatingSystem.IsMacOS()) return;
        CancellationToken token = TestContext.Current.CancellationToken;
        string root = _tree.PathOf(new string('界', 45));
        IInstanceFactory factory = Factory();
        await using IInstance primary = await factory.AcquireOrSignalAsync(root, token);
        Assert.True(primary.IsPrimary);
        string endpoint = TrackEndpoint(root)!;
        Assert.StartsWith("/tmp/orthostreamxp-", endpoint, StringComparison.Ordinal);
        Assert.True(Encoding.UTF8.GetByteCount(endpoint) <= 103);
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute,
            File.GetUnixFileMode(Path.GetDirectoryName(endpoint)!));

        using var stalled = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        await stalled.ConnectAsync(new UnixDomainSocketEndPoint(endpoint), token);
        using var cancelled = CancellationTokenSource.CreateLinkedTokenSource(token);
        cancelled.CancelAfter(TimeSpan.FromMilliseconds(30));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => factory.AcquireOrSignalAsync(root, cancelled.Token).AsTask());
    }

    [Fact(Skip = "Requires Unix domain sockets", SkipUnless = nameof(IsMac))]
    public async Task Mac_leaves_a_replaced_endpoint_alone_when_the_primary_closes()
    {
        if (!OperatingSystem.IsMacOS()) return;
        string root = _tree.PathOf("endpoint replacement");
        string endpoint;
        await using (IInstance primary = await Factory().AcquireOrSignalAsync(root, TestContext.Current.CancellationToken))
        {
            endpoint = TrackEndpoint(root)!;
            File.Delete(endpoint);
            File.WriteAllText(endpoint, "new file");
        }
        Assert.Equal("new file", File.ReadAllText(endpoint));
        File.Delete(endpoint);
    }

    private IInstanceFactory Factory() =>
        OperatingSystem.IsWindows() ? new WindowsInstanceFactory(_name) : Platform.Current.Instances;

    private string? TrackEndpoint(string root)
    {
        if (!OperatingSystem.IsMacOS()) return null;
        (string canonical, _) = MacOsStorage.ResolveAncestor(root);
        string path = MacOsInstanceFactory.Endpoint(canonical, DarwinNative.EffectiveUserId());
        if (path.StartsWith("/tmp/orthostreamxp-", StringComparison.Ordinal)) _fallbacks.Add(Path.GetDirectoryName(path)!);
        return path;
    }

    private static async Task<string?> ReadLine(Process child, CancellationToken token)
    {
        string? line = await child.StandardOutput.ReadLineAsync(token).AsTask().WaitAsync(TestWait, token);
        if (line is null && child.HasExited)
            throw new IOException($"InstanceProbe exited with {child.ExitCode}: {await child.StandardError.ReadToEndAsync(token)}");
        return line;
    }

    private static Process StartProbe(params string[] arguments)
    {
        string path = Path.Join(AppContext.BaseDirectory, "probe", "OrthoStreamXP.InstanceProbe.dll");
        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = Path.GetDirectoryName(path)!,
        };
        start.ArgumentList.Add(path);
        foreach (string argument in arguments) start.ArgumentList.Add(argument);
        return Process.Start(start) ?? throw new IOException("InstanceProbe did not start.");
    }

    public static bool IsMac => OperatingSystem.IsMacOS();

    public void Dispose()
    {
        _tree.Dispose();
        foreach (string folder in _fallbacks)
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
    }
}

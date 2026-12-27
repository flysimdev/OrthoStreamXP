using OrthoStreamXP.Gui;

namespace OrthoStreamXP.Tests;

public sealed class ShutdownTests
{
    [Fact]
    public async Task Forced_shutdown_completes_despite_an_open_prompt_and_a_delayed_dispatcher()
    {
        var posted = new System.Collections.Concurrent.ConcurrentQueue<Action>();
        var prompt = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        int mounts = 0, commits = 0;
        var shutdown = new ShutdownCoordinator(_ => prompt.Task, () => true,
            () => Task.CompletedTask, () => Task.CompletedTask, () => Task.CompletedTask,
            () => true, () => throw new InvalidOperationException("ordinary stop"),
            () =>
            {
                Interlocked.Increment(ref mounts);
                return Task.CompletedTask;
            }, _ => { }, posted.Enqueue, () => commits++);

        shutdown.RequestClose();
        shutdown.RequestClose();
        Assert.True(posted.TryDequeue(out Action? request));
        request();
        Assert.Empty(posted);

        await Task.WhenAll(shutdown.RequestSessionEnd(), shutdown.RequestSessionEnd()).WaitAsync(TestContext.Current.CancellationToken);
        Assert.Equal(1, mounts);
        Assert.False(shutdown.Committed);
        // Execute the posted commit from the dispatcher, after the UI-independent cleanup signalled.
        await WaitForPostAsync(posted, TestContext.Current.CancellationToken);
        Assert.True(posted.TryDequeue(out Action? commit));
        commit();
        prompt.SetResult(false);
        Assert.Equal(1, commits);
    }

    private static async Task WaitForPostAsync(System.Collections.Concurrent.ConcurrentQueue<Action> posted, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(2));
        while (posted.IsEmpty) await Task.Delay(10, timeout.Token);
    }

    [Fact]
    public async Task Ordinary_quit_waits_for_work_and_retries_after_a_refusal()
    {
        var callbacks = new Queue<Action>();
        var promptResults = new Queue<bool>([false, true, true]);
        var prompted = new List<int>();
        bool building = true, mounted = true, blocked = false;
        int stopped = 0, committed = 0;
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var shutdown = new ShutdownCoordinator(prompt =>
        {
            prompted.Add(prompt);
            return Task.FromResult(promptResults.Dequeue());
        }, () => building,
            () => { building = false; return Task.CompletedTask; }, () => Task.CompletedTask,
            () => Task.CompletedTask, () => mounted,
            () => { stopped++; mounted = false; return Task.CompletedTask; }, () => Task.CompletedTask,
            value => blocked = value, callbacks.Enqueue, () => { committed++; done.TrySetResult(); });

        shutdown.RequestClose();
        callbacks.Dequeue()();
        Assert.False(shutdown.IsShuttingDown);
        Assert.True(building);
        Assert.False(blocked);

        shutdown.RequestClose();
        shutdown.RequestClose();
        callbacks.Dequeue()();
        await done.Task.WaitAsync(TestContext.Current.CancellationToken);
        Assert.Equal([ShutdownCoordinator.BuildPrompt, ShutdownCoordinator.BuildPrompt, ShutdownCoordinator.MountPrompt], prompted);
        Assert.Equal(1, stopped);
        Assert.Equal(1, committed);
        Assert.True(blocked);
        Assert.Empty(callbacks);
    }

    [Fact]
    public async Task Ordinary_quit_waits_for_both_builders_before_the_mount()
    {
        var first = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var second = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stoppedMount = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Action? close = null;
        bool mounted = true;
        var shutdown = new ShutdownCoordinator(_ => Task.FromResult(true), () => true,
            () => Task.WhenAll(first.Task, second.Task), () => Task.CompletedTask, () => Task.CompletedTask,
            () => mounted, () =>
            {
                mounted = false;
                stoppedMount.TrySetResult();
                return Task.CompletedTask;
            }, () => Task.CompletedTask, _ => { }, action => close = action, () => finish.TrySetResult());

        shutdown.RequestClose();
        Assert.NotNull(close);
        close();
        Assert.False(stoppedMount.Task.IsCompleted);
        first.SetResult();
        Assert.False(stoppedMount.Task.IsCompleted);
        second.SetResult();
        await finish.Task.WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);
        Assert.True(stoppedMount.Task.IsCompletedSuccessfully);
    }

    [Fact]
    public async Task Forced_session_end_releases_the_native_wait_at_its_deadline()
    {
        var unmount = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource<Action>(TaskCreationOptions.RunContinuationsAsynchronously);
        int commits = 0;
        var shutdown = new ShutdownCoordinator(_ => throw new InvalidOperationException("forced close cannot prompt"),
            () => false, () => Task.CompletedTask, () => Task.CompletedTask, () => Task.CompletedTask, () => true,
            () => Task.CompletedTask, () => unmount.Task, _ => { }, action => finish.SetResult(action), () => commits++);
        try
        {
            await shutdown.RequestSessionEnd().WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.False(unmount.Task.IsCompleted);
            Action commit = await finish.Task.WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);
            commit();
            Assert.Equal(1, commits);
        }
        finally { unmount.TrySetResult(); }
    }

    [Theory]
    [InlineData("stale")]
    [InlineData("mount")]
    [InlineData("builder")]
    [InlineData("mutation")]
    [InlineData("cleanup")]
    [InlineData("forced")]
    [InlineData("desktop")]
    [InlineData("helper")]
    [InlineData("success")]
    public async Task Update_dispatch_requires_the_same_offer_and_completed_ordinary_shutdown(string scenario)
    {
        var order = new List<string>();
        var detached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var verifying = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var forcedCommit = new TaskCompletionSource<Action>(TaskCreationOptions.RunContinuationsAsynchronously);
        bool current = true, mounted = false, building = false, blocked = false;
        var shutdown = new ShutdownCoordinator(_ => throw new InvalidOperationException("updates cannot prompt for shutdown"),
            () => building, () => { order.Add("builders"); return Task.CompletedTask; }, () => Task.CompletedTask,
            () => { order.Add("settled"); return Task.CompletedTask; }, () => mounted,
            () => { order.Add("stopped"); return Task.CompletedTask; }, () => Task.CompletedTask,
            value =>
            {
                blocked = value;
                if (!value) return;
                order.Add("blocked");
                if (scenario is "stale" or "mutation") current = false;
                if (scenario == "mount") mounted = true;
                if (scenario == "builder") building = true;
            }, callback => forcedCommit.SetResult(callback), () => order.Add("finished"));

        Task Verify()
        {
            order.Add("verify");
            verifying.SetResult();
            return detached.Task;
        }
        void Restart()
        {
            order.Add("restart");
            if (scenario == "helper") throw new IOException("helper failed");
        }

        Task update = shutdown.RequestUpdateAsync(Restart, () => current, Verify);
        await shutdown.RequestUpdateAsync(() => throw new InvalidOperationException("duplicate apply"), () => false, Verify);

        if (scenario is "stale" or "mount" or "builder" or "mutation")
        {
            await update;
            Assert.False(shutdown.Committed);
            Assert.False(blocked);
            Assert.Equal(["blocked"], order);
            return;
        }

        CancellationToken token = TestContext.Current.CancellationToken;
        await verifying.Task.WaitAsync(token);
        Assert.False(shutdown.Committed);
        Assert.True(blocked);
        Assert.Equal(["blocked", "builders", "settled", "stopped", "verify"], order);
        if (scenario == "cleanup")
        {
            detached.SetException(new IOException("detach failed"));
            await Assert.ThrowsAsync<IOException>(() => update);
            Assert.False(blocked);
            Assert.False(shutdown.Committed);
            await shutdown.RequestUpdateAsync(Restart, () => current, () => Task.CompletedTask);
            shutdown.DispatchUpdate();
            Assert.Equal(1, order.Count(step => step == "restart"));
            return;
        }
        detached.SetResult();
        await update.WaitAsync(token);
        Assert.Equal("finished", order[^1]);

        if (scenario == "forced")
        {
            await shutdown.RequestSessionEnd().WaitAsync(token);
            (await forcedCommit.Task.WaitAsync(token))();
        }
        if (scenario == "helper") Assert.Throws<IOException>(() => shutdown.DispatchUpdate());
        else shutdown.DispatchUpdate(cleanupSucceeded: scenario != "desktop");
        shutdown.DispatchUpdate();
        Assert.Equal(scenario is "success" or "helper" ? 1 : 0, order.Count(step => step == "restart"));
    }

    [Theory]
    [InlineData(true, System.Runtime.InteropServices.Architecture.Arm64, "OrthoStreamXP.App.osx-arm64", "osx-arm64", true)]
    [InlineData(true, System.Runtime.InteropServices.Architecture.X64, "OrthoStreamXP.App.osx-x64", "osx-x64", true)]
    [InlineData(true, System.Runtime.InteropServices.Architecture.X64, "OrthoStreamXP.App.osx-arm64", "osx-arm64", false)]
    [InlineData(true, System.Runtime.InteropServices.Architecture.X64, "OrthoStreamXP.App.osx-x64", null, false)]
    [InlineData(true, System.Runtime.InteropServices.Architecture.Arm64, "OrthoStreamXP.App", "osx-arm64", false)]
    [InlineData(false, System.Runtime.InteropServices.Architecture.X64, "OrthoStreamXP.App", "win", true)]
    [InlineData(false, System.Runtime.InteropServices.Architecture.X64, "OrthoStreamXP.App", null, true)]
    [InlineData(false, System.Runtime.InteropServices.Architecture.X64, "OrthoStreamXP.App", "win-x64", false)]
    public void Packaged_updates_use_the_feed_for_the_process_architecture(bool macOs,
        System.Runtime.InteropServices.Architecture architecture, string id, string? channel, bool matches) =>
        Assert.Equal(matches, Setup.AppUpdates.FeedMatches(macOs, architecture, id, channel));
}

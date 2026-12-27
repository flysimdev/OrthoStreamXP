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
}

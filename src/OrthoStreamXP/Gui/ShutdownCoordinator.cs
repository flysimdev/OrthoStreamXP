namespace OrthoStreamXP.Gui;

/// <summary>Coordinates cancellable window close and UI-independent session-end cleanup.</summary>
internal sealed class ShutdownCoordinator(
    Func<int, Task<bool>> confirm,
    Func<bool> building,
    Func<Task> stopBuilds,
    Func<Task> cancelBuilds,
    Func<Task> settleMount,
    Func<bool> mounted,
    Func<Task> stopMount,
    Func<Task> fastStopMount,
    Action<bool> blockStarts,
    Action<Action> post,
    Action finish)
{
    public const int BuildPrompt = 0, MountPrompt = 1;
    private int _forced;
    private readonly TaskCompletionSource _forcedCleanup = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool _closing;
    public bool Committed { get; private set; }
    public bool IsShuttingDown => _closing || Volatile.Read(ref _forced) != 0 || Committed;

    public void RequestClose()
    {
        if (IsShuttingDown) return;
        _closing = true;
        post(() => _ = UiWork.RunAsync(CloseAsync));
    }

    private async Task CloseAsync()
    {
        try
        {
            if (Volatile.Read(ref _forced) != 0) return;
            if (building())
            {
                if (!await confirm(BuildPrompt).ConfigureAwait(true) || Volatile.Read(ref _forced) != 0) return;
                await stopBuilds().ConfigureAwait(true);
            }
            await settleMount().ConfigureAwait(true);
            if (Volatile.Read(ref _forced) != 0) return;
            if (mounted() && !await confirm(MountPrompt).ConfigureAwait(true)) return;
            if (Volatile.Read(ref _forced) != 0) return;
            blockStarts(true);
            // Operations may have started while the modal prompt was open.
            await stopBuilds().ConfigureAwait(true);
            await stopMount().ConfigureAwait(true);
            if (!mounted() && Volatile.Read(ref _forced) == 0) Commit();
        }
        finally
        {
            _closing = false;
            if (!Committed && Volatile.Read(ref _forced) == 0) blockStarts(false);
        }
    }

    public Task RequestSessionEnd()
    {
        if (Interlocked.Exchange(ref _forced, 1) == 0)
        {
            blockStarts(true);
            _ = Task.Run(FastCloseAsync);
        }
        return _forcedCleanup.Task;
    }

    private async Task FastCloseAsync()
    {
        Task cleanup = Task.WhenAll(fastStopMount(), cancelBuilds());
        try
        {
            await cleanup.WaitAsync(TimeSpan.FromSeconds(4)).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            Log.Warning("Session end timed out waiting for mount cleanup");
            UiWork.Observe(() => cleanup);
        }
        catch (Exception ex)
        {
            Log.Error("Session end could not clean up the mount", ex);
        }
        finally
        {
            _forcedCleanup.TrySetResult();
            post(Commit);
        }
    }

    private void Commit()
    {
        if (Committed) return;
        Committed = true;
        finish();
    }
}

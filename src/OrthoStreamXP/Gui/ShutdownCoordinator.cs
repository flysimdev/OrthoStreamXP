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
    private readonly Lock _dispatchGate = new();
    private int _forced;
    private Action? _restart;
    private long _updateFaultBaseline;
    public bool HasUpdate => _restart is not null;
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

    public async Task RequestUpdateAsync(Action restart, Func<bool> current, Func<Task> verifyDetached)
    {
        if (IsShuttingDown || building() || mounted() || !current()) return;
        _closing = true;
        try
        {
            _updateFaultBaseline = UiWork.Failures;
            blockStarts(true);
            if (Volatile.Read(ref _forced) != 0 || building() || mounted() || !current()) return;
            await stopBuilds().ConfigureAwait(true);
            await settleMount().ConfigureAwait(true);
            if (Volatile.Read(ref _forced) != 0 || building() || mounted() || !current()) return;
            await stopMount().ConfigureAwait(true);
            await verifyDetached().ConfigureAwait(true);
            if (Volatile.Read(ref _forced) != 0 || mounted() || !current()) return;
            _restart = restart;
            Commit();
        }
        finally
        {
            _closing = false;
            if (!Committed && Volatile.Read(ref _forced) == 0) blockStarts(false);
        }
    }

    public void DispatchUpdate(bool cleanupSucceeded = true)
    {
        lock (_dispatchGate)
        {
            Action? restart = _restart;
            _restart = null;
            if (_forced != 0 || !Committed || !cleanupSucceeded || restart is null) return;
            if (UiWork.Failures != _updateFaultBaseline)
                throw new InvalidOperationException("A background operation failed during update shutdown.");
            restart();
        }
    }

    public Task RequestSessionEnd()
    {
        bool first;
        lock (_dispatchGate) first = Interlocked.Exchange(ref _forced, 1) == 0;
        if (first)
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

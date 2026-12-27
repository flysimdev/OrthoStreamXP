namespace OrthoStreamXP.Gui;

/// <summary>A command with one observed invocation at a time.</summary>
internal sealed class AsyncRelayCommand(
    Func<CancellationToken, Task> execute,
    Func<bool>? canExecute = null,
    Action<Exception>? report = null,
    CancellationToken lifetime = default) : ObservedCommand
{
    private int _running;

    public override bool CanExecute(object? parameter) =>
        Volatile.Read(ref _running) == 0 && !lifetime.IsCancellationRequested && (canExecute?.Invoke() ?? true);

    public override async void Execute(object? parameter) => await ExecuteAsync().ConfigureAwait(true);

    public Task ExecuteAsync() => UiWork.Start(async () =>
    {
        if (!CanExecute(null) || Interlocked.CompareExchange(ref _running, 1, 0) != 0) return;
        try
        {
            RelayCommand.Refresh();
            await execute(lifetime).ConfigureAwait(true);
        }
        finally
        {
            Volatile.Write(ref _running, 0);
            RelayCommand.Refresh();
        }
    }, report, lifetime);
}

/// <summary>Observes tasks started by UI callbacks that have no async return channel.</summary>
internal static class UiWork
{
    internal static Action<Exception>? ReportError { get; set; }

    private static readonly Lock Gate = new();
    private static readonly HashSet<Task> Running = [];
    private static long _failures;
    public static long Failures => Interlocked.Read(ref _failures);

    public static void Observe(Func<Task> work, CancellationToken lifetime = default) => _ = Start(work, lifetime: lifetime);

    public static Task Start(Func<Task> work, Action<Exception>? report = null, CancellationToken lifetime = default)
    {
        Task task = RunAsync(work, report, lifetime);
        if (task.IsCompleted) return task;
        lock (Gate) Running.Add(task);
        _ = task.ContinueWith(static completed =>
        {
            lock (Gate) Running.Remove(completed);
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return task;
    }

    public static Task JoinAsync()
    {
        lock (Gate) return Task.WhenAll(Running);
    }

    public static async Task RunAsync(Func<Task> work, Action<Exception>? report = null, CancellationToken lifetime = default)
    {
        try
        {
            lifetime.ThrowIfCancellationRequested();
            await work().ConfigureAwait(true);
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception ex)
        {
            Interlocked.Increment(ref _failures);
            Log.Error("A desktop operation failed", ex);
            try
            {
                (report ?? ReportError)?.Invoke(ex);
            }
            catch (Exception reportingError)
            {
                Log.Error("Could not report a desktop error", reportingError);
            }
        }
    }
}

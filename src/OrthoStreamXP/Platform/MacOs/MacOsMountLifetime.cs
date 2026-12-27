using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace OrthoStreamXP;

/// <summary>Owns the Mac application's signal registration and joins mount startup before shutdown.</summary>
[SupportedOSPlatform("macos")]
internal sealed class MacOsMountLifetime : IAsyncDisposable
{
    private readonly Lock _gate = new();
    private readonly CancellationTokenSource _startup = new();
    private readonly TaskCompletionSource _shutdown = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly PosixSignalRegistration _terminate;
    private readonly PosixSignalRegistration _interrupt;
    private Task<MountSession>? _starting;
    private int _requested, _disposed;

    private readonly Func<Task>? _sessionEnding;

    public MacOsMountLifetime(Func<Task>? sessionEnding = null)
    {
        _sessionEnding = sessionEnding;
        _terminate = PosixSignalRegistration.Create(PosixSignal.SIGTERM, Handle);
        try
        {
            _interrupt = PosixSignalRegistration.Create(PosixSignal.SIGINT, Handle);
        }
        catch
        {
            _terminate.Dispose();
            _startup.Dispose();
            throw;
        }
    }

    public Task Shutdown => _shutdown.Task;
    public CancellationToken StartupCancellation => _startup.Token;

    public Task<MountSession> StartAsync(MountSettings settings, IMountDriver driver)
    {
        lock (_gate)
        {
            if (_requested != 0) throw new OperationCanceledException("The application is shutting down.");
            if (_starting is { IsCompleted: false } || _starting is { IsCompletedSuccessfully: true } started &&
                !started.Result.Completion.IsCompleted)
                throw new InvalidOperationException("A mount session is already active.");
            return _starting = Task.Run(() => MountSession.Start(settings, driver, _startup.Token), _startup.Token);
        }
    }

    private void Handle(PosixSignalContext context)
    {
        context.Cancel = true;
        RequestShutdown();
    }

    public void RequestShutdown()
    {
        if (Interlocked.Exchange(ref _requested, 1) == 0)
            _ = Task.Run(StopAsync);
    }

    private async Task StopAsync()
    {
        try
        {
            await _startup.CancelAsync().ConfigureAwait(false);
            if (_sessionEnding is not null) await _sessionEnding().ConfigureAwait(false);
            Task<MountSession>? start;
            lock (_gate) start = _starting;
            if (start is not null)
            {
                try
                {
                    MountSession session = await start.ConfigureAwait(false);
                    await session.StopAsync(hurry: true).ConfigureAwait(false);
                }
                catch (OperationCanceledException ex) when (ex.CancellationToken == _startup.Token && !ex.Data.Contains("Mount cleanup"))
                {
                    // Start rolled back after the signal.
                }
            }
            _shutdown.TrySetResult();
        }
        catch (Exception ex)
        {
            _shutdown.TrySetException(ex);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_sessionEnding is null) RequestShutdown();
        try
        {
            if (Volatile.Read(ref _requested) != 0) await Shutdown.ConfigureAwait(false);
        }
        finally
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                _interrupt.Dispose();
                _terminate.Dispose();
                _startup.Dispose();
            }
        }
    }
}

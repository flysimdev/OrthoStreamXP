using System.Diagnostics;
using System.Runtime.Versioning;

namespace OrthoStreamXP;

[SupportedOSPlatform("windows")]
internal sealed class WindowsInstanceFactory(string name = @"Local\OrthoStreamXP.Window") : IInstanceFactory
{
    private readonly string _activateName = name + ".Activate";

    public async ValueTask<IInstance> AcquireOrSignalAsync(string root, CancellationToken cancellationToken)
    {
        long started = Stopwatch.GetTimestamp();
        do
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (TryElect() is { } primary) return primary;
            if (EventWaitHandle.TryOpenExisting(_activateName, out EventWaitHandle? request))
            {
                using (request)
                {
                    if (!request.Set()) throw new IOException("Could not signal the existing OrthoStreamXP window.");
                }
                return SecondaryInstance.Signaled;
            }
            await Task.Delay(50, cancellationToken).ConfigureAwait(false);
        } while (Stopwatch.GetElapsedTime(started) < TimeSpan.FromSeconds(3));
        throw new IOException("The existing OrthoStreamXP window did not accept activation.");
    }

    private WindowsInstance? TryElect() => WindowsInstance.TryAcquire(name, _activateName);
}

[SupportedOSPlatform("windows")]
internal sealed class WindowsInstance : IInstance
{
    private readonly ManualResetEventSlim _release = new(false);
    private readonly Thread _owner;
    private readonly EventWaitHandle _event;
    private readonly RegisteredWaitHandle _registration;
    private readonly InstanceSignals _requests = new();
    private int _disposed;

    private WindowsInstance(Thread owner, ManualResetEventSlim release, EventWaitHandle activateEvent)
    {
        _owner = owner;
        _release = release;
        _event = activateEvent;
        try
        {
            _registration = ThreadPool.RegisterWaitForSingleObject(_event, (_, _) => _requests.Queue(),
                null, Timeout.Infinite, executeOnlyOnce: false);
        }
        catch
        {
            _release.Set();
            _owner.Join();
            _release.Dispose();
            _event.Dispose();
            throw;
        }
    }

    public static WindowsInstance? TryAcquire(string mutexName, string activateName)
    {
        var ready = new ManualResetEventSlim(false);
        var release = new ManualResetEventSlim(false);
        bool acquired = false;
        Exception? failure = null;
        var owner = new Thread(() =>
        {
            try
            {
                using var election = new Mutex(initiallyOwned: false, mutexName);
                try
                {
                    acquired = election.WaitOne(0);
                }
                catch (AbandonedMutexException)
                {
                    acquired = true;
                }
                ready.Set();
                if (!acquired) return;
                try
                {
                    release.Wait();
                }
                finally
                {
                    election.ReleaseMutex();
                }
            }
            catch (Exception ex)
            {
                failure = ex;
                ready.Set();
            }
        })
        {
            IsBackground = true,
            Name = "OrthoStreamXP.InstanceOwner",
        };
        owner.Start();
        ready.Wait();
        ready.Dispose();
        if (failure is not null)
        {
            owner.Join();
            release.Dispose();
            throw failure;
        }
        if (!acquired)
        {
            owner.Join();
            release.Dispose();
            return null;
        }
        try
        {
            var activateEvent = new EventWaitHandle(false, EventResetMode.AutoReset, activateName);
            return new WindowsInstance(owner, release, activateEvent);
        }
        catch
        {
            release.Set();
            owner.Join();
            release.Dispose();
            throw;
        }
    }

    public bool IsPrimary => true;

    public Task WatchAsync(Action activate, CancellationToken cancellationToken) =>
        _requests.WatchAsync(activate, cancellationToken);

    public ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return ValueTask.CompletedTask;
        try
        {
            using var completed = new ManualResetEvent(false);
            if (_registration.Unregister(completed)) completed.WaitOne();
        }
        finally
        {
            _requests.Close();
            _event.Dispose();
            _release.Set();
            _owner.Join();
            _release.Dispose();
        }
        return ValueTask.CompletedTask;
    }
}

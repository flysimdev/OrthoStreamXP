using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using OrthoStreamXP.Scenery;

namespace OrthoStreamXP;

internal sealed class MacOsFuseMountDriver : IMountDriver
{
    public DriverInfo Detect() => MacOsFuseDiscovery.Detect();

    public ISceneryMountHost Create(SceneryFileOperations files, string volumeLabel) =>
        OperatingSystem.IsMacOS() ? new MacOsFuseMountHost(files, volumeLabel) : throw new PlatformNotSupportedException();
}

[SupportedOSPlatform("macos")]
internal sealed class MacOsFuseMountHost(SceneryFileOperations files, string volumeLabel) : ISceneryMountHost
{
    private readonly Lock _gate = new();
    private readonly TaskCompletionSource _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private GCHandle _root;
    private nint _session;
    private string? _mountpoint;
    private int _stopping;

    public Task Completion => _completion.Task;

    public void Mount(string mountpoint, int threads)
    {
        lock (_gate)
        {
            if (_mountpoint is not null || _stopping != 0) throw new InvalidOperationException("Mount hosts are single use.");
            _mountpoint = mountpoint;
            var filesystem = new MacOsFuseFileSystem(files, LoopEnded);
            _root = GCHandle.Alloc(filesystem);
            bool mounted = false;
            try
            {
                MacOsFuseNative.Mount(mountpoint, volumeLabel, checked((uint)threads), GCHandle.ToIntPtr(_root), out _session);
                mounted = true;
            }
            finally
            {
                if (!mounted)
                {
                    Volatile.Write(ref _stopping, 1);
                    if (_session == 0) ReleaseCallbacks();
                    else _ = RetryAsync();
                }
            }
        }
    }

    private void LoopEnded(int status)
    {
        if (Volatile.Read(ref _stopping) == 0)
            _completion.TrySetException(new IOException($"The libfuse loop at '{_mountpoint}' exited unexpectedly (status {status})."));
    }

    public void Unmount()
    {
        lock (_gate)
        {
            Volatile.Write(ref _stopping, 1);
            if (_session != 0)
            {
                int result = MacOsFuseNative.Unmount(_session);
                if (result != 0)
                    throw new IOException($"Could not finish detaching '{_mountpoint}' (Darwin errno {-result}). Verify its mount and directory before retrying.");
                _session = 0;
            }
            ReleaseCallbacks();
            _completion.TrySetResult();
        }
    }

    private void ReleaseCallbacks()
    {
        if (!_root.IsAllocated) return;
        ((MacOsFuseFileSystem)_root.Target!).Drain();
        _root.Free();
    }

    private async Task RetryAsync()
    {
        while (true)
        {
            await Task.Delay(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            try
            {
                Unmount();
                return;
            }
            catch (IOException ex)
            {
                Log.Error("Waiting for failed macOS mount to release its resources", ex);
            }
        }
    }

    public void Dispose() => Unmount();
}

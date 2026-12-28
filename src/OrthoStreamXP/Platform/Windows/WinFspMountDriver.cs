using System.Runtime.Versioning;
using Fsp;
using OrthoStreamXP.Scenery;

namespace OrthoStreamXP;

[SupportedOSPlatform("windows")]
internal sealed class WinFspMountDriver : IMountDriver
{
    private static readonly Uri Help = new("https://winfsp.dev/rel/");

    public DriverInfo Detect() => new("WinFsp", WindowsDriver.IsInstalled(), Help, null);

    public ISceneryMountHost Create(SceneryFileOperations files, string volumeLabel) =>
        new WinFspMountHost(files, volumeLabel);
}

[SupportedOSPlatform("windows")]
internal sealed class WinFspMountHost(SceneryFileOperations files, string label) : ISceneryMountHost
{
    private readonly Lock _gate = new();
    private readonly TaskCompletionSource _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private FileSystemHost? _host;
    private string? _mountpoint;
    private int _stopping;

    public Task Completion => _completion.Task;

    public void Mount(string mountpoint, int threads)
    {
        lock (_gate)
        {
            if (_mountpoint is not null || _stopping != 0) throw new InvalidOperationException("Mount hosts are single use.");
            _mountpoint = mountpoint;
            var host = new FileSystemHost(new WinFspFileSystem(files, label, DispatcherStopped));
            try
            {
                int status = host.MountEx(mountpoint, checked((uint)threads), null, false, 0);
                if (status < 0) throw new IOException($"WinFsp could not mount {mountpoint} (NTSTATUS 0x{status:X8}); is WinFsp installed?");
                _host = host;
            }
            catch
            {
                host.Dispose();
                throw;
            }
        }
    }

    private void DispatcherStopped(bool normally)
    {
        if (!normally && Volatile.Read(ref _stopping) == 0)
            _completion.TrySetException(new IOException($"WinFsp detached '{_mountpoint}' unexpectedly."));
    }

    public void Unmount()
    {
        lock (_gate)
        {
            Volatile.Write(ref _stopping, 1);
            _host?.Unmount();
            _host = null;
            _completion.TrySetResult();
        }
    }

    public void Dispose() => Unmount();
}

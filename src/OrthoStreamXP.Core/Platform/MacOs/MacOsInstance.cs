using System.Net.Sockets;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace OrthoStreamXP;

[SupportedOSPlatform("macos")]
internal sealed class MacOsInstance : IInstance
{
    private readonly SafeFileHandle _ownership;
    private readonly Socket _listener;
    private readonly string _path;
    private readonly DarwinStat _endpoint;
    private readonly InstanceSignals _requests = new();
    private readonly CancellationTokenSource _shutdown = new();
    private readonly Task _accept;
    private int _disposed;

    private MacOsInstance(SafeFileHandle ownership, Socket listener, string path, DarwinStat endpoint)
    {
        _ownership = ownership;
        _listener = listener;
        _path = path;
        _endpoint = endpoint;
        _accept = AcceptAsync(_shutdown.Token);
    }

    public bool IsPrimary => true;

    public Task WatchAsync(Action activate, CancellationToken cancellationToken) =>
        _requests.WatchAsync(activate, cancellationToken);

    internal static MacOsInstance Listen(SafeFileHandle ownership, string path, uint user)
    {
        if (MacOsInstanceFactory.ReadPath(path) is { } stale)
        {
            if (stale.Kind != DarwinNative.SocketKind || stale.User != user)
                throw new IOException($"Activation endpoint is not a user-owned socket: {path}");
            File.Delete(path);
        }

        var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        DarwinStat? bound = null;
        try
        {
            // The instance owns pathname cleanup and checks the inode before unlinking.
            listener.Bind(new ActivationEndpoint(path));
            bound = MacOsInstanceFactory.ReadPath(path);
            if (bound is not { } endpoint || endpoint.Kind != DarwinNative.SocketKind || endpoint.User != user)
                throw new IOException($"Could not verify the bound activation endpoint: {path}");
            listener.Listen(16);
            return new(ownership, listener, path, endpoint);
        }
        catch
        {
            listener.Dispose();
            if (bound is { } endpoint && endpoint.Kind == DarwinNative.SocketKind && endpoint.User == user)
                RemoveEndpoint(path, endpoint);
            throw;
        }
    }

    private async Task AcceptAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (true)
            {
                using Socket client = await _listener.AcceptAsync(cancellationToken).ConfigureAwait(false);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromMilliseconds(500));
                try
                {
                    byte[] message = new byte[1];
                    if (await client.ReceiveAsync(message, SocketFlags.None, timeout.Token).ConfigureAwait(false) == 1
                        && message[0] == MacOsInstanceFactory.Activate && _requests.Queue())
                        _ = await client.SendAsync(message, SocketFlags.None, timeout.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    // A silent client cannot hold up the listener indefinitely.
                }
                catch (SocketException ex)
                {
                    Log.Detail($"Activation client disconnected: {ex.Message}");
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        try
        {
            await _shutdown.CancelAsync().ConfigureAwait(false);
            await _accept.ConfigureAwait(false);
        }
        finally
        {
            _requests.Close();
            _shutdown.Dispose();
            _listener.Dispose();
            try
            {
                RemoveEndpoint(_path, _endpoint);
            }
            finally
            {
                _ownership.Dispose();
            }
        }
    }

    private static void RemoveEndpoint(string path, DarwinStat owned)
    {
        if (MacOsInstanceFactory.ReadPath(path) is { } current && current.Kind == DarwinNative.SocketKind
            && current.User == owned.User && current.Device == owned.Device && current.Inode == owned.Inode)
            File.Delete(path);
    }

    // Socket treats UnixDomainSocketEndPoint passed directly to Bind as owning the pathname.
    // Keep that ownership here so closing the descriptor cannot unlink a replaced endpoint.
    private sealed class ActivationEndpoint(string path) : System.Net.EndPoint
    {
        private readonly UnixDomainSocketEndPoint _socketAddress = new(path);
        public override AddressFamily AddressFamily => AddressFamily.Unix;
        public override System.Net.SocketAddress Serialize() => _socketAddress.Serialize();
        public override System.Net.EndPoint Create(System.Net.SocketAddress socketAddress) => _socketAddress.Create(socketAddress);
    }
}

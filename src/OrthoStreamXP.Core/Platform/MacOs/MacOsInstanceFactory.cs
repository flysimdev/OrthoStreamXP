using System.Diagnostics;
using System.Globalization;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace OrthoStreamXP;

[SupportedOSPlatform("macos")]
internal sealed class MacOsInstanceFactory : IInstanceFactory
{
    internal const int Interrupted = 4;
    private const int AlreadyExists = 17, WouldBlock = 35;
    private const int ReadWrite = 0x0002, NonBlocking = 0x00000004, NoFollow = 0x00000100, CloseOnExec = 0x01000000;
    private const int ExclusiveNonBlocking = 6;
    internal const byte Activate = 1;
    private const UnixFileMode PrivateDirectory = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
    private static readonly TimeSpan RetryFor = TimeSpan.FromSeconds(3);

    public async ValueTask<IInstance> AcquireOrSignalAsync(string root, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        uint user = DarwinNative.EffectiveUserId();
        root = PathIdentity.FullPath(root);
        RequirePrivateDirectory(root, user);
        (string canonical, _) = MacOsStorage.ResolveAncestor(root);
        RequirePrivateDirectory(canonical, user);
        string lockPath = Path.Join(canonical, ".instance.lock");
        string socketPath = Endpoint(canonical, user);

        long start = Stopwatch.GetTimestamp();
        int delay = 20;
        do
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (TryLock(lockPath, user) is { } ownership)
            {
                try
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    return MacOsInstance.Listen(ownership, socketPath, user);
                }
                catch
                {
                    ownership.Dispose();
                    throw;
                }
            }

            TimeSpan remaining = RetryFor - Stopwatch.GetElapsedTime(start);
            if (remaining <= TimeSpan.Zero) break;
            if (await TrySignalAsync(socketPath, remaining, cancellationToken).ConfigureAwait(false))
                return SecondaryInstance.Signaled;

            remaining = RetryFor - Stopwatch.GetElapsedTime(start);
            if (remaining <= TimeSpan.Zero) break;
            await Task.Delay(TimeSpan.FromMilliseconds(Math.Min(delay, remaining.TotalMilliseconds)), cancellationToken)
                .ConfigureAwait(false);
            delay = Math.Min(delay * 2, 200);
        } while (Stopwatch.GetElapsedTime(start) < RetryFor);

        cancellationToken.ThrowIfCancellationRequested();
        throw new IOException("The existing OrthoStreamXP instance did not acknowledge activation.");
    }

    internal static string Endpoint(string canonicalRoot, uint user)
    {
        string socket = Path.Join(canonicalRoot, ".activate.sock");
        if (Encoding.UTF8.GetByteCount(socket) <= 103) return socket;

        string digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonicalRoot)));
        string fallback = string.Create(CultureInfo.InvariantCulture, $"/tmp/orthostreamxp-{user}-{digest[..32]}");
        RequirePrivateDirectory(fallback, user);
        return Path.Join(fallback, ".activate.sock");
    }

    private static void RequirePrivateDirectory(string path, uint user)
    {
        if (ReadPath(path) is null) Directory.CreateDirectory(path, PrivateDirectory);
        if (ReadPath(path) is not { } stat || stat.Kind != DarwinNative.DirectoryKind
            || stat.User != user || (stat.Mode & 0x1ff) != (int)PrivateDirectory)
            throw new IOException($"Instance directory must be owned by the current user and have mode 0700: {path}");
    }

    internal static DarwinStat? ReadPath(string path)
    {
        int error;
        do
        {
            if (DarwinNative.LStat(path, out DarwinStat stat) == 0) return stat;
            error = Marshal.GetLastPInvokeError();
        } while (error == Interrupted);
        return error == DarwinNative.Missing ? null : throw Failure("inspect", path, error);
    }

    private static SafeFileHandle? TryLock(string path, uint user)
    {
        if (ReadPath(path) is not { } stat)
        {
            CreateLockFile(path);
            stat = ReadPath(path) ?? throw new IOException($"Instance lock disappeared: {path}");
        }
        RequireLockFile(path, stat, user);

        int descriptor, error = 0;
        do
        {
            descriptor = DarwinNative.OpenExisting(path, ReadWrite | NonBlocking | NoFollow | CloseOnExec);
            if (descriptor < 0) error = Marshal.GetLastPInvokeError();
        } while (descriptor < 0 && error == Interrupted);
        if (descriptor < 0) throw Failure("open", path, error);

        var handle = new SafeFileHandle(descriptor, ownsHandle: true);
        try
        {
            if (DarwinNative.FStat(handle, out DarwinStat opened) != 0)
                throw Failure("inspect the open descriptor for", path, Marshal.GetLastPInvokeError());
            RequireLockFile(path, opened, user);
            if (opened.Device != stat.Device || opened.Inode != stat.Inode)
                throw new IOException($"Instance lock changed during startup: {path}");

            do
            {
                if (DarwinNative.Flock(handle, ExclusiveNonBlocking) == 0) return handle;
                error = Marshal.GetLastPInvokeError();
            } while (error == Interrupted);

            if (error != WouldBlock) throw Failure("lock", path, error);
        }
        catch
        {
            handle.Dispose();
            throw;
        }
        handle.Dispose();
        return null;
    }

    private static void RequireLockFile(string path, DarwinStat stat, uint user)
    {
        if (stat.Kind != DarwinNative.RegularKind || stat.User != user || (stat.Mode & 0x3f) != 0)
            throw new IOException($"Instance lock must be a private, user-owned regular file: {path}");
    }

    private static unsafe void CreateLockFile(string path)
    {
        // Publish a new 0600 inode atomically, without ever replacing an existing lock inode.
        byte[] template = Encoding.UTF8.GetBytes(path + ".XXXXXX\0");
        SafeFileHandle temporary;
        fixed (byte* bytes = template)
        {
            int descriptor = DarwinNative.MakeTemporaryFile(bytes);
            if (descriptor < 0) throw Failure("create", path, Marshal.GetLastPInvokeError());
            temporary = new SafeFileHandle(descriptor, ownsHandle: true);
        }
        using (temporary)
        {
            string file = Encoding.UTF8.GetString(template.AsSpan(0, template.Length - 1));
            try
            {
                int error;
                do
                {
                    if (DarwinNative.Link(file, path) == 0) return;
                    error = Marshal.GetLastPInvokeError();
                } while (error == Interrupted);
                if (error != AlreadyExists) throw Failure("publish", path, error);
            }
            finally
            {
                File.Delete(file);
            }
        }
    }

    private static async Task<bool> TrySignalAsync(string path, TimeSpan remaining, CancellationToken cancellationToken)
    {
        using var client = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        using var attempt = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        attempt.CancelAfter(remaining < TimeSpan.FromMilliseconds(500) ? remaining : TimeSpan.FromMilliseconds(500));
        try
        {
            await client.ConnectAsync(new UnixDomainSocketEndPoint(path), attempt.Token).ConfigureAwait(false);
            if (await client.SendAsync(new byte[] { Activate }, SocketFlags.None, attempt.Token).ConfigureAwait(false) != 1)
                return false;

            byte[] ack = new byte[1];
            if (await client.ReceiveAsync(ack, SocketFlags.None, attempt.Token).ConfigureAwait(false) != 1) return false;
            return ack[0] == Activate ? true : throw new IOException($"Invalid activation acknowledgement from {path}.");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return false;
        }
        catch (SocketException ex) when (ex.NativeErrorCode == DarwinNative.Missing
            || ex.SocketErrorCode is SocketError.ConnectionRefused or SocketError.AddressNotAvailable
                or SocketError.ConnectionReset or SocketError.NotConnected or SocketError.Shutdown)
        {
            return false; // The owner may still be starting or may have exited. Retry the election.
        }
    }

    private static IOException Failure(string operation, string path, int errno) =>
        new($"Could not {operation} instance path '{path}' (errno {errno}).");
}

using System.Runtime.Versioning;
using System.Security.AccessControl;
using Fsp;
using FspFileInfo = Fsp.Interop.FileInfo;
using VolumeInfo = Fsp.Interop.VolumeInfo;

namespace OrthoStreamXP.Scenery;

[SupportedOSPlatform("windows")]
internal sealed class WinFspFileSystem(SceneryFileOperations files, string label, Action<bool> dispatcherStopped) : FileSystemBase
{
    private const ulong TotalSize = 1UL << 40, FreeSize = 1UL << 39;

    private static readonly byte[] Security = SecurityFromSddl("O:BAG:BAD:P(A;;FA;;;SY)(A;;FA;;;BA)(A;;FA;;;WD)");
    private static byte[] SecurityFromSddl(string sddl)
    {
        var descriptor = new RawSecurityDescriptor(sddl);
        byte[] bytes = new byte[descriptor.BinaryLength];
        descriptor.GetBinaryForm(bytes, 0);
        return bytes;
    }

    public override int Init(object host0)
    {
        var host = (FileSystemHost)host0;
        host.SectorSize = 512;
        host.SectorsPerAllocationUnit = 1;
        host.VolumeCreationTime = (ulong)DateTime.UtcNow.ToFileTimeUtc();
        host.VolumeSerialNumber = 0;
        host.FileInfoTimeout = 1000;
        host.CaseSensitiveSearch = false;
        host.CasePreservedNames = true;
        host.UnicodeOnDisk = true;
        host.PersistentAcls = true;
        host.PostCleanupWhenModifiedOnly = true;
        // A streamed texture's bytes improve while its size stays the same, so X-Plane must never get old cached
        // pages. With FileInfoTimeout below INFINITE, WinFsp does not cache file data (every read reaches Read at
        // X-Plane's own offsets); should that change, dropping the pages when the last handle closes still keeps
        // each load fresh.
        host.FlushAndPurgeOnCleanup = files.Streaming;
        host.FileSystemName = "OrthoStreamXP";
        return STATUS_SUCCESS;
    }

    public override void DispatcherStopped(bool normally) => dispatcherStopped(normally);

    public override int ExceptionHandler(Exception ex)
    {
        switch (ex)
        {
            case NtStatusException nt:
                return nt.Status;
            case FileNotFoundException or DirectoryNotFoundException:
                return STATUS_OBJECT_NAME_NOT_FOUND;
            case UnauthorizedAccessException:
                return STATUS_ACCESS_DENIED;
            default:
                Log.Error("File system operation failed", ex);
                return base.ExceptionHandler(ex);
        }
    }

    public override int GetVolumeInfo(out VolumeInfo volumeInfo)
    {
        volumeInfo = default;
        volumeInfo.TotalSize = TotalSize;
        volumeInfo.FreeSize = FreeSize;
        volumeInfo.SetVolumeLabel(label);
        return STATUS_SUCCESS;
    }

    public override int SetVolumeLabel(string volumeLabel, out VolumeInfo volumeInfo)
    {
        volumeInfo = default;
        return STATUS_MEDIA_WRITE_PROTECTED;
    }

    public override int GetSecurityByName(string fileName, out uint fileAttributes, ref byte[] securityDescriptor)
    {
        fileAttributes = Attributes(files.Stat(VirtualPath.Parse(fileName)));
        if (securityDescriptor is not null) securityDescriptor = Security;
        return STATUS_SUCCESS;
    }

    public override int GetSecurity(object fileNode, object fileDesc, ref byte[] securityDescriptor)
    {
        securityDescriptor = Security;
        return STATUS_SUCCESS;
    }

    public override int Open(string fileName, uint createOptions, uint grantedAccess,
        out object fileNode, out object fileDesc, out FspFileInfo fileInfo, out string normalizedName)
    {
        const uint writeData = 0x0002, appendData = 0x0004;
        fileNode = null!;
        fileDesc = null!;
        fileInfo = default;
        normalizedName = null!;
        if ((grantedAccess & (writeData | appendData)) != 0) return STATUS_MEDIA_WRITE_PROTECTED;
        SceneryHandle handle = files.Open(VirtualPath.Parse(fileName));
        try
        {
            fileInfo = Describe(files.Stat(handle));
            fileNode = handle;
            return STATUS_SUCCESS;
        }
        catch
        {
            files.Close(handle);
            throw;
        }
    }

    public override void Close(object fileNode, object fileDesc) => files.Close((SceneryHandle)fileNode);

    public override int GetFileInfo(object fileNode, object fileDesc, out FspFileInfo fileInfo)
    {
        fileInfo = Describe(files.Stat((SceneryHandle)fileNode));
        return STATUS_SUCCESS;
    }

    public override int Flush(object fileNode, object fileDesc, out FspFileInfo fileInfo)
    {
        fileInfo = default;
        return fileNode is null ? STATUS_SUCCESS : GetFileInfo(fileNode, fileDesc, out fileInfo);
    }

    public override unsafe int Read(object fileNode, object fileDesc, IntPtr buffer, ulong offset, uint length, out uint bytesTransferred)
    {
        bytesTransferred = 0;
        var handle = (SceneryHandle)fileNode;
        if (handle.IsDirectory) return STATUS_ACCESS_DENIED;
        if (offset >= (ulong)handle.Length) return STATUS_END_OF_FILE;
        bytesTransferred = (uint)files.Read(handle, checked((long)offset), new Span<byte>((void*)buffer, checked((int)length)));
        return STATUS_SUCCESS;
    }

    public override bool ReadDirectoryEntry(object fileNode, object fileDesc, string pattern, string marker,
        ref object context, out string fileName, out FspFileInfo fileInfo)
    {
        var handle = (SceneryHandle)fileNode;
        SceneryDirectorySnapshot entries = files.DirectorySnapshot(handle);
        int dots = handle.Path.IsRoot ? 0 : 2;
        string NameAt(int index) => index < dots ? (index == 0 ? "." : "..") : entries.NameAt(index - dots);
        int index = context is int previous ? previous : 0;
        if (context is null && marker is not null)
            while (index < entries.Count + dots && string.Compare(NameAt(index), marker, StringComparison.OrdinalIgnoreCase) <= 0)
                index++;

        if (index < entries.Count + dots)
        {
            context = index + 1;
            fileName = NameAt(index);
            fileInfo = Describe(index < dots ? files.Stat(handle) : entries[index - dots].Metadata);
            return true;
        }
        fileName = null!;
        fileInfo = default;
        return false;
    }

    public override int GetDirInfoByName(object fileNode, object fileDesc, string fileName, out string normalizedName, out FspFileInfo fileInfo)
    {
        var handle = (SceneryHandle)fileNode;
        VirtualPath child = VirtualPath.Parse(fileName);
        if (child.Parts.Length != 1 || child.Name != fileName) throw new NtStatusException(NtStatus.AccessDenied);
        normalizedName = fileName;
        fileInfo = Describe(files.Stat(handle.Path.Child(child.Name)));
        return STATUS_SUCCESS;
    }

    private static uint Attributes(SceneryFileMetadata metadata) =>
        (uint)(metadata.IsDirectory ? FileAttributes.Directory : FileAttributes.Archive);

    private static FspFileInfo Describe(SceneryFileMetadata metadata) => new()
    {
        FileAttributes = Attributes(metadata),
        AllocationSize = (ulong)metadata.Length,
        FileSize = (ulong)metadata.Length,
        CreationTime = (ulong)metadata.CreatedUtc.ToFileTimeUtc(),
        LastAccessTime = (ulong)metadata.AccessedUtc.ToFileTimeUtc(),
        LastWriteTime = (ulong)metadata.WrittenUtc.ToFileTimeUtc(),
        ChangeTime = (ulong)metadata.WrittenUtc.ToFileTimeUtc(),
    };

    // Scenery is read-only: reject writes and metadata changes rather than letting them reach the source package.

    public override int Create(string fileName, uint createOptions, uint grantedAccess, uint fileAttributes, byte[] securityDescriptor,
        ulong allocationSize, out object fileNode, out object fileDesc, out FspFileInfo fileInfo, out string normalizedName)
    {
        fileNode = null!;
        fileDesc = null!;
        fileInfo = default;
        normalizedName = null!;
        return STATUS_MEDIA_WRITE_PROTECTED;
    }

    public override int Overwrite(object fileNode, object fileDesc, uint fileAttributes, bool replaceFileAttributes, ulong allocationSize, out FspFileInfo fileInfo)
    {
        fileInfo = default;
        return STATUS_MEDIA_WRITE_PROTECTED;
    }

    public override int Write(object fileNode, object fileDesc, IntPtr buffer, ulong offset, uint length, bool writeToEndOfFile, bool constrainedIo,
        out uint bytesTransferred, out FspFileInfo fileInfo)
    {
        bytesTransferred = 0;
        fileInfo = default;
        return STATUS_MEDIA_WRITE_PROTECTED;
    }

    public override int SetBasicInfo(object fileNode, object fileDesc, uint fileAttributes, ulong creationTime, ulong lastAccessTime,
        ulong lastWriteTime, ulong changeTime, out FspFileInfo fileInfo)
    {
        fileInfo = default;
        return STATUS_MEDIA_WRITE_PROTECTED;
    }

    public override int SetFileSize(object fileNode, object fileDesc, ulong newSize, bool setAllocationSize, out FspFileInfo fileInfo)
    {
        fileInfo = default;
        return STATUS_MEDIA_WRITE_PROTECTED;
    }

    public override int CanDelete(object fileNode, object fileDesc, string fileName) => STATUS_MEDIA_WRITE_PROTECTED;

    public override int Rename(object fileNode, object fileDesc, string fileName, string newFileName, bool replaceIfExists) =>
        STATUS_MEDIA_WRITE_PROTECTED;

    public override int SetSecurity(object fileNode, object fileDesc, AccessControlSections sections, byte[] securityDescriptor) =>
        STATUS_MEDIA_WRITE_PROTECTED;
}

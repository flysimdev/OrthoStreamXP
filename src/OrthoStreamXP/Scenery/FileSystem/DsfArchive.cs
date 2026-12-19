using SharpCompress.Archives.SevenZip;
using SharpCompress.Common;

namespace OrthoStreamXP.Scenery;

/// <summary>A DSF packed with 7-Zip, which X-Plane reads like a plain one: as Laminar ships its scenery, and some packages their overlays.</summary>
internal static class DsfArchive
{
    private static ReadOnlySpan<byte> Signature => [(byte)'7', (byte)'z', 0xBC, 0xAF, 0x27, 0x1C];

    /// <summary>The bytes of a file's start that <see cref="IsPacked"/> needs.</summary>
    public const int SignatureBytes = 6;

    /// <summary>Whether a file that starts with <paramref name="start"/> is a 7-Zip archive.</summary>
    public static bool IsPacked(ReadOnlySpan<byte> start) => start.StartsWith(Signature);

    /// <summary>
    /// What <paramref name="read"/> makes of the DSF in the archive (its first file), given its contents from the start
    /// and its length; unpacked only as far as it reads. Null when the archive holds no file.
    /// </summary>
    /// <exception cref="InvalidDataException">The archive cannot be unpacked.</exception>
    public static T? Read<T>(Stream archive, Func<Stream, long, T> read) where T : class
    {
        try
        {
            using var opened = SevenZipArchive.OpenArchive(archive);
            foreach (var entry in opened.Entries)
            {
                if (entry.IsDirectory || entry.Size == 0) continue;
                using Stream dsf = entry.OpenEntryStream();
                return read(dsf, entry.Size);
            }
            return null;
        }
        catch (Exception ex) when (ex is SharpCompressException or EndOfStreamException or InvalidOperationException or NotSupportedException)
        {
            throw new InvalidDataException($"the 7-Zip archive cannot be unpacked: {ex.Message}", ex);
        }
    }

    /// <summary>The whole DSF the archive holds.</summary>
    /// <exception cref="InvalidDataException">The archive cannot be unpacked, or holds no DSF of a usable size.</exception>
    public static byte[] Unpack(byte[] archive)
    {
        using var packed = new MemoryStream(archive, writable: false);
        return Read(packed, (dsf, length) =>
        {
            if (length > Array.MaxLength) throw new InvalidDataException("the DSF in the 7-Zip archive is too large");
            byte[] contents = new byte[length];
            dsf.ReadExactly(contents);
            return contents;
        }) ?? throw new InvalidDataException("the 7-Zip archive holds no DSF");
    }
}

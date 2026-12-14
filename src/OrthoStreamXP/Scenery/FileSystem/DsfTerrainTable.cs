using System.Buffers.Binary;
using System.Text;
using SharpCompress.Archives.SevenZip;
using SharpCompress.Common;

namespace OrthoStreamXP.Scenery;

/// <summary>
/// The terrain definitions a DSF uses, from its terrain table (the DEFN atom's TERT strings): what X-Plane opens when
/// it loads the tile, read without X-Plane. The table sits after the 100-byte header, before the mesh, so only the
/// first few KB of the DSF are read (17 KB for a tile of 478 definitions). A DSF packed with 7-Zip, as Laminar ships
/// them and the Build page makes them, is unpacked only that far: the decoder stops once the table is read.
/// </summary>
internal static class DsfTerrainTable
{
    private const int HeaderBytes = 12; // "XPLNEDSF" and the version
    private const int AtomHeaderBytes = 8; // id and length, the length counting these 8 bytes
    // Atom ids are 4 characters stored as a little-endian number, so they appear reversed in the file.
    private const uint Definitions = 'D' << 24 | 'E' << 16 | 'F' << 8 | 'N';
    private const uint TerrainTable = 'T' << 24 | 'E' << 16 | 'R' << 8 | 'T';
    /// <summary>A definitions atom larger than this is not a terrain table worth reading (they run to tens of KB).</summary>
    private const int MaxDefinitionsBytes = 16 << 20;

    private static ReadOnlySpan<byte> SevenZipSignature => [(byte)'7', (byte)'z', 0xBC, 0xAF, 0x27, 0x1C];

    /// <summary>
    /// The terrain definition names (such as "terrain/22992_34800_BI16.ter"), plain or 7-Zip packed; empty when the
    /// file is no DSF or has no terrain table.
    /// </summary>
    /// <exception cref="InvalidDataException">The file is a 7-Zip archive that cannot be unpacked.</exception>
    public static IReadOnlyList<string> Read(string dsfPath)
    {
        using var file = new FileStream(dsfPath, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 4096, FileOptions.RandomAccess);
        Span<byte> signature = stackalloc byte[SevenZipSignature.Length];
        bool packed = file.ReadAtLeast(signature, signature.Length, throwOnEndOfStream: false) == signature.Length
                      && signature.SequenceEqual(SevenZipSignature);
        file.Position = 0;
        return packed ? ReadPacked(file, dsfPath) : Read(file);
    }

    /// <summary>The terrain table of the DSF a 7-Zip archive holds (its first file).</summary>
    private static string[] ReadPacked(FileStream file, string dsfPath)
    {
        try
        {
            using var archive = SevenZipArchive.OpenArchive(file);
            foreach (var entry in archive.Entries)
            {
                if (entry.IsDirectory || entry.Size == 0) continue;
                using Stream dsf = entry.OpenEntryStream();
                return Read(dsf);
            }
            return [];
        }
        catch (Exception ex) when (ex is SharpCompressException or EndOfStreamException or InvalidOperationException or NotSupportedException)
        {
            throw new InvalidDataException($"{dsfPath} is a 7-Zip archive that cannot be unpacked: {ex.Message}", ex);
        }
    }

    /// <summary>The terrain table of a DSF read from its start, front to back (an unpacking stream cannot seek).</summary>
    private static string[] Read(Stream dsf)
    {
        Span<byte> header = stackalloc byte[HeaderBytes];
        if (dsf.ReadAtLeast(header, HeaderBytes, throwOnEndOfStream: false) < HeaderBytes || !header[..8].SequenceEqual("XPLNEDSF"u8)) return [];

        Span<byte> atom = stackalloc byte[AtomHeaderBytes];
        while (dsf.ReadAtLeast(atom, AtomHeaderBytes, throwOnEndOfStream: false) == AtomHeaderBytes)
        {
            uint id = BinaryPrimitives.ReadUInt32LittleEndian(atom);
            uint length = BinaryPrimitives.ReadUInt32LittleEndian(atom[4..]);
            if (length < AtomHeaderBytes) return [];
            if (id == Definitions)
            {
                if (length > MaxDefinitionsBytes) return [];
                byte[] definitions = new byte[length - AtomHeaderBytes];
                return dsf.ReadAtLeast(definitions, definitions.Length, throwOnEndOfStream: false) == definitions.Length ? TerrainNames(definitions) : [];
            }
            if (!Skip(dsf, length - AtomHeaderBytes)) return [];
        }
        return [];
    }

    /// <summary>Moves past <paramref name="bytes"/>; false when the DSF ends first.</summary>
    private static bool Skip(Stream dsf, long bytes)
    {
        if (dsf.CanSeek)
        {
            if (dsf.Position + bytes > dsf.Length) return false;
            dsf.Seek(bytes, SeekOrigin.Current);
            return true;
        }
        Span<byte> discard = stackalloc byte[4096];
        while (bytes > 0)
        {
            int read = dsf.Read(discard[..(int)Math.Min(bytes, discard.Length)]);
            if (read == 0) return false;
            bytes -= read;
        }
        return true;
    }

    /// <summary>The TERT strings among the definitions atom's sub-atoms.</summary>
    private static string[] TerrainNames(ReadOnlySpan<byte> definitions)
    {
        int at = 0;
        while (at + AtomHeaderBytes <= definitions.Length)
        {
            uint id = BinaryPrimitives.ReadUInt32LittleEndian(definitions[at..]);
            int length = (int)Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(definitions[(at + 4)..]), int.MaxValue);
            if (length < AtomHeaderBytes || at + length > definitions.Length) return [];
            if (id == TerrainTable)
                return Encoding.ASCII.GetString(definitions.Slice(at + AtomHeaderBytes, length - AtomHeaderBytes))
                    .Split('\0', StringSplitOptions.RemoveEmptyEntries);
            at += length;
        }
        return [];
    }
}

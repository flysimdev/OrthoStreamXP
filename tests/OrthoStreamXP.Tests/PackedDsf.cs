using SharpCompress.Common;
using SharpCompress.Writers.SevenZip;

namespace OrthoStreamXP.Tests;

/// <summary>Packs DSFs with 7-Zip, as Laminar and some overlay packages ship them.</summary>
internal static class PackedDsf
{
    /// <summary>A 7-Zip archive of one file, LZMA.</summary>
    public static byte[] Of(string name, byte[] contents)
    {
        using var packed = new MemoryStream();
        using (var writer = new SevenZipWriter(packed, new SevenZipWriterOptions(CompressionType.LZMA) { LeaveStreamOpen = true }))
            writer.Write(name, new MemoryStream(contents, writable: false), DateTime.Now);
        return packed.ToArray();
    }
}

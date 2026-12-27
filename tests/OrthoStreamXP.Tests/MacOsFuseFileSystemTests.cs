using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using OrthoStreamXP.Scenery;
using OrthoStreamXP.Textures;

namespace OrthoStreamXP.Tests;

public sealed unsafe class MacOsFuseFileSystemTests : IDisposable
{
    private readonly TempTree _tree = new();

    public void Dispose() => _tree.Dispose();

    private SceneryOverlay Overlay()
    {
        _tree.WriteText("source/sub/café", "abc");
        return new SceneryOverlay(new SceneryRoots(_tree.PathOf("source"), _tree.PathOf("cache"), null,
            new TexturePlan(-2)), null, false);
    }

    private static MacOsFuseFileSystem Translate(SceneryOverlay overlay) => new(
        new SceneryFileOperations(overlay, null, "Test", null, null, null, null), _ => { });

    [Theory]
    [InlineData("/.DS_Store", -2)]
    [InlineData("/sub/.SPOTLIGHT-V100/a", -2)]
    [InlineData("/.trashes", -2)]
    [InlineData("/sub/.fseventsd/x", -2)]
    [InlineData("/.TemporaryItems/a", -2)]
    [InlineData("/textures/._21904_35824_BI16.dds", -2)]
    [InlineData("/sub/../café", -13)]
    [InlineData("/sub\\café", -22)]
    [InlineData("sub/café", -22)]
    [InlineData("/missing", -2)]
    public void Probes_filter_before_touching_the_overlay(string path, int error)
    {
        SceneryOverlay overlay = Overlay();
        GCHandle root = GCHandle.Alloc(Translate(overlay));
        try
        {
            byte[] name = System.Text.Encoding.UTF8.GetBytes(path + '\0');
            fixed (byte* bytes = name)
            {
                FuseMetadata stat = new() { Size = 100 };
                Assert.Equal(error, MacOsFuseFileSystem.Callbacks.Stat(GCHandle.ToIntPtr(root), bytes, 0, &stat));
                Assert.Equal(0, stat.Size);
            }
            Assert.Equal((0, 0), overlay.RequestCounts());
        }
        finally
        {
            root.Free();
        }
    }

    [Fact]
    public void Native_trampolines_serve_UTF8_names_and_bound_reads_and_handle_lifetimes()
    {
        GCHandle first = GCHandle.Alloc(Translate(Overlay())), second = GCHandle.Alloc(Translate(Overlay()));
        try
        {
            FuseCallbacks callbacks = MacOsFuseFileSystem.Callbacks;
            nint a = GCHandle.ToIntPtr(first), b = GCHandle.ToIntPtr(second);
            ulong id = 0, other = 0;
            fixed (byte* path = "/sub/café\0"u8)
            {
                Assert.Equal(-20, callbacks.Open(a, path, 1, &id));
                Assert.Equal(0UL, id);
                Assert.Equal(0, callbacks.Open(a, path, 0, &id));
                Assert.Equal(0, callbacks.Open(b, path, 0, &other));
                Assert.Equal(id, other);
            }
            byte* result = stackalloc byte[] { 255, 255, 255, 255 };
            Assert.Equal(2, callbacks.Read(a, id, 1, result + 1, 3));
            Assert.Equal(new byte[] { 255, (byte)'b', (byte)'c', 255 }, new Span<byte>(result, 4).ToArray());
            Assert.Equal(0, callbacks.Read(a, id, 3, result, 1));
            Assert.Equal(-22, callbacks.Read(a, id, -1, result, 1));
            Assert.Equal(-84, callbacks.Read(a, id, 0, result, uint.MaxValue));
            Assert.Equal(-22, callbacks.Read(a, id, 0, null, 1));
            FuseMetadata stat;
            Assert.Equal(0, callbacks.Stat(a, null, id, &stat));
            Assert.Equal(3, stat.Size);
            Assert.Equal(0, callbacks.Close(a, id));
            Assert.Equal(-9, callbacks.Close(a, id));
            Assert.Equal(-9, callbacks.Read(a, id, 0, result, 1));
            Assert.Equal(1, callbacks.Read(b, other, 0, result, 1));
            Assert.Equal(0, callbacks.Close(b, other));
            fixed (byte* badPath = new byte[] { 47, 255, 0 })
                Assert.Equal(-22, callbacks.Stat(a, badPath, 0, &stat));
        }
        finally
        {
            ((MacOsFuseFileSystem)first.Target!).Drain();
            ((MacOsFuseFileSystem)second.Target!).Drain();
            first.Free();
            second.Free();
        }
    }

    [Fact]
    public void Readdir_restarts_at_the_last_accepted_cookie_and_keeps_valid_dotfiles()
    {
        _tree.WriteText("source/sub/._invisible", "skip");
        _tree.WriteText("source/sub/.DS_STORE", "skip");
        _tree.WriteText("source/sub/.visible", "yes");
        GCHandle root = GCHandle.Alloc(Translate(Overlay()));
        var sink = new Sink();
        GCHandle output = GCHandle.Alloc(sink);
        try
        {
            nint context = GCHandle.ToIntPtr(root), target = GCHandle.ToIntPtr(output);
            FuseCallbacks callbacks = MacOsFuseFileSystem.Callbacks;
            ulong id;
            fixed (byte* path = "/sub\0"u8)
            {
                Assert.Equal(-21, callbacks.Open(context, path, 0, &id));
                Assert.Equal(0, callbacks.Open(context, path, 1, &id));
            }
            Assert.Equal(-21, callbacks.Read(context, id, 0, null, 0));
            Assert.Equal(0, callbacks.List(context, id, 0, target, &Fill));
            Assert.Equal(new[] { ".", ".." }, sink.Names);
            Assert.Equal(2, sink.Last);
            sink.Names.Clear();
            Assert.Equal(0, callbacks.List(context, id, sink.Last, target, &Fill));
            Assert.Equal(new[] { ".visible", "café" }, sink.Names);
            Assert.Equal(4, sink.Last);
            Assert.Equal(0, callbacks.Close(context, id));
        }
        finally
        {
            ((MacOsFuseFileSystem)root.Target!).Drain();
            root.Free();
            output.Free();
        }
    }

    [Fact]
    public void Metadata_retains_subsecond_and_pre_epoch_timestamps()
    {
        DateTime epoch = DateTime.UnixEpoch;
        FuseMetadata stat = MacOsFuseFileSystem.Metadata(new(false, 42, epoch.AddTicks(-1), epoch.AddTicks(47), epoch.AddTicks(12345)));
        Assert.Equal(-1, stat.CreatedTicks);
        Assert.Equal(47, stat.AccessedTicks);
        Assert.Equal(12345, stat.WrittenTicks);
        Assert.Equal(42, stat.Size);
        Assert.Equal(0u, stat.Reserved);
    }

    private sealed class Sink
    {
        public List<string> Names { get; } = [];
        public long Last { get; set; }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int Fill(nint context, byte* name, FuseMetadata* stat, long next)
    {
        var sink = (Sink)GCHandle.FromIntPtr(context).Target!;
        if (sink.Names.Count == 2) return 1;
        sink.Names.Add(Marshal.PtrToStringUTF8((nint)name)!);
        sink.Last = next;
        return 0;
    }
}

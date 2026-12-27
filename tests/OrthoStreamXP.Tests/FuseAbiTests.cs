using System.Runtime.InteropServices;

namespace OrthoStreamXP.Tests;

public sealed class FuseAbiTests
{
    [Fact]
    public void Managed_layout_matches_the_Darwin_LP64_bridge()
    {
        Assert.Equal(40, Marshal.SizeOf<FuseMetadata>());
        Assert.Equal(0, Marshal.OffsetOf<FuseMetadata>(nameof(FuseMetadata.Size)));
        Assert.Equal(8, Marshal.OffsetOf<FuseMetadata>(nameof(FuseMetadata.CreatedTicks)));
        Assert.Equal(16, Marshal.OffsetOf<FuseMetadata>(nameof(FuseMetadata.AccessedTicks)));
        Assert.Equal(24, Marshal.OffsetOf<FuseMetadata>(nameof(FuseMetadata.WrittenTicks)));
        Assert.Equal(32, Marshal.OffsetOf<FuseMetadata>(nameof(FuseMetadata.Directory)));
        Assert.Equal(36, Marshal.OffsetOf<FuseMetadata>(nameof(FuseMetadata.Reserved)));
        Assert.Equal(56, Marshal.SizeOf<FuseCallbacks>());
        Assert.Equal(8, Marshal.OffsetOf<FuseCallbacks>(nameof(FuseCallbacks.Stat)));
        Assert.Equal(48, Marshal.OffsetOf<FuseCallbacks>(nameof(FuseCallbacks.Ended)));
    }
}

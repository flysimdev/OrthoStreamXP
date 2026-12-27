using System.Text;
using OrthoStreamXP.Gui;
using OrthoStreamXP.Setup;
using SkiaSharp;

namespace OrthoStreamXP.Tests;

[Collection(nameof(HeadlessDesktop))]
public sealed class AddonPictureTests(HeadlessSession fixture)
{
    [Theory]
    [InlineData("png")]
    [InlineData("jpg")]
    public Task Corrupt_card_picture_can_be_replaced_without_an_open_file_handle(string extension) =>
        fixture.Dispatch(async () =>
        {
            using var tree = new TempTree();
            var server = new AddonsTests.FakeGitHub();
            using var http = new HttpClient(server);
            var catalog = new Uri(AddonCatalog.FilesBase, "catalog.json");
            var picture = new Uri(AddonCatalog.FilesBase, $"images/example.{extension}");
            server.Files[catalog.AbsoluteUri] = Encoding.UTF8.GetBytes($$"""
                { "schema": 1, "addons": [
                  { "id": "sample", "kind": "plugin", "name": "Sample", "repository": "sample/plugin",
                    "folder": "Sample", "picture": "images/example.{{extension}}" }
                ] }
                """);
            server.Files[picture.AbsoluteUri] = [1, 2, 3];
            var model = new AddonsViewModel(http, () => null, tree.Root);

            await model.LoadAsync(refresh: false).ConfigureAwait(true);
            Assert.False(Assert.Single(model.Plugins).HasPicture);
            Assert.Empty(Directory.GetFiles(tree.PathOf("pictures")));

            server.Files[picture.AbsoluteUri] = extension == "jpg" ? JpegFixture() : PngFixture();

            await model.LoadAsync(refresh: false).ConfigureAwait(true);
            AddonCard card = Assert.Single(model.Plugins);
            try
            {
                Assert.Equal(new Avalonia.PixelSize(800, 400), card.Picture?.PixelSize);
                using var exclusive = File.Open(Assert.Single(Directory.GetFiles(tree.PathOf("pictures"))),
                    FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                Assert.True(exclusive.Length > 3);
            }
            finally { model.StopBackgroundWork(); }
            Assert.False(card.HasPicture);
        });

    private static byte[] JpegFixture()
    {
        using Stream jpeg = typeof(AddonPictureTests).Assembly.GetManifestResourceStream("OrthoStreamXP.Tests.addon-picture.jpg")!;
        using var bytes = new MemoryStream();
        jpeg.CopyTo(bytes);
        return bytes.ToArray();
    }

    private static byte[] PngFixture()
    {
        using var source = new SKBitmap(1200, 600);
        source.Erase(new SKColor(40, 90, 160));
        using SKData encoded = source.Encode(SKEncodedImageFormat.Png, 100);
        return encoded.ToArray();
    }
}

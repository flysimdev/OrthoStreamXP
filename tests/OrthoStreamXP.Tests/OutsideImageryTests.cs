using OrthoStreamXP.Setup;
using OrthoStreamXP.Textures;
using SkiaSharp;

namespace OrthoStreamXP.Tests;

public sealed class OutsideImageryTests
{
    [Fact]
    public void Selected_clean_source_detects_thin_clouds_without_changing_bright_ground()
    {
        const int side = CloudRepair.SampleSize;
        var cloudy = new byte[side * side * 3];
        var clear = new byte[cloudy.Length];
        Array.Fill(cloudy, (byte)85);
        Array.Fill(clear, (byte)85);
        for (int y = 90; y < 102; y++)
        for (int x = 70; x < 82; x++)
            cloudy.AsSpan((y * side + x) * 3, 3).Fill(150);
        for (int y = 90; y < 102; y++)
        for (int x = 150; x < 162; x++)
        {
            cloudy.AsSpan((y * side + x) * 3, 3).Fill(155);
            clear.AsSpan((y * side + x) * 3, 3).Fill(150);
        }

        Assert.False(CloudRepair.MayContainCloud(cloudy));
        byte[]? mask = CloudRepair.DetectSelectedClouds(cloudy, clear, new bool[side * side]);
        Assert.NotNull(mask);
        Assert.True(InMask(76, 96));
        Assert.False(InMask(156, 96));

        bool InMask(int x, int y)
        {
            int at = y * side + x;
            return (mask[at / 8] & (1 << (at % 8))) != 0;
        }
    }

    [Fact]
    public void Same_wayback_release_does_not_override_automatic_cloud_repair()
    {
        var texture = new TextureName(21488, 38448, TextureName.CacheCode, 16);
        var replacement = new ImageryChoice("wayback", 14829, .25, BlendOutside: true);
        var donor = new ImageryChoice("wayback", 14829, 0);
        var rules = ImageryReplacements.Load(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString()))
            .WithChoice([texture], replacement);
        Assert.Null(rules.WithCloudDonor([texture], donor).CloudDonorFor(texture, 1024));
        var different = donor with { WaybackRelease = 64001 };
        Assert.Equal(different, rules.WithCloudDonor([texture], different).CloudDonorFor(texture, 1024));
    }

    [Fact]
    public void Removing_all_cloud_repair_variants_persists_without_removing_provider_replacements()
    {
        var texture = new TextureName(21488, 38448, TextureName.CacheCode, 16);
        var adjacent = texture with { Col = texture.Col + Tiles.TextureSpan };
        var replacement = new ImageryChoice("bing", null, .05);
        var donor = new ImageryChoice("wayback", 14829, 0);
        string cache = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var rules = ImageryReplacements.Load(cache);
        string recipe = rules.RepairRecipePath(texture, 13, 512);
        string detailed = rules.RepairRecipePath(texture, 16, 4096);
        string automatic = Path.ChangeExtension(recipe, "bing-0-test.json");
        string selectedSource = Path.ChangeExtension(detailed, "esri-0-test.selected.json");
        string review = Path.ChangeExtension(recipe, "review");
        string other = rules.RepairRecipePath(adjacent, 13, 512);
        string folder = Path.GetDirectoryName(recipe)!;
        using var source = new TileSource([new("esri", FakeTileServer.Template)], 1, handler: new FakeTileServer());
        var builder = new TextureBuilder(source, 1)
        {
            Replacements = rules,
            AutomaticImageryRepair = true,
            ReplacementBuilder = _ => new TextureBuilder(source, 1),
        };
        try
        {
            rules.Save([texture], replacement);
            rules.SaveCloudDonor([texture], donor);
            Directory.CreateDirectory(folder);
            foreach (string file in new[] { recipe, detailed, automatic, selectedSource, review, other }) File.WriteAllText(file, "{}");
            string? before = builder.ImagerySignature(texture);
            Assert.True(builder.CanRepair(texture, 512));

            rules.RemoveCloudCorrection(new HashSet<TextureName> { texture });

            var reopened = ImageryReplacements.Load(cache);
            Assert.True(reopened.CloudRepairDeleted(texture));
            Assert.Equal(replacement, reopened.ChoiceFor(texture));
            Assert.Null(reopened.CloudDonorFor(texture, 512));
            Assert.NotEqual(before, builder.ImagerySignature(texture));
            Assert.False(builder.CanRepair(texture, 512));
            Assert.False(builder.CanRepair(texture, 4096));
            Assert.False(File.Exists(recipe));
            Assert.False(File.Exists(detailed));
            Assert.False(File.Exists(automatic));
            Assert.False(File.Exists(selectedSource));
            Assert.False(File.Exists(review));
            Assert.True(File.Exists(other));
            Assert.True(builder.CanRepair(adjacent, 512));
            rules.SaveCloudDonor([texture], donor);
            Assert.True(builder.CanRepair(texture, 512));
        }
        finally
        {
            foreach (string file in new[] { recipe, detailed, automatic, selectedSource, review, other }) File.Delete(file);
            if (Directory.Exists(folder)) Directory.Delete(folder);
            File.Delete(Path.ChangeExtension(folder, ".json"));
        }
    }

    [Fact]
    public async Task Legacy_coarse_only_provider_choice_applies_to_coarse_and_fine_mips()
    {
        var texture = new TextureName(21456, 38416, TextureName.CacheCode, 16);
        var oldChoice = new ImageryChoice("wayback", 14829, 0, MaximumSize: 256, DisableAutomaticColourCorrection: true);
        var cloudDonor = new ImageryChoice("bing", null, 0, MaximumSize: 256);
        string cache = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var empty = ImageryReplacements.Load(cache);
        string folder = Path.GetDirectoryName(empty.RepairRecipePath(texture, 13, 256))!;
        string savedRules = Path.ChangeExtension(folder, ".json");
        Directory.CreateDirectory(Path.GetDirectoryName(savedRules)!);
        File.WriteAllBytes(savedRules, System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(
            new Dictionary<string, ImageryChoice>
            {
                ["16/21456/38416"] = oldChoice,
                ["repair/16/21456/38416"] = cloudDonor,
            }));

        try
        {
            var rules = ImageryReplacements.Load(cache);
            Assert.Equal(oldChoice with { MaximumSize = null }, rules.ChoiceFor(texture));
            Assert.Equal(cloudDonor, rules.CloudDonorFor(texture, 256));
            Assert.Null(rules.CloudDonorFor(texture, 512));

            var baseServer = new TileServer(new SKColor(40, 40, 40));
            var waybackServer = new TileServer(new SKColor(190, 190, 190));
            using var baseline = new TileSource([new("esri", "http://base.test/{z}/{x}/{y}")], 4, handler: baseServer);
            using var wayback = new TileSource([new("wayback", "http://wayback.test/14829/{z}/{x}/{y}")], 4, handler: waybackServer);
            var alternate = new TextureBuilder(wayback, 1);
            var builder = new TextureBuilder(baseline, 1)
            {
                Replacements = rules.WithCloudDonor([texture], null),
                AutomaticImageryRepair = false,
                ReplacementBuilder = choice =>
                {
                    Assert.Equal(14829, choice.WaybackRelease);
                    return alternate;
                },
            };
            DdsLayout layout = DdsLayout.For(512);
            foreach (var (mip, zoom) in new[] { (1, 13), (0, 14) })
            {
                int size = layout.SizeOf(mip);
                byte[] chain = await builder.BuildChainAsync(texture, layout, mip, zoom, new(FetchPriority.Background), new());
                byte[] decoded = Dds.DecodeLevel(chain.AsSpan(0, layout.LengthOf(mip)), size, size);
                Assert.InRange(decoded[0], 175, 205);
            }
            Assert.Empty(baseServer.Requests);
            Assert.Contains(waybackServer.Requests, path => path.StartsWith("/14829/13/", StringComparison.Ordinal));
            Assert.Contains(waybackServer.Requests, path => path.StartsWith("/14829/14/", StringComparison.Ordinal));
        }
        finally { File.Delete(savedRules); }
    }

    [Fact]
    public async Task Missing_wayback_tile_can_use_its_parent_from_the_same_release()
    {
        var server = new FakeTileServer(status: zoom => zoom == 18 ? System.Net.HttpStatusCode.NotFound : System.Net.HttpStatusCode.OK);
        using var source = new TileSource([new("wayback", FakeTileServer.Template)], 4, handler: server);
        var builder = new TextureBuilder(source, 1);
        var name = new TextureName(64, 64, TextureName.CacheCode, 22);
        var ticket = new FetchTicket(FetchPriority.Background);
        var stats = new TileStats();
        await Assert.ThrowsAsync<TileNotAvailableException>(() => builder.FetchRegionAsync(name, 18, 128, ticket, stats));
        var (rgb, size) = await builder.FetchRegionAsync(name, 18, 128, ticket, stats, downloadParents: true);
        Assert.Equal(128, size);
        Assert.Equal([40, 90, 160], rgb[..3]);
        Assert.Equal(1, stats.FromParents);
        Assert.Contains(server.Requests, uri => uri.AbsolutePath == "/17/2/2");
    }

    [Fact]
    public void Mixed_zoom_inside_transition_follows_only_the_exposed_part_of_a_shared_edge()
    {
        const int size = 128;
        var coarse = new TextureName(32, 32, TextureName.CacheCode, 16);
        var firstFine = new TextureName(128, 192, TextureName.CacheCode, 18);
        var secondFine = firstFine with { Row = 144 };
        var choice = new ImageryChoice("wayback", 3026, .125);
        var rules = ImageryReplacements.Load(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString()))
            .WithChoice([coarse, firstFine, secondFine], choice);
        var edges = rules.ExposedEdges(coarse, choice);
        Assert.Equal(new TransitionEdge(ImageSide.East, .5, 1),
            Assert.Single(edges, edge => edge.Side == ImageSide.East));
        var fineEdges = rules.ExposedEdges(firstFine, choice);
        Assert.DoesNotContain(fineEdges, edge => edge.Side is ImageSide.West or ImageSide.South);
        Assert.NotEqual(rules.SignatureFor(coarse, "esri"), rules.WithChoice([secondFine], null).SignatureFor(coarse, "esri"));
        byte[] replacement = Enumerable.Repeat((byte)180, size * size * 3).ToArray();
        byte[] ordinary = Enumerable.Repeat((byte)45, size * size * 3).ToArray();
        ImageryReplacement.BlendEdges(replacement, ordinary, size, choice.TransitionFraction, edges);
        Assert.Equal(180, replacement[(24 * size + size - 1) * 3]);
        Assert.Equal(45, replacement[(96 * size + size - 1) * 3]);
    }

    [Fact]
    public void Outside_rules_reach_neighbors_at_different_zooms_and_disappear_after_reset()
    {
        var west = new TextureName(32, 32, TextureName.CacheCode, 16);
        var east = west with { Col = 48 };
        var detail = new TextureName(64, 128, TextureName.CacheCode, 17);
        var coast = new TextureName(64, 144, TextureName.CacheCode, 17);
        var choice = new ImageryChoice("wayback", 3026, .25, BlendOutside: true);
        var rules = ImageryReplacements.Load(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString()))
            .WithChoice([west, east], choice);

        Assert.Empty(rules.OutsideFor(west));
        Assert.Empty(rules.OutsideFor(east));
        var band = Assert.Single(rules.OutsideFor(detail));
        Assert.Equal(east, band.Origin);
        Assert.Equal(3026, band.Choice.WaybackRelease);
        Assert.Equal(-2, band.Left);
        Assert.Equal(2, band.Side);
        Assert.Empty(rules.OutsideFor(coast));
        Assert.NotNull(rules.SignatureFor(detail, "esri,bing"));
        Assert.Null(rules.WithChoice([east], null).SignatureFor(detail, "esri,bing"));
        Assert.Null(rules.WithChoice([east], choice with { BlendOutside = false }).SignatureFor(detail, "esri,bing"));
    }

    [Fact]
    public async Task Outside_preview_and_DDS_use_the_same_source_at_the_neighbors_coordinates()
    {
        const int size = 128;
        const int zoom = 12;
        var selected = new TextureName(128, 128, TextureName.CacheCode, 16);
        var neighbor = selected with { Col = 144 };
        var choice = new ImageryChoice("wayback", 3026, .25, 0, 0, BlendOutside: true);
        var rules = ImageryReplacements.Load(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString()))
            .WithChoice([selected], choice);
        var baseServer = new TileServer(new SKColor(40, 40, 40));
        var donorServer = new TileServer(new SKColor(190, 190, 190));
        using var baseline = new TileSource([new("esri", "http://base.test/{z}/{x}/{y}")], 4, handler: baseServer);
        using var donor = new TileSource([new("wayback", "http://wayback.test/3026/{z}/{x}/{y}")], 4, handler: donorServer);
        var alternate = new TextureBuilder(donor, 1);
        var builder = new TextureBuilder(baseline, 1)
        {
            Replacements = rules,
            AutomaticImageryRepair = false,
            ReplacementBuilder = replacement =>
            {
                Assert.Equal(3026, replacement.WaybackRelease);
                return alternate;
            },
        };
        var ticket = new FetchTicket(FetchPriority.Background);
        var editing = new HashSet<TextureName> { selected };
        var selectedPreview = await builder.PreparePreviewAsync(selected, zoom, size, size, editing, false, ticket, new());
        var neighborPreview = await builder.PreparePreviewAsync(neighbor, zoom, size, size, editing, false, ticket, new());
        byte[] image = neighborPreview!.Render(choice);
        Assert.Equal(190, Pixel(selectedPreview!.Render(choice), size - 1));
        Assert.InRange(Pixel(image, 0), 187, 190);
        Assert.InRange(Pixel(image, 16), 100, 120);
        Assert.Equal(40, Pixel(image, 32));
        Assert.Equal(40, Pixel(neighborPreview.Render(choice with { TransitionFraction = 0 }), 0));
        Assert.Contains("/3026/12/9/8", donorServer.Requests);

        DdsLayout layout = DdsLayout.For(size);
        byte[] chain = await builder.BuildChainAsync(neighbor, layout, 0, zoom, ticket, new());
        byte[] decoded = Dds.DecodeLevel(chain.AsSpan(0, layout.LengthOf(0)), size, size);
        Assert.InRange(Pixel(decoded, 0), 175, 205);
        Assert.InRange(Pixel(decoded, 64), 35, 45);

        var revised = choice with { TransitionFraction = .125, Colour = new(.15, 1, 0, 0) };
        byte[] revisedPreview = neighborPreview.Render(revised);
        Assert.True(Pixel(revisedPreview, 0) > Pixel(image, 0));
        Assert.Equal(40, Pixel(revisedPreview, 16));
        var rebuilt = new TextureBuilder(baseline, 1)
        {
            Replacements = rules.WithChoice([selected], revised),
            AutomaticImageryRepair = false,
            ReplacementBuilder = _ => alternate,
        };
        byte[] revisedChain = await rebuilt.BuildChainAsync(neighbor, layout, 0, zoom, ticket, new());
        byte[] revisedDds = Dds.DecodeLevel(revisedChain.AsSpan(0, layout.LengthOf(0)), size, size);
        Assert.InRange(Pixel(revisedDds, 0), Pixel(revisedPreview, 0) - 12, Pixel(revisedPreview, 0) + 12);
        Assert.InRange(Pixel(revisedDds, 16), 35, 45);

        static byte Pixel(byte[] image, int x) => image[(size / 2 * size + x) * 3];
    }

    [Theory]
    [InlineData("bing", null)]
    [InlineData("wayback", 3026)]
    public async Task Whole_area_matches_surrounding_tones_using_the_selected_source(string provider, int? release)
    {
        const int size = 128;
        var area = new AreaName(52, 30);
        var easternArea = new AreaName(52, 31);
        var selected = TextureName.At(52.5, 30.5, TextureName.CacheCode, 16);
        var choice = new ImageryChoice(provider, release, .08);
        var rules = ImageryReplacements.Load(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString()))
            .WithChoice([], choice, new HashSet<AreaName> { area, easternArea });
        var saved = rules.ChoiceFor(selected)!;
        var sample = rules.SurroundingReferenceFor(selected, saved)!.Value;
        Assert.True(saved.Exclusive);
        Assert.NotEqual(area, AreaName.Of(sample));
        Assert.NotEqual(easternArea, AreaName.Of(sample));
        Assert.Equal(sample, rules.SurroundingReferenceFor(TextureName.At(52.5, 31.5, TextureName.CacheCode, 16), saved));

        var baselineServer = new TileServer(new SKColor(45, 45, 45), new SKColor(120, 120, 120));
        var donorServer = new TileServer(new SKColor(100, 100, 100), new SKColor(145, 145, 145));
        using var baseline = new TileSource([new("esri", "http://base.test/{z}/{x}/{y}")], 4, handler: baselineServer);
        using var donor = new TileSource([new(provider, "http://donor.test/{z}/{x}/{y}")], 4, handler: donorServer);
        var alternate = new TextureBuilder(donor, 1);
        var builder = new TextureBuilder(baseline, 1)
        {
            Replacements = rules,
            AutomaticImageryRepair = false,
            ReplacementBuilder = replacement =>
            {
                Assert.Equal(provider, replacement.Source);
                Assert.Equal(release, replacement.WaybackRelease);
                return alternate;
            },
        };
        var image = await builder.PreparePreviewAsync(selected, 12, size, size, new HashSet<TextureName>(),
            true, new FetchTicket(FetchPriority.Background), new());
        Assert.NotNull(image);
        var raw = image.Render(choice with { BrightnessStrength = 0, ContrastStrength = 0 });
        var brightnessOnly = image.Render(choice with { ContrastStrength = 0 });
        var corrected = image.Render(choice);
        Assert.InRange(raw[0], 99, 101);
        Assert.True(brightnessOnly[0] < raw[0]);
        int right = (size - 1) * 3;
        Assert.True(corrected[right] - corrected[0] > brightnessOnly[right] - brightnessOnly[0]);
        Assert.NotEmpty(baselineServer.Requests);
        Assert.All(baselineServer.Requests, path => Assert.StartsWith("/14/", path));
    }

    [Fact]
    public async Task Replacement_preview_and_DDS_share_automatic_colour_matching_and_manual_adjustments()
    {
        const int size = 128, zoom = 12;
        var selected = new TextureName(128, 128, TextureName.CacheCode, 16);
        var choice = new ImageryChoice("wayback", 3026, 0, 0, 0, Colour: new(.1, 1, 0, 0));
        var rules = ImageryReplacements.Load(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString()))
            .WithChoice([selected], choice);
        var reference = rules.ReferenceFor(selected, choice);
        Assert.NotEqual(selected, reference);
        Assert.Null(rules.ChoiceFor(reference));
        using var baseline = new TileSource([new("esri", "http://base.test/{z}/{x}/{y}")], 4,
            handler: new TileServer(new SKColor(100, 100, 100)));
        using var donor = new TileSource([new("wayback", "http://donor.test/{z}/{x}/{y}")], 4,
            handler: new TileServer(new SKColor(120, 100, 85)));
        var alternate = new TextureBuilder(donor, 1);
        var builder = new TextureBuilder(baseline, 1)
        {
            Replacements = rules,
            AutomaticImageryRepair = false,
            ReplacementBuilder = _ => alternate,
        };
        var ticket = new FetchTicket(FetchPriority.Background);
        var preview = await builder.PreparePreviewAsync(selected, zoom, size, size, new HashSet<TextureName> { selected },
            false, ticket, new());
        Assert.NotNull(preview);
        byte[] automatic = preview.Render(choice with { Colour = null });
        Assert.Equal(automatic[0], automatic[1]);
        Assert.Equal(automatic[1], automatic[2]);
        byte[] adjusted = preview.Render(choice);
        Assert.InRange(adjusted[0] - automatic[0], 12, 14);
        DdsLayout layout = DdsLayout.For(size);
        byte[] chain = await builder.BuildChainAsync(selected, layout, 0, zoom, ticket, new());
        byte[] decoded = Dds.DecodeLevel(chain.AsSpan(0, layout.LengthOf(0)), size, size);
        for (int channel = 0; channel < 3; channel++)
            Assert.InRange(decoded[channel], adjusted[channel] - 8, adjusted[channel] + 8);

        var manualChoice = choice with { DisableAutomaticColourCorrection = true };
        var manual = new TextureBuilder(baseline, 1)
        {
            Replacements = rules.WithChoice([selected], manualChoice),
            AutomaticImageryRepair = false,
            ReplacementBuilder = _ => alternate,
        };
        var manualPreview = await manual.PreparePreviewAsync(selected, zoom, size, size, new HashSet<TextureName> { selected },
            false, ticket, new());
        Assert.NotNull(manualPreview);
        Assert.Equal<byte>([120, 100, 85], manualPreview.Render(manualChoice with { Colour = null })[..3]);
        byte[] manualPixels = manualPreview.Render(manualChoice);
        Assert.Equal<byte>([133, 113, 98], manualPixels[..3]);
        var manualChain = await manual.BuildChainAsync(selected, layout, 0, zoom, ticket, new());
        byte[] manualDds = Dds.DecodeLevel(manualChain.AsSpan(0, layout.LengthOf(0)), size, size);
        for (int channel = 0; channel < 3; channel++)
            Assert.InRange(manualDds[channel], manualPixels[channel] - 8, manualPixels[channel] + 8);
    }

    private sealed class TileServer(SKColor colour, SKColor? right = null) : HttpMessageHandler
    {
        private readonly byte[] _image = Encode(colour, right);
        public System.Collections.Concurrent.ConcurrentQueue<string> Requests { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Enqueue(request.RequestUri!.AbsolutePath);
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new ByteArrayContent(_image) });
        }

        private static byte[] Encode(SKColor colour, SKColor? right)
        {
            using var bitmap = new SKBitmap(256, 256);
            bitmap.Erase(colour);
            if (right is SKColor bright)
            {
                using var canvas = new SKCanvas(bitmap);
                using var paint = new SKPaint { Color = bright };
                canvas.DrawRect(128, 0, 128, 256, paint);
                canvas.Flush();
            }
            using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
            return png.ToArray();
        }
    }
}

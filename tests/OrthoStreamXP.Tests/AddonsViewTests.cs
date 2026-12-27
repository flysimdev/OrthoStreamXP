using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OrthoStreamXP.Gui;
using OrthoStreamXP.Setup;
using SkiaSharp;

namespace OrthoStreamXP.Tests;

[Collection(nameof(HeadlessDesktop))]
public sealed class AddonsViewTests(HeadlessSession fixture)
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Catalog_tabs_cards_and_aircraft_selection_keep_their_contract(bool dark) => fixture.Dispatch(async () =>
    {
        using var tree = new TempTree();
        using var http = new HttpClient();
        var model = new AddonsViewModel(http, () => tree.Root, tree.PathOf("addons"));
        var release = new AddonRelease("v2", new MeshAsset("p.zip", "https://example.test/p.zip", 1000));
        var plugin = new AddonCard(model, new Addon("p", AddonKind.Plugin, "Plugin", "What it does.", "o/p", "Plugin", null, null))
        {
            Release = release, Confirming = true, Picture = TallPicture(),
        };
        plugin.SetPlaces([new AddonPlace(tree.PathOf("plugins"), new InstalledAddon("v1"))]);
        var livery = new AddonCard(model, new Addon("l", AddonKind.Livery, "Livery", "", "o/l", "Livery",
            "Laminar Research/Cessna 172 SP", null));
        livery.SetPlaces([]);
        var copies = new AddonCard(model, new Addon("c", AddonKind.Livery, "Copies", "", "o/c", "Copies",
            "Laminar Research/Cessna 172 SP", null, "Cessna_172SP.acf")) { Release = release };
        copies.SetPlaces([new AddonPlace(tree.PathOf("Cessna 172 SP"), null),
            new AddonPlace(tree.PathOf("REP - Cessna 172 SP"), new InstalledAddon("v2"))]);
        model.Plugins.Add(plugin);
        model.Liveries.Add(livery);
        model.Liveries.Add(copies);

        var page = new AddonsView { DataContext = model };
        var window = ControlRendering.Show(page, dark, 1000, 900);
        try
        {
            Flush(window);
            Assert.Equal(new Size(1000, 900), page.Bounds.Size);
            var tabs = page.FindControl<TabControl>("KindTabs")!;
            var plugins = page.FindControl<ItemsControl>("Plugins")!;
            var liveries = page.FindControl<ItemsControl>("Liveries")!;
            var pluginsHeading = page.FindControl<TextBlock>("PluginsHeading")!;
            var liveriesHeading = page.FindControl<TextBlock>("LiveriesHeading")!;
            Assert.Equal(new[] { "All", "Plugins", "Liveries" }, tabs.Items.Cast<TabItem>().Select(tab => tab.Header));
            Assert.All(tabs.Items.Cast<TabItem>(), tab => Assert.Null(tab.Content));
            Assert.True(pluginsHeading.IsEffectivelyVisible && liveriesHeading.IsEffectivelyVisible);

            var pluginCard = plugins.ContainerFromItem(plugin)!;
            var missingCard = liveries.ContainerFromItem(livery)!;
            var copiesCard = liveries.ContainerFromItem(copies)!;
            Assert.Equal(missingCard.Bounds.Top, copiesCard.Bounds.Top);
            Assert.True(copiesCard.Bounds.Left > missingCard.Bounds.Left);
            Assert.Equal(missingCard.Bounds.Size, copiesCard.Bounds.Size);
            Assert.True(Text(pluginCard, "What it does.").IsEffectivelyVisible);
            Assert.True(Text(pluginCard, "Update available: v1 → v2").IsEffectivelyVisible);
            Assert.True(Text(pluginCard, plugin.RemoveQuestion).IsEffectivelyVisible);
            Assert.True(Button(pluginCard, "Update").IsEffectivelyVisible);
            Assert.True(Button(pluginCard, "Remove").IsEffectivelyVisible);
            Assert.True(Button(pluginCard, "Cancel").IsEffectivelyVisible);
            Assert.False(Text(pluginCard, "Installed").IsEffectivelyVisible);
            Assert.True(RemoveButton(pluginCard).IsEffectivelyVisible);
            Assert.False(Selector(pluginCard).IsEffectivelyVisible);
            Assert.True(Text(missingCard, "Livery · Cessna 172 SP").IsEffectivelyVisible);
            Assert.Contains(missingCard.GetVisualDescendants().OfType<TextBlock>(),
                text => text.IsEffectivelyVisible && text.Text?.Contains("Cessna 172 SP aircraft", StringComparison.Ordinal) == true);
            Assert.False(Selector(missingCard).IsEffectivelyVisible);
            Assert.Same(model.OpenCatalog, Button(page, "Source").Command);

            var picture = pluginCard.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "Picture");
            Assert.Equal(190, picture.Bounds.Height);
            Point photo = picture.TranslatePoint(default, page)!.Value;
            using (var frame = ControlRendering.Render(page))
            {
                int x = (int)Math.Ceiling(photo.X), y = (int)Math.Ceiling(photo.Y);
                Assert.Equal(SKColors.Magenta, frame.GetPixel(x + 15, y + 20));
                Assert.Equal(SKColors.Magenta, frame.GetPixel(x + 15, y + 170));
                Assert.NotEqual(SKColors.Magenta, frame.GetPixel(x, y));
                Assert.NotEqual(SKColors.Magenta, frame.GetPixel(x + 15, y + 191));
            }

            var selector = Selector(copiesCard);
            Assert.True(copies.HasChoice);
            Assert.True(selector.IsEffectivelyVisible && selector.IsEffectivelyEnabled);
            Assert.Equal("Aircraft for Copies", AutomationProperties.GetName(selector));
            Assert.True(Text(selector, "REP - Cessna 172 SP · installed v2").IsEffectivelyVisible);
            Assert.True(Text(copiesCard, "Installed").IsEffectivelyVisible);
            Assert.False(Button(copiesCard, "Update").IsEffectivelyVisible);
            Assert.True(RemoveButton(copiesCard).IsEffectivelyVisible);

            copies.Busy = true;
            copies.Report(new InstallProgress("Downloading", 25, 100));
            Assert.False(selector.IsEffectivelyEnabled);
            var progress = copiesCard.GetVisualDescendants().OfType<ProgressBar>().Single(bar => !bar.IsIndeterminate);
            Assert.True(progress.IsEffectivelyVisible);
            Assert.Equal(25, progress.Value);
            Assert.True(Button(copiesCard, "Stop").IsEffectivelyVisible);
            copies.Busy = false;

            copies.Release = release with { Version = "v3" };
            Flush(window);
            AddonUpdateOffer? offer = null;
            model.UpdateOffered += (_, e) => offer = e;
            await Assert.IsType<AsyncRelayCommand>(Button(copiesCard, "Update").Command).ExecuteAsync().ConfigureAwait(true);
            Assert.NotNull(offer);
            Assert.True(model.IsCurrentOffer(offer));
            RemoveButton(copiesCard).Command!.Execute(null);
            Assert.True(Button(copiesCard, "Remove").IsEffectivelyVisible);

            selector.SelectedIndex = 0;
            Flush(window);
            Assert.Same(copies.Places[0], copies.Place);
            Assert.True(Text(selector, "Cessna 172 SP · not installed").IsEffectivelyVisible);
            Assert.False(copies.IsInstalled);
            Assert.False(Text(copiesCard, "Installed").IsEffectivelyVisible);
            Assert.False(RemoveButton(copiesCard).IsEffectivelyVisible);
            Assert.False(Button(copiesCard, "Remove").IsEffectivelyVisible);
            Assert.True(Button(copiesCard, "Install").IsEffectivelyVisible);
            Assert.False(model.IsCurrentOffer(offer));

            tabs.SelectedIndex = 2;
            Flush(window);
            Assert.Equal(2, model.Tab);
            Assert.False(plugins.IsEffectivelyVisible);
            Assert.True(liveries.IsEffectivelyVisible);
            Assert.False(liveriesHeading.IsEffectivelyVisible);
            model.Plugins.Clear();
            tabs.SelectedIndex = 1;
            Flush(window);
            Assert.True(Text(page, "No plugins yet.").IsEffectivelyVisible);
            tabs.SelectedIndex = 0;
            Flush(window);
            Assert.Equal(0, model.Tab);
            Assert.True(liveriesHeading.IsEffectivelyVisible);
            Assert.DoesNotContain(page.GetVisualDescendants().OfType<TextBlock>(),
                text => text.Text == "No plugins yet." && text.IsEffectivelyVisible);
        }
        finally
        {
            window.Close();
            plugin.Picture = null;
            model.StopBackgroundWork();
        }
    });

    private static Bitmap TallPicture()
    {
        using var image = new SKBitmap(60, 180);
        using var canvas = new SKCanvas(image);
        using var paint = new SKPaint { Color = SKColors.Magenta };
        canvas.Clear(SKColors.Blue);
        canvas.DrawRect(0, 0, 60, 40, paint);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        using var stream = data.AsStream();
        return new Bitmap(stream);
    }

    private static TextBlock Text(Control root, string text) =>
        root.GetVisualDescendants().OfType<TextBlock>().First(block => block.Text == text);

    private static Button Button(Control root, string text) =>
        root.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, text));

    private static Button RemoveButton(Control root) =>
        root.GetVisualDescendants().OfType<Button>().Single(button => Equals(ToolTip.GetTip(button), "Remove"));

    private static ComboBox Selector(Control card) => card.GetVisualDescendants().OfType<ComboBox>().Single();

    private static void Flush(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }
}

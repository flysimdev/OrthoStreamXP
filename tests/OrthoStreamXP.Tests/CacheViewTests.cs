using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using OrthoStreamXP.Gui;
using OrthoStreamXP.Setup;
using OrthoStreamXP.Textures;

namespace OrthoStreamXP.Tests;

[Collection(nameof(HeadlessDesktop))]
public sealed class CacheViewTests(HeadlessSession fixture)
{
    private const string Old = "cache/level0_4096-4096/P/textures/21840_35872_BI16.dds";
    private const string Recent = "cache/level+1_4096-4096/P/textures/44416_70592_BI17.dds";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Cache_map_realizes_scaled_tiles_fixed_city_labels_and_selected_frame(bool dark) => fixture.Dispatch(async () =>
    {
        using var tree = new TempTree();
        using var main = CreateMain(tree);
        using var diagnostics = new BatchBViewDiagnostics();
        var model = main.Cache;
        var page = new CacheView { DataContext = model };
        var window = ControlRendering.Show(page, dark, 1200, 900);
        try
        {
            await Refresh(window, model).ConfigureAwait(true);
            var map = page.FindControl<ZoomPanel>("AreasMap")!;
            var graticule = Assert.Single(map.GetVisualDescendants().OfType<Graticule>());
            Assert.True(map.IsEffectivelyVisible);
            Assert.Equal(model.Map.Width, map.ContentWidth);
            Assert.Equal(model.Map.Height, map.ContentHeight);
            Assert.Equal(model.Map.Projection, graticule.Projection);
            Assert.False(graticule.IsHitTestVisible);
            Assert.Same(graticule.FindResource(window.ActualThemeVariant, "TextFillColorSecondaryBrush"), graticule.Foreground);
            Assert.Same(graticule.FindResource(window.ActualThemeVariant, "SolidBackgroundFillColorBaseBrush"), graticule.LabelBackground);
            Assert.Equal(map.Scale, model.Map.Zoom);
            Assert.True(map.Viewport.IsFitted);

            var old = Assert.Single(model.Map.Tiles, tile => tile.IsOld);
            var button = ButtonFor(page, old.Toggle);
            Assert.Equal(old.ToolTip, ToolTip.GetTip(button));
            Assert.Equal(old.ToolTip, AutomationProperties.GetName(button));
            var picture = Assert.Single(button.GetVisualDescendants().OfType<Image>());
            Assert.Equal(0.4, picture.Opacity);
            await BatchBViewDiagnostics.Until(() => picture.Source is not null).ConfigureAwait(true);
            Assert.Same(old.Picture, picture.Source);
            AssertTileBounds(map, old);

            var frame = button.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "Frame");
            Point tileCenter = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window)!.Value;
            window.MouseMove(tileCenter);
            BatchBViewDiagnostics.Flush(window);
            Assert.Same(frame.FindResource(window.ActualThemeVariant, "TextFillColorPrimaryBrush"), frame.BorderBrush);
            BatchBViewDiagnostics.Click(window, button);
            BatchBViewDiagnostics.Flush(window);
            Assert.True(old.IsSelected);
            Assert.Equal(new Thickness(3), frame.BorderThickness);
            Assert.Same(frame.FindResource(window.ActualThemeVariant, "AccentFillColorDefaultBrush"), frame.BorderBrush);
            Assert.Equal(0.4, picture.Opacity);
            Assert.True(Text(page, model.Map.SelectionText).IsEffectivelyVisible);

            var city = model.Map.CityLabels.First(label => label.Name == "Wrocław");
            var label = CityPresenter(map, city);
            Size citySize = label.Bounds.Size;
            Assert.True(citySize.Width > 0);
            Assert.Equal(6, Assert.Single(label.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Ellipse>()).Bounds.Width);
            Assert.False(label.FindAncestorOfType<ItemsControl>()!.IsHitTestVisible);
            AssertCityBounds(map, city, label);

            var zoomIn = ButtonFor(page, map.ZoomIn);
            var zoomOut = ButtonFor(page, map.ZoomOut);
            var fit = ButtonFor(page, map.ShowAll);
            Assert.True(zoomIn.IsEffectivelyEnabled);
            Assert.False(zoomOut.IsEffectivelyEnabled);
            Assert.False(fit.IsEffectivelyEnabled);
            double fittedScale = map.Scale;
            Point anchor = map.TranslatePoint(new Point(map.Bounds.Width / 2, map.Bounds.Height / 2), window)!.Value;
            window.MouseWheel(anchor, new Vector(0, 1));
            BatchBViewDiagnostics.Flush(window);
            Assert.True(map.Scale > fittedScale);
            Assert.Equal(map.Scale, model.Map.Zoom);
            Assert.True(zoomOut.IsEffectivelyEnabled);
            Assert.True(fit.IsEffectivelyEnabled);
            AssertTileBounds(map, old);
            var zoomedCity = model.Map.CityLabels.First(city => city.Name == "Wrocław");
            var zoomedLabel = CityPresenter(map, zoomedCity);
            Assert.Equal(citySize, zoomedLabel.Bounds.Size);
            AssertCityBounds(map, zoomedCity, zoomedLabel);

            double oldOffset = map.Viewport.OffsetY;
            window.MouseDown(anchor, MouseButton.Left);
            window.MouseMove(anchor + new Vector(28, 12), RawInputModifiers.LeftMouseButton);
            window.MouseUp(anchor + new Vector(28, 12), MouseButton.Left);
            BatchBViewDiagnostics.Flush(window);
            Assert.NotEqual(oldOffset, map.Viewport.OffsetY);
            Assert.True(old.IsSelected);
            AssertTileBounds(map, old);

            window.Width = 820;
            BatchBViewDiagnostics.Flush(window);
            Assert.Equal(map.Scale, model.Map.Zoom);
            fit.BringIntoView();
            BatchBViewDiagnostics.Flush(window);
            BatchBViewDiagnostics.Click(window, fit);
            BatchBViewDiagnostics.Flush(window);
            Assert.True(map.Viewport.IsFitted);
            Assert.False(fit.IsEffectivelyEnabled);
            Assert.False(zoomOut.IsEffectivelyEnabled);
            AssertTileBounds(map, old);
            using var bitmap = ControlRendering.Render(map);
            Assert.True(ControlRendering.Count(bitmap, new PixelRect(0, 0, bitmap.Width, bitmap.Height), color => color.Alpha > 0) > 1000);
        }
        finally
        {
            window.Close();
            await main.StopBackgroundWorkAsync().WaitAsync(TimeSpan.FromSeconds(8), TestContext.Current.CancellationToken).ConfigureAwait(true);
        }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Cache_commands_handle_both_confirmations_in_use_errors_and_empty_scan(bool dark) => fixture.Dispatch(async () =>
    {
        using var tree = new TempTree();
        using var main = CreateMain(tree);
        using var diagnostics = new BatchBViewDiagnostics();
        string legacy = Directory.CreateDirectory(tree.PathOf("cache/Legacy")).FullName;
        tree.WriteText("cache/Legacy/saved.txt", "keep unless confirmed");
        var model = main.Cache;
        using var window = new MainWindow(main, () => { })
        {
            Width = 1200, Height = 900, RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light,
        };
        main.Show(model);
        window.Show();
        try
        {
            await BatchBViewDiagnostics.Until(() => !model.Scanning).ConfigureAwait(true);
            BatchBViewDiagnostics.Flush(window);
            var page = Assert.Single(window.GetVisualDescendants().OfType<CacheView>());
            Assert.Same(model, page.DataContext);
            Assert.Equal(window.RequestedThemeVariant, page.ActualThemeVariant);
            Assert.True(Text(page, model.Root).IsEffectivelyVisible);
            Assert.True(Text(page, model.Summary).IsEffectivelyVisible);
            var limit = page.GetVisualDescendants().OfType<ComboBox>().Single(c => AutomationProperties.GetName(c) == "Cache limit");
            limit.SelectedItem = model.LimitChoices[2];
            Assert.Equal("50", SettingsDocument.Load(main.SettingsPath).Get("cache-limit"));
            Assert.True(Text(page, model.LimitText).IsEffectivelyVisible);

            var item = model.Items.Single(item => item.Entry.Path == legacy);
            Assert.True(Text(page, item.Title).IsEffectivelyVisible);
            Assert.True(Text(page, item.Details).IsEffectivelyVisible);
            Assert.True(Text(page, item.Size).IsEffectivelyVisible);
            var open = ButtonFor(page, item.Open);
            Assert.Equal("Open folder", ToolTip.GetTip(open));
            Assert.Equal("Open folder", AutomationProperties.GetName(open));
            Assert.True(ButtonFor(page, model.Map.SelectOld).IsEffectivelyEnabled);
            ClickCommand(window, page, model.Map.SelectOld);
            Assert.Equal(1, model.Map.SelectedCount);
            Assert.True(Assert.Single(model.Map.Tiles, tile => tile.IsSelected).IsOld);
            ClickCommand(window, page, model.Map.AskDelete);
            Assert.True(Text(page, model.Map.DeleteQuestion).IsEffectivelyVisible);
            ClickCommand(window, page, model.Map.CancelDelete);
            Assert.False(model.Map.Confirming);
            Assert.True(File.Exists(tree.PathOf(Old)));

            BatchBViewDiagnostics.SetMountState(main.Mount, MountState.Starting);
            BatchBViewDiagnostics.Flush(window);
            Assert.True(Text(page, model.InUseNote!).IsEffectivelyVisible);
            Assert.False(ButtonFor(page, model.Map.AskDelete).IsEffectivelyEnabled);
            Assert.All(model.Items, inUse => Assert.False(ButtonFor(page, inUse.AskDelete).IsEffectivelyEnabled));
            Assert.Contains(page.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "In use" && t.IsEffectivelyVisible);
            BatchBViewDiagnostics.SetMountState(main.Mount, MountState.Stopped);
            BatchBViewDiagnostics.Flush(window);
            Assert.True(ButtonFor(page, model.Map.AskDelete).IsEffectivelyEnabled);

            ClickCommand(window, page, model.Map.AskDelete);
            ClickCommand(window, page, model.Map.Delete);
            await BatchBViewDiagnostics.Until(() => !model.Scanning && model.Map.Tiles.Count == 1).ConfigureAwait(true);
            Assert.False(File.Exists(tree.PathOf(Old)));
            Assert.True(File.Exists(tree.PathOf(Recent)));
            Assert.False(model.Map.Confirming);

            item = model.Items.Single(item => item.Entry.Path == legacy);
            ClickCommand(window, page, item.AskDelete);
            Assert.True(Text(page, item.DeleteQuestion).IsEffectivelyVisible);
            ClickCommand(window, page, item.CancelDelete);
            Assert.False(item.Confirming);
            Assert.True(Directory.Exists(legacy));
            ClickCommand(window, page, item.AskDelete);
            // The folder disappeared after confirmation was offered.
            Directory.Move(legacy, legacy + "-moved");
            var error = page.GetVisualDescendants().OfType<TextBlock>()
                .Single(t => ReferenceEquals(t.Foreground, t.FindResource(window.ActualThemeVariant, "SystemFillColorCriticalBrush")));
            var presentedErrors = new List<string>();
            error.PropertyChanged += (_, e) =>
            {
                if (e.Property == TextBlock.TextProperty && error.Text is { Length: > 0 } message)
                    presentedErrors.Add(message);
            };
            bool showedDeleting = false;
            void OnDeletingChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
            {
                if (args.PropertyName == nameof(CacheItem.Deleting) && item.Deleting)
                    showedDeleting = true;
            }

            item.PropertyChanged += OnDeletingChanged;
            ClickCommand(window, page, item.Delete);
            Assert.True(showedDeleting);
            item.PropertyChanged -= OnDeletingChanged;
            await BatchBViewDiagnostics.Until(() => !item.Deleting && !model.Scanning).ConfigureAwait(true);
            Assert.Contains(presentedErrors, message => message.Contains("could not be deleted completely", StringComparison.Ordinal));
            Assert.True(File.Exists(Path.Join(legacy + "-moved", "saved.txt")));

            item = model.Items.Single(item => item.Entry.Path == legacy + "-moved");
            ClickCommand(window, page, item.AskDelete);
            ClickCommand(window, page, item.Delete);
            await BatchBViewDiagnostics.Until(() => !item.Deleting && !model.Scanning).ConfigureAwait(true);
            Assert.False(Directory.Exists(legacy + "-moved"));

            main.Settings.CacheFolder = tree.PathOf("empty");
            await Refresh(window, model).ConfigureAwait(true);
            Assert.True(Text(page, "The cache is empty. It fills up as you fly.").IsEffectivelyVisible);
            Assert.False(page.FindControl<ZoomPanel>("AreasMap")!.IsEffectivelyVisible);
            ClickCommand(window, page, model.ChangeFolder);
            var settings = Assert.Single(window.GetVisualDescendants().OfType<SettingsView>());
            Assert.Same(main.Settings, settings.DataContext);
            Assert.Equal(SettingsViewModel.FoldersTab, settings.FindControl<TabControl>("Tabs")!.SelectedIndex);
        }
        finally
        {
            BatchBViewDiagnostics.SetMountState(main.Mount, MountState.Stopped);
            window.RequestClose();
            await BatchBViewDiagnostics.Until(() => window.Committed).ConfigureAwait(true);
            window.Close();
            await main.StopBackgroundWorkAsync().WaitAsync(TimeSpan.FromSeconds(8), TestContext.Current.CancellationToken).ConfigureAwait(true);
        }
    });

    private static MainViewModel CreateMain(TempTree tree)
    {
        tree.WriteText(SettingsOptions.DefaultSettingsFile, $"cache = {tree.PathOf("cache")}");
        byte[] picture = Dds.Encode(Images.SyntheticTile(3, 4, 14), 256, 256, 1, out _, out _);
        string old = tree.WriteBytes(Old, picture);
        File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddDays(-60));
        tree.WriteBytes(Recent, picture);
        tree.WriteText($"cache/{CacheInventory.LogsFolder}/{AreaUsage.FileName}", $$"""
            { "+51+017": "{{DateTime.UtcNow.AddDays(-60):O}}", "+50+013": "{{DateTime.UtcNow:O}}" }
            """);
        return new MainViewModel(new TestFolderPicker(), startBackgroundWork: false, profileRoot: tree.Root);
    }

    private static async Task Refresh(Window window, CacheViewModel model)
    {
        await Assert.IsType<AsyncRelayCommand>(model.Refresh).ExecuteAsync().ConfigureAwait(true);
        BatchBViewDiagnostics.Flush(window);
        Assert.False(model.Scanning);
    }

    private static void AssertTileBounds(ZoomPanel map, AreaTile tile)
    {
        var container = map.GetVisualDescendants().OfType<ContentPresenter>()
            .Single(presenter => ReferenceEquals(presenter.Content, tile));
        Assert.Equal(tile.Left, MapCanvas.GetX(container));
        Assert.Equal(tile.Top, MapCanvas.GetY(container));
        Assert.Equal(tile.Width, MapCanvas.GetSpanWidth(container));
        Assert.Equal(tile.Height, MapCanvas.GetSpanHeight(container));
        Assert.InRange(Math.Abs(tile.Width * map.Scale - container.Bounds.Width), 0, 1);
        Assert.InRange(Math.Abs(tile.Height * map.Scale - container.Bounds.Height), 0, 1);
        AssertPosition(map.Viewport.ToScreen(new Point(tile.Left, tile.Top)), container.Bounds.Position);
    }

    private static ContentPresenter CityPresenter(ZoomPanel map, CityLabel city) =>
        map.GetVisualDescendants().OfType<ContentPresenter>().Single(presenter => ReferenceEquals(presenter.Content, city));

    private static void AssertCityBounds(ZoomPanel map, CityLabel city, ContentPresenter label)
    {
        Assert.Equal(city.X, MapCanvas.GetX(label));
        Assert.Equal(city.Y, MapCanvas.GetY(label));
        AssertPosition(map.Viewport.ToScreen(new Point(city.X, city.Y)), label.Bounds.Position);
        Assert.Contains(label.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == city.Name);
    }

    private static void AssertPosition(Point expected, Point actual)
    {
        Assert.InRange(Math.Abs(expected.X - actual.X), 0, 1);
        Assert.InRange(Math.Abs(expected.Y - actual.Y), 0, 1);
    }

    private static void ClickCommand(Window window, Control page, System.Windows.Input.ICommand command)
    {
        var button = ButtonFor(page, command);
        button.BringIntoView();
        BatchBViewDiagnostics.Flush(window);
        Assert.True(button.IsEffectivelyVisible);
        Assert.True(button.IsEffectivelyEnabled);
        BatchBViewDiagnostics.Click(window, button);
    }

    private static Button ButtonFor(Control page, System.Windows.Input.ICommand command) =>
        page.GetVisualDescendants().OfType<Button>().Single(button => ReferenceEquals(button.Command, command));

    private static TextBlock Text(Control page, string text) =>
        page.GetVisualDescendants().OfType<TextBlock>().First(block => block.Text == text);
}

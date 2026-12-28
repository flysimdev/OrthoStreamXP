using System.IO.Compression;
using System.Net;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using OrthoStreamXP.Gui;
using OrthoStreamXP.Setup;

namespace OrthoStreamXP.Tests;

[Collection(nameof(HeadlessDesktop))]
public sealed class PackagesViewTests(HeadlessSession fixture)
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Build_log_follows_while_active_or_hidden_without_moving_the_page(bool dark) => fixture.Dispatch(async () =>
    {
        using var tree = new TempTree();
        var picker = new TestFolderPicker();
        using var main = new MainViewModel(picker, startBackgroundWork: false, profileRoot: tree.Root);
        using var diagnostics = new BatchBViewDiagnostics();
        using var cancel = new CancellationTokenSource();
        using var handler = new DownloadHandler(async (_, token) =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, token).ConfigureAwait(false);
            throw new InvalidOperationException("The offline request should have been canceled.");
        });
        using var http = new HttpClient(handler);
        var download = new PackagesViewModel(main.Mount, main.Preferences, http, new InstallSlot(), () => tree.Root,
            lifetime: cancel.Token);
        var store = new SceneryBuildPreferencesStore(tree.PathOf("scenery-build.json"));
        store.Save(new SceneryBuildPreferences { ShowStreetMap = false });
        var build = new BuildSceneryViewModel(main.Mount, () => null, () => tree.Root, _ => { }, store, picker);
        var model = new PackagesPageViewModel(download, build);
        var page = new PackagesView { DataContext = model };
        var window = ControlRendering.Show(page, dark, 1000, 500);
        // Hold a refresh in the fake transport so opening the Download tab
        // exercises its loading UI without accessing the profile's cached catalog.
        Task loading = download.LoadAsync(refresh: true);
        try
        {
            var tabs = page.FindControl<TabControl>("Tabs")!;
            var outer = page.FindControl<ScrollViewer>("Scroller")!;
            Assert.Equal("Build own packages", ((TabItem)tabs.Items[0]!).Header);
            Assert.Equal("Download kubilus1 packages", ((TabItem)tabs.Items[1]!).Header);
            Assert.Equal(PackagesPageViewModel.BuildTab, tabs.SelectedIndex);
            var builder = Assert.Single(page.GetVisualDescendants().OfType<BuildSceneryView>());
            var log = builder.FindControl<ListBox>("LogLines")!;
            Assert.Same(build, builder.DataContext);
            Assert.True(builder.IsEffectivelyVisible);
            Assert.True(outer.Extent.Height > outer.Viewport.Height && outer.Viewport.Height > 0);
            var changes = new List<double>();
            outer.ScrollChanged += (_, e) =>
            {
                if (ReferenceEquals(e.Source, outer) && e.OffsetDelta.Y != 0) changes.Add(outer.Offset.Y);
            };

            for (int line = 0; line < 50; line++) build.BuildLog.Add($"line {line}");
            BatchBViewDiagnostics.Flush(window);
            Assert.Equal(0, outer.Offset.Y);
            Assert.Empty(changes);

            outer.Offset = new Vector(0, outer.Extent.Height);
            BatchBViewDiagnostics.Flush(window);
            AssertLastLine(log, 49, "line 49");
            double offset = outer.Offset.Y;
            Assert.True(offset > 0);
            changes.Clear();
            build.BuildLog.Add("line 49");
            BatchBViewDiagnostics.Flush(window);
            AssertLastLine(log, 50, "line 49");
            Assert.Equal(offset, outer.Offset.Y);
            Assert.Empty(changes);

            outer.Offset = default;
            BatchBViewDiagnostics.Flush(window);
            BatchBViewDiagnostics.Click(window, (TabItem)tabs.Items[PackagesPageViewModel.DownloadTab]!);
            BatchBViewDiagnostics.Flush(window);
            Assert.Equal(PackagesPageViewModel.DownloadTab, model.Tab);
            Assert.DoesNotContain(builder, page.GetVisualDescendants());
            Assert.Null(builder.GetVisualRoot());
            var regions = Assert.Single(page.GetVisualDescendants().OfType<RegionListView>());
            Assert.Same(download, regions.DataContext);
            Assert.True(regions.IsEffectivelyVisible);
            Assert.True(Text(page, download.FolderText).IsEffectivelyVisible);
            Assert.True(ButtonFor(page, download.OpenFolder).IsEffectivelyVisible);
            Assert.False(ButtonFor(page, download.Refresh).IsEffectivelyEnabled);
            Assert.Contains(regions.GetVisualDescendants().OfType<ProgressBar>(), bar => bar.IsIndeterminate && bar.IsEffectivelyVisible);
            Assert.Empty(regions.GetVisualDescendants().OfType<ScrollViewer>());
            Assert.Same(outer, regions.FindAncestorOfType<ScrollViewer>());
            offset = outer.Offset.Y;
            changes.Clear();
            build.BuildLog.Add("while downloading");
            build.BuildLog.Add("while downloading");
            BatchBViewDiagnostics.Flush(window);
            Assert.Equal(offset, outer.Offset.Y);
            Assert.Empty(changes);
            Assert.Same(download, regions.DataContext);

            BatchBViewDiagnostics.Click(window, (TabItem)tabs.Items[PackagesPageViewModel.BuildTab]!);
            BatchBViewDiagnostics.Flush(window);
            Assert.Equal(PackagesPageViewModel.BuildTab, model.Tab);
            Assert.Same(builder, Assert.Single(page.GetVisualDescendants().OfType<BuildSceneryView>()));
            Assert.Same(build, builder.DataContext);
            Assert.Equal(0, outer.Offset.Y);
            Assert.Empty(changes);
            outer.Offset = new Vector(0, outer.Extent.Height);
            BatchBViewDiagnostics.Flush(window);
            AssertLastLine(log, 52, "while downloading");

            // Setup's reusable builder is backed by a different VM, with independent state.
            main.RunSetup();
            var setupBuild = main.Setup!.Builder;
            Assert.NotSame(setupBuild, build);
            Assert.NotSame(setupBuild.Map, build.Map);
            Assert.Empty(setupBuild.BuildLog);

            var reopen = new PackagesView { DataContext = model };
            window.Content = reopen;
            BatchBViewDiagnostics.Flush(window);
            Assert.Same(build, Assert.Single(reopen.GetVisualDescendants().OfType<BuildSceneryView>()).DataContext);
            var reopenedOuter = reopen.FindControl<ScrollViewer>("Scroller")!;
            reopenedOuter.Offset = new Vector(0, reopenedOuter.Extent.Height);
            BatchBViewDiagnostics.Flush(window);
            var reopenedLog = Assert.Single(reopen.GetVisualDescendants().OfType<ListBox>(), list => list.Name == "LogLines");
            AssertLastLine(reopenedLog, 52, "while downloading");
        }
        finally
        {
            window.Close();
            await cancel.CancelAsync().ConfigureAwait(true);
            await loading.ConfigureAwait(true);
            build.Detach();
            await main.StopBackgroundWorkAsync().ConfigureAwait(true);
        }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Region_buttons_share_slot_and_present_cancel_failure_success_and_removal(bool dark) => fixture.Dispatch(async () =>
    {
        using var tree = new TempTree();
        using var diagnostics = new BatchBViewDiagnostics();
        using var mount = new MountController(tree.PathOf("settings.ini"));
        string packages = Directory.CreateDirectory(tree.PathOf("packages")).FullName;
        string prefPath = tree.PathOf("window.json");
        var preferences = WindowPreferences.Load(prefPath);
        var slot = new InstallSlot();
        byte[] zip = MeshZip();
        int europeRequests = 0, africaRequests = 0;
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var handler = new DownloadHandler(async (uri, token) =>
        {
            if (uri.AbsolutePath == "/z_eur_00.zip")
            {
                Interlocked.Increment(ref europeRequests);
                await Task.Delay(Timeout.InfiniteTimeSpan, token).ConfigureAwait(false);
            }
            else if (uri.AbsolutePath == "/z_afr_00.zip")
            {
                if (Interlocked.Increment(ref africaRequests) == 1)
                    return Reply(new byte[zip.Length]); // the bytes arrived whole, but the archive is invalid
                return Reply(zip);
            }
            throw new InvalidOperationException($"Unexpected request for {uri}");
        });
        using var http = new HttpClient(handler);
        var setup = new PackagesViewModel(mount, preferences, http, slot, () => packages, lifetime: lifetime.Token);
        var download = new PackagesViewModel(mount, preferences, http, slot, () => packages, lifetime: lifetime.Token);
        var eur = new RegionRow(setup, new MeshRegion("eur", "1", [Asset("z_eur_00.zip", zip.Length)], []));
        var afr = new RegionRow(download, new MeshRegion("afr", "1", [Asset("z_afr_00.zip", zip.Length)],
            [Asset("y_afr_overlays.zip", 10)]));
        setup.Rows.Add(eur);
        download.Rows.Add(afr);
        var setupList = new RegionListView { DataContext = setup };
        var regionList = new RegionListView { DataContext = download };
        var root = new StackPanel { Children = { setupList, regionList } };
        var window = ControlRendering.Show(root, dark, 1000, 900);
        try
        {
            var overlays = regionList.GetVisualDescendants().OfType<CheckBox>()
                .Single(check => AutomationProperties.GetName(check) == "Download roads, forests and buildings with each region");
            Assert.True(overlays.IsChecked);
            BatchBViewDiagnostics.Click(window, overlays);
            Assert.False(download.DownloadOverlays);
            Assert.False(WindowPreferences.Load(prefPath).DownloadOverlays);
            Assert.True(Text(regionList, afr.Name).IsEffectivelyVisible);
            Assert.True(Text(regionList, afr.Details).IsEffectivelyVisible);
            Assert.Equal("Source", ButtonFor(regionList, download.OpenProject).Content);
            Assert.Equal("Install", ButtonFor(regionList, afr.Install).Content);

            BatchBViewDiagnostics.Click(window, ButtonFor(setupList, eur.Install));
            await BatchBViewDiagnostics.Until(() => Volatile.Read(ref europeRequests) == 1).ConfigureAwait(true);
            BatchBViewDiagnostics.Flush(window);
            Assert.True(slot.Busy);
            Assert.True(eur.Busy);
            Assert.False(ButtonFor(setupList, eur.Install).IsVisible);
            var stop = ButtonFor(setupList, eur.Stop);
            Assert.True(stop.IsEffectivelyVisible);
            Assert.False(ButtonFor(regionList, afr.Install).IsEffectivelyEnabled);
            Assert.Equal(0, Volatile.Read(ref africaRequests));
            var progress = setupList.GetVisualDescendants().OfType<ProgressBar>()
                .Single(bar => bar.IsEffectivelyVisible && !bar.IsIndeterminate);
            Assert.Equal(100, progress.Maximum);
            Assert.Equal(eur.Percent, progress.Value);
            Assert.True(Text(setupList, eur.Status).IsEffectivelyVisible);
            BatchBViewDiagnostics.Click(window, stop);
            await BatchBViewDiagnostics.Until(() => !eur.Busy).ConfigureAwait(true);
            BatchBViewDiagnostics.Flush(window);
            Assert.Null(eur.Error);
            Assert.False(slot.Busy);
            Assert.False(stop.IsVisible);
            Assert.False(progress.IsVisible);

            var install = ButtonFor(regionList, afr.Install);
            Assert.True(install.IsEffectivelyEnabled);
            BatchBViewDiagnostics.Click(window, install);
            await BatchBViewDiagnostics.Until(() => afr.HasError && !afr.Busy).ConfigureAwait(true);
            BatchBViewDiagnostics.Flush(window);
            var error = Text(regionList, afr.Error!);
            Assert.True(error.IsEffectivelyVisible);
            Assert.Same(error.FindResource(window.ActualThemeVariant, "SystemFillColorCriticalBrush"), error.Foreground);
            Assert.False(slot.Busy);
            Assert.False(afr.IsInstalled);
            // Drop the corrupted offline response to exercise the same row's retry.
            Directory.Delete(Path.Join(packages, RegionInstaller.WorkFolderName, afr.Region.Id), recursive: true);
            download.FolderChanged();
            BatchBViewDiagnostics.Flush(window);
            BatchBViewDiagnostics.Click(window, install);
            await BatchBViewDiagnostics.Until(() => afr.UpToDate && !afr.Busy).ConfigureAwait(true);
            BatchBViewDiagnostics.Flush(window);
            string package = Path.Join(packages, afr.Region.PackageName);
            string tile = Path.Join(package, "Earth nav data", "+30+000", "+31+001.dsf");
            Assert.Equal("fixture DSF", File.ReadAllText(tile));
            Assert.True(Text(regionList, "Installed").IsEffectivelyVisible);
            Assert.False(install.IsVisible);
            Assert.False(error.IsVisible);
            Assert.False(Directory.Exists(Path.Join(packages, MeshRegion.OverlaysPackageName)));

            BatchBViewDiagnostics.SetMountState(mount, MountState.Running);
            BatchBViewDiagnostics.Flush(window);
            Assert.True(Text(regionList, download.RunningNote!).IsEffectivelyVisible);
            Assert.False(ButtonFor(regionList, afr.AskDelete).IsEffectivelyEnabled);
            BatchBViewDiagnostics.SetMountState(mount, MountState.Stopped);
            BatchBViewDiagnostics.Flush(window);
            BatchBViewDiagnostics.Click(window, ButtonFor(regionList, afr.AskDelete));
            BatchBViewDiagnostics.Flush(window);
            Assert.True(Text(regionList, afr.DeleteQuestion).IsEffectivelyVisible);
            BatchBViewDiagnostics.Click(window, ButtonFor(regionList, afr.CancelDelete));
            Assert.False(afr.Confirming);
            Assert.True(File.Exists(tile));
            BatchBViewDiagnostics.Flush(window);
            BatchBViewDiagnostics.Click(window, ButtonFor(regionList, afr.AskDelete));
            BatchBViewDiagnostics.Flush(window);
            BatchBViewDiagnostics.Click(window, ButtonFor(regionList, afr.Delete));
            await BatchBViewDiagnostics.Until(() => !afr.IsInstalled).ConfigureAwait(true);
            Assert.False(Directory.Exists(package));
            Assert.False(slot.Busy);

            using var image = ControlRendering.Render(regionList);
            Assert.True(ControlRendering.Count(image, new PixelRect(0, 0, image.Width, image.Height), c => c.Alpha > 0) > 1000);
        }
        finally
        {
            BatchBViewDiagnostics.SetMountState(mount, MountState.Stopped);
            window.Close();
            await lifetime.CancelAsync().ConfigureAwait(true);
            await UiWork.JoinAsync().ConfigureAwait(true);
        }
    });

    private static void AssertLastLine(ListBox log, int index, string expected)
    {
        Assert.True(log.IsEffectivelyVisible);
        var inner = Assert.Single(log.GetVisualDescendants().OfType<ScrollViewer>());
        Assert.True(inner.Extent.Height > inner.Viewport.Height && inner.Viewport.Height > 0);
        Assert.True(inner.Offset.Y > 0);
        Assert.Equal(index + 1, log.ItemCount);
        var last = Assert.IsType<ListBoxItem>(log.ContainerFromIndex(index));
        Assert.Equal(expected, last.Content);
        var viewport = Assert.Single(inner.GetVisualDescendants().OfType<ScrollContentPresenter>());
        double top = last.TranslatePoint(default, viewport)!.Value.Y;
        Assert.InRange(top, -1, viewport.Bounds.Height - last.Bounds.Height + 1);
    }

    private static Button ButtonFor(Control page, System.Windows.Input.ICommand command) =>
        page.GetVisualDescendants().OfType<Button>().Single(button => ReferenceEquals(button.Command, command));

    private static TextBlock Text(Control page, string text) =>
        page.GetVisualDescendants().OfType<TextBlock>().First(block => block.Text == text);

    private static MeshAsset Asset(string name, long length) => new(name, new Uri(new Uri("https://example.test"), name).AbsoluteUri, length);

    private static HttpResponseMessage Reply(byte[] bytes) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };

    private static byte[] MeshZip()
    {
        using var bytes = new MemoryStream();
        using (var zip = new ZipArchive(bytes, ZipArchiveMode.Create, leaveOpen: true))
        using (var tile = new StreamWriter(zip.CreateEntry("z_afr_00/Earth nav data/+30+000/+31+001.dsf").Open()))
            tile.Write("fixture DSF");
        return bytes.ToArray();
    }

    private sealed class DownloadHandler(Func<Uri, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            send(request.RequestUri!, cancellationToken);
    }
}

using OrthoStreamXP.Gui;

namespace OrthoStreamXP.Tests;

public sealed class SceneryViewModelTests : IDisposable
{
    private const string Packs =
        "I\r\n1000 Version\r\nSCENERY\r\n\r\n"
        + "SCENERY_PACK Custom Scenery/KDEN - Denver International Airport/\r\n"
        + "SCENERY_PACK *GLOBAL_AIRPORTS*\r\n"
        + "SCENERY_PACK_DISABLED Custom Scenery/SFD_KLAX_Los_Angeles_HD_2_Mesh/\r\n"
        + "SCENERY_PACK Custom Scenery/Z KDEN Mesh/\r\n";

    private readonly TempTree _tree = new();

    public SceneryViewModelTests() => _tree.WriteText("X-Plane 12/Custom Scenery/scenery_packs.ini", Packs);

    public void Dispose() => _tree.Dispose();

    private string FileText => File.ReadAllText(_tree.PathOf("X-Plane 12/Custom Scenery/scenery_packs.ini"));

    private SceneryViewModel Page()
    {
        var page = new SceneryViewModel(new MountController(), () => _tree.PathOf("X-Plane 12"));
        page.OnShown();
        return page;
    }

    /// <summary>The rows the page's list shows: the view of Rows the search filters.</summary>
    private static List<string> Shown(SceneryViewModel page) =>
        [.. page.Shown.Select(r => r.Name)];

    private static SceneryPackRow Row(SceneryViewModel page, string name) => page.Rows.Single(r => r.Name == name);

    [Fact]
    public void Without_a_search_every_package_is_shown_and_can_be_dragged()
    {
        SceneryViewModel page = Page();

        Assert.Equal(["KDEN - Denver International Airport", "*GLOBAL_AIRPORTS*", "SFD_KLAX_Los_Angeles_HD_2_Mesh", "Z KDEN Mesh"], Shown(page));
        Assert.Equal("4 packages", page.CountText);
        Assert.False(page.IsSearching);
        Assert.True(page.CanDrag);
        Assert.Null(page.SearchNote);
    }

    [Fact]
    public void A_search_shows_only_the_matching_packages_in_the_files_order()
    {
        SceneryViewModel page = Page();

        page.Search = "kden";

        Assert.Equal(["KDEN - Denver International Airport", "Z KDEN Mesh"], Shown(page));
        Assert.Equal(4, page.Rows.Count); // nothing is taken out of the list itself
        Assert.Equal("2 of 4 packages", page.CountText);
        Assert.True(page.IsSearching);
    }

    [Fact]
    public void While_searching_rows_cannot_be_dragged_and_a_drop_changes_nothing()
    {
        SceneryViewModel page = Page();
        page.Search = "kden";

        page.Drop(Row(page, "Z KDEN Mesh"), 0);

        Assert.False(page.CanDrag);
        Assert.Equal("Clear the search to drag packages into a new order.", page.SearchNote);
        Assert.Equal(Packs, FileText);
        Assert.Equal("Z KDEN Mesh", page.Rows[^1].Name);
    }

    [Fact]
    public void Once_the_search_is_cleared_a_drop_moves_the_package()
    {
        SceneryViewModel page = Page();
        page.Search = "kden";
        page.Search = "";

        page.Drop(Row(page, "Z KDEN Mesh"), 0);

        Assert.True(page.CanDrag);
        Assert.Equal("Z KDEN Mesh", page.Rows[0].Name);
        Assert.StartsWith("I\r\n1000 Version\r\nSCENERY\r\n\r\nSCENERY_PACK Custom Scenery/Z KDEN Mesh/", FileText, StringComparison.Ordinal);
    }

    [Fact]
    public void A_search_that_matches_nothing_says_so()
    {
        SceneryViewModel page = Page();

        page.Search = "  KSEZ ";

        Assert.Empty(Shown(page));
        Assert.Equal("0 of 4 packages", page.CountText);
        Assert.Equal("No package matches \"KSEZ\".", page.SearchNote);
    }

    [Fact]
    public void The_search_stays_when_the_list_is_read_again()
    {
        SceneryViewModel page = Page();
        page.Search = "mesh";

        page.Refresh.Execute(null);

        Assert.Equal(["SFD_KLAX_Los_Angeles_HD_2_Mesh", "Z KDEN Mesh"], Shown(page));
        Assert.Equal("2 of 4 packages", page.CountText);
    }

    [Fact]
    public void A_switch_flipped_while_searching_changes_that_package_alone()
    {
        SceneryViewModel page = Page();
        page.Search = "kden";

        // Second of the rows shown, fourth in the file: the switch must find it by the package, not by where it is shown.
        Assert.Equal(["KDEN - Denver International Airport", "Z KDEN Mesh"], Shown(page));
        Row(page, "Z KDEN Mesh").IsEnabled = false;

        Assert.Equal(Packs.Replace("SCENERY_PACK Custom Scenery/Z KDEN Mesh/", "SCENERY_PACK_DISABLED Custom Scenery/Z KDEN Mesh/", StringComparison.Ordinal), FileText);
        Assert.False(Row(page, "Z KDEN Mesh").IsEnabled);
        Assert.True(Row(page, "KDEN - Denver International Airport").IsEnabled);
    }

    [Fact]
    public void Reading_the_list_again_removes_the_highlight()
    {
        SceneryViewModel page = Page();
        page.ShowInList(Row(page, "Z KDEN Mesh"));

        page.Refresh.Execute(null);

        Assert.DoesNotContain(page.Rows, r => r.IsHighlighted);
    }

    [Fact]
    public void The_search_keeps_packages_added_to_the_file_since_it_was_read()
    {
        SceneryViewModel page = Page();
        page.Search = "kden";
        _tree.WriteText("X-Plane 12/Custom Scenery/scenery_packs.ini", Packs + "SCENERY_PACK Custom Scenery/Y KDEN Overlay/\r\n");

        page.Refresh.Execute(null);

        Assert.Equal(["KDEN - Denver International Airport", "Z KDEN Mesh", "Y KDEN Overlay"], Shown(page));
        Assert.Equal("3 of 5 packages", page.CountText);
    }

    [Fact]
    public void Without_an_x_plane_folder_a_search_shows_nothing_and_no_count()
    {
        var page = new SceneryViewModel(new MountController(), () => null);
        page.OnShown();

        page.Search = "kden";

        Assert.Empty(Shown(page));
        Assert.Null(page.CountText);
        Assert.Null(page.SearchNote);
    }

    [Fact]
    public void Show_in_list_clears_the_search_and_highlights_only_that_package()
    {
        SceneryViewModel page = Page();
        page.Search = "kden";
        page.ShowInList(Row(page, "KDEN - Denver International Airport"));
        page.Search = "kden";

        page.ShowInList(Row(page, "Z KDEN Mesh"));

        Assert.Equal("", page.Search);
        Assert.Equal(4, Shown(page).Count);
        Assert.True(page.CanDrag);
        Assert.Equal(["Z KDEN Mesh"], page.Rows.Where(r => r.IsHighlighted).Select(r => r.Name));
    }

    [Theory]
    [InlineData(0, 4, 3)]
    [InlineData(0, 3, 2)]
    [InlineData(3, 0, 0)]
    [InlineData(1, 1, 1)]
    [InlineData(1, 2, 1)]
    public void Drop_uses_the_original_gap_and_keeps_the_row_instances(int from, int gap, int to)
    {
        SceneryViewModel page = Page();
        var shown = page.Shown;
        SceneryPackRow row = shown[from];

        page.Drop(row, gap);

        Assert.Same(shown, page.Shown);
        Assert.Same(row, shown[to]);
        Assert.Equal(page.Rows, shown);
        if (to == from) Assert.Equal(Packs, FileText);
    }

    [Fact]
    public void A_drop_from_before_reload_cannot_move_the_new_row()
    {
        SceneryViewModel page = Page();
        SceneryPackRow old = page.Shown[0];
        page.OnShown();

        page.Drop(old, 4);

        Assert.NotSame(old, page.Shown[0]);
        Assert.Equal(Packs, FileText);
    }

    [Fact]
    public void A_drop_reloads_a_file_reordered_on_disk()
    {
        SceneryViewModel page = Page();
        string changed = Packs.Replace("SCENERY_PACK *GLOBAL_AIRPORTS*\r\n", "", StringComparison.Ordinal)
            + "SCENERY_PACK *GLOBAL_AIRPORTS*\r\n";
        _tree.WriteText("X-Plane 12/Custom Scenery/scenery_packs.ini", changed);

        page.Drop(page.Shown[0], 2);

        Assert.Equal(changed, FileText);
        Assert.Equal("*GLOBAL_AIRPORTS*", page.Shown[^1].Name);
    }

    [Fact]
    public void A_nonempty_search_for_the_only_package_still_disables_drag()
    {
        _tree.WriteText("X-Plane 12/Custom Scenery/scenery_packs.ini", "SCENERY_PACK Custom Scenery/KDEN/\r\n");
        SceneryViewModel page = Page();
        page.Search = "KDEN";

        Assert.Same(Assert.Single(page.Rows), Assert.Single(page.Shown));
        Assert.False(page.CanDrag);
    }

    [Fact]
    public async Task Mount_start_blocks_drop_and_failed_start_reloads_the_projection()
    {
        using var driver = new SlowDriver();
        using var mount = new MountController(driverFactory: () => driver);
        var page = new SceneryViewModel(mount, () => _tree.PathOf("X-Plane 12"));
        page.OnShown();
        SceneryPackRow row = page.Shown[^1];
        Task startup = mount.StartAsync();
        try
        {
            Assert.Equal(MountState.Starting, mount.State);
            Assert.False(page.CanDrag);
            page.Drop(row, 0);
            Assert.Equal(Packs, FileText);
        }
        finally
        {
            driver.Release();
            await startup.WaitAsync(TestContext.Current.CancellationToken);
        }

        Assert.True(page.CanDrag);
        Assert.NotSame(row, page.Shown[^1]);
        Assert.Equal(page.Rows, page.Shown);
    }

    private sealed class SlowDriver : IMountDriver, IDisposable
    {
        private readonly ManualResetEventSlim _probe = new();

        public DriverInfo Detect()
        {
            if (!_probe.Wait(TimeSpan.FromSeconds(3))) throw new TimeoutException("Driver probe was not released.");
            return new DriverInfo("Test driver", false, new Uri("https://example.test/driver"), null);
        }

        public void Release() => _probe.Set();
        public ISceneryMountHost Create(OrthoStreamXP.Scenery.SceneryFileOperations files, string volumeLabel) =>
            throw new InvalidOperationException("The unavailable driver does not mount.");
        public void Dispose() => _probe.Dispose();
    }
}

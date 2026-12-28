using OrthoStreamXP.Setup;

namespace OrthoStreamXP.Tests;

public sealed partial class MeshPackagesTests
{
    [Fact]
    public async Task While_the_setup_installs_a_region_the_Packages_page_starts_no_other()
    {
        MeshRegion eur = Region("eur", "1", [Zip(("z_eur_00/Earth nav data/+40+000/+45+005.dsf", "A"))]);
        MeshRegion afr = Region("afr", "1", [Zip(("z_afr_00/Earth nav data/+30+000/+31+001.dsf", "B"))]);
        var asked = new TaskCompletionSource();
        _server.OnRequest = async (url, cancel) =>
        {
            if (!url.Contains("z_eur_00", StringComparison.Ordinal)) return;
            asked.TrySetResult();
            await Task.Delay(Timeout.Infinite, cancel); // held until the install is stopped
        };
        var mount = new OrthoStreamXP.Gui.MountController();
        var preferences = new OrthoStreamXP.Gui.WindowPreferences();
        var slot = new OrthoStreamXP.Gui.InstallSlot();
        var setup = new OrthoStreamXP.Gui.PackagesViewModel(mount, preferences, _http, slot, () => Packages);
        var page = new OrthoStreamXP.Gui.PackagesViewModel(mount, preferences, _http, slot, () => Packages);
        var setupRow = new OrthoStreamXP.Gui.RegionRow(setup, eur);
        var pageRow = new OrthoStreamXP.Gui.RegionRow(page, afr);

        Task installing = setup.InstallAsync(setupRow);
        await asked.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        Assert.False(page.CanInstall(pageRow));
        await page.InstallAsync(pageRow); // refused: returns at once, nothing asked
        Assert.DoesNotContain(_server.Requests, r => r.Url.Contains("z_afr_00", StringComparison.Ordinal));

        setup.StopInstall();
        await installing.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        Assert.True(page.CanInstall(pageRow)); // the slot is free again
    }

    [Fact]
    public void A_region_installed_without_its_supplement_offers_an_update_of_the_tiles_alone()
    {
        var page = new OrthoStreamXP.Gui.PackagesViewModel(new OrthoStreamXP.Gui.MountController(), new OrthoStreamXP.Gui.WindowPreferences(),
            _http, new OrthoStreamXP.Gui.InstallSlot(), () => Packages);
        MeshRegion na = Region("na", "1", [Zip(("z_na_00/Earth nav data/+40-130/+43-124.dsf", "AO dsf"))]) with
        {
            Supplement = Supplement("na", 2, Zip(("z_na_supplement/Earth nav data/+40-130/+44-124.dsf", "our dsf"))),
        };
        var row = new OrthoStreamXP.Gui.RegionRow(page, na) { Installed = new InstalledRegion("na", "1", true, DateTime.UtcNow, Supplement: 1) };

        Assert.False(row.UpToDate);
        Assert.True(row.OnlyTilesLacking);
        Assert.Equal("Update", row.InstallLabel);
        Assert.Contains("tiles AutoOrtho lacks", row.Status, StringComparison.Ordinal);

        row.Installed = row.Installed with { Supplement = 2 };

        Assert.True(row.UpToDate);
        Assert.False(row.OnlyTilesLacking);
    }
}

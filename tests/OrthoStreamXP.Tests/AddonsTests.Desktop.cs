using OrthoStreamXP.Gui;
using OrthoStreamXP.Setup;

namespace OrthoStreamXP.Tests;

public sealed partial class AddonsTests
{
    [Fact]
    public async Task The_update_is_gone_once_the_page_installed_it()
    {
        PublishCatalog();
        Directory.CreateDirectory(Plugins);
        await Installer().InstallAsync(TrimSpeed, Plugins, Publish(TrimSpeed.Repository, "v1.0.0", PluginZip("TrimSpeedXP", "one")), NoProgress, CancellationToken.None);
        Publish(TrimSpeed.Repository, "v1.1.0", PluginZip("TrimSpeedXP", "two"));
        var page = new AddonsViewModel(_http, () => XPlane, _tree.PathOf("addons"));

        await page.CheckForNewsAsync();
        Assert.Equal("TrimSpeedXP", Assert.Single(page.Updates).Name);
        Assert.True(page.HasNews);

        await page.LoadAsync(refresh: false);
        Assert.Single(page.Updates);
        await page.InstallAsync(page.Plugins[0]);
        Assert.Empty(page.Updates);
        Assert.False(page.HasNews);
    }

    [Fact]
    public async Task Update_shows_the_release_notes_and_installs_nothing_until_confirmed()
    {
        PublishCatalog();
        Directory.CreateDirectory(Plugins);
        await Installer().InstallAsync(TrimSpeed, Plugins, Publish(TrimSpeed.Repository, "v1.0.0", PluginZip("TrimSpeedXP", "one")), NoProgress, CancellationToken.None);
        Publish(TrimSpeed.Repository, "v1.1.0", PluginZip("TrimSpeedXP", "two"), "- Fixed: the trim.");
        var page = new AddonsViewModel(_http, () => XPlane, _tree.PathOf("addons"));
        await page.LoadAsync(refresh: false);
        AddonUpdateOffer? offered = null;
        page.UpdateOffered += (_, offer) => offered = offer;

        page.Plugins[0].Install.Execute(null);

        Assert.Equal("TrimSpeedXP v1.1.0 is available", offered?.Offer.Heading);
        Assert.Equal("Fixed: the trim.", Assert.Single(offered!.Offer.Notes).Text);
        Assert.Equal("https://github.com/flysimdev/TrimSpeedXP/releases/tag/v1.1.0", offered.Offer.ReleasePage);
        Assert.Equal("v1.0.0", AddonInstaller.Installed(TrimSpeed, Plugins)?.Version);

        Assert.True(page.IsCurrentOffer(offered));
        AddonRelease previousRelease = offered.Card.Release!;
        offered.Card.Release = previousRelease with { Version = "v1.2.0" };
        Assert.False(page.IsCurrentOffer(offered));
        offered.Card.Release = previousRelease;

        await page.InstallAsync(offered.Card); // confirmed
        Assert.Equal("v1.1.0", AddonInstaller.Installed(TrimSpeed, Plugins)?.Version);
    }

    [Fact]
    public void The_update_window_says_which_version_is_there()
    {
        var release = new AddonRelease("v2", new MeshAsset("l.zip", "https://example.test/l.zip", 1));

        Assert.StartsWith("You have v1. ", UpdateOffer.ForAddon(Livery, new InstalledAddon("v1"), release).Intro, StringComparison.Ordinal);
        Assert.StartsWith("The version you have is not known", UpdateOffer.ForAddon(TrimSpeed, new InstalledAddon(null), release).Intro, StringComparison.Ordinal);
        Assert.Empty(UpdateOffer.ForAddon(TrimSpeed, new InstalledAddon("v1"), release).Notes);
    }

    [Fact]
    public async Task Looking_for_updates_offline_or_without_an_XPlane_folder_finds_none()
    {
        var offline = new AddonsViewModel(_http, () => XPlane, _tree.PathOf("addons"));
        await offline.CheckForNewsAsync();
        Assert.Empty(offline.Updates);
        Assert.Null(offline.Message); // the page was not opened: no error waits on it

        var noFolder = new AddonsViewModel(_http, () => null, _tree.PathOf("addons"));
        await noFolder.CheckForNewsAsync();
        Assert.Empty(noFolder.Updates);
    }

    [Fact]
    public async Task An_addon_added_to_the_catalog_is_new_until_the_page_is_opened()
    {
        PublishCatalog();
        var page = new AddonsViewModel(_http, () => null, _tree.PathOf("addons"));
        await page.CheckForNewsAsync();
        Assert.Empty(page.Added); // the first look: what is there already is not news

        PublishCatalog("""{ "id": "new", "kind": "plugin", "name": "NewXP", "repository": "flysimdev/NewXP", "folder": "NewXP" },""");
        File.Delete(_tree.PathOf("addons/catalog.json")); // the hour it is kept has passed
        await page.CheckForNewsAsync();
        Assert.Equal("NewXP", Assert.Single(page.Added).Name);
        Assert.True(page.HasNews);

        // Still new after a restart, until seen.
        page = new AddonsViewModel(_http, () => null, _tree.PathOf("addons"));
        await page.CheckForNewsAsync();
        Assert.Single(page.Added);
        await page.LoadAsync(refresh: false);
        Assert.Empty(page.Added);
        await page.CheckForNewsAsync();
        Assert.Empty(page.Added);
    }

    [Fact]
    public void Home_names_the_new_addons()
    {
        var open = new RelayCommand(() => { });
        Assert.Null(HomeViewModel.NewAddonsNotice([], open));
        Assert.Equal("New plugin: TrimSpeedXP", HomeViewModel.NewAddonsNotice([TrimSpeed], open)!.Title);
        Assert.Equal("New livery: Test livery", HomeViewModel.NewAddonsNotice([Livery], open)!.Title);
        Notice two = HomeViewModel.NewAddonsNotice([TrimSpeed, Livery], open)!;
        Assert.Equal("2 new add-ons", two.Title);
        Assert.Contains("TrimSpeedXP, Test livery", two.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Home_names_the_addons_with_an_update()
    {
        var open = new RelayCommand(() => { });
        Assert.Null(HomeViewModel.AddonUpdatesNotice([], open));

        Notice one = HomeViewModel.AddonUpdatesNotice([new AddonUpdate("TrimSpeedXP", "v1.0.0", "v1.1.0")], open)!;
        Assert.Equal("TrimSpeedXP v1.1.0 is available", one.Title);
        Assert.Contains("you have v1.0.0", one.Message, StringComparison.Ordinal);
        Assert.Same(open, one.Action);

        Notice two = HomeViewModel.AddonUpdatesNotice([new AddonUpdate("TrimSpeedXP", "v1.0.0", "v1.1.0"), new AddonUpdate("Blue", "v1", "v2")], open)!;
        Assert.Equal("2 add-ons have a new version", two.Title);
        Assert.Contains("TrimSpeedXP v1.1.0, Blue v2", two.Message, StringComparison.Ordinal);
    }
}

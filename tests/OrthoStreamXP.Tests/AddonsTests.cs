using System.IO.Compression;
using System.Net;
using System.Text;
using OrthoStreamXP.Gui;
using OrthoStreamXP.Setup;

namespace OrthoStreamXP.Tests;

public sealed class AddonsTests : IDisposable
{
    private readonly TempTree _tree = new();
    private readonly FakeGitHub _server = new();
    private readonly HttpClient _http;

    public AddonsTests() => _http = new HttpClient(_server);

    public void Dispose()
    {
        _http.Dispose();
        _tree.Dispose();
    }

    private string XPlane => _tree.PathOf("X-Plane 12");

    private static readonly IProgress<InstallProgress> NoProgress = new Progress<InstallProgress>();

    private static readonly Addon TrimSpeed = new("trimspeedxp", AddonKind.Plugin, "TrimSpeedXP", "Trim in one press.", "flysimdev/TrimSpeedXP",
        "TrimSpeedXP", null, null);

    private static readonly Addon Livery = new("c172-test", AddonKind.Livery, "Test livery", "A livery.", "flysimdev/C172Livery",
        "Test livery", "Laminar Research/Cessna 172 SP", null);

    private string Plugins => Path.Join(XPlane, "Resources", "plugins");
    private string Cessna => Path.Join(XPlane, "Aircraft", "Laminar Research", "Cessna 172 SP");

    private AddonInstaller Installer() => new(new AssetDownload(_http, attempts: 1), XPlane, _tree.PathOf("downloads"));

    // ---------------------------------------------------------------- the catalog

    [Fact]
    public void The_catalog_reads_plugins_and_liveries_and_places_pictures_in_its_repository()
    {
        IReadOnlyList<Addon> addons = AddonCatalog.Parse("""
            { "schema": 1, "addons": [
              { "id": "trimspeedxp", "kind": "plugin", "name": "TrimSpeedXP", "summary": "Trim in one press.",
                "repository": "flysimdev/TrimSpeedXP", "folder": "TrimSpeedXP", "picture": "images/trimspeedxp.png" },
              { "id": "c172", "kind": "livery", "name": "Blue C172", "summary": "",
                "repository": "flysimdev/C172", "folder": "Blue", "aircraft": "Laminar Research/Cessna 172 SP",
                "picture": "https://example.test/blue.png", "acf": "Cessna_172SP.acf" } ] }
            """);

        Assert.Equal(2, addons.Count);
        Assert.Equal(AddonKind.Plugin, addons[0].Kind);
        Assert.Equal(new Uri(AddonCatalog.FilesBase, "images/trimspeedxp.png"), addons[0].Picture);
        Assert.Equal("https://github.com/flysimdev/TrimSpeedXP", addons[0].ProjectPage);
        Assert.Equal(AddonKind.Livery, addons[1].Kind);
        Assert.Equal("Laminar Research/Cessna 172 SP", addons[1].Aircraft);
        Assert.Equal("Cessna_172SP.acf", addons[1].Acf);
        Assert.Null(addons[0].Acf);
    }

    [Theory]
    [InlineData("""{ "id": "a", "kind": "plugin", "name": "A", "repository": "o/r", "folder": "..\\..\\Windows" }""")]
    [InlineData("""{ "id": "a", "kind": "plugin", "name": "A", "repository": "o/r", "folder": ".." }""")]
    [InlineData("""{ "id": "a", "kind": "plugin", "name": "A", "repository": "o/r", "folder": "C:" }""")]
    [InlineData("""{ "id": "a", "kind": "livery", "name": "A", "repository": "o/r", "folder": "L" }""")]
    [InlineData("""{ "id": "a", "kind": "livery", "name": "A", "repository": "o/r", "folder": "L", "aircraft": "../../Resources" }""")]
    [InlineData("""{ "id": "a", "kind": "plugin", "name": "A", "repository": "o/r", "folder": "P", "picture": "http://example.test/a.png" }""")]
    [InlineData("""{ "id": "a", "kind": "plugin", "name": "A", "repository": "https://evil.test/x", "folder": "P" }""")]
    [InlineData("""{ "id": "a", "kind": "scenery", "name": "A", "repository": "o/r", "folder": "P" }""")]
    [InlineData("""{ "id": "a", "kind": "plugin", "name": "A", "repository": "o/r", "folder": 5 }""")]
    [InlineData("""{ "id": "a", "kind": "livery", "name": "A", "repository": "o/r", "folder": "L", "aircraft": "X", "acf": "../x.acf" }""")]
    [InlineData("""{ "id": "a", "kind": "livery", "name": "A", "repository": "o/r", "folder": "L", "aircraft": "X", "acf": "Cessna.obj" }""")]
    [InlineData("""{ "id": "a", "kind": "plugin", "name": "A", "repository": "o/r", "folder": "P", "acf": "x.acf" }""")]
    [InlineData("""17""")]
    public void An_entry_that_cannot_be_used_is_left_out(string entry)
    {
        string json = $$"""{ "schema": 1, "addons": [ {{entry}}, { "id": "ok", "kind": "plugin", "name": "OK", "repository": "o/ok", "folder": "OK" } ] }""";

        Assert.Equal(["ok"], AddonCatalog.Parse(json).Select(a => a.Id));
    }

    [Fact]
    public void A_catalog_of_another_format_or_a_repeated_id_gives_nothing_new()
    {
        Assert.Empty(AddonCatalog.Parse("""{ "schema": 2, "addons": [ { "id": "a", "kind": "plugin", "name": "A", "repository": "o/r", "folder": "A" } ] }"""));
        Assert.Single(AddonCatalog.Parse("""
            { "schema": 1, "addons": [
              { "id": "a", "kind": "plugin", "name": "A", "repository": "o/r", "folder": "A" },
              { "id": "a", "kind": "plugin", "name": "B", "repository": "o/r", "folder": "B" } ] }
            """));
    }

    [Fact]
    public async Task The_catalog_kept_stands_in_when_GitHub_does_not_answer()
    {
        string cache = _tree.PathOf("addons/catalog.json");
        _server.Files[new Uri(AddonCatalog.FilesBase, "catalog.json").ToString()] =
            Encoding.UTF8.GetBytes("""{ "schema": 1, "addons": [ { "id": "a", "kind": "plugin", "name": "A", "repository": "o/r", "folder": "A" } ] }""");
        var catalog = new AddonCatalog(_http, cache);
        Assert.Single(await catalog.LoadAsync(refresh: true, CancellationToken.None));

        _server.Files.Clear();
        Assert.Single(await catalog.LoadAsync(refresh: true, CancellationToken.None));

        File.Delete(cache);
        await Assert.ThrowsAsync<IOException>(() => catalog.LoadAsync(refresh: true, CancellationToken.None));
    }

    // ---------------------------------------------------------------- the releases

    [Fact]
    public void A_release_offers_its_tag_and_its_first_zip()
    {
        AddonRelease? release = AddonReleases.ParseLatest("""
            { "tag_name": "v1.0.1", "assets": [
              { "name": "notes.txt", "browser_download_url": "https://example.test/notes.txt", "size": 3 },
              { "name": "CockpitGridViewXP-v1.0.1.zip", "browser_download_url": "https://example.test/c.zip", "size": 3883178 } ] }
            """);

        Assert.Equal("v1.0.1", release?.Version);
        Assert.Equal("CockpitGridViewXP-v1.0.1.zip", release?.Zip.Name);
        Assert.Equal(3883178, release?.Zip.Size);
        Assert.Null(AddonReleases.ParseLatest("""{ "tag_name": "v1", "assets": [ { "name": "a.txt", "browser_download_url": "https://e.test/a", "size": 1 } ] }"""));
        Assert.Null(AddonReleases.ParseLatest("""{ "tag_name": "v1", "assets": [ { "name": "a.zip", "browser_download_url": "http://e.test/a.zip", "size": 1 } ] }"""));
    }

    [Fact]
    public async Task A_release_known_before_is_offered_when_GitHub_does_not_answer()
    {
        string cache = _tree.PathOf("addons/releases.json");
        Publish(TrimSpeed.Repository, "v1.0.0", PluginZip("TrimSpeedXP", "one"));
        var releases = new AddonReleases(_http, cache);
        Assert.Equal("v1.0.0", (await releases.LoadAsync([TrimSpeed.Repository], refresh: true, CancellationToken.None))[TrimSpeed.Repository].Version);

        _server.Files.Clear();
        _server.Status = HttpStatusCode.Forbidden; // GitHub's hourly limit
        Assert.Equal("v1.0.0", (await releases.LoadAsync([TrimSpeed.Repository], refresh: true, CancellationToken.None))[TrimSpeed.Repository].Version);
    }

    [Fact]
    public async Task A_releases_notes_come_with_it_and_are_kept()
    {
        Publish(TrimSpeed.Repository, "v1.1.0", PluginZip("TrimSpeedXP", "two"), "- Fixed: the trim.");
        var releases = new AddonReleases(_http, _tree.PathOf("addons/releases.json"));
        Assert.Equal("- Fixed: the trim.", (await releases.LoadAsync([TrimSpeed.Repository], refresh: true, CancellationToken.None))[TrimSpeed.Repository].Notes);

        _server.Files.Clear();
        Assert.Equal("- Fixed: the trim.", (await releases.LoadAsync([TrimSpeed.Repository], refresh: false, CancellationToken.None))[TrimSpeed.Repository].Notes);
    }

    [Fact]
    public async Task Releases_kept_by_a_version_that_kept_no_notes_are_asked_for_again_once()
    {
        // 2.2.1 and older: for up to an hour the update window said there were no notes.
        string file = _tree.WriteText("addons/releases.json", """
            { "flysimdev/TrimSpeedXP": { "Version": "v1.1.0", "Zip": { "Name": "t.zip", "Url": "https://example.test/t.zip", "Size": 1 } } }
            """);
        Publish(TrimSpeed.Repository, "v1.1.0", PluginZip("TrimSpeedXP", "two")); // its notes are empty
        var releases = new AddonReleases(_http, file);

        Assert.Equal("", (await releases.LoadAsync([TrimSpeed.Repository], refresh: false, CancellationToken.None))[TrimSpeed.Repository].Notes);
        Assert.Single(_server.Asked);
        await releases.LoadAsync([TrimSpeed.Repository], refresh: false, CancellationToken.None);
        Assert.Single(_server.Asked); // a release without notes is not asked for each time
    }

    [Fact]
    public async Task A_repository_without_releases_has_none()
    {
        IReadOnlyDictionary<string, AddonRelease> found =
            await new AddonReleases(_http, _tree.PathOf("releases.json")).LoadAsync(["flysimdev/Nothing"], refresh: true, CancellationToken.None);

        Assert.Empty(found);
    }

    // ---------------------------------------------------------------- the zips

    [Theory]
    [InlineData("TrimSpeedXP/64/win.xpl", "TrimSpeedXP/")]
    [InlineData("Plugin/win_x64/Plugin.xpl", "Plugin/")]
    [InlineData("Deep/Plugin/win.xpl", "Deep/Plugin/")]
    [InlineData("64/win.xpl", "")]
    [InlineData("win.xpl", "")]
    public void A_plugins_folder_is_the_one_above_its_platform_folder(string xpl, string prefix)
    {
        Assert.Equal(prefix, AddonArchive.ContentPrefix(["Guide.pdf", xpl], AddonKind.Plugin));
    }

    [Fact]
    public void A_zip_without_a_plugin_or_with_several_livery_folders_is_read_as_it_is()
    {
        Assert.Throws<InvalidDataException>(() => AddonArchive.ContentPrefix(["readme.txt", "x/y.dll"], AddonKind.Plugin));
        Assert.Equal("Blue/", AddonArchive.ContentPrefix(["Blue/objects/a.png", "Blue/icon.png", "readme.txt"], AddonKind.Livery));
        Assert.Equal("", AddonArchive.ContentPrefix(["objects/a.png", "cockpit/b.png"], AddonKind.Livery));
    }

    [Fact]
    public void An_entry_pointing_outside_the_folder_is_refused()
    {
        using var zip = new MemoryStream(Zip(("Evil/64/win.xpl", "x"), ("Evil/../../outside.txt", "x")));

        Assert.Throws<InvalidDataException>(() => AddonArchive.Unpack(zip, _tree.PathOf("staged"), AddonKind.Plugin, CancellationToken.None));
        Assert.False(File.Exists(_tree.PathOf("outside.txt")));
    }

    // ---------------------------------------------------------------- install, update, remove

    [Fact]
    public async Task A_plugin_is_installed_with_its_guide_in_its_folder()
    {
        Directory.CreateDirectory(Path.Join(XPlane, "Resources", "plugins"));
        AddonRelease release = Publish(TrimSpeed.Repository, "v1.0.0", PluginZip("TrimSpeedXP", "one"));
        AddonInstaller installer = Installer();
        Assert.Null(AddonInstaller.Installed(TrimSpeed, Plugins));

        await installer.InstallAsync(TrimSpeed, Plugins, release, NoProgress, CancellationToken.None);

        string folder = Path.Join(XPlane, "Resources", "plugins", "TrimSpeedXP");
        Assert.Equal("one", File.ReadAllText(Path.Join(folder, "64", "win.xpl")));
        Assert.True(File.Exists(Path.Join(folder, "TrimSpeedXP User Guide.pdf")));
        Assert.Equal("v1.0.0", AddonInstaller.Installed(TrimSpeed, Plugins)?.Version);
        Assert.Equal(["TrimSpeedXP"], Directory.GetDirectories(Path.Join(XPlane, "Resources", "plugins")).Select(Path.GetFileName));
        Assert.Empty(Directory.GetFiles(_tree.PathOf("downloads")));
    }

    [Fact]
    public async Task An_update_replaces_the_plugin_and_keeps_the_settings_it_made()
    {
        string folder = Path.Join(XPlane, "Resources", "plugins", "TrimSpeedXP");
        _tree.WriteText("X-Plane 12/Resources/plugins/TrimSpeedXP/win_x64/TrimSpeedXP.xpl", "old layout");
        _tree.WriteText("X-Plane 12/Resources/plugins/TrimSpeedXP/64/win.xpl", "old");
        _tree.WriteText("X-Plane 12/Resources/plugins/TrimSpeedXP/settings/C172.ini", "step=2");
        AddonInstaller installer = Installer();
        Assert.Null(AddonInstaller.Installed(TrimSpeed, Plugins)!.Version); // put there by hand

        await installer.InstallAsync(TrimSpeed, Plugins, Publish(TrimSpeed.Repository, "v1.1.0", PluginZip("TrimSpeedXP", "new")), NoProgress, CancellationToken.None);

        Assert.Equal("new", File.ReadAllText(Path.Join(folder, "64", "win.xpl")));
        Assert.Equal("step=2", File.ReadAllText(Path.Join(folder, "settings", "C172.ini")));
        Assert.False(Directory.Exists(Path.Join(folder, "win_x64")));
        Assert.Equal("v1.1.0", AddonInstaller.Installed(TrimSpeed, Plugins)?.Version);
    }

    [Fact]
    public async Task A_plugin_in_use_is_left_as_it_was()
    {
        string folder = Path.Join(XPlane, "Resources", "plugins", "TrimSpeedXP");
        _tree.WriteText("X-Plane 12/Resources/plugins/TrimSpeedXP/64/win.xpl", "old");
        AddonRelease release = Publish(TrimSpeed.Repository, "v1.1.0", PluginZip("TrimSpeedXP", "new"));

        // X-Plane holds the plugin it loaded open, without sharing its deletion.
        using (new FileStream(Path.Join(folder, "64", "win.xpl"), FileMode.Open, FileAccess.Read, FileShare.Read))
            await Assert.ThrowsAsync<InstallException>(() => Installer().InstallAsync(TrimSpeed, Plugins, release, NoProgress, CancellationToken.None));

        Assert.Equal("old", File.ReadAllText(Path.Join(folder, "64", "win.xpl")));
        Assert.Equal(["TrimSpeedXP"], Directory.GetDirectories(Path.Join(XPlane, "Resources", "plugins")).Select(Path.GetFileName));
    }

    [Fact]
    public async Task A_livery_goes_into_its_aircraft_and_needs_it()
    {
        AddonRelease release = Publish(Livery.Repository, "v2", Zip(("Blue/objects/body.png", "png"), ("Blue/icon11.png", "icon")));
        AddonInstaller installer = Installer();
        Assert.Empty(installer.Places(Livery));
        await Assert.ThrowsAsync<InstallException>(() => installer.InstallAsync(Livery, Cessna, release, NoProgress, CancellationToken.None));

        Directory.CreateDirectory(Cessna);
        Assert.Equal([Cessna], installer.Places(Livery));
        await installer.InstallAsync(Livery, Cessna, release, NoProgress, CancellationToken.None);

        string folder = Path.Join(Cessna, "liveries", "Test livery");
        Assert.Equal("png", File.ReadAllText(Path.Join(folder, "objects", "body.png")));
        Assert.Equal(folder, AddonInstaller.FolderOf(Livery, Cessna));
        Assert.Equal("v2", AddonInstaller.Installed(Livery, Cessna)?.Version);
    }

    [Fact]
    public async Task A_livery_with_an_acf_is_offered_for_each_copy_of_its_aircraft()
    {
        Addon livery = Livery with { Acf = "Cessna_172SP.acf" };
        string rep = Path.Join(XPlane, "Aircraft", "Laminar Research", "REP - Cessna 172 SP");
        _tree.WriteText("X-Plane 12/Aircraft/Laminar Research/Cessna 172 SP/Cessna_172SP.acf", "acf");
        _tree.WriteText("X-Plane 12/Aircraft/Laminar Research/REP - Cessna 172 SP/cessna_172sp.acf", "acf");
        _tree.WriteText("X-Plane 12/Aircraft/Laminar Research/Cirrus SR22/Cirrus_SR22.acf", "acf");
        _tree.WriteText("X-Plane 12/Aircraft/Laminar Research/Cessna 172 SP/liveries/Old/Cessna_172SP.acf", "too deep");
        AddonInstaller installer = Installer();

        // The catalog's own aircraft first, then the copies found by their .acf.
        Assert.Equal([Cessna, rep], installer.Places(livery));
        Assert.Equal([Cessna], installer.Places(Livery));

        await installer.InstallAsync(livery, rep, Publish(livery.Repository, "v3", Zip(("Blue/objects/body.png", "png"))), NoProgress, CancellationToken.None);

        Assert.Equal("v3", AddonInstaller.Installed(livery, rep)?.Version);
        Assert.Null(AddonInstaller.Installed(livery, Cessna));

        AddonInstaller.Remove(livery, rep);
        Assert.Null(AddonInstaller.Installed(livery, rep));
    }

    [Fact]
    public async Task Removing_an_addon_deletes_its_folder_only()
    {
        Directory.CreateDirectory(Path.Join(XPlane, "Resources", "plugins", "Other"));
        AddonInstaller installer = Installer();
        await installer.InstallAsync(TrimSpeed, Plugins, Publish(TrimSpeed.Repository, "v1.0.0", PluginZip("TrimSpeedXP", "one")), NoProgress, CancellationToken.None);

        AddonInstaller.Remove(TrimSpeed, Plugins);

        Assert.Null(AddonInstaller.Installed(TrimSpeed, Plugins));
        Assert.True(Directory.Exists(Path.Join(XPlane, "Resources", "plugins", "Other")));
    }

    // ---------------------------------------------------------------- updates waiting

    [Fact]
    public async Task A_newer_release_of_an_installed_plugin_or_livery_is_an_update()
    {
        PublishCatalog();
        Directory.CreateDirectory(Plugins);
        Directory.CreateDirectory(Cessna);
        await Installer().InstallAsync(TrimSpeed, Plugins, Publish(TrimSpeed.Repository, "v1.0.0", PluginZip("TrimSpeedXP", "one")), NoProgress, CancellationToken.None);
        await Installer().InstallAsync(Livery, Cessna, Publish(Livery.Repository, "v1", Zip(("Blue/objects/a.png", "a"))), NoProgress, CancellationToken.None);
        Assert.Empty(await Updates().FindAsync([TrimSpeed, Livery], CancellationToken.None));

        File.Delete(_tree.PathOf("addons/releases.json")); // the hour it is kept has passed
        Publish(TrimSpeed.Repository, "v1.1.0", PluginZip("TrimSpeedXP", "two"));
        Publish(Livery.Repository, "v2", Zip(("Blue/objects/a.png", "b")));

        Assert.Equal([new AddonUpdate("TrimSpeedXP", "v1.0.0", "v1.1.0"), new AddonUpdate("Test livery", "v1", "v2")],
            await Updates().FindAsync([TrimSpeed, Livery], CancellationToken.None));
    }

    [Fact]
    public async Task An_addon_not_installed_or_put_there_by_hand_has_no_update_and_GitHub_is_not_asked()
    {
        PublishCatalog();
        Publish(TrimSpeed.Repository, "v1.1.0", PluginZip("TrimSpeedXP", "two"));
        _tree.WriteText("X-Plane 12/Resources/plugins/TrimSpeedXP/64/win.xpl", "by hand: its version is unknown");

        Assert.Empty(await Updates().FindAsync([TrimSpeed, Livery], CancellationToken.None));
        Assert.DoesNotContain(_server.Asked, url => url.StartsWith("https://api.github.com/", StringComparison.Ordinal));
    }

    [Fact]
    public void A_livery_is_an_update_when_any_copy_of_its_aircraft_has_an_older_one()
    {
        var release = new AddonRelease("v2", new MeshAsset("l.zip", "https://example.test/l.zip", 1));

        Assert.Equal(new AddonUpdate("Test livery", "v1", "v2"), AddonUpdates.Of(Livery, release, [new InstalledAddon("v2"), null, new InstalledAddon("v1")]));
        Assert.Null(AddonUpdates.Of(Livery, release, [new InstalledAddon("v2"), null]));
        Assert.Null(AddonUpdates.Of(Livery, null, [new InstalledAddon("v1")]));
    }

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
    public void A_catalog_that_cannot_be_read_does_not_make_every_addon_new_later()
    {
        var seen = new SeenAddons(_tree.PathOf("addons/seen.json"));
        Assert.Empty(seen.NewIn([])); // a catalog in a newer format gives none
        Assert.Empty(seen.NewIn([TrimSpeed]));
        Assert.Equal([Livery], seen.NewIn([TrimSpeed, Livery]));
        seen.Mark([Livery]);
        Assert.Empty(seen.NewIn([TrimSpeed, Livery]));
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

    // ---------------------------------------------------------------- helpers

    private AddonUpdates Updates() => new(new AddonReleases(_http, _tree.PathOf("addons/releases.json")), Installer());

    /// <summary>The catalog on the fake GitHub: <see cref="TrimSpeed"/> and <see cref="Livery"/>.</summary>
    private void PublishCatalog(string more = "") =>
        _server.Files[new Uri(AddonCatalog.FilesBase, "catalog.json").ToString()] = Encoding.UTF8.GetBytes($$"""
            { "schema": 1, "addons": [ {{more}}
              { "id": "trimspeedxp", "kind": "plugin", "name": "TrimSpeedXP", "repository": "flysimdev/TrimSpeedXP", "folder": "TrimSpeedXP" },
              { "id": "c172-test", "kind": "livery", "name": "Test livery", "repository": "flysimdev/C172Livery", "folder": "Test livery",
                "aircraft": "Laminar Research/Cessna 172 SP" } ] }
            """);

    /// <summary>A plugin's zip as FlySimDev's releases make it: the plugin's folder and its guide beside it.</summary>
    private static byte[] PluginZip(string name, string content) => Zip(
        ($"{name}/64/win.xpl", content), ($"{name}/64/mac.xpl", content), ($"{name}/64/lin.xpl", content), ($"{name} User Guide.pdf", "%PDF"));

    private static byte[] Zip(params (string Name, string Content)[] entries)
    {
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
            foreach ((string name, string content) in entries)
            {
                using Stream entry = archive.CreateEntry(name).Open();
                entry.Write(Encoding.UTF8.GetBytes(content));
            }
        return stream.ToArray();
    }

    /// <summary>Publishes the zip as the repository's latest release on the fake GitHub.</summary>
    private AddonRelease Publish(string repository, string tag, byte[] zip, string notes = "")
    {
        string zipUrl = $"https://example.test/{repository}/{tag}.zip";
        _server.Files[zipUrl] = zip;
        _server.Files[$"https://api.github.com/repos/{repository}/releases/latest"] = Encoding.UTF8.GetBytes($$"""
            { "tag_name": "{{tag}}", "body": "{{notes}}", "assets": [ { "name": "{{repository.Split('/')[1]}}-{{tag}}.zip", "browser_download_url": "{{zipUrl}}", "size": {{zip.Length}} } ] }
            """);
        return AddonReleases.ParseLatest(Encoding.UTF8.GetString(_server.Files[$"https://api.github.com/repos/{repository}/releases/latest"]))!;
    }

    private sealed class FakeGitHub : HttpMessageHandler
    {
        public Dictionary<string, byte[]> Files { get; } = [];

        /// <summary>The answer for an address it does not have.</summary>
        public HttpStatusCode Status { get; set; } = HttpStatusCode.NotFound;

        /// <summary>The addresses asked for.</summary>
        public List<string> Asked { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Asked.Add(request.RequestUri!.ToString());
            return Task.FromResult(Files.TryGetValue(request.RequestUri.ToString(), out byte[]? data)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(data) }
                : new HttpResponseMessage(Status));
        }
    }
}

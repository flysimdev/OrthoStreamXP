using System.IO.Compression;
using System.Net;
using System.Text;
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

    // ---------------------------------------------------------------- helpers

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
    private AddonRelease Publish(string repository, string tag, byte[] zip)
    {
        string zipUrl = $"https://example.test/{repository}/{tag}.zip";
        _server.Files[zipUrl] = zip;
        _server.Files[$"https://api.github.com/repos/{repository}/releases/latest"] = Encoding.UTF8.GetBytes($$"""
            { "tag_name": "{{tag}}", "assets": [ { "name": "{{repository.Split('/')[1]}}-{{tag}}.zip", "browser_download_url": "{{zipUrl}}", "size": {{zip.Length}} } ] }
            """);
        return AddonReleases.ParseLatest(Encoding.UTF8.GetString(_server.Files[$"https://api.github.com/repos/{repository}/releases/latest"]))!;
    }

    private sealed class FakeGitHub : HttpMessageHandler
    {
        public Dictionary<string, byte[]> Files { get; } = [];

        /// <summary>The answer for an address it does not have.</summary>
        public HttpStatusCode Status { get; set; } = HttpStatusCode.NotFound;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(Files.TryGetValue(request.RequestUri!.ToString(), out byte[]? data)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(data) }
                : new HttpResponseMessage(Status));
    }
}

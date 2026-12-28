using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows.Input;
using OrthoStreamXP.Setup;

namespace OrthoStreamXP.Gui;

/// <summary>A page that wants to refresh when it is shown.</summary>
internal interface IPage
{
    void OnShown();
}

/// <summary>A sidebar entry.</summary>
internal sealed class NavItem(string title, string glyph, IPage page) : ObservableObject
{
    private bool _hasNews;

    public string Title { get; } = title;
    public string Glyph { get; } = glyph;
    public IPage Page { get; } = page;

    /// <summary>Something new waits on the page: a dot marks the entry.</summary>
    public bool HasNews
    {
        get => _hasNews;
        set
        {
            if (Set(ref _hasNews, value)) Raise(nameof(SpokenTitle));
        }
    }

    /// <summary>The title as a screen reader says it, which does not see the dot.</summary>
    public string SpokenTitle => HasNews ? $"{Title}, something new" : Title;
}

/// <summary>The window's own choices, kept in window.json in the application data folder (not in the mount settings).</summary>
internal sealed class WindowPreferences
{
    private string? _path;
    private string FilePath => _path ?? Path.Join(AppPaths.Root, "window.json");

    /// <summary>Start the mount as soon as the window opens.</summary>
    public bool AutoStart { get; set; }

    /// <summary>Download a mesh region's roads, forests and buildings (its overlays) with it.</summary>
    public bool DownloadOverlays { get; set; } = true;

    /// <summary>Light, dark, or follow the operating system.</summary>
    [JsonConverter(typeof(JsonStringEnumConverter<AppTheme>))]
    public AppTheme Theme { get; set; }

    public static WindowPreferences Load(string? path = null)
    {
        path ??= Path.Join(AppPaths.Root, "window.json");
        try
        {
            var preferences = File.Exists(path) ? JsonSerializer.Deserialize<WindowPreferences>(File.ReadAllText(path)) ?? new() : new();
            preferences._path = path;
            return preferences;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return new() { _path = path };
        }
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warning($"Could not save the window preferences: {ex.Message}");
        }
    }
}

/// <summary>The window: the sidebar pages, the first-run setup, and the actions problems offer.</summary>
internal sealed class MainViewModel : ObservableObject, IDisposable
{
    private NavItem _selected;
    private SetupViewModel? _setup;
    private readonly CancellationTokenSource _lifetime = new();
    private Task? _supplements;
    private long _lastSetupEdit;

    public MainViewModel(IFolderPicker folderPicker, bool startBackgroundWork = true, string? profileRoot = null)
    {
        FolderPicker = folderPicker;
        StartBackgroundWork = startBackgroundWork;
        ProfileRoot = profileRoot ?? AppPaths.Root;
        HistoryPath = Path.Join(ProfileRoot, "history");
        SettingsPath = Path.Join(ProfileRoot, SettingsOptions.DefaultSettingsFile);
        Mount = new MountController(SettingsPath);
        Preferences = WindowPreferences.Load(Path.Join(ProfileRoot, "window.json"));
        LogPage = new LogViewModel(startTimer: startBackgroundWork);
        Home = new HomeViewModel(this);
        Settings = new SettingsViewModel(this);
        Cache = new CacheViewModel(this);
        Packages = new PackagesViewModel(Mount, Preferences, MeshHttp, MeshInstalls, PackagesFolder, lifetime: Lifetime);
        // The Build tab sets the packages folder through the Settings page, so that page shows it and checks it as its own box does.
        BuildScenery = new BuildSceneryViewModel(Mount, () => SettingsDocument.Load(SettingsPath).Get("xplane"), PackagesFolder,
            folder => Settings.PackagesFolder = folder, new SceneryBuildPreferencesStore(Path.Join(ProfileRoot, "scenery-build.json")), FolderPicker);
        PackagesPage = new PackagesPageViewModel(Packages, BuildScenery);
        Scenery = new SceneryViewModel(Mount, () => SettingsDocument.Load(SettingsPath).Get("xplane"));
        Airports = new AirportsViewModel(Mount, () => SettingsDocument.Load(SettingsPath).Get("xplane"));
        About = new AboutViewModel(settingsPath: SettingsPath);
        Addons = new AddonsViewModel(MeshHttp, () => SettingsDocument.Load(SettingsPath).Get("xplane"), Path.Join(ProfileRoot, "addons"), Lifetime);
        Navigation =
        [
            new NavItem("Home", Icons.Home, Home),
            new NavItem("Settings", Icons.Settings, Settings),
            new NavItem("Cache", Icons.HardDrive, Cache),
            new NavItem("Packages", Icons.Download, PackagesPage),
            new NavItem("X-Plane Custom Scenery", Icons.MapLayers, Scenery),
            new NavItem("Airports", Icons.Airplane, Airports),
            new NavItem("Add-ons", Icons.Puzzle, Addons),
            new NavItem("Log", Icons.ReportDocument, LogPage),
            new NavItem("About", Icons.Info, About),
        ];
        _selected = Navigation[0];
        NavItem addons = Navigation.First(n => n.Page == Addons);
        Addons.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is not (nameof(AddonsViewModel.Updates) or nameof(AddonsViewModel.Added))) return;
            addons.HasNews = Addons.HasNews;
            Home.ShowAddonNews();
        };
        HandleProblem = new RelayCommand<ProblemAction>(Handle);
        Donate = new RelayCommand(() => Shell.Open(AboutViewModel.DonationPage));
        ChangeTheme = new RelayCommand(() => Theme = Theme.Next(AppThemeExtensions.SystemUsesLight));
        Mount.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MountController.State)) Raise(nameof(SidebarStatus));
        };
    }

    public bool StartBackgroundWork { get; }
    public CancellationToken Lifetime => _lifetime.Token;
    public IFolderPicker FolderPicker { get; }
    public MountController Mount { get; }
    public string ProfileRoot { get; }
    public string SettingsPath { get; }
    public string HistoryPath { get; }
    public WindowPreferences Preferences { get; }
    public HomeViewModel Home { get; }
    public SettingsViewModel Settings { get; }
    public CacheViewModel Cache { get; }
    /// <summary>The regions of the mesh to download into the scenery packages folder.</summary>
    public PackagesViewModel Packages { get; }
    /// <summary>The client mesh downloads share, the setup's and the Packages page's.</summary>
    public HttpClient MeshHttp { get; } = PackagesViewModel.CreateHttpClient();
    /// <summary>One region install or delete at a time, from the Packages page or the setup.</summary>
    public bool HasActiveMutation => MeshInstalls.Busy || Addons.HasActiveMutation || Cache.Items.Any(item => item.Deleting) || Airports.IsChanging;

    public InstallSlot MeshInstalls { get; } = new(RelayCommand.Refresh);
    /// <summary>Photo-terrain packages made from X-Plane's own Global Scenery, for the tiles picked on a map: the Packages page's Build tab.</summary>
    public BuildSceneryViewModel BuildScenery { get; }
    /// <summary>The Packages page: its Download and Build tabs.</summary>
    public PackagesPageViewModel PackagesPage { get; }
    /// <summary>X-Plane's scenery_packs.ini, to switch packages on or off.</summary>
    public SceneryViewModel Scenery { get; }
    /// <summary>Flattens the terrain under an airport, one at a time, and undoes it.</summary>
    public AirportsViewModel Airports { get; }
    /// <summary>FlySimDev's plugins and liveries, to install into X-Plane.</summary>
    public AddonsViewModel Addons { get; }
    public LogViewModel LogPage { get; }
    public AboutViewModel About { get; }
    public IReadOnlyList<NavItem> Navigation { get; }

    public NavItem SelectedNav
    {
        get => _selected;
        set
        {
            if (value is null || !Set(ref _selected, value)) return;
            Raise(nameof(CurrentPage));
            value.Page.OnShown();
        }
    }

    public IPage CurrentPage => _selected.Page;

    /// <summary>The first-run setup, shown instead of the pages while it is open.</summary>
    public SetupViewModel? Setup
    {
        get => _setup;
        private set
        {
            Set(ref _setup, value);
            Raise(nameof(InSetup));
        }
    }

    public bool InSetup => Setup is not null;

    /// <summary>"Running" or "Stopped", under the sidebar.</summary>
    public string SidebarStatus => Mount.State switch
    {
        MountState.Running => "Running",
        MountState.Starting => "Starting…",
        MountState.Stopping => "Stopping…",
        _ => "Stopped",
    };

    public ICommand HandleProblem { get; }

    /// <summary>Opens the donation page, from the sidebar.</summary>
    public ICommand Donate { get; }

    /// <summary>The sidebar's theme button: Follow the system, then pin the other theme, then pin the system's current theme.</summary>
    public ICommand ChangeTheme { get; }

    /// <summary>The current theme, applied immediately and saved for the next start.</summary>
    public ThemeChoice Theme
    {
        get => ThemeChoice.Of(Preferences.Theme);
        private set
        {
            if (value.Theme == Preferences.Theme) return;
            Preferences.Theme = value.Theme;
            Preferences.Save();
            value.Theme.Apply();
            Raise();
        }
    }

    public void Show(IPage page) => SelectedNav = Navigation.First(n => n.Page == page);

    /// <summary>
    /// Called when the window has opened: setup on the first run, otherwise the auto-start, with the tiles AutoOrtho lacks
    /// added meanwhile to the regions installed without them (they only add files, so the streaming need not wait).
    /// </summary>
    public async Task OnOpenedAsync()
    {
        if (NeedsSetup())
        {
            RunSetup();
            return;
        }
        _supplements = AddLackingTilesAsync();
        if (Preferences.AutoStart) await Mount.StartAsync().ConfigureAwait(true);
    }

    private string? PackagesFolder() => SettingsDocument.Load(SettingsPath).Get("base-packages");

    /// <summary>The tiles AutoOrtho lacks, added to the installed regions without them; Home shows it while it runs.</summary>
    private async Task AddLackingTilesAsync()
    {
        var progress = new Progress<InstallProgress>(Home.ShowTilesProgress);
        IReadOnlyList<string> added = [];
        try
        {
            var updater = new SupplementUpdater(MeshHttp, PackagesViewModel.Supplements(MeshHttp), MeshInstalls, PackagesFolder);
            added = await updater.RunAsync(progress, Lifetime).ConfigureAwait(true);
        }
        catch (OperationCanceledException) when (Lifetime.IsCancellationRequested) { }
        catch (Exception ex)
        {
            // Runs unawaited as the window opens: nothing that goes wrong may vanish, or stop the window.
            Log.Error("The tiles AutoOrtho lacks could not be added; they are added at the next start", ex);
        }
        finally
        {
            Home.ShowTilesAdded(added);
            Packages.FolderChanged();
        }
    }

    /// <summary>No settings file yet, or one without the folders a mount needs.</summary>
    public bool NeedsSetup()
    {
        SettingsDocument settings = SettingsDocument.Load(SettingsPath);
        return settings.Get("cache") is null
               || (settings.Get("base-packages") ?? settings.Get("source")) is null
               || (settings.Get("xplane") ?? settings.Get("mountpoint")) is null;
    }

    public void RunSetup() => Setup = new SetupViewModel(this);

    public void SaveBuildChoices()
    {
        BuildSceneryViewModel? setup = Setup?.Builder;
        if (setup is not null && setup.LastEdit > BuildScenery.LastEdit) setup.SaveChoices();
        else if (BuildScenery.LastEdit > _lastSetupEdit) BuildScenery.SaveChoices();
    }

    public void CloseSetup()
    {
        SaveBuildChoices();
        if (Setup is { } setup)
        {
            _lastSetupEdit = Math.Max(_lastSetupEdit, setup.Builder.LastEdit);
            setup.Builder.Detach();
        }
        Setup = null;
        RelayCommand.Refresh();
    }

    /// <summary>The setup saved the settings: show them, and start when asked to.</summary>
    public async Task FinishSetupAsync(bool startNow)
    {
        CloseSetup();
        Settings.Reload();
        SelectedNav = Navigation[0];
        Home.OnShown();
        if (startNow) await Mount.StartAsync().ConfigureAwait(true);
    }

    public async Task StopBackgroundWorkAsync()
    {
        await _lifetime.CancelAsync().ConfigureAwait(true);
        Home.StopBackgroundWork();
        Settings.StopBackgroundWork();
        Cache.Map.StopBackgroundWork();
        Addons.StopBackgroundWork();
        Packages.StopInstall();
        LogPage.Dispose();
        if (_supplements is { } supplements) await supplements.ConfigureAwait(true);
        await UiWork.JoinAsync().ConfigureAwait(true);
    }

    public void Dispose()
    {
        MeshHttp.Dispose();
        _lifetime.Dispose();
        Mount.Dispose();
    }

    private void Handle(ProblemAction action)
    {
        switch (action)
        {
            case ProblemAction.OpenSettings:
                Show(Settings);
                break;
            case ProblemAction.RunSetup:
                RunSetup();
                break;
            case ProblemAction.DownloadDriver:
                Shell.Open(DesktopDriver.Probe().DownloadUri.AbsoluteUri);
                break;
            case ProblemAction.OpenCustomScenery:
                if (SettingsDocument.Load(SettingsPath).Get("xplane") is { } xplane)
                    Shell.Open(Path.Join(xplane, "Custom Scenery"));
                break;
        }
    }
}

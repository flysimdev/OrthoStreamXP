using System.Collections.ObjectModel;
using System.Windows.Input;
using OrthoStreamXP.Setup;

namespace OrthoStreamXP.Gui;

/// <summary>A folder offered as a choice card in the setup.</summary>
internal sealed class FolderOption(string path, string description, Action<FolderOption> choose) : ObservableObject
{
    private bool _isSelected;

    public string Path { get; } = path;
    public string Description { get; } = description;

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (Set(ref _isSelected, value) && value) choose(this);
        }
    }

    public void Show(bool selected)
    {
        _isSelected = selected;
        Raise(nameof(IsSelected));
    }
}

/// <summary>
/// The first-run setup: checks the filesystem driver, finds X-Plane, asks for the folder of the person's own scenery packages,
/// and lets them pick a cache folder and a quality; then writes orthostreamxp.ini.
/// </summary>
internal sealed class SetupViewModel : ObservableObject
{
    public static readonly string[] StepTitles = ["Welcome", "X-Plane", "Scenery", "Cache", "Quality", "Ready"];

    private readonly MainViewModel _main;
    private int _step;
    private DesktopDriver _driver;
    private string? _xplane, _packages;
    private string _cache;
    /// <summary>The cache folder came from the settings or the person: it no longer follows the packages folder.</summary>
    private bool _cacheChosen;
    private QualityPreset _preset = PresetMemory.Recommended.Preset;
    private bool _startNow;
    private string? _error;
    /// <summary>Downloads at once the connection test suggested in this setup, saved when it finishes.</summary>
    private int? _testedWorkers;

    public SetupViewModel(MainViewModel main, Func<DesktopDriver>? probeDriver = null)
    {
        _main = main;
        SettingsDocument existing = SettingsDocument.Load(_main.SettingsPath);
        probeDriver ??= () => DesktopDriver.Probe();
        _driver = probeDriver();
        // Before the folders are chosen below: each choice tells it where packages would be built. "Stream from here" and a
        // build that made tiles both make that folder this setup's packages folder.
        Builder = new BuildSceneryViewModel(_main.Mount, () => _xplane, () => BuildFolder, UsePackagesFolder,
            new SceneryBuildPreferencesStore(Path.Join(_main.ProfileRoot, "scenery-build.json")), _main.FolderPicker, () => ReferenceEquals(_main.Setup, this));
        Builder.TilesBuilt += (_, folder) => UsePackagesFolder(folder);

        XPlaneOptions = [.. SystemCheck.FindXPlaneFolders().Select(f => new FolderOption(f, "X-Plane found here", ChooseXPlane))];
        // Which packages to use is the person's own choice: nothing is searched for, only the folder chosen before is offered.
        PackageOptions = [];
        // Each card keeps its own resolution, and Dynamic's its base, until the setup finishes and writes them all;
        // a base changed while Dynamic is chosen chooses Dynamic from it.
        Presets = [.. QualityPreset.Choices.Select(p => new PresetOption(p, preset => Preset = preset, (_, _) => Raise(nameof(Summary)),
            dynamic => { if (Preset.IsDynamic) Preset = dynamic; }))];
        QualityPreset dynamic = QualityPreset.DynamicIn(existing);
        foreach (PresetOption option in Presets)
        {
            option.ShowBase(dynamic);
            option.ShowResolution(option.Preset.ResolutionIn(existing));
        }
        // Re-running the setup starts from the current settings; a first setup suggests the cache beside the packages.
        _cacheChosen = existing.Get("cache") is not null;
        _cache = existing.Get("cache") ?? SystemCheck.SuggestedCacheFolder(null);
        Select(XPlaneOptions, existing.Get("xplane") ?? XPlaneOptions.FirstOrDefault()?.Path, ChooseXPlane, "X-Plane found here");
        Select(PackageOptions, existing.Get("base-packages"), ChoosePackages, null);
        PresetMemory.Load(existing.Get("cache"));
        foreach (PresetOption option in Presets) option.RefreshMemory();
        // A first setup starts at the recommendation, resolution and all; a rerun at what the settings have.
        if (existing.GetInt("level-change") is { } level)
            Preset = QualityPreset.Current(level, existing.GetBool(QualityPreset.DynamicQualityKey) == true) ?? PresetMemory.Recommended.Preset;
        else
            ChooseRecommended();
        IsRerun = existing.Get("cache") is not null;
        ConnectionTest = new ConnectionTestViewModel(
            () => existing.Get("texture-provider") ?? "bing,esri",
            () => _main.Mount.State == MountState.Stopped,
            result =>
            {
                if (result.Suggested > 0) _testedWorkers = result.Suggested;
                // The recommendation follows the measured speed, and is chosen for the person (they may pick another).
                PresetMemory.Load(_cache);
                foreach (PresetOption option in Presets) option.RefreshMemory();
                ChooseRecommended();
            });

        Back = new RelayCommand(() => Step--, () => Step > 0 && Builder.IsIdle);
        Next = new RelayCommand(() => Step++, () => Step < StepTitles.Length - 1 && CanLeave(Step));
        Finish = new AsyncRelayCommand(_ => FinishAsync(), () => Step == StepTitles.Length - 1 && Builder.IsIdle);
        Cancel = new AsyncRelayCommand(async _ =>
        {
            await Builder.StopAndJoinAsync().ConfigureAwait(true);
            if (ReferenceEquals(_main.Setup, this)) _main.CloseSetup();
        }, lifetime: main.Lifetime);
        CheckDriver = new RelayCommand(() =>
        {
            _driver = probeDriver();
            Raise(nameof(DriverOk));
            Raise(nameof(DriverText));
            Raise(nameof(DriverName));
            Raise(nameof(GetDriverText));
            RelayCommand.Refresh();
        });
        GetDriver = new RelayCommand(() => Shell.Open(_driver.DownloadUri.AbsoluteUri));
        bool CanBrowse() => ReferenceEquals(_main.Setup, this) && _main.Mount.IsStopped && Builder.IsIdle;
        BrowseXPlane = FolderPicker.Command(main.FolderPicker, "Choose the folder X-Plane is installed in",
            () => _xplane, folder => Select(XPlaneOptions, folder, ChooseXPlane,
                SystemCheck.IsXPlaneFolder(folder) ? "Chosen by you" : "Not an X-Plane folder"), CanBrowse, () => Step, main.Lifetime);
        BrowsePackages = FolderPicker.Command(main.FolderPicker, "Choose the folder that holds your scenery packages",
            () => _packages, folder => Select(PackageOptions, folder, ChoosePackages, null), CanBrowse, () => (Step, _xplane), main.Lifetime);
        BrowseCache = FolderPicker.Command(main.FolderPicker, "Choose a folder for the cache",
            () => CacheFolder, folder => CacheFolder = folder, CanBrowse, () => (Step, _packages), main.Lifetime);
        ShowBuilder = new RelayCommand(() =>
        {
            BuilderShown = true;
            RelayCommand.Refresh();
            Builder.OnShown();
        }, () => !BuilderShown);
    }

    /// <summary>
    /// Photo-scenery packages built from X-Plane's own Global Scenery (the Packages page's Build tab), for someone without
    /// scenery packages: built into the folder chosen, or a suggested one.
    /// </summary>
    public BuildSceneryViewModel Builder { get; }

    public ICommand ShowBuilder { get; }

    public bool BuilderShown
    {
        get => _builderShown;
        private set => Set(ref _builderShown, value);
    }

    private bool _builderShown;

    /// <summary>The packages folder chosen, when it can hold packages; otherwise the one the setup suggests.</summary>
    private string BuildFolder =>
        _packages is not null && XPlaneOk && !SystemCheck.IsInCustomScenery(_packages, _xplane) ? _packages : SystemCheck.SuggestedPackagesFolder();

    /// <summary>Packages were built in a folder: it becomes the packages folder, its card telling the packages now in it.</summary>
    private void UsePackagesFolder(string folder)
    {
        FolderOption? old = PackageOptions.FirstOrDefault(o => string.Equals(o.Path, folder, StringComparison.OrdinalIgnoreCase));
        if (old is not null) PackageOptions.Remove(old);
        Select(PackageOptions, folder, ChoosePackages, null);
    }

    public ObservableCollection<FolderOption> XPlaneOptions { get; }
    public ObservableCollection<FolderOption> PackageOptions { get; }
    public IReadOnlyList<PresetOption> Presets { get; }
    /// <summary>The connection test above the presets: the recommendation follows its speed.</summary>
    public ConnectionTestViewModel ConnectionTest { get; }
    public ICommand Back { get; }
    public ICommand Next { get; }
    public ICommand Finish { get; }
    public ICommand Cancel { get; }
    public ICommand CheckDriver { get; }
    public ICommand GetDriver { get; }
    public ICommand BrowseXPlane { get; }
    public ICommand BrowsePackages { get; }
    public ICommand BrowseCache { get; }

    /// <summary>Settings exist already: the setup can be closed without finishing.</summary>
    public bool IsRerun { get; }

    public int Step
    {
        get => _step;
        set
        {
            if (!Set(ref _step, Math.Clamp(value, 0, StepTitles.Length - 1))) return;
            Raise(nameof(IsLastStep));
            Raise(nameof(Steps));
            RelayCommand.Refresh();
        }
    }

    public bool IsLastStep => Step == StepTitles.Length - 1;

    /// <summary>The step indicator: each step's number, title and whether it is done, current or still to come.</summary>
    public IReadOnlyList<SetupStep> Steps => [.. StepTitles.Select((title, i) => new SetupStep(i + 1, title, i < Step, i == Step))];

    public bool DriverOk => _driver.Available;
    public string DriverName => _driver.DisplayName;
    public string GetDriverText => _driver.DownloadLabel;
    public string DriverText => _driver.Remediation;

    public bool XPlaneOk => SystemCheck.IsXPlaneFolder(_xplane);

    public string XPlaneHint
    {
        get
        {
            string program = OperatingSystem.IsMacOS() ? "X-Plane.app" : "X-Plane.exe";
            if (XPlaneOk) return "OrthoStreamXP shows your scenery packages in this X-Plane's Custom Scenery folder.";
            string choose = $"Choose the installation folder containing {program} and Custom Scenery.";
            return XPlaneOptions.Count == 0 && _xplane is null
                ? $"X-Plane was not found automatically. {choose}"
                : $"That folder is missing {program} or Custom Scenery. {choose}";
        }
    }

    public static string PackageFolderExample
    {
        get
        {
            string example = OperatingSystem.IsMacOS() ? "/Users/alex/OrthoPackages" : @"D:\OrthoPackages";
            return $"Choose the folder that holds your packages, such as {example}, with the packages Europe and Asia in it. Have none yet? Build your own below.";
        }
    }

    public bool PackagesOk => XPlaneOk && !SystemCheck.IsInCustomScenery(_packages, _xplane) && SystemCheck.PackagesIn(_packages).Count > 0;

    /// <summary>A folder was chosen and it has no packages (shown in red; before a choice the hint is just a hint).</summary>
    public bool PackagesWrong => _packages is not null && !PackagesOk;

    public string PackagesHint
    {
        get
        {
            if (_packages is null)
                return PackageOptions.Count == 0
                    ? "Choose the folder that holds your scenery packages."
                    : "Choose where your scenery packages are.";
            if (!XPlaneOk) return SystemCheck.XPlaneFirstExplanation;
            if (SystemCheck.IsInCustomScenery(_packages, _xplane)) return SystemCheck.InCustomSceneryExplanation;
            IReadOnlyList<string> found = SystemCheck.PackagesIn(_packages);
            if (found.Count == 0)
                return "That folder has no scenery packages: none of its folders has an Earth nav data folder. " +
                       "Choose the folder that holds your packages, not a package itself. No packages yet? Build your own below.";
            IReadOnlyList<string> taken = SystemCheck.TakenInCustomScenery(_xplane, found);
            return taken.Count == 0
                ? "OrthoStreamXP adds photos to these packages while it runs. They stay unchanged on disk."
                : $"X-Plane's Custom Scenery already has {string.Join(", ", taken)}. Close any other program that shows these packages to X-Plane before you start OrthoStreamXP.";
        }
    }

    public QualityPreset Preset
    {
        get => _preset;
        private set
        {
            _preset = value;
            foreach (PresetOption option in Presets) option.Show(option.Preset == value);
            Raise();
            Raise(nameof(Summary));
        }
    }

    /// <summary>The chosen preset's card.</summary>
    private PresetOption Chosen => Presets.First(o => o.Preset == Preset);

    /// <summary>Chooses the recommended preset at the recommended resolution (the person may pick another).</summary>
    private void ChooseRecommended()
    {
        Preset = PresetMemory.Recommended.Preset;
        Chosen.Resolution = PresetMemory.Recommended.Resolution;
    }

    /// <summary>The cache folder; set from the window (typed or browsed), it is the person's choice from then on.</summary>
    public string CacheFolder
    {
        get => _cache;
        set
        {
            _cacheChosen = true;
            SetCache(value);
        }
    }

    private void SetCache(string value)
    {
        if (!Set(ref _cache, value.Trim(), nameof(CacheFolder))) return;
        Raise(nameof(CacheOk));
        Raise(nameof(CacheWrong));
        Raise(nameof(CacheHint));
        Raise(nameof(Summary));
        RelayCommand.Refresh();
    }

    /// <summary>The cache folder is a full path (it is created when the setup finishes).</summary>
    public bool CacheOk => CacheFolder.Length > 0 && Path.IsPathFullyQualified(CacheFolder);

    /// <summary>Something was typed that is not a full path (shown in red).</summary>
    public bool CacheWrong => CacheFolder.Length > 0 && !CacheOk;

    public string CacheHint
    {
        get
        {
            if (!CacheOk)
                return CacheWrong
                    ? $"Type a full path, such as {CacheExample}, or press Browse."
                    : "Choose a folder on a drive with plenty of free space.";
            return SystemCheck.FreeBytes(CacheFolder) is { } free
                ? $"{CacheInventory.FormatBytes(free)} free on this drive. Each new area you fly takes up to about 8 GB; a fast SSD is best."
                : "Choose a folder on a drive with plenty of free space.";
        }
    }

    private static string CacheExample => OperatingSystem.IsMacOS() ? "/Users/alex/OrthoStreamXP/Cache" : @"D:\OrthoStreamXP\Cache";

    public bool StartNow
    {
        get => _startNow;
        set => Set(ref _startNow, value);
    }

    public string Summary =>
        $"X-Plane: {_xplane}\nScenery packages: {string.Join(", ", SystemCheck.PackagesIn(_packages))} in {_packages}\n" +
        $"Quality: {Preset.Title}{(Chosen.Resolution.IsFull ? "" : $" at {Chosen.Resolution.Label} resolution")}\nCache: {CacheFolder}";

    public string? Error
    {
        get => _error;
        private set => Set(ref _error, value);
    }

    private bool CanLeave(int step) => Builder.IsIdle && (step switch
    {
        0 => DriverOk,
        1 => XPlaneOk,
        2 => PackagesOk,
        3 => CacheOk,
        _ => true,
    });

    private void ChooseXPlane(FolderOption option)
    {
        _xplane = option.Path;
        foreach (FolderOption other in XPlaneOptions) other.Show(other == option);
        Raise(nameof(XPlaneOk));
        Raise(nameof(XPlaneHint));
        Raise(nameof(PackagesOk));
        Raise(nameof(PackagesWrong));
        Raise(nameof(PackagesHint));
        Raise(nameof(Summary));
        if (BuilderShown) Builder.OnShown();
        RelayCommand.Refresh();
    }

    private void ChoosePackages(FolderOption option)
    {
        _packages = option.Path;
        if (!_cacheChosen) SetCache(SystemCheck.SuggestedCacheFolder(_packages));
        foreach (FolderOption other in PackageOptions) other.Show(other == option);
        Raise(nameof(PackagesOk));
        Raise(nameof(PackagesWrong));
        Raise(nameof(PackagesHint));
        Raise(nameof(Summary));
        if (BuilderShown) Builder.OnShown();
        RelayCommand.Refresh();
    }

    /// <summary>Selects a folder, adding it to the choices when it is not one of them.</summary>
    private static void Select(ObservableCollection<FolderOption> options, string? path, Action<FolderOption> choose, string? description)
    {
        if (path is null) return;
        FolderOption? option = options.FirstOrDefault(o => string.Equals(o.Path, path, StringComparison.OrdinalIgnoreCase));
        if (option is null)
        {
            option = new FolderOption(path, description ?? Describe(path), choose);
            options.Add(option);
        }
        choose(option);
    }

    private static string Describe(string folder)
    {
        IReadOnlyList<string> found = SystemCheck.PackagesIn(folder);
        return found.Count == 0 ? "No scenery packages in this folder" : string.Join(", ", found);
    }

    private async Task FinishAsync()
    {
        try
        {
            string path = _main.SettingsPath;
            SettingsDocument settings;
            if (File.Exists(path))
            {
                // Keep everything else the person has set; change only what the setup asked about.
                settings = SettingsDocument.Load(path);
                settings.Set("xplane", _xplane);
                settings.Set("base-packages", _packages);
                settings.Set("source", null);
                settings.Set("mountpoint", null);
                settings.Set("cache", CacheFolder);
                Tuning.TunedSettings.ChoosePreset(settings, Preset, Tuning.TunedStore.Load(path));
                if (settings.Get("texture-provider") is null) settings.Set("texture-provider", "bing,esri");
                if (settings.Get("track-aircraft") is null) settings.Set("track-aircraft", "true");
                if (settings.Get("download-workers") is null) settings.Set("download-workers", "128");
            }
            else
            {
                settings = SettingsDocument.CreateNew(path, _xplane!, _packages!, CacheFolder, Preset);
            }
            foreach (PresetOption option in Presets)
            {
                settings.Set(option.Preset.ResolutionKey, option.Resolution.Value);
                if (option.Base is { } near) settings.Set(QualityPreset.DynamicBaseKey, near.Name.ToLowerInvariant());
            }
            if (_testedWorkers is { } workers) settings.Set("download-workers", workers);
            Directory.CreateDirectory(CacheFolder);
            settings.Save();
            Log.Info($"Setup saved the settings to {path}");
            await _main.FinishSetupAsync(StartNow).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Error = $"The settings could not be saved: {ex.Message}";
        }
    }
}

/// <summary>One step in the setup's step indicator.</summary>
internal sealed record SetupStep(int Number, string Title, bool Done, bool Current);

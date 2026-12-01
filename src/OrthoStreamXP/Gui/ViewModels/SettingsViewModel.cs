using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Input;
using OrthoStreamXP.Setup;
using OrthoStreamXP.Textures;
using OrthoStreamXP.Tuning;

namespace OrthoStreamXP.Gui;

/// <summary>The Settings page: everything in orthostreamxp.ini, in plain words, saved as soon as it changes.</summary>
internal sealed class SettingsViewModel : ObservableObject, IPage
{
    private static readonly IReadOnlyList<Choice> BuiltInProviders =
    [
        new Choice("Bing, then Esri where Bing has no picture (recommended)", "bing,esri"),
        new Choice("Esri (ArcGIS), then Bing where Esri has no picture", "esri,bing"),
        new Choice("Bing only", "bing"),
        new Choice("Geoportal in Poland (national orthophoto), Bing and Esri elsewhere", "geoportal,bing,esri"),
    ];

    private readonly MainViewModel _main;
    private SettingsDocument _document = SettingsDocument.Load(SettingsDocument.DefaultPath);
    private DateTime _loadedWrite;
    private bool _loading;
    private string _xplane = "", _packages = "", _cache = "";
    private string? _saveError;
    private string _toastText = "";
    private bool _showToast;
    private readonly System.Windows.Threading.DispatcherTimer _toastTimer = new();
    private string? _customLevelNote;
    private bool _confirmingReset;

    private IReadOnlyList<Choice> _providers = BuiltInProviders;
    private bool _isAddingSource;
    private string _newSourceName = "";
    private string _newSourceUrl = "";
    private string? _newSourceError;

    public SettingsViewModel(MainViewModel main)
    {
        _main = main;
        Presets = [.. QualityPreset.Choices.Select(p => new PresetOption(p, ChoosePreset, SaveResolution, ChooseDynamicBase))];

        BeginAddSource = new RelayCommand(() =>
        {
            NewSourceName = $"Custom Source {CustomSources.Count + 1}";
            NewSourceUrl = "";
            NewSourceError = null;
            IsAddingSource = true;
        }, () => CanEdit && !IsAddingSource);
        CancelAddSource = new RelayCommand(() =>
        {
            IsAddingSource = false;
            NewSourceError = null;
        });
        ConfirmAddSource = new RelayCommand(AddCustomSource);
        OpenHybridMap = new RelayCommand(() => _main.Show(_main.HybridMap));

        BrowseXPlane = new RelayCommand(() =>
        {
            if (Shell.PickFolder("Choose the X-Plane folder", XPlaneFolder) is { } folder) XPlaneFolder = folder;
        });
        BrowsePackages = new RelayCommand(() =>
        {
            if (Shell.PickFolder("Choose the folder that holds your scenery packages", PackagesFolder) is { } folder) PackagesFolder = folder;
        });
        BrowseCache = new RelayCommand(() =>
        {
            if (Shell.PickFolder("Choose the cache folder", CacheFolder) is { } folder) CacheFolder = folder;
        });
        OpenFile = new RelayCommand(() => Shell.Reveal(_document.Path));
        RunSetup = new RelayCommand(_main.RunSetup, () => CanEdit);
        _toastTimer.Tick += (_, _) =>
        {
            _toastTimer.Stop();
            ShowToast = false;
        };
        AskReset = new RelayCommand(() => ConfirmingReset = true, () => CanReset);
        CancelReset = new RelayCommand(() => ConfirmingReset = false);
        Reset = new RelayCommand(ResetToDefaults);
        StopStreaming = new RelayCommand(() => _ = _main.Mount.StopAsync(), () => _main.Mount.IsRunning);

        Other =
        [
            Field("scenery-packs", "Keep the photo scenery below airports and overlays",
                "Moves the packages to the end of X-Plane's scenery_packs.ini at every start. Leave it on unless you order the list yourself.", FieldKind.Toggle, on: "on", off: "off"),
            Field("xplane-address", "X-Plane address", "Only needed when X-Plane runs on another PC.", FieldKind.Text, placeholder: "127.0.0.1:49000"),
            Field("xplane-arguments", "X-Plane start options",
                "Added when OrthoStreamXP starts X-Plane (Start and fly), such as --allow_reshade. Takes effect the next time X-Plane is started.",
                FieldKind.Text, placeholder: "--allow_reshade"),
        ];
        ConnectionTest = new ConnectionTestViewModel(
            () => _document.Get("texture-provider") ?? "bing,esri",
            () => _main.Mount.State == MountState.Stopped,
            _ =>
            {
                PresetMemory.Load(_document.Get("cache"));
                foreach (PresetOption option in Presets) option.RefreshMemory();
            },
            workers => DownloadWorkers = workers,
            () => (int)DownloadWorkers,
            () => CustomMapSources.ToLookup(CustomSources.Select(s => s.Source)));
        _main.Mount.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(MountController.State)) return;
            RefreshStatus();
            ConnectionTest.Refresh();
        };
        ColourPreview = new ColourPreviewViewModel(() => _document.Get("cache"), () => ColourSettings);
        Reload();
    }

    public ConnectionTestViewModel ConnectionTest { get; }
    public ColourPreviewViewModel ColourPreview { get; }

    private ColourAdjustments ColourSettings => new(
        new Scenery.SeasonOptions(SeasonsOn, SeasonStrength / 100, SeasonModel.Names.GetValueOrDefault(Season?.Value ?? "auto", SeasonChoice.Auto)), Exposure);

    public IReadOnlyList<PresetOption> Presets { get; }

    public IReadOnlyList<Choice> Providers
    {
        get => _providers;
        private set => Set(ref _providers, value);
    }

    public ObservableCollection<CustomSourceRow> CustomSources { get; } = [];

    public ICommand BeginAddSource { get; }
    public ICommand CancelAddSource { get; }
    public ICommand ConfirmAddSource { get; }
    public ICommand OpenHybridMap { get; }

    public bool IsAddingSource
    {
        get => _isAddingSource;
        set
        {
            if (Set(ref _isAddingSource, value)) RelayCommand.Refresh();
        }
    }

    public string NewSourceName
    {
        get => _newSourceName;
        set => Set(ref _newSourceName, value);
    }

    public string NewSourceUrl
    {
        get => _newSourceUrl;
        set => Set(ref _newSourceUrl, value);
    }

    public string? NewSourceError
    {
        get => _newSourceError;
        private set => Set(ref _newSourceError, value);
    }

    public IReadOnlyList<SettingField> Other { get; }
    public ICommand BrowseXPlane { get; }
    public ICommand BrowsePackages { get; }
    public ICommand BrowseCache { get; }
    public ICommand OpenFile { get; }
    public ICommand RunSetup { get; }
    public ICommand StopStreaming { get; }
    public ICommand AskReset { get; }
    public ICommand CancelReset { get; }
    public ICommand Reset { get; }

    public string FilePath => _document.Path;

    public const int FoldersTab = 1;
    public const int PicturesTab = 2;
    public const int ColoursTab = 3;

    public int Tab
    {
        get => _tab;
        set
        {
            if (Set(ref _tab, value) && value == ColoursTab) ColourPreview.Show();
        }
    }

    private int _tab;

    private QualityPreset? CurrentPreset =>
        QualityPreset.Current(_document.GetInt("level-change") ?? 0, _document.GetBool(QualityPreset.DynamicQualityKey) == true);

    public IReadOnlyList<TunedRow> TunedRows => CurrentPreset is { } preset
        ? [.. TunedSettings.Changed(_document, preset).Select(c => new TunedRow(c.Setting.Label, c.Setting.Show(c.Value), $"{preset.Name}: {c.Setting.Show(c.Default)}"))]
        : [];

    public string TuningText => CurrentPreset is not { } preset
        ? "Choose a quality above: tuning starts from its settings."
        : TunedRows.Count == 0
            ? $"{preset.Name} uses its own settings. After a flight of {Tuner.MinMinutesInFlight:0} minutes or more, Home suggests changes when they would help; nothing changes without your OK."
            : $"Tuned for this PC and connection from your flights. {preset.Name}'s own values are shown beside them.";

    public bool CanReset => CurrentPreset is { } preset && TunedSettings.DiffersFromDefaults(_document, preset);

    public string ResetQuestion => $"Put every setting back to the {CurrentPreset?.Name} defaults and forget what was tuned for it? The folders, the picture source, the resolutions and Downloads at once stay as they are.";

    public bool ConfirmingReset
    {
        get => _confirmingReset;
        set => Set(ref _confirmingReset, value);
    }

    public string? CustomLevelNote
    {
        get => _customLevelNote;
        private set => Set(ref _customLevelNote, value);
    }

    public Choice? Provider
    {
        get
        {
            string current = _document.Get("texture-provider")?.Replace(" ", "", StringComparison.Ordinal) ?? "bing,esri";
            return Providers.FirstOrDefault(c => string.Equals(c.Value.Replace(" ", "", StringComparison.Ordinal), current, StringComparison.OrdinalIgnoreCase));
        }
        set
        {
            if (value is null) return;
            Save("texture-provider", value.Value);
            Raise();
            ConnectionTest.Refresh();
        }
    }

    public double DownloadWorkers
    {
        get => _document.GetInt("download-workers") ?? 8;
        set
        {
            int workers = Math.Clamp((int)Math.Round(value), 1, 256);
            bool changed = _document.GetInt("download-workers") is { } before && before != workers;
            Save("download-workers", workers.ToString(CultureInfo.InvariantCulture));
            Raise();
            Raise(nameof(DownloadWorkersText));
            if (changed) ConnectionTest?.Decide();
            else ConnectionTest?.Refresh();
        }
    }

    public string DownloadWorkersText => $"{DownloadWorkers} at once";

    public IReadOnlyList<Choice> SeasonChoices { get; } =
    [
        new Choice("Automatic: X-Plane's date and the place", "auto"),
        new Choice("Satellite: grass and fields as they really were", "satellite"),
        new Choice("Early spring", "early-spring"),
        new Choice("Spring", "spring"),
        new Choice("Summer (the pictures as they are)", "summer"),
        new Choice("Early autumn", "early-autumn"),
        new Choice("Autumn", "autumn"),
        new Choice("Late autumn", "late-autumn"),
        new Choice("Winter, without snow", "winter"),
    ];

    public bool SeasonsOn
    {
        get => _document.GetBool("seasons") == true;
        set
        {
            Save("seasons", value ? "on" : "off");
            Raise();
            Raise(nameof(SeasonsOnText));
            ColourPreview.Refresh();
        }
    }

    public string SeasonsOnText => SeasonsOn ? "On" : "Off";

    public Choice? Season
    {
        get => SeasonChoices.FirstOrDefault(c => c.Value == (_document.Get("season") ?? "auto")) ?? SeasonChoices[0];
        set
        {
            if (value is null) return;
            Save("season", value.Value);
            Raise();
            ColourPreview.Refresh();
        }
    }

    public double SeasonStrength
    {
        get => _document.GetDouble("season-strength") ?? Scenery.SeasonOptions.DefaultStrength;
        set
        {
            Save("season-strength", Math.Clamp((int)Math.Round(value), 0, 100).ToString(CultureInfo.InvariantCulture));
            Raise();
            Raise(nameof(SeasonStrengthText));
            ColourPreview.Refresh();
        }
    }

    public string SeasonStrengthText => $"{SeasonStrength:0} %";

    public double Exposure
    {
        get => _document.GetDouble("exposure") ?? Textures.Exposure.Full;
        set
        {
            Save("exposure", Math.Clamp((int)Math.Round(value), Textures.Exposure.Min, Textures.Exposure.Full).ToString(CultureInfo.InvariantCulture));
            Raise();
            Raise(nameof(ExposureText));
            ColourPreview.Refresh();
        }
    }

    public string ExposureText => $"{Exposure:0} %";

    public double GroundDetail
    {
        get => Math.Clamp(_document.GetDouble("ground-detail") ?? Scenery.TerrainDecals.Min, Scenery.TerrainDecals.Min, Scenery.TerrainDecals.Full);
        set
        {
            Save("ground-detail", Math.Clamp((int)Math.Round(value), Scenery.TerrainDecals.Min, Scenery.TerrainDecals.Full).ToString(CultureInfo.InvariantCulture));
            Raise();
            Raise(nameof(GroundDetailText));
        }
    }

    public string GroundDetailText => $"{GroundDetail:0} %";

    public bool NightLightsOn
    {
        get => _document.GetBool("night-lights") == true;
        set
        {
            Save("night-lights", value ? "on" : "off");
            Raise();
            Raise(nameof(NightLightsOnText));
        }
    }

    public string NightLightsOnText => NightLightsOn ? "On" : "Off";

    public bool SkipPhotosAtNight
    {
        get => _document.GetBool("skip-photos-at-night") == true;
        set
        {
            Save("skip-photos-at-night", value ? "on" : "off");
            Raise();
            Raise(nameof(SkipPhotosAtNightText));
        }
    }

    public string SkipPhotosAtNightText => SkipPhotosAtNight ? "On" : "Off";

    public string XPlaneFolder
    {
        get => _xplane;
        set
        {
            if (!Set(ref _xplane, value.Trim())) return;
            if (!_loading)
            {
                Save("xplane", _xplane.Length == 0 ? null : _xplane);
                SavePackages();
            }
            Raise(nameof(XPlaneOk));
            Raise(nameof(XPlaneStatus));
            Raise(nameof(PackagesOk));
            Raise(nameof(PackagesStatus));
        }
    }

    public bool XPlaneOk => SystemCheck.IsXPlaneFolder(XPlaneFolder);

    public string XPlaneStatus => XPlaneOk
        ? "X-Plane found. The packages appear in its Custom Scenery folder while OrthoStreamXP runs."
        : "This is not an X-Plane folder: it has no Custom Scenery folder.";

    public string PackagesFolder
    {
        get => _packages;
        set
        {
            if (!Set(ref _packages, value.Trim())) return;
            if (!_loading) SavePackages();
            Raise(nameof(PackagesOk));
            Raise(nameof(PackagesStatus));
        }
    }

    private bool PackagesAllowed => _packages.Length == 0 || (XPlaneOk && !SystemCheck.IsInCustomScenery(_packages, _xplane));

    private void SavePackages()
    {
        string? value = _packages.Length == 0 ? null : _packages;
        if (PackagesAllowed && _document.Get("base-packages") != value) Save("base-packages", value);
    }

    public bool PackagesOk => XPlaneOk && !SystemCheck.IsInCustomScenery(PackagesFolder, XPlaneFolder) && SystemCheck.PackagesIn(PackagesFolder).Count > 0;

    public string PackagesStatus
    {
        get
        {
            if (!XPlaneOk) return SystemCheck.XPlaneFirstExplanation;
            if (SystemCheck.IsInCustomScenery(PackagesFolder, XPlaneFolder)) return SystemCheck.InCustomSceneryExplanation;
            IReadOnlyList<string> found = SystemCheck.PackagesIn(PackagesFolder);
            if (found.Count == 0) return "No scenery packages here. Choose the folder that holds them: each package is a folder with an Earth nav data folder in it.";
            IReadOnlyList<string> taken = _main.Mount.IsRunning ? [] : SystemCheck.TakenInCustomScenery(XPlaneFolder, found);
            return $"Found {string.Join(", ", found)}." + (taken.Count == 0 ? ""
                : $" Custom Scenery already has {string.Join(", ", taken)}: close any other program that shows these packages to X-Plane before you start OrthoStreamXP.");
        }
    }

    public string CacheFolder
    {
        get => _cache;
        set
        {
            if (!Set(ref _cache, value.Trim())) return;
            if (!_loading) Save("cache", _cache.Length == 0 ? null : _cache);
            Raise(nameof(CacheStatus));
            if (!_loading) ColourPreview.Refresh();
        }
    }

    public string CacheStatus => SystemCheck.FreeBytes(CacheFolder) is { } free
        ? $"{CacheInventory.FormatBytes(free)} free on this drive. {CacheEstimate}"
        : "Choose a folder on a fast drive with plenty of free space.";

    public string CacheEstimate
    {
        get
        {
            int size = QualityPreset.PlanIn(_document).SizeFor(16);
            return $"Each new area takes up to about {CacheInventory.FormatBytes(3000L * size * size * 2 / 3)} at this texture size.";
        }
    }

    public string? SaveError
    {
        get => _saveError;
        private set => Set(ref _saveError, value);
    }

    public bool CanEdit => _main.Mount.State == MountState.Stopped;
    public bool IsLocked => !CanEdit;

    public string LockedText => _main.Mount.State == MountState.Running
        ? "Streaming is running. Stop it to change settings."
        : "Streaming is starting or stopping. Settings can be changed once it has stopped.";

    public string ToastText
    {
        get => _toastText;
        private set => Set(ref _toastText, value);
    }

    public bool ShowToast
    {
        get => _showToast;
        private set => Set(ref _showToast, value);
    }

    private void Saved()
    {
        ToastText = "Saved";
        ShowToast = true;
        _toastTimer.Stop();
        _toastTimer.Interval = TimeSpan.FromSeconds(2);
        _toastTimer.Start();
    }

    private void RefreshStatus()
    {
        foreach (string name in new[] { nameof(CanEdit), nameof(IsLocked), nameof(LockedText) })
            Raise(name);
        RelayCommand.Refresh();
    }

    public void OnShown()
    {
        if (File.Exists(_document.Path) && File.GetLastWriteTimeUtc(_document.Path) != _loadedWrite) Reload();
        Raise(nameof(PackagesStatus));
        Raise(nameof(CacheStatus));
        RefreshStatus();
        if (Tab == ColoursTab) ColourPreview.Show();
    }

    public void Reload()
    {
        _document = SettingsDocument.Load(SettingsDocument.DefaultPath);
        PresetMemory.Load(_document.Get("cache"));
        foreach (PresetOption option in Presets) option.RefreshMemory();
        _loadedWrite = File.Exists(_document.Path) ? File.GetLastWriteTimeUtc(_document.Path) : default;
        _loading = true;
        XPlaneFolder = _document.Get("xplane") ?? "";
        PackagesFolder = _document.Get("base-packages") ?? _document.Get("source") ?? "";
        CacheFolder = _document.Get("cache") ?? "";
        LoadCustomSources();
        _loading = false;
        int level = _document.GetInt("level-change") ?? 0;
        QualityPreset? current = CurrentPreset;
        QualityPreset dynamic = QualityPreset.DynamicIn(_document);
        foreach (PresetOption option in Presets)
        {
            option.ShowBase(dynamic);
            option.Show(option.Preset == current);
            option.ShowResolution(option.Preset.ResolutionIn(_document));
        }
        CustomLevelNote = QualityPreset.ForLevel(level) is null
            ? $"Your settings file uses level-change {level}, which is not one of these. Choosing one replaces it."
            : null;
        foreach (SettingField field in Other)
            field.Load(_document.Get(field.Key), Default(field.Key));
        ConfirmingReset = false;
        foreach (string name in new[]
                 {
                     nameof(Provider), nameof(DownloadWorkers), nameof(DownloadWorkersText), nameof(FilePath), nameof(CacheEstimate),
                     nameof(SeasonsOn), nameof(SeasonsOnText), nameof(Season), nameof(SeasonStrength), nameof(SeasonStrengthText), nameof(Exposure), nameof(ExposureText),
                     nameof(GroundDetail), nameof(GroundDetailText), nameof(NightLightsOn), nameof(NightLightsOnText), nameof(SkipPhotosAtNight), nameof(SkipPhotosAtNightText),
                     nameof(TunedRows), nameof(TuningText), nameof(CanReset), nameof(ResetQuestion),
                 })
            Raise(name);
        RelayCommand.Refresh();
        ColourPreview.Refresh();
    }

    private void LoadCustomSources()
    {
        CustomSources.Clear();
        try
        {
            foreach (CustomMapSource source in CustomMapSources.ParseSources(_document.Get(CustomMapSources.SourcesKey)))
                CustomSources.Add(new CustomSourceRow(source, RemoveCustomSource));
        }
        catch (SettingsException ex)
        {
            SaveError = ex.Message;
        }
        RefreshProviderChoices();
    }

    private void RefreshProviderChoices()
    {
        List<Choice> customChoices = [.. CustomSources.Select(s => new Choice(s.Name, s.Name))];
        Providers = [.. BuiltInProviders, .. customChoices];
        Raise(nameof(Provider));
    }

    private void AddCustomSource()
    {
        string name = NewSourceName.Trim();
        string url = NewSourceUrl.Trim();
        if (CustomMapSources.ValidateSource(name, url) is { } error)
        {
            NewSourceError = error;
            return;
        }
        if (CustomSources.Any(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase)))
        {
            NewSourceError = $"A custom source named '{name}' already exists.";
            return;
        }

        CustomSources.Add(new CustomSourceRow(new CustomMapSource(name, url), RemoveCustomSource));
        RefreshProviderChoices();
        SaveCustomSources();
        IsAddingSource = false;
        NewSourceError = null;
    }

    private void RemoveCustomSource(CustomSourceRow row)
    {
        CustomSources.Remove(row);
        RefreshProviderChoices();
        SaveCustomSources();

        if (string.Equals(_document.Get("texture-provider")?.Trim(), row.Name, StringComparison.OrdinalIgnoreCase))
        {
            Save("texture-provider", "bing,esri");
            Raise(nameof(Provider));
        }

        // Remove layers in orthostreamxp.ini that relied solely on the removed custom source.
        try
        {
            IReadOnlyList<HybridLayer> layers = CustomMapSources.ParseLayers(_document.Get(CustomMapSources.OverridesKey));
            List<HybridLayer> kept = [.. layers.Where(l => !string.Equals(l.Providers.Trim(), row.Name, StringComparison.OrdinalIgnoreCase))];
            if (kept.Count != layers.Count)
            {
                string formatted = CustomMapSources.FormatLayers(kept);
                Save(CustomMapSources.OverridesKey, formatted.Length == 0 ? null : formatted);
            }
        }
        catch (SettingsException)
        {
            // Keep existing invalid text untouched.
        }
    }

    private void SaveCustomSources()
    {
        string formatted = CustomMapSources.FormatSources(CustomSources.Select(s => s.Source));
        Save(CustomMapSources.SourcesKey, formatted.Length == 0 ? null : formatted);
    }

    private void ChoosePreset(QualityPreset preset)
    {
        TunedSettings.ChoosePreset(_document, preset, TunedStore.Load(_document.Path));
        SaveDocument();
        foreach (PresetOption option in Presets) option.Show(option.Preset == preset);
        CustomLevelNote = null;
        Reload();
    }

    private void ChooseDynamicBase(QualityPreset dynamic)
    {
        if (CurrentPreset is { IsDynamic: true }) ChoosePreset(dynamic);
        else Save(QualityPreset.DynamicBaseKey, dynamic.DynamicBase!.Name.ToLowerInvariant());
    }

    private void SaveResolution(QualityPreset preset, TextureResolution resolution)
    {
        Save(preset.ResolutionKey, resolution.Value);
        Raise(nameof(CacheEstimate));
        Raise(nameof(CacheStatus));
    }

    private void ResetToDefaults()
    {
        if (CurrentPreset is not { } preset) return;
        TunedStore store = TunedStore.Load(_document.Path);
        TunedSettings.Reset(_document, preset, store);
        SaveDocument();
        try
        {
            store.Save();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SaveError = $"What was tuned could not be forgotten: {ex.Message}";
        }
        Reload();
    }

    private void Save(string key, string? value)
    {
        _document.Set(key, value);
        SaveDocument();
    }

    private void SaveDocument()
    {
        try
        {
            _document.Save();
            _loadedWrite = File.GetLastWriteTimeUtc(_document.Path);
            SaveError = null;
            Saved();
            RefreshStatus();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SaveError = $"The settings could not be saved: {ex.Message}";
        }
    }

    private SettingField Field(string key, string label, string help, FieldKind kind, double min = 0, double max = 0, bool decimals = false,
        IReadOnlyList<Choice>? choices = null, string on = "true", string off = "false", string? placeholder = null) =>
        new(key, label, help, kind, Save, min, max, decimals, choices, on, off, placeholder);

    private static string Default(string key) => key switch
    {
        "scenery-packs" => "on",
        _ => "",
    };
}
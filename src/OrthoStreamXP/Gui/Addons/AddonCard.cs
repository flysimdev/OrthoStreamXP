using System.Collections.ObjectModel;
using System.Windows.Input;
using Avalonia.Media.Imaging;
using OrthoStreamXP.Setup;

namespace OrthoStreamXP.Gui;

/// <summary>
/// One plugin or livery on the Add-ons page: its picture, whether and which version is installed, and its buttons. A livery
/// whose aircraft X-Plane has more than once (the default Cessna and a copy REP made) shows a list of them: the buttons act
/// on the aircraft chosen there.
/// </summary>
internal sealed class AddonCard : ObservableObject
{
    private readonly AddonsViewModel _owner;
    private AddonRelease? _release;
    private AddonPlace? _place;
    private bool _placesKnown, _filling, _busy, _confirming, _removing;
    private InstallProgress? _progress;
    private string? _error;
    private Bitmap? _picture;

    public AddonCard(AddonsViewModel owner, Addon addon)
    {
        _owner = owner;
        Addon = addon;
        Install = new AsyncRelayCommand(_ => _owner.InstallOrOfferAsync(this), () => _owner.CanInstall(this));
        Stop = new RelayCommand(_owner.StopInstall, () => Busy);
        AskRemove = new RelayCommand(() => Confirming = true, () => _owner.CanRemove(this));
        CancelRemove = new RelayCommand(() => Confirming = false);
        Remove = new AsyncRelayCommand(_ => _owner.RemoveAsync(this), () => _owner.CanRemove(this));
        OpenPage = new RelayCommand(() => Shell.Open(Addon.ProjectPage));
    }

    public Addon Addon { get; }
    public ICommand Install { get; }
    public ICommand Stop { get; }
    public ICommand AskRemove { get; }
    public ICommand CancelRemove { get; }
    public ICommand Remove { get; }
    public ICommand OpenPage { get; }

    public string Name => Addon.Name;
    public string Summary => Addon.Summary;

    /// <summary>"Plugin", or "Livery · Cessna 172 SP".</summary>
    public string KindText => Addon.Kind == AddonKind.Plugin ? "Plugin" : $"Livery · {Addon.Aircraft!.Split('/')[^1]}";

    /// <summary>The newest release; null when none is known (no release yet, or GitHub did not answer).</summary>
    public AddonRelease? Release
    {
        get => _release;
        set
        {
            _release = value;
            RaiseState();
        }
    }

    /// <summary>Where it can go: X-Plane's plugins folder, or each copy of the livery's aircraft.</summary>
    public ObservableCollection<AddonPlace> Places { get; } = [];

    /// <summary>The place the buttons act on.</summary>
    public AddonPlace? Place
    {
        get => _place;
        set
        {
            // The list's own changes while it is filled again (SetPlaces) are not a choice.
            if (_filling) return;
            if (!Set(ref _place, value)) return;
            Confirming = false;
            Error = null;
            RaiseState();
        }
    }

    /// <summary>The add-on in the chosen place, or null.</summary>
    public InstalledAddon? Installed => Place?.Installed;

    /// <summary>X-Plane has a place it goes in (the plugins folder, or the livery's aircraft); true until the places are known.</summary>
    public bool HasPlace => !_placesKnown || Places.Count > 0;

    /// <summary>The livery's aircraft is there more than once: the card offers the list.</summary>
    public bool HasChoice => Places.Count > 1;

    /// <summary>Nothing running on the card: the aircraft may be changed.</summary>
    public bool Idle => !Busy && !Removing;

    /// <summary>The places as found now, keeping the one chosen (else the first where it is installed, else the first).</summary>
    public void SetPlaces(IReadOnlyList<AddonPlace> places)
    {
        string? chosen = _place?.Path;
        _placesKnown = true;
        _filling = true;
        try
        {
            Places.Clear();
            foreach (AddonPlace place in places) Places.Add(place);
        }
        finally
        {
            _filling = false;
        }
        _place = places.FirstOrDefault(p => string.Equals(p.Path, chosen, StringComparison.OrdinalIgnoreCase))
                 ?? places.FirstOrDefault(p => p.Installed is not null) ?? (places.Count > 0 ? places[0] : null);
        Raise(nameof(Place));
        Raise(nameof(HasPlace));
        Raise(nameof(HasChoice));
        RaiseState();
    }

    public bool IsInstalled => Installed is not null;

    /// <summary>The update waiting for it in any of its places, or null.</summary>
    public AddonUpdate? Update => AddonUpdates.Of(Addon, Release, Places.Select(p => p.Installed));

    public bool UpToDate => Installed?.Version is { } version && Release is { } release && version == release.Version;

    public Bitmap? Picture
    {
        get => _picture;
        set
        {
            Bitmap? previous = _picture;
            if (!Set(ref _picture, value)) return;
            Raise(nameof(HasPicture));
            previous?.Dispose();
        }
    }

    public bool HasPicture => Picture is not null;

    public bool Busy
    {
        get => _busy;
        set
        {
            if (!Set(ref _busy, value)) return;
            if (!value) _progress = null;
            Raise(nameof(Idle));
            RaiseState();
        }
    }

    public bool Confirming
    {
        get => _confirming;
        set => Set(ref _confirming, value);
    }

    public bool Removing
    {
        get => _removing;
        set
        {
            if (!Set(ref _removing, value)) return;
            Confirming = false;
            Raise(nameof(Idle));
        }
    }

    public string? Error
    {
        get => _error;
        set
        {
            Set(ref _error, value);
            Raise(nameof(HasError));
        }
    }

    public bool HasError => Error is not null;

    /// <summary>Install, or Update (also over one put there by hand, whose version is unknown); hidden when up to date.</summary>
    public string InstallLabel => IsInstalled ? "Update" : "Install";

    public bool ShowInstall => !Busy && !UpToDate && Release is not null;

    public string RemoveQuestion => Addon.Kind == AddonKind.Plugin
        ? $"Remove {Name}? Its folder in X-Plane's plugins, with the settings it keeps there, is deleted."
        : $"Remove the {Name} livery from the {Place?.Name} aircraft? Its folder in the aircraft's liveries is deleted.";

    public string Status
    {
        get
        {
            if (Busy)
                return _progress is not { } p ? "Starting…"
                    : p.Stage == "Downloading" ? $"Downloading: {CacheInventory.FormatBytes(p.Done)} of {CacheInventory.FormatBytes(p.Total)}"
                    : $"{p.Stage}…";
            if (!HasPlace && !IsInstalled)
                return Addon.Kind == AddonKind.Plugin
                    ? "Choose your X-Plane folder in Settings to install it."
                    : $"Needs the {Addon.Aircraft} aircraft, which is not in your X-Plane.";
            if (Installed is { } installed)
                return installed.Version is null ? "Installed, not by OrthoStreamXP: Update puts the newest version in its place"
                    : UpToDate ? $"Installed · version {installed.Version}"
                    : Release is { } newer ? $"Update available: {installed.Version} → {newer.Version}"
                    : $"Installed · version {installed.Version}";
            return Release is { } release
                ? $"Version {release.Version} · {CacheInventory.FormatBytes(release.Zip.Size)}"
                : "No release published yet.";
        }
    }

    /// <summary>0 to 100.</summary>
    public double Percent => _progress is { Total: > 0 } p ? 100.0 * p.Done / p.Total : 0;

    public void Report(InstallProgress progress)
    {
        _progress = progress;
        Raise(nameof(Status));
        Raise(nameof(Percent));
    }

    private void RaiseState()
    {
        Raise(nameof(Installed));
        Raise(nameof(RemoveQuestion));
        Raise(nameof(IsInstalled));
        Raise(nameof(UpToDate));
        Raise(nameof(InstallLabel));
        Raise(nameof(ShowInstall));
        Raise(nameof(Status));
        Raise(nameof(Percent));
        RelayCommand.Refresh();
    }
}

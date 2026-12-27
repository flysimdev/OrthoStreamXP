using System.Collections.ObjectModel;
using System.Windows.Input;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using OrthoStreamXP.Setup;

namespace OrthoStreamXP.Gui;

/// <summary>
/// The Add-ons page: FlySimDev's X-Plane plugins and liveries from the add-ons catalog, as cards, each installed, updated or
/// removed in the X-Plane folder of the settings. One install or removal runs at a time.
/// </summary>
internal sealed class AddonsViewModel : ObservableObject, IPage
{
    private readonly HttpClient _http;
    private readonly Func<string?> _xplane;
    private readonly string _files;
    private CancellationTokenSource? _install;
    private readonly CancellationToken _lifetime;
    private bool _working, _loading;
    private bool? _xplaneRunning;
    private int _tab;
    private string? _message;
    private readonly SeenAddons _seen;
    private IReadOnlyList<AddonUpdate> _updates = [];
    private IReadOnlyList<Addon> _added = [];

    /// <param name="xplane">The X-Plane folder of the settings; null while there is none.</param>
    /// <param name="files">Where the catalog, the releases, the pictures and the downloads are kept.</param>
    public AddonsViewModel(HttpClient http, Func<string?> xplane, string files, CancellationToken lifetime = default)
    {
        _lifetime = lifetime;
        _http = http;
        _xplane = xplane;
        _files = files;
        _seen = new SeenAddons(Path.Join(files, "seen.json"));
        Refresh = new AsyncRelayCommand(_ => LoadAsync(refresh: true), () => !Loading);
        OpenPlugins = new DirectoryCommand(() => _xplane() is { } x ? Path.Join(x, "Resources", "plugins") : null);
        OpenCatalog = new RelayCommand(() => Shell.Open(AddonCatalog.ProjectPage));
    }

    public ObservableCollection<AddonCard> Plugins { get; } = [];
    public ObservableCollection<AddonCard> Liveries { get; } = [];
    public ICommand Refresh { get; }
    public ICommand OpenPlugins { get; }
    public ICommand OpenCatalog { get; }

    /// <summary>The installed add-ons with a newer version, as last looked for: Home tells of them.</summary>
    public IReadOnlyList<AddonUpdate> Updates
    {
        get => _updates;
        private set => Set(ref _updates, value);
    }

    /// <summary>The add-ons that joined the catalog since this page was last opened: Home tells of them.</summary>
    public IReadOnlyList<Addon> Added
    {
        get => _added;
        private set => Set(ref _added, value);
    }

    public bool HasActiveMutation => _working;

    /// <summary>An update or a new add-on waits: the sidebar marks the page.</summary>
    public bool HasNews => Updates.Count > 0 || Added.Count > 0;

    public bool HasPlugins => Plugins.Count > 0;
    public bool HasLiveries => Liveries.Count > 0;

    /// <summary>The tab shown: 0 all add-ons (under a heading for each kind), 1 the plugins, 2 the liveries.</summary>
    public int Tab
    {
        get => _tab;
        set
        {
            if (Set(ref _tab, value)) RaiseSections();
        }
    }

    public bool ShowPlugins => HasPlugins && Tab != 2;
    public bool ShowLiveries => HasLiveries && Tab != 1;

    /// <summary>The kinds' headings, on the All tab only (the other tabs name their kind).</summary>
    public bool ShowPluginsHeading => ShowPlugins && Tab == 0;
    public bool ShowLiveriesHeading => ShowLiveries && Tab == 0;

    /// <summary>"No liveries yet.", on a tab whose kind the catalog has none of; null otherwise.</summary>
    public string? EmptyTabText =>
        Loading || HasMessage ? null
        : Tab == 1 && !HasPlugins ? "No plugins yet."
        : Tab == 2 && !HasLiveries ? "No liveries yet."
        : null;

    public bool Loading
    {
        get => _loading;
        private set
        {
            Set(ref _loading, value);
            Raise(nameof(EmptyTabText));
            RelayCommand.Refresh();
        }
    }

    public string? Message
    {
        get => _message;
        private set
        {
            Set(ref _message, value);
            Raise(nameof(HasMessage));
            Raise(nameof(EmptyTabText));
        }
    }

    public bool HasMessage => Message is not null;

    public string FolderText => _xplane() is { } xplane
        ? $"Plugins are installed in {Path.Join(xplane, "Resources", "plugins")}, liveries in their aircraft's liveries folder."
        : "Choose your X-Plane folder in Settings first: the add-ons are installed there.";

    public string? RunningNote => _xplaneRunning switch
    {
        true => "X-Plane is running: a plugin installed now is loaded at its next start. Close X-Plane to update or remove an add-on.",
        null => "X-Plane status is unavailable. Check that it is closed before changing add-ons.",
        false => null,
    };

    public void OnShown()
    {
        _xplaneRunning = SystemCheck.IsXPlaneRunning();
        Raise(nameof(RunningNote));
        Raise(nameof(FolderText));
        UiWork.Observe(() => LoadAsync(refresh: false));
    }

    /// <summary>
    /// Looks for new versions of the installed add-ons and for add-ons new in the catalog, without the page being open. A
    /// failure (offline) is only logged: the next look may find them.
    /// </summary>
    public async Task CheckForNewsAsync()
    {
        try
        {
            IReadOnlyList<AddonUpdate> before = Updates;
            IReadOnlyList<Addon> addons = await Catalog().LoadAsync(refresh: false, _lifetime).ConfigureAwait(true);
            IReadOnlyList<AddonUpdate> updates = Installer() is { } installer
                ? await new AddonUpdates(Releases(), installer).FindAsync(addons, _lifetime).ConfigureAwait(true)
                : [];
            // The page found them itself meanwhile (an install ended): what it found is newer.
            if (ReferenceEquals(before, Updates)) Updates = updates;
            Added = _seen.NewIn(addons);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (IOException ex)
        {
            Log.Info($"New add-ons and versions could not be looked for: {ex.Message}");
        }
        catch (Exception ex)
        {
            // Runs unawaited from a timer: nothing that goes wrong may vanish.
            Log.Error("New add-ons and versions could not be looked for", ex);
        }
    }

    /// <summary>The catalog and the newest releases from GitHub (or the ones kept), and what is installed; cards of a running install are kept.</summary>
    public async Task LoadAsync(bool refresh)
    {
        if (Loading) return;
        Loading = true;
        try
        {
            IReadOnlyList<Addon> addons = await Catalog().LoadAsync(refresh, _lifetime).ConfigureAwait(true);
            IReadOnlyDictionary<string, AddonRelease> releases = await Releases().LoadAsync([.. addons.Select(a => a.Repository)], refresh, _lifetime).ConfigureAwait(true);
            if (!_working)
            {
                foreach (AddonCard card in Cards()) card.Picture = null;
                Plugins.Clear();
                Liveries.Clear();
                foreach (Addon addon in addons)
                    (addon.Kind == AddonKind.Plugin ? Plugins : Liveries).Add(new AddonCard(this, addon));
                RaiseSections();
                _seen.Mark(addons);
                Added = [];
            }
            foreach (AddonCard card in Cards()) card.Release = releases.GetValueOrDefault(card.Addon.Repository);
            Message = addons.Count == 0 ? "The add-ons catalog lists nothing at the moment." : null;
            await UpdateInstalledAsync().ConfigureAwait(true);
            await LoadPicturesAsync().ConfigureAwait(true);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (IOException ex)
        {
            Message = $"{ex.Message} Check the internet connection, then press Refresh.";
        }
        finally
        {
            Loading = false;
        }
    }

    public bool CanInstall(AddonCard card) =>
        !_working && _xplane() is not null && card.Release is not null && card.Place is not null && !card.UpToDate;

    public bool CanRemove(AddonCard card) => !_working && card.IsInstalled && card.Place is not null && !card.Removing;

    /// <summary>The person asked to update an add-on: the window shows the release notes and asks to confirm.</summary>
    public event EventHandler<AddonUpdateOffer>? UpdateOffered;

    /// <summary>The card's button: installs an add-on not there yet; an update is offered with its release notes first.</summary>
    public async Task InstallOrOfferAsync(AddonCard card)
    {
        if (!CanInstall(card)) return;
        if (card.Installed is { } installed)
            UpdateOffered?.Invoke(this, new AddonUpdateOffer(card, card.Place!, card.Release!, UpdateOffer.ForAddon(card.Addon, installed, card.Release!)));
        else
            await InstallAsync(card).ConfigureAwait(true);
    }

    public bool IsCurrentOffer(AddonUpdateOffer offer) => Cards().Contains(offer.Card) &&
        ReferenceEquals(offer.Card.Place, offer.Place) && ReferenceEquals(offer.Card.Release, offer.Release) && CanInstall(offer.Card);

    public void StopBackgroundWork()
    {
        StopInstall();
        foreach (AddonCard card in Cards()) card.Picture = null;
    }

    public void StopInstall() => _install?.Cancel();

    public async Task InstallAsync(AddonCard card)
    {
        if (!CanInstall(card) || Installer() is not { } installer || card.Place is not { } place) return;
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(_lifetime);
        _install = cancel;
        _working = true;
        card.Error = null;
        card.Busy = true;
        try
        {
            await installer.InstallAsync(card.Addon, place.Path, card.Release!, new Progress<InstallProgress>(card.Report), cancel.Token)
                .ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            Log.Info($"The install of {card.Name} was stopped; what was downloaded is kept for the next time");
        }
        catch (Exception ex) when (ex is InstallException or IOException or InvalidDataException or UnauthorizedAccessException)
        {
            card.Error = ex.Message;
            Log.Warning(ex.Message);
        }
        catch (Exception ex)
        {
            // The install runs unawaited from a button: nothing that goes wrong may vanish.
            card.Error = $"{card.Name} could not be installed: {ex.Message}";
            Log.Error(card.Error, ex);
        }
        finally
        {
            _install = null;
            _working = false;
            card.Busy = false;
            await UpdateInstalledAsync().ConfigureAwait(true);
        }
    }

    public async Task RemoveAsync(AddonCard card)
    {
        if (!CanRemove(card) || card.Place is not { } place) return;
        _working = true;
        card.Removing = true;
        card.Error = null;
        try
        {
            await Task.Run(() => AddonInstaller.Remove(card.Addon, place.Path)).ConfigureAwait(true);
        }
        catch (InstallException ex)
        {
            card.Error = ex.Message;
            Log.Warning(ex.Message);
        }
        catch (Exception ex)
        {
            card.Error = $"{card.Name} could not be removed: {ex.Message}";
            Log.Error(card.Error, ex);
        }
        finally
        {
            _working = false;
            card.Removing = false;
            await UpdateInstalledAsync().ConfigureAwait(true);
        }
    }

    private IEnumerable<AddonCard> Cards() => Plugins.Concat(Liveries);

    private void RaiseSections()
    {
        Raise(nameof(HasPlugins));
        Raise(nameof(HasLiveries));
        Raise(nameof(ShowPlugins));
        Raise(nameof(ShowLiveries));
        Raise(nameof(ShowPluginsHeading));
        Raise(nameof(ShowLiveriesHeading));
        Raise(nameof(EmptyTabText));
    }

    private AddonCatalog Catalog() => new(_http, Path.Join(_files, "catalog.json"));

    private AddonReleases Releases() => new(_http, Path.Join(_files, "releases.json"));

    private AddonInstaller? Installer() =>
        _xplane() is { } xplane ? new AddonInstaller(new AssetDownload(_http), xplane, Path.Join(_files, "downloads")) : null;

    /// <summary>Where each card's add-on can go and is installed, read from the disk away from the window (aircraft are looked for).</summary>
    private async Task UpdateInstalledAsync()
    {
        AddonInstaller? installer = Installer();
        List<AddonCard> cards = [.. Cards()];
        List<AddonPlace[]> places = await Task.Run(() => cards.Select(card => installer is null ? []
            : installer.Places(card.Addon).Select(p => new AddonPlace(p, AddonInstaller.Installed(card.Addon, p))).ToArray()).ToList()).ConfigureAwait(true);
        for (int i = 0; i < cards.Count; i++) cards[i].SetPlaces(places[i]);
        Updates = cards.Select(c => c.Update).OfType<AddonUpdate>().ToList();
        RelayCommand.Refresh();
    }

    private async Task LoadPicturesAsync()
    {
        var pictures = new AddonPictures(_http, Path.Join(_files, "pictures"));
        foreach (AddonCard card in Cards().Where(c => c.Picture is null && c.Addon.Picture is not null).ToList())
        {
            if (await pictures.GetAsync(card.Addon.Picture!, _lifetime).ConfigureAwait(true) is not { } file) continue;
            try
            {
                byte[] encoded = await File.ReadAllBytesAsync(file, _lifetime).ConfigureAwait(false);
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    if (_lifetime.IsCancellationRequested || !Cards().Contains(card)) return;
                    using var stream = new MemoryStream(encoded, writable: false);
                    try
                    {
                        card.Picture = Bitmap.DecodeToWidth(stream, 800);
                    }
                    catch (NullReferenceException ex)
                    {
                        // Avalonia.Skia 11.3 can dereference a null codec for corrupt input.
                        throw new InvalidDataException("The picture is not a readable PNG or JPEG.", ex);
                    }
                });
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or NotSupportedException or InvalidOperationException or ArgumentException)
            {
                Log.Info($"The add-on picture {file} could not be read: {ex.Message}");
                await Task.Run(() => TryDelete(file)).ConfigureAwait(true);
            }
        }
    }

    private static void TryDelete(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warning($"Could not delete {file}: {ex.Message}");
        }
    }
}

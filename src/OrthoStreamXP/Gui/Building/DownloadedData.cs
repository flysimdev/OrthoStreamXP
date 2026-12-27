using System.Windows.Input;
using OrthoStreamXP.Setup;

namespace OrthoStreamXP.Gui;

/// <summary>One kind of downloads of the world objects under Options: what it takes, and deleting it, which asks first.</summary>
internal sealed class DownloadedData : ObservableObject
{
    private readonly SceneryObjectsDownloads _downloads;
    private readonly DownloadKind _kind;
    private DiskUse _use;
    private bool _confirming, _deleting;

    /// <param name="mayDelete">Whether nothing else uses the files now.</param>
    /// <param name="deleted">Told what came of a delete, and whether something went wrong.</param>
    public DownloadedData(SceneryObjectsDownloads downloads, DownloadKind kind, Func<bool> mayDelete, Action<DownloadedData, string, bool> deleted)
    {
        _downloads = downloads;
        _kind = kind;
        AskDelete = new RelayCommand(() => Confirming = true, () => _use.Files > 0 && !Deleting && mayDelete());
        CancelDelete = new RelayCommand(() => Confirming = false);
        Delete = new RelayCommand(async () => await DeleteAsync(deleted).ConfigureAwait(true), () => !Deleting && mayDelete());
    }

    public ICommand AskDelete { get; }
    public ICommand CancelDelete { get; }
    public ICommand Delete { get; }

    public DownloadKind Kind => _kind;

    public string Title => _kind switch
    {
        DownloadKind.Maps => "Downloaded maps",
        DownloadKind.TreeHeights => "Downloaded tree heights",
        _ => "Downloaded extra buildings",
    };

    public string DeleteLabel => _kind switch
    {
        DownloadKind.Maps => "Delete the downloaded maps",
        DownloadKind.TreeHeights => "Delete the downloaded tree heights",
        _ => "Delete the downloaded extra buildings",
    };

    public string Detail =>
        Deleting ? "Deleting…"
        : Confirming ? $"Delete {CacheInventory.FormatBytes(_use.Bytes)}? The tiles you built stay. What a build needs is downloaded again."
        : _use.Files == 0 ? "None"
        : CacheInventory.FormatBytes(_use.Bytes);

    public bool Confirming
    {
        get => _confirming;
        private set
        {
            if (Set(ref _confirming, value)) Raise(nameof(Detail));
        }
    }

    public bool Deleting
    {
        get => _deleting;
        private set
        {
            if (!Set(ref _deleting, value)) return;
            Raise(nameof(Detail));
            RelayCommand.Refresh();
        }
    }

    public async Task MeasureAsync()
    {
        try
        {
            _use = await Task.Run(() => _downloads.Measure(_kind)).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warning($"{Title} could not be measured: {ex.Message}");
        }
        Raise(nameof(Detail));
        RelayCommand.Refresh();
    }

    private async Task DeleteAsync(Action<DownloadedData, string, bool> deleted)
    {
        Confirming = false;
        Deleting = true;
        string result;
        bool failed = false;
        try
        {
            var (gone, problem) = await Task.Run(() => _downloads.Delete(_kind)).ConfigureAwait(true);
            result = FormattableString.Invariant($"{Title}: {gone.Files:N0} files deleted, ") + $"{CacheInventory.FormatBytes(gone.Bytes)} freed";
            failed = problem is not null;
            if (failed) result += $". Some could not be deleted: {problem}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            (result, failed) = ($"{Title} could not be deleted: {ex.Message}", true);
        }
        await MeasureAsync().ConfigureAwait(true);
        Deleting = false;
        deleted(this, result, failed);
    }
}

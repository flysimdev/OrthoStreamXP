using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace OrthoStreamXP.Gui;

internal sealed class DesktopFolderPicker(Func<TopLevel?> owner) : FolderPicker
{
    protected override async Task<string?> PickCoreAsync(string title, string? start, CancellationToken cancellationToken)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (owner() is not { } window || !window.IsVisible || !window.StorageProvider.CanPickFolder) return null;
        IStorageProvider storage = window.StorageProvider;
        using IStorageFolder? suggested = await SuggestedAsync(storage, start).ConfigureAwait(true);
        if (cancellationToken.IsCancellationRequested || !ReferenceEquals(owner(), window) || !window.IsVisible) return null;
        IReadOnlyList<IStorageFolder> folders = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            SuggestedStartLocation = suggested,
        }).ConfigureAwait(true);
        try
        {
            if (folders.Count == 0 || cancellationToken.IsCancellationRequested || !ReferenceEquals(window, owner()) || !window.IsVisible)
                return null;
            return folders[0].TryGetLocalPath() ?? throw new IOException("Choose a folder on a local filesystem.");
        }
        finally
        {
            foreach (IStorageFolder folder in folders) folder.Dispose();
        }
    }

    private static async Task<IStorageFolder?> SuggestedAsync(IStorageProvider storage, string? start)
    {
        if (start is null || !Path.IsPathFullyQualified(start) || !Directory.Exists(start)) return null;
        try
        {
            return await storage.TryGetFolderFromPathAsync(new Uri(Path.GetFullPath(start))).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UriFormatException or UnauthorizedAccessException)
        {
            Log.Info($"The suggested folder is unavailable: {ex.Message}");
            return null;
        }
    }
}

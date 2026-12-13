using System.Security.Cryptography;
using System.Text;

namespace OrthoStreamXP.Setup;

/// <summary>
/// The add-ons' card pictures, kept in a folder by their address: a picture is downloaded once, and a changed one (a new
/// address in the catalog) is downloaded as a new file.
/// </summary>
internal sealed class AddonPictures(HttpClient http, string folder)
{
    private const long MaxBytes = 8 << 20;
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(30);

    /// <summary>The picture's file, downloaded when it is not kept yet; null when it cannot be had.</summary>
    public async Task<string?> GetAsync(Uri picture, CancellationToken cancel)
    {
        string hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(picture.AbsoluteUri)))[..16];
        string file = Path.Join(folder, hash + Path.GetExtension(picture.AbsolutePath));
        if (File.Exists(file)) return file;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            timeout.CancelAfter(RequestTimeout);
            using HttpResponseMessage response = await http.GetAsync(picture, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength > MaxBytes) throw new IOException($"the picture is over {MaxBytes >> 20} MB");
            byte[] bytes = await response.Content.ReadAsByteArrayAsync(timeout.Token).ConfigureAwait(false);
            Directory.CreateDirectory(folder);
            AtomicFile.Write(file, bytes);
            return file;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException or OperationCanceledException && !cancel.IsCancellationRequested)
        {
            Log.Info($"The add-on picture {picture} could not be downloaded: {ex.Message}");
            return null;
        }
    }
}

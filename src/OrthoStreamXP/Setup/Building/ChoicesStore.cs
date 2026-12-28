using System.Text.Json;

namespace OrthoStreamXP.Setup;

/// <summary>Keeps a page's choices as JSON in a file of their own, such as <c>%LOCALAPPDATA%\OrthoStreamXP\scenery-build.json</c>.</summary>
/// <param name="what">What the log calls the choices, such as "Build Scenery".</param>
internal class ChoicesStore<T>(string path, string what) where T : class, new()
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    /// <summary>The saved choices; the defaults when there are none or they cannot be read.</summary>
    public T Load()
    {
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path), Json) ?? new() : new();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            Log.Warning($"The {what} choices could not be read, the defaults are used: {ex.Message}");
            return new();
        }
    }

    public void Save(T choices)
    {
        try
        {
            AtomicFile.Write(path, JsonSerializer.SerializeToUtf8Bytes(choices, Json));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warning($"The {what} choices could not be saved: {ex.Message}");
        }
    }
}

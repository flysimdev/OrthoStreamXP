namespace OrthoStreamXP.Setup;

/// <summary>Keeps the Build Scenery tab's choices in <c>%LOCALAPPDATA%\OrthoStreamXP\scenery-build.json</c>.</summary>
internal sealed class SceneryBuildPreferencesStore(string path) : ChoicesStore<SceneryBuildPreferences>(path, "Build Scenery")
{
    public static string DefaultPath => Path.Join(AppPaths.Root, "scenery-build.json");
}

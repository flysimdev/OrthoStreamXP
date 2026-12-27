using System.ComponentModel;
using System.Diagnostics;

namespace OrthoStreamXP;

internal static class DesktopDiscovery
{
    internal readonly record struct ProcessSnapshot(Simulator Simulator, string? Executable);

    public static IEnumerable<string> InstallRecords(string directory)
    {
        foreach (string record in new[] { "x-plane_install_12.txt", "x-plane_install_11.txt" })
        {
            string[] lines;
            try
            {
                lines = File.ReadAllLines(Path.Join(directory, record));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }
            foreach (string line in lines)
                yield return line.Trim();
        }
    }

    public static IReadOnlyList<string> Installed(IEnumerable<string> candidates, IStorage storage)
    {
        var result = new List<string>();
        foreach (string candidate in candidates)
        {
            try
            {
                if (!Path.IsPathFullyQualified(candidate)) continue;
                string folder = PathIdentity.FullPath(candidate);
                if (Setup.SystemCheck.IsXPlaneFolder(folder) && !result.Any(path => SameInstallation(path, folder, storage)))
                    result.Add(folder);
            }
            catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
            {
                // An individual malformed or inaccessible record must not hide the other installations.
            }
        }
        return result;
    }

    private static bool SameInstallation(string first, string second, IStorage storage)
    {
        try
        {
            return storage.SamePath(first, second);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public static IReadOnlyList<ProcessSnapshot>? Processes(bool namedOnly, Func<int, string?>? executable = null)
    {
        Process[] processes;
        try
        {
            processes = namedOnly ? Process.GetProcessesByName("X-Plane") : Process.GetProcesses();
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            Log.Warning($"Could not determine whether X-Plane is running: {ex.Message}");
            return null;
        }

        try
        {
            var snapshots = new List<ProcessSnapshot>();
            foreach (Process process in processes)
            {
                try
                {
                    if (process.HasExited) continue;
                    int id = process.Id;
                    string? path = executable?.Invoke(id);
                    // Avoid querying timestamps from every unrelated process in the fallback scan.
                    if (!namedOnly && path is null) continue;
                    DateTime? startedAt = null;
                    if (namedOnly || path?.Contains("/X-Plane.app/Contents/MacOS/", StringComparison.Ordinal) == true)
                    {
                        try
                        {
                            startedAt = process.StartTime;
                        }
                        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or UnauthorizedAccessException)
                        {
                            if (process.HasExited) continue;
                        }
                    }
                    snapshots.Add(new(new(id, startedAt), path));
                }
                catch (InvalidOperationException)
                {
                    // The process disappeared during the snapshot.
                }
                catch (Exception ex) when (ex is Win32Exception or UnauthorizedAccessException)
                {
                    if (namedOnly) snapshots.Add(new(new(process.Id, null), null));
                }
            }
            return snapshots;
        }
        finally
        {
            foreach (Process process in processes) process.Dispose();
        }
    }
}

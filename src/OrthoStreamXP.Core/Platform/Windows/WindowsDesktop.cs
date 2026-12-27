using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.Versioning;
using Microsoft.Win32;
using OrthoStreamXP.Setup;

namespace OrthoStreamXP;

[SupportedOSPlatform("windows")]
internal sealed class WindowsDesktop(IStorage storage) : IDesktop
{
    internal SimulatorTarget Target { get; } = new(storage, executable => executable);

    public IReadOnlyList<string> FindXPlaneFolders()
    {
        var candidates = DesktopDiscovery.InstallRecords(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)).ToList();
        foreach (DriveInfo drive in FixedDrives())
            candidates.Add(Path.Join(drive.RootDirectory.FullName, "X-Plane 12"));
        if (Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) is string steam)
            candidates.Add(Path.Join(steam.Replace('/', '\\'), "steamapps", "common", "X-Plane 12"));
        return DesktopDiscovery.Installed(candidates, storage);
    }

    public string? XPlaneProgram(string? folder)
    {
        string? program = null;
        if (!string.IsNullOrWhiteSpace(folder))
        {
            string executable = Path.Join(folder, "X-Plane.exe");
            if (File.Exists(executable)) program = Path.GetFullPath(executable);
        }
        Target.Select(program);
        return program;
    }

    public IReadOnlyList<Simulator>? Running() =>
        DesktopDiscovery.Processes(namedOnly: true)?.Select(process => process.Simulator).ToArray();

    internal static IReadOnlyList<DesktopDiscovery.ProcessSnapshot>? RunningProcesses() =>
        DesktopDiscovery.Processes(namedOnly: true, Executable);

    private static string? Executable(int processId)
    {
        try
        {
            using Process process = Process.GetProcessById(processId);
            return process.MainModule?.FileName;
        }
        catch (Exception ex) when (ex is Win32Exception or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    public void StartXPlane(string program, string? arguments)
    {
        string folder = Path.GetDirectoryName(program)!, options = arguments ?? "";
        Target.Starting(program);
        if (DesktopShell.TryStart(program, options, folder)) return;
        Process.Start(new ProcessStartInfo(program, options) { WorkingDirectory = folder, UseShellExecute = true })?.Dispose();
    }

    public void Open(string target) => Process.Start(new ProcessStartInfo(target) { UseShellExecute = true })?.Dispose();

    public void Reveal(string file)
    {
        if (File.Exists(file))
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{file}\"") { UseShellExecute = true })?.Dispose();
        else if (Path.GetDirectoryName(file) is { } folder && Directory.Exists(folder))
            Open(folder);
    }

    private static IEnumerable<DriveInfo> FixedDrives()
    {
        foreach (DriveInfo drive in DriveInfo.GetDrives())
        {
            bool ready;
            try
            {
                ready = drive.DriveType == DriveType.Fixed && drive.IsReady;
            }
            catch (IOException)
            {
                ready = false;
            }
            if (ready) yield return drive;
        }
    }
}

using System.Runtime.Versioning;
using Microsoft.Win32;

namespace OrthoStreamXP;

[SupportedOSPlatform("windows")]
internal static class WindowsDriver
{
    public static bool IsInstalled()
    {
        string? folder = Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\WinFsp", "InstallDir", null) as string
                         ?? Path.Join(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "WinFsp");
        return File.Exists(Path.Join(folder, "bin", "winfsp-x64.dll"));
    }
}

using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace OrthoStreamXP;

[SupportedOSPlatform("windows")]
internal sealed partial class WindowsWindowFocus(WindowsDesktop desktop) : IWindowFocus
{
    private const int SwRestore = 9;

    public FocusState Observe()
    {
        if (WindowsDesktop.RunningProcesses() is not { } running) return default;
        int? target = desktop.Target.Choose(running);
        if (running.Count > 0 && target is null) return default;
        if (target is { } pid && Window(pid) == 0) return default;
        return new(target, ProcessOf(GetForegroundWindow()));
    }

    public bool Activate(int processId)
    {
        if (ProcessOf(GetForegroundWindow()) != Environment.ProcessId) return false;
        nint window = Window(processId);
        if (window == 0 || ProcessOf(window) != processId) return false;
        if (IsIconic(window)) _ = ShowWindow(window, SwRestore);
        int? foreground = ProcessOf(GetForegroundWindow());
        return foreground == processId || (foreground == Environment.ProcessId && ProcessOf(window) == processId
            && SetForegroundWindow(window));
    }

    private static nint Window(int processId)
    {
        try
        {
            using Process process = Process.GetProcessById(processId);
            return process.MainWindowHandle;
        }
        catch (Exception ex) when (ex is Win32Exception or ArgumentException or InvalidOperationException)
        {
            return 0;
        }
    }

    private static int? ProcessOf(nint window) => window != 0
        && GetWindowThreadProcessId(window, out uint processId) != 0 && processId > 0 ? (int)processId : null;

    [LibraryImport("user32.dll")]
    private static partial nint GetForegroundWindow();

    [LibraryImport("user32.dll")]
    private static partial uint GetWindowThreadProcessId(nint window, out uint processId);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetForegroundWindow(nint window);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsIconic(nint window);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ShowWindow(nint window, int command);
}

using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using System.Xml.Linq;

namespace OrthoStreamXP;

[SupportedOSPlatform("macos")]
internal sealed partial class MacOsDesktop : IDesktop
{
    private const string BundleExecutableFolder = "/X-Plane.app/Contents/MacOS/";
    private readonly IStorage _storage;
    private readonly string _home, _applications;
    private readonly Func<bool, IReadOnlyList<DesktopDiscovery.ProcessSnapshot>?> _processes;
    private readonly Action<ProcessStartInfo> _run;
    internal SimulatorTarget Target { get; }

    public MacOsDesktop(IStorage storage) : this(storage, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        "/Applications", namedOnly => DesktopDiscovery.Processes(namedOnly, Executable), OpenCommand.Run) { }

    internal MacOsDesktop(IStorage storage, string home, string applications,
        Func<bool, IReadOnlyList<DesktopDiscovery.ProcessSnapshot>?> processes, Action<ProcessStartInfo> run)
    {
        _storage = storage;
        _home = home;
        _applications = applications;
        _processes = processes;
        _run = run;
        Target = new(storage, executable =>
            executable[..(executable.LastIndexOf(BundleExecutableFolder, StringComparison.Ordinal) + "/X-Plane.app".Length)]);
    }

    public IReadOnlyList<string> FindXPlaneFolders() => DesktopDiscovery.Installed(
        DesktopDiscovery.InstallRecords(Path.Join(_home, "Library", "Preferences")).Concat([
            Path.Join(_applications, "X-Plane 12"),
            Path.Join(_home, "X-Plane 12"),
            Path.Join(_home, "Desktop", "X-Plane 12"),
            Path.Join(_home, "Library", "Application Support", "Steam", "steamapps", "common", "X-Plane 12")
        ]), _storage);

    public string? XPlaneProgram(string? folder)
    {
        string? program = null;
        if (!string.IsNullOrWhiteSpace(folder))
        {
            string bundle = Path.Join(folder, "X-Plane.app");
            if (Directory.Exists(bundle)) program = Path.GetFullPath(bundle);
        }
        Target.Select(program);
        return program;
    }

    public IReadOnlyList<Simulator>? Running() => VerifiedProcesses()?.Select(process => process.Simulator).ToArray();

    internal IReadOnlyList<DesktopDiscovery.ProcessSnapshot>? VerifiedProcesses()
    {
        var named = _processes(true);
        var matches = named?.Where(IsSimulator).ToDictionary(process => process.Simulator.Id) ?? [];
        bool incomplete = named?.Any(process => process.Executable is null) == true;
        if (matches.Count > 0 && !incomplete) return matches.Values.ToArray();

        if (_processes(false) is not { } all)
            return matches.Count > 0 ? matches.Values.ToArray() : null;

        foreach (var process in all)
            if (IsSimulator(process)) matches.TryAdd(process.Simulator.Id, process);

        if (matches.Count == 0 && (incomplete || named is null)) return null;
        return matches.Values.ToArray();
    }

    public void StartXPlane(string program, string? arguments)
    {
        ProcessStartInfo command = OpenCommand.Launch(program, arguments);
        Target.Starting(program);
        _run(command);
    }
    public void Open(string target) => _run(OpenCommand.Open(target));
    public void Reveal(string file)
    {
        if (OpenCommand.Reveal(file) is { } command) _run(command);
    }

    private static bool IsSimulator(DesktopDiscovery.ProcessSnapshot process)
    {
        if (process.Executable is not { } path) return false;
        int offset = path.LastIndexOf(BundleExecutableFolder, StringComparison.Ordinal);
        if (offset < 0) return false;
        string name = path[(offset + BundleExecutableFolder.Length)..];
        if (!PortableName.IsValid(name)) return false;
        if (name == "X-Plane") return true;

        string plist = Path.Join(path[..offset], "X-Plane.app", "Contents", "Info.plist");
        try
        {
            return XDocument.Load(plist).Root?.Element("dict")?.Elements("key")
                .Any(key => key.Value == "CFBundleExecutable" && key.ElementsAfterSelf().FirstOrDefault() is { } value
                            && value.Name == "string" && value.Value == name) == true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Xml.XmlException)
        {
            return false;
        }
    }

    private static unsafe string? Executable(int pid)
    {
        const int capacity = 4096;
        byte* buffer = stackalloc byte[capacity];
        int length = ProcPidPath(pid, buffer, capacity);
        if (length <= 0 || length >= capacity) return null;
        return Encoding.UTF8.GetString(new ReadOnlySpan<byte>(buffer, length)).TrimEnd('\0');
    }

    [LibraryImport(DarwinNative.Lib, EntryPoint = "proc_pidpath")]
    private static unsafe partial int ProcPidPath(int pid, byte* buffer, uint capacity);
}

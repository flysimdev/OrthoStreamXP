using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using OrthoLifeXP.Overture;

namespace OrthoStreamXP.Setup;

/// <summary>Something sceneryobjects-build.exe is asked for.</summary>
internal abstract record WorkerRequest
{
    /// <summary>The command line it takes.</summary>
    public abstract IReadOnlyList<string> Arguments { get; }
}

/// <summary>The water of tiles by OpenStreetMap, a file for each in <paramref name="Folder"/>, for the photo tiles to be corrected by.</summary>
internal sealed record WaterRequest(string Folder, string Downloads, bool NewerMap, IReadOnlyList<string> Tiles) : WorkerRequest
{
    public override IReadOnlyList<string> Arguments =>
        ["--water", Folder, "--downloads", Downloads, .. NewerMap ? (string[])["--newer-map"] : [], .. Tiles];
}

/// <summary>What the Build tab's world objects ask sceneryobjects-build.exe to build.</summary>
/// <param name="Tiles">The tiles by name (+51+017), in the order they are to be made.</param>
/// <param name="Rebuild">Makes every layer anew, as OrthoLifeXP's "build" does, even where nothing changed.</param>
internal sealed record SceneryObjectsRequest(string XPlane, string Output, string Downloads, int TreeLevel, bool NewerMap, IReadOnlyList<string> Tiles, bool Rebuild = false) : WorkerRequest
{
    /// <summary>Lamps along every road and railway; tiles made with them lose them again when built without.</summary>
    public bool LampsEverywhere { get; init; }

    /// <summary>How many of the buildings OpenStreetMap lacks are added; tiles made with them lose them again when built without.</summary>
    public MoreBuildings MoreBuildings { get; init; }

    /// <summary>The packages whose DSFs are the ground of some tiles, in place of X-Plane's own, and the names of those tiles.</summary>
    public IReadOnlyList<(string Package, IReadOnlyList<string> Tiles)> Meshes { get; init; } = [];

    public override IReadOnlyList<string> Arguments =>
    [
        "--xplane", XPlane, "--out", Output, "--downloads", Downloads,
        "--canopy-level", TreeLevel.ToString(System.Globalization.CultureInfo.InvariantCulture),
        .. NewerMap ? (string[])["--newer-map"] : [],
        .. Rebuild ? (string[])["--rebuild"] : [],
        .. LampsEverywhere ? (string[])["--lamps-everywhere"] : [],
        .. MoreBuildings != MoreBuildings.Off ? (string[])["--more-buildings", MoreBuildings.ToString()] : [],
        .. Meshes.SelectMany(m => (string[])["--mesh", $"{m.Package}={string.Join(',', m.Tiles)}"]),
        .. Tiles,
    ];
}

/// <summary>
/// Runs the SceneryObjects engine in sceneryobjects-build.exe beside OrthoStreamXP, a process with the memory settings that engine is
/// fast with (server garbage collection, large arrays in the young heap), which would not suit the window streaming for X-Plane.
/// Its lines (<see cref="WorkerMessage"/>) are passed on as they come. Stopping asks it to stop after the step under way, and ends
/// it if it has not within <see cref="StopTimeout"/>. Should OrthoStreamXP end first, its input closes and it stops by itself.
/// </summary>
/// <param name="program">The path of sceneryobjects-build.exe.</param>
internal sealed class SceneryObjectsWorker(string program)
{
    public const string FileName = "sceneryobjects-build.exe";

    public static TimeSpan StopTimeout { get; } = TimeSpan.FromSeconds(30);

    /// <summary>sceneryobjects-build.exe next to orthostreamxp.exe, where the build and the installer put it.</summary>
    public static string DefaultPath => Path.Join(AppContext.BaseDirectory, FileName);

    /// <summary>Builds; returns when it ran to the end, whether or not every tile could be made (their messages say).</summary>
    /// <exception cref="OperationCanceledException">It was stopped.</exception>
    /// <exception cref="IOException">It could not be started, or could not start building (its own message).</exception>
    public async Task RunAsync(WorkerRequest request, IProgress<WorkerMessage> progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(progress);
        if (!File.Exists(program)) throw new FileNotFoundException($"{FileName} is missing beside OrthoStreamXP ({program}): install OrthoStreamXP again.", program);
        var start = new ProcessStartInfo(program)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = Path.GetDirectoryName(program)!,
        };
        foreach (string argument in request.Arguments) start.ArgumentList.Add(argument);

        Process process;
        try
        {
            process = Process.Start(start) ?? throw new IOException($"{FileName} could not be started.");
        }
        catch (Win32Exception ex)
        {
            throw new IOException($"{FileName} could not be started: {ex.Message}", ex);
        }
        using (process)
        {
            var errors = new StringBuilder();
            process.ErrorDataReceived += (_, e) =>
            {
                if (e.Data is not { } line) return;
                lock (errors) errors.AppendLine(line);
            };
            process.BeginErrorReadLine();

            using var killAfter = new CancellationTokenSource();
            using CancellationTokenRegistration kill = killAfter.Token.Register(() => Kill(process));
            using CancellationTokenRegistration ask = cancellationToken.Register(() =>
            {
                AskToStop(process);
                killAfter.CancelAfter(StopTimeout);
            });

            // Read to the end of its output: it ends when the process does (or is ended).
            while (await process.StandardOutput.ReadLineAsync(CancellationToken.None).ConfigureAwait(false) is { } line)
                progress.Report(WorkerMessage.Parse(line));
            await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);

            cancellationToken.ThrowIfCancellationRequested();
            if (process.ExitCode != 0)
            {
                string message;
                lock (errors) message = errors.ToString().Trim();
                throw new IOException(message.Length > 0 ? message : $"{FileName} ended with code {process.ExitCode}.");
            }
        }
    }

    private static void AskToStop(Process process)
    {
        try
        {
            process.StandardInput.WriteLine("stop");
            process.StandardInput.Close();
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or ObjectDisposedException)
        {
            // Gone already.
        }
    }

    private static void Kill(Process process)
    {
        try
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException)
        {
            // Gone already.
        }
    }
}

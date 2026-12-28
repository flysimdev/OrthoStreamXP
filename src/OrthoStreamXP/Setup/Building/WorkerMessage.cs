using System.Globalization;
using OrthoLifeXP.Downloads;

namespace OrthoStreamXP.Setup;

/// <summary>What a line of sceneryobjects-build.exe says.</summary>
internal enum WorkerMessageKind
{
    /// <summary>A line for the log.</summary>
    Log,
    /// <summary>The tile waits for its map to be downloaded.</summary>
    Waiting,
    /// <summary>The tile is being made.</summary>
    Building,
    /// <summary>The tile is made or was up to date; the text says how.</summary>
    Built,
    /// <summary>The tile could not be made; the text says why.</summary>
    Failed,
    /// <summary>How far the downloads are: the text is a <see cref="DownloadState"/> as numbers (<see cref="WorkerMessage.Downloads"/>).</summary>
    Downloads,
}

/// <summary>
/// A line sceneryobjects-build.exe writes to its output for the window, one per line: the kind, the tile (+51+017, empty for none) and
/// the text, with tabs between. This file is compiled into both programs.
/// </summary>
internal sealed record WorkerMessage(WorkerMessageKind Kind, string Tile, string Text)
{
    private const char Separator = '\t';

    public static WorkerMessage Log(string text) => new(WorkerMessageKind.Log, "", text);

    /// <summary>How far the downloads are: files, ended, sized, bytes expected, bytes received.</summary>
    public static WorkerMessage Downloads(DownloadState state) => new(WorkerMessageKind.Downloads, "",
        string.Create(CultureInfo.InvariantCulture, $"{state.Files} {state.Done} {state.Sized} {state.Expected} {state.Received}"));

    /// <summary>The state a <see cref="WorkerMessageKind.Downloads"/> message holds; null for any other.</summary>
    public DownloadState? DownloadState
    {
        get
        {
            if (Kind != WorkerMessageKind.Downloads) return null;
            string[] n = Text.Split(' ');
            return n.Length == 5
                   && int.TryParse(n[0], CultureInfo.InvariantCulture, out int files) && int.TryParse(n[1], CultureInfo.InvariantCulture, out int done)
                   && int.TryParse(n[2], CultureInfo.InvariantCulture, out int sized) && long.TryParse(n[3], CultureInfo.InvariantCulture, out long expected)
                   && long.TryParse(n[4], CultureInfo.InvariantCulture, out long received)
                ? new DownloadState(files, done, sized, expected, received)
                : null;
        }
    }

    /// <summary>The line; tabs and line breaks in the text become spaces.</summary>
    public string ToLine() => string.Join(Separator, Kind.ToString(), Tile, Flatten(Text));

    /// <summary>The message a line holds; anything else the program wrote is a line for the log.</summary>
    public static WorkerMessage Parse(string line)
    {
        ArgumentNullException.ThrowIfNull(line);
        string[] parts = line.Split(Separator, 3);
        return parts.Length == 3 && Enum.TryParse(parts[0], ignoreCase: false, out WorkerMessageKind kind) && Enum.IsDefined(kind)
            ? new WorkerMessage(kind, parts[1], parts[2])
            : Log(line.TrimEnd());
    }

    private static string Flatten(string text) => text.ReplaceLineEndings(" ").Replace(Separator, ' ').TrimEnd();
}

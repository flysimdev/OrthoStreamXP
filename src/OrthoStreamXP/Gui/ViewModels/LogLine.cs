namespace OrthoStreamXP.Gui;

/// <summary>A line of the Log page: time, kind (STEP, WARNING or ERROR) and text.</summary>
internal sealed record LogLine(string Time, string Level, string Text)
{
    public bool IsProblem => Level is "WARNING" or "ERROR";

    public static LogLine Parse(string line)
    {
        // "2026-10-25 21:05:58,742 INFO message"
        string[] parts = line.Split(' ', 4);
        return parts.Length == 4 && parts[1].Length >= 8
            ? new LogLine(parts[1][..8], parts[2], parts[3])
            : new LogLine("", "INFO", line);
    }

    public static LogLine Step(string message) => new(DateTime.Now.ToString("HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture), "STEP", message);
}

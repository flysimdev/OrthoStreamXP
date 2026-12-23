using System.Globalization;
using OrthoLifeXP.Downloads;

namespace OrthoStreamXP.Setup;

/// <summary>
/// The line under a build's progress bar that says how far the downloads of maps and tree heights are: files, bytes, speed over
/// the last seconds, and the time left once every file has told its size. Fed with the downloads' states as they come.
/// </summary>
internal sealed class DownloadLine
{
    /// <summary>The speed is that of so long: steady, yet following a change within seconds.</summary>
    private static readonly TimeSpan Window = TimeSpan.FromSeconds(5);

    private readonly Queue<(TimeSpan At, long Received)> _samples = new();

    /// <summary>The line for <paramref name="state"/>, seen at <paramref name="at"/> (from any fixed start); empty while nothing is downloaded.</summary>
    public string Add(DownloadState state, TimeSpan at)
    {
        _samples.Enqueue((at, state.Received));
        while (_samples.Count > 2 && at - _samples.Peek().At > Window) _samples.Dequeue();
        if (state.Files == 0) return "";
        if (state.Done >= state.Files) return Invariant($"Downloaded {state.Files:N0} {Files(state.Files)}, {Size(state.Received)}.");

        var (firstAt, firstReceived) = _samples.Peek();
        double seconds = (at - firstAt).TotalSeconds, speed = seconds > 0 ? Math.Max(0, state.Received - firstReceived) / seconds : 0;
        string total = state.IsSized ? Size(Math.Max(state.Expected, state.Received)) : "at least " + Size(Math.Max(state.Expected, state.Received));
        string line = Invariant($"Downloading maps and tree heights: {state.Done:N0} of {state.Files:N0} {Files(state.Files)} done, {Size(state.Received)} of {total}");
        if (seconds > 0) line += Invariant($", {speed / 1e6:F1} MB/s");
        if (state.IsSized && speed > 0) line += $", {Left((state.Expected - state.Received) / speed)}";
        return line;
    }

    private static string Files(int count) => count == 1 ? "file" : "files";

    private static string Size(long bytes) => bytes >= 1e9 ? Invariant($"{bytes / 1e9:F2} GB") : Invariant($"{bytes / 1e6:F0} MB");

    private static string Left(double seconds) => seconds switch
    {
        <= 0 => "nearly done",
        < 90 => "under 2 min left",
        < 3600 => Invariant($"about {Math.Round(seconds / 60):F0} min left"),
        _ => Invariant($"about {seconds / 3600:F1} h left"),
    };

    private static string Invariant(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
}

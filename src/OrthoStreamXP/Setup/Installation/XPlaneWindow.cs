namespace OrthoStreamXP.Setup;

/// <summary>Hands the foreground to X-Plane while keeping this window visible during startup.</summary>
internal static class XPlaneWindow
{
    private static readonly TimeSpan CheckEvery = TimeSpan.FromMilliseconds(250);

    public static Task<bool> HandOverAsync(TimeSpan settle, TimeSpan timeout, CancellationToken cancellationToken = default) =>
        HandOverAsync(settle, timeout, Platform.Current.Focus, TimeProvider.System, cancellationToken);

    internal static async Task<bool> HandOverAsync(TimeSpan settle, TimeSpan timeout, IWindowFocus focus,
        TimeProvider time, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        long started = time.GetTimestamp();
        long? inFrontSince = null;
        int? lastTarget = null;
        int? reportedActivation = null;
        int own = Environment.ProcessId;

        while (time.GetElapsedTime(started) < timeout)
        {
            cancellationToken.ThrowIfCancellationRequested();
            FocusState state = focus.Observe();
            if (state.Front is { } front && front != own && front != state.Target)
            {
                Log.Info("Another application came to the front while X-Plane started.");
                return false;
            }

            if (state.Target is { } target)
            {
                if (target != lastTarget) inFrontSince = null;
                lastTarget = target;
                if (state.Front == target)
                {
                    inFrontSince ??= time.GetTimestamp();
                    if (time.GetElapsedTime(inFrontSince.Value) >= settle)
                    {
                        Log.Info($"X-Plane's window is in front (after {time.GetElapsedTime(started).TotalSeconds:0} s)");
                        return true;
                    }
                }
                else if (state.Front == own)
                {
                    inFrontSince = null;
                    bool activated = focus.Activate(target);
                    if (reportedActivation != target)
                        Log.Info(activated ? "X-Plane activation was requested." : "X-Plane activation was declined.");
                    reportedActivation = target;
                }
            }
            else if (lastTarget is not null && state.Front is not null)
            {
                Log.Info("X-Plane quit while it started.");
                return false;
            }

            await Task.Delay(CheckEvery, time, cancellationToken).ConfigureAwait(true);
        }

        cancellationToken.ThrowIfCancellationRequested();
        Log.Info($"X-Plane's window did not settle in front within {timeout.TotalSeconds:0} s");
        return false;
    }
}

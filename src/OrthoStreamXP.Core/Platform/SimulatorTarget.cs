namespace OrthoStreamXP;

/// <summary>Chooses one simulator by installation, then by the launch we just requested.</summary>
internal sealed class SimulatorTarget(IStorage storage, Func<string, string> programOf)
{
    private readonly object _gate = new();
    private string? _selected;
    private DateTime? _launched;
    private bool _ambiguous;

    public void Select(string? program)
    {
        lock (_gate)
        {
            if (string.Equals(program, _selected, StringComparison.Ordinal)) return;
            _selected = program;
            _launched = null;
        }
    }

    public void Starting(string program)
    {
        lock (_gate)
        {
            _selected = program;
            _launched = DateTime.Now;
        }
    }

    public int? Choose(IReadOnlyList<DesktopDiscovery.ProcessSnapshot> running)
    {
        lock (_gate)
        {
            if (running.Count < 2)
            {
                _ambiguous = false;
                return running.Count == 0 ? null : running[0].Simulator.Id;
            }

            var selected = running.Where(FromSelectedInstallation).ToArray();
            int? id = selected.Length == 1 ? selected[0].Simulator.Id :
                RecentlyLaunched(selected.Length == 0 ? running : selected);
            if (id is null && !_ambiguous)
                Log.Warning("Several copies of X-Plane are running. The simulator window could not be identified.");
            _ambiguous = id is null;
            return id;
        }
    }

    private int? RecentlyLaunched(IReadOnlyList<DesktopDiscovery.ProcessSnapshot> running)
    {
        if (_launched is not { } requestedAt) return null;
        var started = running.Where(process => process.Simulator.StartedAt >= requestedAt).ToArray();
        return started.Length == 1 ? started[0].Simulator.Id : null;
    }

    private bool FromSelectedInstallation(DesktopDiscovery.ProcessSnapshot process)
    {
        if (_selected is not { } selected || process.Executable is not { } executable) return false;
        try
        {
            return storage.SamePath(selected, programOf(executable));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }
}

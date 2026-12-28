using OrthoStreamXP.Setup;

namespace OrthoStreamXP.Gui;

internal enum MountState
{
    Stopped,
    Starting,
    Running,
    Stopping,
}

/// <summary>What the person can do about a problem, shown as a button next to it.</summary>
internal enum ProblemAction
{
    None,
    OpenSettings,
    RunSetup,
    OpenCustomScenery,
    DownloadDriver,
}

/// <summary>A problem in plain words: what happened, and what to do about it.</summary>
internal sealed record UserProblem(string Title, string Message, ProblemAction Action = ProblemAction.None, string? ActionLabel = null);

/// <summary>Starts and stops the mount for the window, and turns failures into <see cref="UserProblem"/>s.</summary>
internal sealed class MountController(string? settingsPath = null, Func<IMountDriver>? driverFactory = null) : ObservableObject, IDisposable
{
    private readonly string _settingsPath = settingsPath ?? SettingsDocument.DefaultPath;
    private MountState _state;
    private UserProblem? _problem;
    private MountSession? _session;
    private Tuning.FlightReview? _lastReview;

    public MountState State
    {
        get => _state;
        private set
        {
            if (!Set(ref _state, value)) return;
            Raise(nameof(IsRunning));
            Raise(nameof(IsStopped));
            Raise(nameof(IsTransitioning));
            RelayCommand.Refresh();
        }
    }

    public bool IsRunning => State == MountState.Running;

    public bool IsStopped => State == MountState.Stopped;

    public bool IsTransitioning => State is MountState.Starting or MountState.Stopping;

    /// <summary>Why the last start failed, until the next start.</summary>
    public UserProblem? Problem
    {
        get => _problem;
        private set => Set(ref _problem, value);
    }

    /// <summary>The settings the running mount started with.</summary>
    public MountSettings? Running => _session?.Settings;

    /// <summary>The settings file's values when the running mount started (null when stopped).</summary>
    public IReadOnlyDictionary<string, string>? StartedWith { get; private set; }

    /// <summary>
    /// The settings changed in the file since the running mount started, by the names the window gives them; empty
    /// when stopped or nothing changed. They take effect at the next start.
    /// </summary>
    public IReadOnlyList<string> ChangedSinceStart()
    {
        if (StartedWith is not { } started || State != MountState.Running) return [];
        string path = _settingsPath;
        DateTime written = File.Exists(path) ? File.GetLastWriteTimeUtc(path) : default;
        if (_changes is { } known && known.Written == written) return known.Names;
        IReadOnlyDictionary<string, string> now = SettingsDocument.Load(path).Values();
        IReadOnlyList<string> names = SettingNames.Of(started.Keys.Union(now.Keys)
            .Where(key => !SettingNames.NotForStreaming.Contains(key))
            .Where(key => !(started.TryGetValue(key, out string? a) && now.TryGetValue(key, out string? b) && a == b)));
        _changes = (written, names);
        return names;
    }

    private (DateTime Written, IReadOnlyList<string> Names)? _changes;

    /// <summary>Stops and starts again, with the settings as the file has them now.</summary>
    public async Task RestartAsync()
    {
        await StopAsync().ConfigureAwait(true);
        await StartAsync().ConfigureAwait(true);
    }

    /// <summary>X-Plane was already running when the mount started, so it has not seen the photo scenery.</summary>
    public bool XPlaneWasRunningAtStart { get; private set; }

    /// <summary>When the running mount started.</summary>
    public DateTime StartedAt { get; private set; }

    public MountStatus? Status() => _session?.Status();

    /// <summary>The flight report of the session stopped last in this window (null before one stops, or without a flight).</summary>
    public Tuning.FlightReport? LastReport { get; private set; }

    /// <summary>The flight tuning's review of the session stopped last in this window (null before one stops).</summary>
    public Tuning.FlightReview? LastReview
    {
        get => _lastReview;
        private set => Set(ref _lastReview, value);
    }

    private readonly Lock _operations = new();
    private readonly CancellationTokenSource _forcedStartupStop = new();
    private Task<(MountSession Session, IReadOnlyDictionary<string, string> Values)>? _workerStart;
    private Task? _starting, _pendingStop, _cleanup;
    private readonly List<Task> _detachedSessions = [];
    private int _preventStarts;

    public bool StartsBlocked => Volatile.Read(ref _preventStarts) != 0;
    public void BlockStarts() => Interlocked.Exchange(ref _preventStarts, 1);
    public void AllowStarts() => Interlocked.Exchange(ref _preventStarts, 0);

    public Task StartAsync()
    {
        lock (_operations)
        {
            if (StartsBlocked || State != MountState.Stopped || _starting is { IsCompleted: false })
                return _starting ?? Task.CompletedTask;
            CancellationToken token = _forcedStartupStop.Token;
            _cleanup = null;
            _workerStart = Task.Run(() =>
            {
                IMountDriver driver = driverFactory?.Invoke() ?? MountDrivers.Current;
                DesktopDriver status = DesktopDriver.Probe(driver);
                if (!status.Available) throw new MissingDriverException(status);
                string path = _settingsPath;
                SettingsDocument document = SettingsDocument.Load(path);
                MountSettings settings = MountSettings.FromValues(document.Parse(), console: false);
                Log.Configure(settings.LogOutput, settings.LogPath, settings.LogDetail);
                if (settings.LogOutput.HasFlag(LogOutput.File)) Log.Info($"Log file: {settings.LogPath}{(settings.LogDetail ? " (detailed)" : "")}");
                Log.Info($"Settings file: {path}");
                return (MountSession.Start(settings, driver, token), document.Values());
            }, token);

            // Register the publishing task before State subscribers can request a stop.
            var published = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _starting = published.Task;
            Problem = null;
            LastReview = null;
            State = MountState.Starting;
            Log.Step("Starting OrthoStreamXP");
            UiWork.Observe(() => PublishStartAsync(_workerStart, published));
            return _starting;
        }
    }

    private async Task PublishStartAsync(Task<(MountSession Session, IReadOnlyDictionary<string, string> Values)> started,
        TaskCompletionSource published)
    {
        try
        {
            var result = await started.ConfigureAwait(true);
            _session = result.Session;
            StartedWith = result.Values;
            _changes = null;
            XPlaneWasRunningAtStart = SystemCheck.IsXPlaneRunning() == true;
            StartedAt = DateTime.Now;
            State = MountState.Running;
            UiWork.Observe(() => ObserveCompletionAsync(result.Session));
        }
        catch (OperationCanceledException) when (_forcedStartupStop.IsCancellationRequested)
        {
            TrackStartupRollback(started.Exception?.GetBaseException());
            State = MountState.Stopped;
        }
        catch (Exception ex)
        {
            TrackStartupRollback(ex);
            Log.Error("OrthoStreamXP could not start", ex);
            Problem = ex is MissingDriverException missing
                ? new UserProblem("The filesystem driver is unavailable", missing.Driver.Remediation,
                    ProblemAction.DownloadDriver, missing.Driver.DownloadLabel)
                : Explain(ex);
            State = _session is null ? MountState.Stopped : MountState.Running;
        }
        finally
        {
            published.TrySetResult();
        }
    }

    private void TrackStartupRollback(Exception? error)
    {
        if (error?.Data[nameof(MountSession.CleanupCompletion)] is Task cleanup) TrackDetached(cleanup);
    }

    private void TrackDetached(Task cleanup)
    {
        _detachedSessions.RemoveAll(task => task.IsCompletedSuccessfully);
        if (!cleanup.IsCompletedSuccessfully) _detachedSessions.Add(cleanup);
    }

    public async Task VerifyStoppedForUpdateAsync()
    {
        if (!IsStopped || _session is not null)
            throw new InvalidOperationException("Stop all scenery mounts before installing the update.");
        await Task.WhenAll(_detachedSessions).WaitAsync(TimeSpan.FromSeconds(15)).ConfigureAwait(true);
    }

    public Task WhenStableAsync() => _pendingStop is { IsCompleted: false } stop ? stop : _starting ?? Task.CompletedTask;

    public Task StopAsync(bool hurry = false)
    {
        if (_pendingStop is { IsCompleted: false })
        {
            if (hurry && _session is { } active) UiWork.Observe(() => CleanUpAsync(active, hurry: true));
            return _pendingStop;
        }
        return _pendingStop = StopCoreAsync(hurry);
    }

    // Only this path is used by OS callbacks. It can complete while the UI is blocked in a native callback or dialog.
    public async Task StopForSessionEndAsync()
    {
        BlockStarts();
        await _forcedStartupStop.CancelAsync().ConfigureAwait(false);
        Task<(MountSession Session, IReadOnlyDictionary<string, string> Values)>? starting;
        lock (_operations) starting = _workerStart;
        if (starting is null) return;
        MountSession session;
        try
        {
            (session, _) = await starting.ConfigureAwait(false);
        }
        catch (Exception ex) when (!ex.Data.Contains("Mount cleanup"))
        {
            return; // Startup either never mounted or completed its rollback.
        }
        await CleanUpAsync(session, hurry: true).ConfigureAwait(false);
    }

    private Task CleanUpAsync(MountSession session, bool hurry)
    {
        lock (_operations)
        {
            if (hurry)
            {
                Task expedited = session.StopAsync(hurry: true);
                if (_cleanup is null || _cleanup.IsFaulted || _cleanup.IsCanceled) _cleanup = FinishAsync(expedited);
            }
            return _cleanup is null || _cleanup.IsFaulted || _cleanup.IsCanceled
                ? _cleanup = FinishAsync(session.StopAsync())
                : _cleanup;
        }

        async Task FinishAsync(Task stop)
        {
            await stop.ConfigureAwait(false);
            // A hurried stop returns once detached. MountSession retains its workers until they finish.
            session.Dispose();
        }
    }

    private async Task StopCoreAsync(bool hurry)
    {
        await Task.Yield();
        if (_starting is { } starting) await starting.ConfigureAwait(true);
        if (_session is not { } session) return;
        State = MountState.Stopping;
        try
        {
            await CleanUpAsync(session, hurry).ConfigureAwait(true);
            Log.Step("OrthoStreamXP stopped: the photo scenery is no longer shown to X-Plane");
            LastReview = session.Review;
            LastReport = session.Report;
            TrackDetached(session.CleanupCompletion);
            _session = null;
            StartedWith = null;
            State = MountState.Stopped;
        }
        catch (Exception ex)
        {
            Log.Error("OrthoStreamXP could not finish stopping", ex);
            Problem = new UserProblem("The scenery could not be unmounted", ex.Message);
            State = MountState.Running;
        }
    }

    private async Task ObserveCompletionAsync(MountSession session)
    {
        try
        {
            await session.Completion.ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            if (!ReferenceEquals(_session, session) || State != MountState.Running) return;
            Problem = new UserProblem("The scenery disconnected", ex.Message);
            await StopAsync(hurry: true).ConfigureAwait(true);
        }
    }

    public void Dispose() => _forcedStartupStop.Dispose();

    private sealed class MissingDriverException(DesktopDriver driver) : Exception(driver.Status)
    {
        public DesktopDriver Driver { get; } = driver;
    }

    /// <summary>Turns a start failure into words and a way out.</summary>
    internal static UserProblem Explain(Exception ex)
    {
        string message = ex.Message;
        if (ex is SettingsException)
        {
            if (message.StartsWith(MountSettings.InCustomScenery, StringComparison.Ordinal))
                return new UserProblem("Your scenery packages are in Custom Scenery", SystemCheck.InCustomSceneryExplanation,
                    ProblemAction.OpenSettings, "Open settings");
            if (message.Contains("must not already exist", StringComparison.Ordinal))
            {
                if (message.Contains("mounted volume", StringComparison.Ordinal))
                    return new UserProblem("A scenery folder is in the way", message, ProblemAction.OpenCustomScenery, "Open Custom Scenery");
                string folder = message[(message.IndexOf(": ", StringComparison.Ordinal) + 2)..];
                int end = folder.IndexOf(" (", StringComparison.Ordinal);
                string name = Path.GetFileName(end > 0 ? folder[..end] : folder);
                return new UserProblem("A scenery folder is in the way",
                    $"X-Plane's Custom Scenery folder already has a folder called {name}. Usually another program still shows that package " +
                    "there: close it and press Start again. If it is a real folder, move or rename it.",
                    ProblemAction.OpenCustomScenery, "Open Custom Scenery");
            }
            if (message.Contains("Setting required", StringComparison.Ordinal) || message.Contains("give either", StringComparison.Ordinal))
                return new UserProblem("Setup is not finished",
                    "OrthoStreamXP needs to know where X-Plane, your scenery packages and the cache are.", ProblemAction.RunSetup, "Run setup");
            if (message.Contains("Base packages folder", StringComparison.Ordinal) || message.Contains("No scenery packages", StringComparison.Ordinal))
                return new UserProblem("Your scenery packages were not found",
                    "The scenery packages folder is missing or has no packages in it. Choose the folder that holds them.",
                    ProblemAction.OpenSettings, "Open settings");
            if (message.Contains("Not an X-Plane folder", StringComparison.Ordinal))
                return new UserProblem("X-Plane was not found",
                    "The X-Plane folder in the settings has no Custom Scenery folder. Choose the folder X-Plane is installed in.",
                    ProblemAction.OpenSettings, "Open settings");
            return new UserProblem("A setting needs attention", message, ProblemAction.OpenSettings, "Open settings");
        }
        if (OperatingSystem.IsWindows() && (ex is DllNotFoundException or TypeInitializationException or BadImageFormatException
            || message.Contains("winfsp", StringComparison.OrdinalIgnoreCase)))
            return new UserProblem("WinFsp could not show the scenery",
                $"{message} If you installed WinFsp or OrthoStreamXP since Windows last started, restart your computer. Otherwise installing (or repairing) WinFsp usually fixes this.", ProblemAction.DownloadDriver, "Get WinFsp");
        if (message.Contains("must not already exist", StringComparison.Ordinal))
            return new UserProblem("A scenery folder is in the way", message, ProblemAction.OpenCustomScenery, "Open Custom Scenery");
        if (ex is UnauthorizedAccessException)
            return new UserProblem("A folder cannot be written",
                $"{message} Choose a cache folder you can write to, such as one in your user folder.", ProblemAction.OpenSettings, "Open settings");
        return new UserProblem("OrthoStreamXP could not start", message);
    }
}

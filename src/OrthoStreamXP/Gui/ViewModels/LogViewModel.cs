using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Windows.Input;
using Avalonia.Threading;
using OrthoStreamXP.Setup;

namespace OrthoStreamXP.Gui;

/// <summary>
/// The Log page: the major steps (OrthoStreamXP started, running, stopped, X-Plane connected, the flight's report) and every
/// warning and error, newest in view. Everything else is only in the log file, in the log folder.
/// </summary>
internal sealed class LogViewModel : ObservableObject, IPage, IDisposable
{
    private const int MaxLines = 2000;
    private readonly ConcurrentQueue<LogLine> _incoming = new();
    private readonly ObservableCollection<LogLine> _visible = [];
    private readonly DispatcherTimer? _timer;
    private string _search = "";

    public LogViewModel(bool startTimer = true)
    {
        View = new(_visible);
        Log.StepSink += OnStep;
        Log.Sink += OnLog;
        if (startTimer)
        {
            _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            _timer.Tick += OnTick;
            _timer.Start();
        }
        OpenFolder = new RelayCommand(() =>
        {
            Directory.CreateDirectory(AppPaths.Logs);
            Shell.Open(AppPaths.Logs);
        });
    }

    public ObservableCollection<LogLine> Lines { get; } = [];
    public ReadOnlyObservableCollection<LogLine> View { get; }
    public ICommand OpenFolder { get; }

    /// <summary>Raised after new lines arrive, so the view can scroll to the newest one.</summary>
    public event EventHandler? LinesAdded;

    public string Search
    {
        get => _search;
        set
        {
            if (!Set(ref _search, value ?? "")) return;
            _visible.Clear();
            foreach (LogLine line in Lines)
                if (Matches(line)) _visible.Add(line);
        }
    }

    public void OnShown()
    {
    }

    private bool Matches(LogLine line) => line.Text.Contains(_search, StringComparison.OrdinalIgnoreCase);

    private void OnStep(string message) => _incoming.Enqueue(LogLine.Step(message));

    private void OnLog(string text)
    {
        LogLine line = LogLine.Parse(text);
        if (line.IsProblem) _incoming.Enqueue(line);
    }

    private void OnTick(object? sender, EventArgs e) => Drain();

    internal void Drain()
    {
        if (!_incoming.TryDequeue(out LogLine? line)) return;
        do
        {
            Lines.Add(line);
            if (Matches(line)) _visible.Add(line);
        }
        while (_incoming.TryDequeue(out line));

        while (Lines.Count > MaxLines)
        {
            bool wasVisible = Matches(Lines[0]);
            Lines.RemoveAt(0);
            if (wasVisible) _visible.RemoveAt(0);
        }
        LinesAdded?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose()
    {
        if (_timer is not null)
        {
            _timer.Stop();
            _timer.Tick -= OnTick;
        }
        Log.StepSink -= OnStep;
        Log.Sink -= OnLog;
    }
}

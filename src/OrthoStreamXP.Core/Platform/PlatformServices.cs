namespace OrthoStreamXP;

internal readonly record struct DataPaths(string Root, string Logs);

internal interface IStorage
{
    DataPaths Paths { get; }
    long? FreeBytes(string? folder);
    bool SamePath(string a, string b);
    bool IsWithinOrEqual(string folder, string parent);
}

internal readonly record struct Simulator(int Id, DateTime? StartedAt);

internal interface IDesktop
{
    IReadOnlyList<string> FindXPlaneFolders();
    string? XPlaneProgram(string? folder);
    IReadOnlyList<Simulator>? Running();
    void StartXPlane(string program, string? arguments);
    void Open(string target);
    void Reveal(string file);
}

internal readonly record struct FocusState(int? Target, int? Front);

internal interface IWindowFocus
{
    FocusState Observe();
    bool Activate(int processId);
}

internal readonly record struct MemoryReading(long Total, long Available, int LoadPercent);

internal interface IMetrics
{
    (long Idle, long Total)? Cpu();
    MemoryReading? Memory();
    long? GraphicsBudget();
}

internal interface IInstance : IAsyncDisposable
{
    bool IsPrimary { get; }
    Task WatchAsync(Action activate, CancellationToken cancellationToken);
}

internal interface IInstanceFactory
{
    ValueTask<IInstance> AcquireOrSignalAsync(string root, CancellationToken cancellationToken);
}

internal sealed record PlatformServices(IStorage Storage, IDesktop Desktop, IWindowFocus Focus, IMetrics Metrics,
    IInstanceFactory Instances);

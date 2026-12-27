using OrthoStreamXP.Scenery;

namespace OrthoStreamXP;

internal readonly record struct DriverInfo(string Name, bool Installed, Uri Help, string? Problem);

internal interface IMountDriver
{
    DriverInfo Detect();
    ISceneryMountHost Create(SceneryFileOperations files, string volumeLabel);
}

internal interface ISceneryMountHost : IDisposable
{
    void Mount(string mountpoint, int threads);
    void Unmount();
    Task Completion { get; }
}

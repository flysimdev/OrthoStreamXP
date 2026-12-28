using OrthoStreamXP;
using OrthoStreamXP.Textures;

if (args is ["bc1-fallback", string inputPath, string outputPath])
{
    if (IspcBc1.IsAvailable || Dds.Encoder != "range-fit")
    {
        Console.Error.WriteLine($"Expected range-fit, got {Dds.Encoder}.");
        return 2;
    }

    byte[] rgb = File.ReadAllBytes(inputPath);
    File.WriteAllBytes(outputPath, Dds.Encode(rgb, 13, 7, workers: 1, out _, out _));
    Console.WriteLine(Dds.Encoder);
    return 0;
}

if (args is ["appkit"] && OperatingSystem.IsMacOS())
{
    // The first managed thread is the process main thread. Observe before any asynchronous wait.
    FocusState observation = Platform.Current.Focus.Observe();
    Console.WriteLine($"APPKIT_FRONT={observation.Front}");
    return observation.Front is null ? 2 : 0;
}

if (args is not ["instance", string root, string name]) return 2;
IInstanceFactory factory = OperatingSystem.IsWindows() ? new WindowsInstanceFactory(name) : Platform.Current.Instances;
await using IInstance instance = await factory.AcquireOrSignalAsync(root, CancellationToken.None).ConfigureAwait(false);
if (!instance.IsPrimary)
{
    Console.WriteLine("SECONDARY");
    return 0;
}

Console.WriteLine("READY");
using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(1));
await instance.WatchAsync(() => Console.WriteLine("ACTIVATED"), deadline.Token).ConfigureAwait(false);
return 0;

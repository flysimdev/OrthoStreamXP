namespace OrthoStreamXP;

internal static class MetalBudget
{
    internal static long? Read(Func<nint> pushPool, Func<nint> createDevice, Func<nint, ulong?> workingSet,
        Action<nint> releaseDevice, Action<nint> popPool)
    {
        nint pool = pushPool();
        try
        {
            nint device = createDevice();
            if (device == 0) return null;

            // MTLCreateSystemDefaultDevice returns a retained device.
            try
            {
                return workingSet(device) is > 0 and <= long.MaxValue and { } bytes ? (long)bytes : null;
            }
            finally
            {
                releaseDevice(device);
            }
        }
        finally
        {
            popPool(pool);
        }
    }
}

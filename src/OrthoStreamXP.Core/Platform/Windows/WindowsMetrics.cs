using Microsoft.Win32;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace OrthoStreamXP;

[SupportedOSPlatform("windows")]
internal sealed partial class WindowsMetrics : IMetrics
{
    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint Length, MemoryLoad;
        public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtendedVirtual;
    }

    public (long Idle, long Total)? Cpu() =>
        GetSystemTimes(out long idle, out long kernel, out long user) ? (idle, kernel + user) : null;

    public MemoryReading? Memory()
    {
        var status = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        return GlobalMemoryStatusEx(ref status)
            ? new((long)status.TotalPhys, (long)status.AvailPhys, (int)status.MemoryLoad) : null;
    }

    public long? GraphicsBudget()
    {
        try
        {
            using RegistryKey? cards = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
            if (cards is null) return null;
            long best = 0;
            foreach (string name in cards.GetSubKeyNames())
            {
                object? value;
                try
                {
                    using RegistryKey? card = cards.OpenSubKey(name);
                    value = card?.GetValue("HardwareInformation.qwMemorySize") ?? card?.GetValue("HardwareInformation.MemorySize");
                }
                catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException)
                {
                    continue; // a key Windows keeps to itself ("Properties"): not a card
                }
                long bytes = value switch
                {
                    long l => l,
                    int i => (uint)i,
                    byte[] { Length: >= 8 } b => BitConverter.ToInt64(b),
                    byte[] { Length: >= 4 } b => BitConverter.ToUInt32(b),
                    _ => 0,
                };
                best = Math.Max(best, bytes);
            }
            return best > 0 ? best : null;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return null;
        }
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetSystemTimes(out long idle, out long kernel, out long user);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GlobalMemoryStatusEx(ref MemoryStatusEx status);
}

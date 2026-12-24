using System.Runtime.InteropServices;

namespace SprintEngine;

public static class RamCalc
{
    public const int MinAutoMb = 2048;
    public const int MaxAutoMb = 4096;

    /// <summary>
    /// Returns ram_mb from config when it is greater than 0.
    /// Otherwise uses 50% of total system RAM, clamped to 2048..4096 MB.
    /// </summary>
    private static bool _loggedAutoRam;

    public static int Compute(int configuredMb)
    {
        if (configuredMb > 0)
            return configuredMb;

        ulong totalBytes = GetTotalPhysicalMemory();
        long totalMb = (long)(totalBytes / (1024UL * 1024UL));
        long half = totalMb / 2;
        long ram = Math.Clamp(half, MinAutoMb, MaxAutoMb);
        if (!_loggedAutoRam)
        {
            _loggedAutoRam = true;
            Log.Info($"Auto RAM: system={totalMb} MB, chosen={ram} MB");
        }
        return (int)ram;
    }

    public static ulong GetTotalPhysicalMemory()
    {
        try
        {
            var status = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
            if (GlobalMemoryStatusEx(ref status))
                return status.TotalPhys;
        }
        catch (Exception ex)
        {
            Log.Warn("Could not read system memory size: " + ex.Message);
        }
        return 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhys;
        public ulong AvailPhys;
        public ulong TotalPageFile;
        public ulong AvailPageFile;
        public ulong TotalVirtual;
        public ulong AvailVirtual;
        public ulong AvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx buffer);
}

using System.Runtime.InteropServices;

sealed class MachineStatus
{
    private readonly object gate = new();
    private (ulong Idle, ulong Total)? prior;
    private int? lastCpu;

    public MachineSnapshot Read()
    {
        lock (gate)
        {
            if (GetSystemTimes(out var idle, out var kernel, out var user))
            {
                var total = kernel.Value + user.Value;
                if (prior is { } previous && total > previous.Total && idle.Value >= previous.Idle)
                {
                    var usage = 1 - (idle.Value - previous.Idle) / (double)(total - previous.Total);
                    lastCpu = (int)Math.Round(Math.Clamp(usage, 0, 1) * 100);
                }
                prior = (idle.Value, total);
            }
            var memory = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
            var hasMemory = GlobalMemoryStatusEx(ref memory);
            return new MachineSnapshot(lastCpu, hasMemory ? (int)memory.Load : null,
                hasMemory ? memory.TotalPhysical : null, hasMemory ? memory.TotalPhysical - memory.AvailablePhysical : null);
        }
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemTimes(out FileTime idle, out FileTime kernel, out FileTime user);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatus memory);

    [StructLayout(LayoutKind.Sequential)]
    private struct FileTime { public uint Low, High; public readonly ulong Value => ((ulong)High << 32) | Low; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length, Load;
        public ulong TotalPhysical, AvailablePhysical, TotalPage, AvailablePage, TotalVirtual, AvailableVirtual, Extended;
    }
}

record MachineSnapshot(int? CpuPercent, int? MemoryPercent, ulong? TotalMemory, ulong? UsedMemory);

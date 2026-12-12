using System.Diagnostics;
using System.Runtime.InteropServices;

namespace PhotoArchive.Infrastructure;

public sealed class PreprocessingResources : IDisposable
{
    private readonly Process process = Process.GetCurrentProcess();
    private readonly int processorCount = Environment.ProcessorCount;
    private readonly long initialMemoryBudget = AvailableMemory() * 3 / 4;
    private CpuSample? previousSample;
    private int workers;

    public PreprocessingResources()
    {
        workers = ProcessorLimit;
        previousSample = ReadCpu();
    }

    public int ProcessorLimit => Math.Max(1, processorCount * 3 / 4);

    public int Workers()
    {
        var current = ReadCpu();
        if (previousSample is { } previous && current is { } sample
            && sample.Total - previous.Total >= TimeSpan.TicksPerSecond * (long)processorCount)
        {
            var elapsed = sample.Total - previous.Total;
            var otherBusy = Math.Clamp(
                (double)(elapsed - (sample.Idle - previous.Idle) - (sample.Process - previous.Process)) / elapsed,
                0, 1);
            var target = Math.Max(1, (int)(processorCount * (1 - otherBusy) * 0.75));
            workers = Math.Min(target, workers + 1);
            previousSample = current;
        }

        return workers;
    }

    public long MemoryBudget => Math.Min(initialMemoryBudget, AvailableMemory() * 3 / 4);

    private CpuSample? ReadCpu() =>
        OperatingSystem.IsWindows() && GetSystemTimes(out var idle, out var kernel, out var user)
            ? new CpuSample(idle, kernel + user, process.TotalProcessorTime.Ticks)
            : null;

    private static long AvailableMemory()
    {
        var status = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        if (OperatingSystem.IsWindows() && GlobalMemoryStatusEx(ref status))
        {
            return (long)status.AvailablePhysical;
        }

        var memory = GC.GetGCMemoryInfo();
        return Math.Max(0, memory.TotalAvailableMemoryBytes - memory.MemoryLoadBytes);
    }

    public void Dispose() => process.Dispose();

    private readonly record struct CpuSample(long Idle, long Total, long Process);

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length;
        public uint Load;
        public ulong TotalPhysical;
        public ulong AvailablePhysical;
        public ulong TotalPageFile;
        public ulong AvailablePageFile;
        public ulong TotalVirtual;
        public ulong AvailableVirtual;
        public ulong AvailableExtendedVirtual;
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
}

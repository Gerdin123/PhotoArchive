using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using PhotoArchive.App.Diagnostics;

namespace PhotoArchive.App.Review;

internal sealed class WindowsChildProcessJob(SafeFileHandle handle) : IDisposable
{
    private const int BasicAccountingInformation = 1;
    private const int ExtendedLimitInformation = 9;
    private const uint KillOnJobClose = 0x00002000;
    private const uint LimitProcessMemory = 0x00000100;

    public static WindowsChildProcessJob? TryAttach(Process process, IApplicationLogger logger, nuint memoryLimit = 0)
    {
        if (!OperatingSystem.IsWindows() || process.HasExited)
        {
            return null;
        }

        var job = CreateJobObjectW(IntPtr.Zero, IntPtr.Zero);
        var limits = new ExtendedLimits
        {
            Basic = new BasicLimits { Flags = KillOnJobClose | (memoryLimit == 0 ? 0 : LimitProcessMemory) },
            ProcessMemoryLimit = memoryLimit
        };
        if (!job.IsInvalid
            && SetInformationJobObject(job, ExtendedLimitInformation, ref limits, (uint)Marshal.SizeOf<ExtendedLimits>())
            && AssignProcessToJobObject(job, process.SafeHandle))
        {
            return new WindowsChildProcessJob(job);
        }

        var error = Marshal.GetLastWin32Error();
        job.Dispose();
        if (!process.HasExited)
        {
            logger.Warning(nameof(WindowsChildProcessJob), $"Could not attach child process {process.Id} to a Windows job ({error}).");
        }

        return null;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        if (GetActiveProcessCount() == 0)
        {
            return;
        }

        if (!TerminateJobObject(handle, 1))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        while (GetActiveProcessCount() > 0)
        {
            await Task.Delay(25, cancellationToken);
        }
    }

    public void Dispose() => handle.Dispose();

    private uint GetActiveProcessCount()
    {
        if (!QueryInformationJobObject(handle, BasicAccountingInformation, out var accounting,
            (uint)Marshal.SizeOf<BasicAccounting>(), IntPtr.Zero))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        return accounting.ActiveProcesses;
    }

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateJobObjectW(IntPtr attributes, IntPtr name);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetInformationJobObject(SafeFileHandle job, int informationClass, ref ExtendedLimits information, uint length);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryInformationJobObject(SafeFileHandle job, int informationClass, out BasicAccounting information, uint length, IntPtr returnLength);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AssignProcessToJobObject(SafeFileHandle job, SafeProcessHandle process);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TerminateJobObject(SafeFileHandle job, uint exitCode);

    [StructLayout(LayoutKind.Sequential)]
    private struct BasicLimits
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint Flags;
        public nuint MinimumWorkingSetSize;
        public nuint MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public nuint Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ExtendedLimits
    {
        public BasicLimits Basic;
        public ulong ReadOperations;
        public ulong WriteOperations;
        public ulong OtherOperations;
        public ulong ReadBytes;
        public ulong WrittenBytes;
        public ulong OtherBytes;
        public nuint ProcessMemoryLimit;
        public nuint JobMemoryLimit;
        public nuint PeakProcessMemoryUsed;
        public nuint PeakJobMemoryUsed;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BasicAccounting
    {
        public long TotalUserTime;
        public long TotalKernelTime;
        public long ThisPeriodTotalUserTime;
        public long ThisPeriodTotalKernelTime;
        public uint TotalPageFaultCount;
        public uint TotalProcesses;
        public uint ActiveProcesses;
        public uint TotalTerminatedProcesses;
    }
}

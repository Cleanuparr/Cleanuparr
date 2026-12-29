using System.Runtime.InteropServices;

namespace Cleanuparr.StressTests.Driver;

internal static class MacProcessInfo
{
    private const int ProcPidTaskInfo = 4;

    [DllImport("libproc.dylib", EntryPoint = "proc_pidinfo")]
    private static extern int ProcPidInfo(
        int pid,
        int flavor,
        ulong argument,
        out MacTaskInfo buffer,
        int bufferSize);

    public static ProcessSample Read(int pid)
    {
        int size = Marshal.SizeOf<MacTaskInfo>();
        int written = ProcPidInfo(pid, ProcPidTaskInfo, 0, out MacTaskInfo info, size);
        if (written <= 0)
        {
            throw new InvalidOperationException($"proc_pidinfo failed for process {pid}");
        }

        long cpuUsec = checked((long)((info.TotalUserTime + info.TotalSystemTime) / 1000UL));
        return new ProcessSample(checked((long)info.ResidentSize), cpuUsec);
    }
}

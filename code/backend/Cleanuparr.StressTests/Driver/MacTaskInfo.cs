using System.Runtime.InteropServices;

namespace Cleanuparr.StressTests.Driver;

[StructLayout(LayoutKind.Sequential)]
internal struct MacTaskInfo
{
    public ulong VirtualSize;
    public ulong ResidentSize;
    public ulong TotalUserTime;
    public ulong TotalSystemTime;
    public ulong ThreadsUserTime;
    public ulong ThreadsSystemTime;
    public int Policy;
    public int Faults;
    public int Pageins;
    public int CowFaults;
    public int MessagesSent;
    public int MessagesReceived;
    public int SyscallsMach;
    public int SyscallsUnix;
    public int ContextSwitches;
    public int ThreadCount;
    public int RunningThreads;
    public int Priority;
}

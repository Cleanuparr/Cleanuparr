using System.Runtime.InteropServices;

namespace Cleanuparr.StressTests.Driver;

internal static class NativeSignal
{
    public const int SigTerm = 15;

    [DllImport("libc", EntryPoint = "kill", SetLastError = true)]
    private static extern int Kill(int pid, int signal);

    public static bool SendTerminate(int pid)
    {
        return Kill(pid, SigTerm) == 0;
    }
}

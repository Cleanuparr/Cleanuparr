using System.Diagnostics;

namespace Cleanuparr.StressTests.Driver;

public static class ProcessTermination
{
    public static async Task TerminateAsync(Process process, TimeSpan timeout)
    {
        if (process.HasExited)
        {
            return;
        }

        if (OperatingSystem.IsWindows())
        {
            process.Kill(true);
            await WaitForExitAsync(process, timeout);
            return;
        }

        NativeSignal.SendTerminate(process.Id);

        bool exited = await WaitForExitAsync(process, timeout);
        if (!exited && !process.HasExited)
        {
            process.Kill(true);
            await WaitForExitAsync(process, TimeSpan.FromSeconds(5));
        }
    }

    private static async Task<bool> WaitForExitAsync(Process process, TimeSpan timeout)
    {
        using CancellationTokenSource cancellation = new(timeout);
        try
        {
            await process.WaitForExitAsync(cancellation.Token);
            return true;
        }
        catch (OperationCanceledException)
        {
            return process.HasExited;
        }
    }
}

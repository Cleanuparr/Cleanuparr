using Serilog;
using Serilog.Events;

namespace Cleanuparr.Api;

internal static class UnhandledExceptionHandler
{
    public static void Register()
    {
        AppDomain.CurrentDomain.UnhandledException += OnUnhandledException;
    }

    private static void OnUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        Exception exception = e.ExceptionObject as Exception
            ?? new Exception(e.ExceptionObject?.ToString() ?? "Unknown unhandled exception");

        try
        {
            Console.Error.WriteLine(exception);

            if (Log.IsEnabled(LogEventLevel.Fatal))
            {
                Log.Fatal(exception, "Unhandled exception");
                Log.CloseAndFlush();
            }
        }
        finally
        {
            // PID 1 ignores SIGABRT and spins instead of exiting.
            Environment.Exit(1);
        }
    }
}

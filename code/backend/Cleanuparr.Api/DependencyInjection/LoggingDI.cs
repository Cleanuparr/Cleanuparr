using Cleanuparr.Infrastructure.Logging;
using Cleanuparr.Persistence.Models.Configuration.General;
using Serilog;
using Serilog.Extensions.Hosting;

namespace Cleanuparr.Api.DependencyInjection;

public static class LoggingDI
{
    public static ILoggingBuilder AddLogging(this ILoggingBuilder builder)
    {
        LoggingConfig logConfig = LoggingConfigManager.LoadLoggingConfig();
        Log.Logger = LoggingConfigManager.CreateLoggerConfiguration(logConfig).CreateBootstrapLogger();
        LoggingConfigManager.SetLogLevel(logConfig.Level);

        return builder.ClearProviders().AddSerilog();
    }

    /// <summary>
    /// Rebuilds the running logger from the supplied settings and keeps the old one when that fails
    /// </summary>
    /// <param name="logConfig">Logging settings to apply</param>
    public static void ReconfigureLogging(LoggingConfig logConfig)
    {
        try
        {
            LoggerConfiguration loggerConfiguration = LoggingConfigManager.CreateLoggerConfiguration(logConfig);
            if (Log.Logger is ReloadableLogger reloadableLogger)
            {
                // Reload disposes the old logger before creating the new one, so the file is closed before it reopens.
                reloadableLogger.Reload(_ => loggerConfiguration);
            }
            else
            {
                Log.Logger = loggerConfiguration.CreateLogger();
            }

            LoggingConfigManager.SetLogLevel(logConfig.Level);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to reconfigure logger");
        }
    }
}

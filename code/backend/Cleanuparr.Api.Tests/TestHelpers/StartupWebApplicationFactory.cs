using Cleanuparr.Shared.Configuration;
using Cleanuparr.Shared.Helpers;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Quartz.Logging;

namespace Cleanuparr.Api.Tests.TestHelpers;

/// <summary>
/// Runs the real host startup against a caller-owned config folder.
/// </summary>
public sealed class StartupWebApplicationFactory : WebApplicationFactory<Program>
{
    private readonly string _previousConfigPath;
    private readonly string? _previousConfigPathEnvironment;

    public StartupWebApplicationFactory(string configPath)
    {
        _previousConfigPath = ConfigurationPathProvider.GetConfigPath();
        _previousConfigPathEnvironment = Environment.GetEnvironmentVariable(ConfigurationKeys.ConfigPath);
        Environment.SetEnvironmentVariable(ConfigurationKeys.ConfigPath, configPath);
        ConfigurationPathProvider.SetConfigPath(configPath);
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");

        builder.ConfigureServices(services =>
        {
            foreach (ServiceDescriptor hostedService in services.Where(descriptor => descriptor.ServiceType == typeof(IHostedService)).ToList())
            {
                services.Remove(hostedService);
            }
        });
    }

    protected override IHost CreateHost(IHostBuilder builder)
    {
        IHost host = base.CreateHost(builder);

        // Quartz keeps the logger factory of an earlier, disposed host in a static field
        LogContext.SetCurrentLogProvider(NullLoggerFactory.Instance);

        return host;
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);

        if (disposing)
        {
            Environment.SetEnvironmentVariable(ConfigurationKeys.ConfigPath, _previousConfigPathEnvironment);
            ConfigurationPathProvider.SetConfigPath(_previousConfigPath);
        }
    }
}

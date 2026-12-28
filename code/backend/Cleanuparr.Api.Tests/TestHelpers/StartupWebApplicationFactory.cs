using Cleanuparr.Shared.Configuration;
using Cleanuparr.Shared.Helpers;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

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

using System.Net;
using System.Runtime.InteropServices;
using Cleanuparr.Api;
using Cleanuparr.Api.Commands;
using Cleanuparr.Api.DependencyInjection;
using Cleanuparr.Api.Extensions;
using Cleanuparr.Infrastructure.Logging;
using Cleanuparr.Infrastructure.Realtime;
using Cleanuparr.Shared.Configuration;
using Cleanuparr.Shared.Helpers;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Serilog;

UnhandledExceptionHandler.Register();

if (MigrateToPostgresCommand.Matches(args))
{
    Environment.Exit(await MigrateToPostgresCommand.RunAsync(args));
}

var builder = WebApplication.CreateBuilder(args);

builder.Configuration
    .AddJsonFile(ConfigurationPathProvider.GetConfigFilePath(), optional: true, reloadOnChange: true);
DatabaseConfigProvider.Initialize(builder.Configuration);
ApiKeyConfigProvider.Initialize(builder.Configuration);

await builder.InitAsync();
builder.Logging.AddLogging();

// Fix paths for single-file deployment on macOS
if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
{
    var appDir = AppContext.BaseDirectory;
    builder.Environment.ContentRootPath = appDir;
    
    var wwwrootPath = Path.Combine(appDir, "wwwroot");
    if (Directory.Exists(wwwrootPath))
    {
        builder.Environment.WebRootPath = wwwrootPath;
    }
}

int.TryParse(builder.Configuration.GetValue<string>(ConfigurationKeys.Port), out int port);
port = port is 0 ? 11011 : port;

string? bindAddress = builder.Configuration.GetValue<string>(ConfigurationKeys.BindAddress);

if (!builder.Environment.IsDevelopment())
{
    builder.WebHost.ConfigureKestrel(options =>
    {
        if (string.IsNullOrEmpty(bindAddress) || bindAddress is "0.0.0.0" || bindAddress is "*")
        {
            options.ListenAnyIP(port);
        }
        else if (IPAddress.TryParse(bindAddress, out var ipAddress))
        {
            options.Listen(ipAddress, port);
        }
        else
        {
            throw new ArgumentException($"Invalid BIND_ADDRESS: '{bindAddress}'");
        }
    });
}

builder.Services.AddResponseCompression(options =>
{
    options.EnableForHttps = true;
});

// Add services to the container
builder.Services
    .AddInfrastructure(builder.Configuration)
    .AddApiServices()
    .AddAuthServices();

// Persist Data Protection keys to the config directory
builder.Services
    .AddDataProtection()
    .PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(ConfigurationPathProvider.GetConfigPath(), "DataProtection-Keys")))
    .SetApplicationName("Cleanuparr");

// CORS is needed only for development
if (builder.Environment.IsDevelopment())
{
    builder.Services.AddCors(options =>
    {
        options.AddPolicy("DevSpa", policy =>
        {
            policy
                .WithOrigins(HttpRequestExtensions.DevServerOrigins)
                .AllowAnyHeader()
                .AllowAnyMethod()
                .AllowCredentials();
        });
    });
}

if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
{
    builder.Host.UseWindowsService(options =>
    {
        options.ServiceName = "Cleanuparr";
    });
    builder.Logging.AddEventLog(settings =>
    {
        settings.SourceName = "Cleanuparr";
    });
}

var app = builder.Build();

// Configure BASE_PATH immediately after app build and before any other configuration
string? basePath = app.Configuration.GetValue<string>(ConfigurationKeys.BasePath);
ILogger<Program> logger = app.Services.GetRequiredService<ILogger<Program>>();

if (basePath is not null)
{
    // Validate the base path
    var validationResult = BasePathValidator.Validate(basePath);
    if (!validationResult.IsValid)
    {
        logger.LogError("Invalid BASE_PATH configuration: {ErrorMessage}", validationResult.ErrorMessage);
        await Console.Error.WriteLineAsync($"Invalid BASE_PATH configuration: {validationResult.ErrorMessage}");
        await Log.CloseAndFlushAsync();
        Environment.Exit(1);
    }

    // Normalize the base path
    basePath = BasePathValidator.Normalize(basePath);
    
    if (!string.IsNullOrEmpty(basePath))
    {
        app.Use(async (context, next) =>
        {
            if (!string.IsNullOrEmpty(basePath) && !context.Request.Path.StartsWithSegments(basePath, StringComparison.OrdinalIgnoreCase))
            {
                // Redirect root to the base path for convenience
                if (!context.Request.Path.HasValue || context.Request.Path.Value == "/")
                {
                    context.Response.Redirect(basePath + "/");
                    return;
                }

                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }

            await next();
        });
        app.UsePathBase(basePath);
    }
    else
    {
        logger.LogInformation("No base path configured - serving from root");
    }
}

logger.LogInformation("Server configuration: BIND_ADDRESS={bindAddress}, PORT={port}, BASE_PATH={basePath}", bindAddress ?? "0.0.0.0", port, basePath ?? "/");

// Initialize the host
app.Init();

// Point the log sink at the hub adapter
RealtimeLogSink.Instance.SetNotifier(app.Services.GetRequiredService<ILogNotifier>());

// Health middleware matches its path literally, while controllers also accept trailing slashes and mixed case
app.Use(async (context, next) =>
{
    string path = context.Request.Path.Value ?? string.Empty;
    string trimmed = path.Length > 1 ? path.TrimEnd('/') : path;

    if (string.Equals(trimmed, "/health", StringComparison.OrdinalIgnoreCase))
    {
        context.Request.Path = "/health";
    }
    else if (string.Equals(trimmed, "/health/ready", StringComparison.OrdinalIgnoreCase))
    {
        context.Request.Path = "/health/ready";
    }

    await next();
});

// Configure health check endpoints as middleware (before auth pipeline) so they don't require authentication
app.UseHealthChecks("/health", new HealthCheckOptions
{
    Predicate = registration => registration.Tags.Contains("liveness"),
    ResponseWriter = HealthCheckResponseWriter.WriteMinimalPlaintext
});

app.UseHealthChecks("/health/ready", new HealthCheckOptions
{
    Predicate = registration => registration.Tags.Contains("readiness"),
    ResponseWriter = HealthCheckResponseWriter.WriteMinimalPlaintext
});

app.ConfigureApi();

await app.RunAsync();

await Log.CloseAndFlushAsync();

// Make Program class accessible for testing
public partial class Program { }

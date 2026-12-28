using System.Diagnostics;
using Shouldly;

namespace Cleanuparr.Api.Tests;

public class StartupFailureTests
{
    private static readonly TimeSpan StartupTimeout = TimeSpan.FromSeconds(30);

    [Fact]
    public async Task BrokenConfigFile_ExitsWithErrorOnStderr()
    {
        string configPath = CreateConfigDirectory("cleanuparr.json", "{ \"broken\"");
        try
        {
            (int exitCode, string stderr) = await RunAppAsync(configPath);

            exitCode.ShouldBe(1);
            stderr.ShouldContain("cleanuparr.json");
        }
        finally
        {
            Directory.Delete(configPath, true);
        }
    }

    [Fact]
    public async Task InvalidBasePath_ExitsWithErrorOnStderr()
    {
        string configPath = CreateConfigDirectory();
        try
        {
            (int exitCode, string stderr) = await RunAppAsync(
                configPath,
                new Dictionary<string, string> { ["BASE_PATH"] = "/invalid/path." });

            exitCode.ShouldBe(1);
            stderr.ShouldContain("BASE_PATH");
        }
        finally
        {
            Directory.Delete(configPath, true);
        }
    }

    private static string CreateConfigDirectory(string? fileName = null, string? content = null)
    {
        string path = Path.Combine(Path.GetTempPath(), $"cleanuparr-startup-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);

        if (fileName is not null && content is not null)
        {
            File.WriteAllText(Path.Combine(path, fileName), content);
        }

        return path;
    }

    private static async Task<(int ExitCode, string Stderr)> RunAppAsync(
        string configPath,
        IReadOnlyDictionary<string, string>? environment = null)
    {
        ProcessStartInfo startInfo = new("dotnet")
        {
            WorkingDirectory = configPath,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        startInfo.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "Cleanuparr.dll"));
        startInfo.Environment["CLEANUPARR_CONFIG_PATH"] = configPath;
        startInfo.Environment["DOTNET_USE_POLLING_FILE_WATCHER"] = "true";
        startInfo.Environment.Remove("DOTNET_RUNNING_IN_CONTAINER");
        startInfo.Environment.Remove("ASPNETCORE_ENVIRONMENT");
        startInfo.Environment.Remove("DOTNET_ENVIRONMENT");
        startInfo.Environment.Remove("BASE_PATH");
        startInfo.Environment.Remove("PORT");
        startInfo.Environment.Remove("HTTP_PORTS");
        startInfo.Environment.Remove("BIND_ADDRESS");
        startInfo.Environment.Remove("DATABASE_PROVIDER");
        startInfo.Environment.Remove("CLEANUPARR_LOGS_PATH");
        startInfo.Environment.Remove("CLEANUPARR_API_KEY");

        if (environment is not null)
        {
            foreach (KeyValuePair<string, string> pair in environment)
            {
                startInfo.Environment[pair.Key] = pair.Value;
            }
        }

        using Process process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Failed to start Cleanuparr.");

        Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync();
        Task<string> stderrTask = process.StandardError.ReadToEndAsync();

        using CancellationTokenSource timeout = new(StartupTimeout);
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            process.WaitForExit(TimeSpan.FromSeconds(10));
            throw new TimeoutException($"Cleanuparr did not exit within {StartupTimeout.TotalSeconds} seconds.");
        }

        await stdoutTask;
        string stderr = await stderrTask;

        return (process.ExitCode, stderr);
    }
}

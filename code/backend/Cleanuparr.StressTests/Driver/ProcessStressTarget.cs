using System.Diagnostics;
using System.Globalization;
using Cleanuparr.Shared.Enums;
using Cleanuparr.StressTests.Common;
using Cleanuparr.StressTests.Files;

namespace Cleanuparr.StressTests.Driver;

public sealed class ProcessStressTarget : IStressTarget
{
    private readonly DriverOptions _options;
    private Process? _mockProcess;
    private Process? _appProcess;
    private ProcessMetricProbe? _metricProbe;
    private string? _tempRoot;
    private string? _configDir;
    private string? _dataRoot;
    private DateTimeOffset _appStartedAt;

    public ProcessStressTarget(DriverOptions options)
    {
        _options = options;
    }

    public string Name => "process";

    public string MemoryMeasurement => OperatingSystem.IsLinux()
        ? "process RSS from /proc/<pid>/status (VmRSS), peak VmHWM"
        : "process RSS from ps -o rss=,cputime=, highest sample is peak";

    public string DataRoot => _dataRoot
        ?? throw new InvalidOperationException("process target has not started");

    public async Task StartAsync()
    {
        string binaryPath = Path.GetFullPath(
            _options.AppBinary ?? throw new InvalidOperationException("STRESS_APP_BINARY is required for process target"));
        if (!File.Exists(binaryPath))
        {
            throw new InvalidOperationException($"app binary not found: {binaryPath}");
        }

        _tempRoot = Path.Combine(Path.GetTempPath(), $"cleanuparr-stress-process-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
        _dataRoot = Path.Combine(_tempRoot, "data");
        Directory.CreateDirectory(_dataRoot);
        _configDir = string.IsNullOrWhiteSpace(_options.ConfigDir)
            ? Path.Combine(_tempRoot, "config")
            : Path.GetFullPath(_options.ConfigDir);
        Directory.CreateDirectory(_configDir);

        try
        {
            await StartMockAsync();
            StartApp(binaryPath);
        }
        catch
        {
            await StopAsync();
            throw;
        }
    }

    public async Task StopAsync()
    {
        await StopAppAsync();
        await StopMockAsync();
        if (_tempRoot is not null)
        {
            TryDeleteDirectory(_tempRoot);
        }
    }

    public async Task<DateTimeOffset> RestartAsync()
    {
        await StopAppAsync();
        string binaryPath = Path.GetFullPath(
            _options.AppBinary ?? throw new InvalidOperationException("STRESS_APP_BINARY is required for process target"));
        StartApp(binaryPath);
        return _appStartedAt;
    }

    public Task<DateTimeOffset> ReadStartedAtAsync()
    {
        return Task.FromResult(_appStartedAt);
    }

    public Task<long?> ReadAppSizeBytesAsync()
    {
        string binaryPath = Path.GetFullPath(
            _options.AppBinary ?? throw new InvalidOperationException("STRESS_APP_BINARY is required for process target"));
        string? directory = Path.GetDirectoryName(binaryPath);
        if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
        {
            return Task.FromResult<long?>(null);
        }

        long total = 0;
        foreach (string file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
        {
            total = checked(total + new FileInfo(file).Length);
        }

        return Task.FromResult<long?>(total);
    }

    public Task<string?> TryReadRevisionAsync()
    {
        return Task.FromResult<string?>(null);
    }

    public Task ResetPeakAsync()
    {
        return Probe.ResetPeakAsync();
    }

    public Task<long> ReadAnonBytesAsync()
    {
        return Probe.ReadRssBytesAsync();
    }

    public Task<long> ReadCurrentBytesAsync()
    {
        return Probe.ReadRssBytesAsync();
    }

    public Task<long> ReadFileBytesAsync()
    {
        return Task.FromResult(0L);
    }

    public Task<long> ReadCpuUsageUsecAsync()
    {
        return Probe.ReadCpuUsageUsecAsync();
    }

    public Task<long?> ReadPeakMemoryBytesAsync()
    {
        return ReadPeakBytesAsync();
    }

    public async Task<MemoryTimelinePoint> SampleOnceAsync(Stopwatch clock)
    {
        long rss = await Probe.ReadRssBytesAsync();
        return new MemoryTimelinePoint(clock.ElapsedMilliseconds, rss, rss, 0);
    }

    public Task<long?> ReadSqliteDatabaseSizeBytesAsync()
    {
        if (_options.DatabaseProvider is not DatabaseProvider.Sqlite)
        {
            return Task.FromResult<long?>(null);
        }

        string configDir = _configDir
            ?? throw new InvalidOperationException("process target has not started");
        if (!Directory.Exists(configDir))
        {
            return Task.FromResult<long?>(0);
        }

        long total = 0;
        foreach (string file in Directory.EnumerateFiles(configDir, "*.db*", SearchOption.TopDirectoryOnly))
        {
            total = checked(total + new FileInfo(file).Length);
        }

        return Task.FromResult<long?>(total);
    }

    public Task<IReadOnlyList<string?[]>> QuerySqliteAsync(string sql, IReadOnlyList<object?> parameters)
    {
        string configDir = _configDir
            ?? throw new InvalidOperationException("process target has not started");
        string databasePath = Path.Combine(configDir, "events.db");
        return LocalSqlite.QueryAsync(databasePath, sql, parameters);
    }

    public Task RunFilesHelperAsync(FilesOptions files)
    {
        FilesRunner.Run(files, chown: false);
        return Task.CompletedTask;
    }

    public Task<IReadOnlyDictionary<string, long>> CountFilesAsync(IReadOnlyList<string> paths)
    {
        Dictionary<string, long> counts = new(StringComparer.Ordinal);
        foreach (string path in paths)
        {
            long total = 0;
            if (Directory.Exists(path))
            {
                foreach (string file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
                {
                    total++;
                }
            }

            counts[path] = total;
        }

        return Task.FromResult<IReadOnlyDictionary<string, long>>(counts);
    }

    private ProcessMetricProbe Probe => _metricProbe
        ?? throw new InvalidOperationException("process target has no running app");

    private async Task<long?> ReadPeakBytesAsync()
    {
        try
        {
            return await Probe.ReadPeakBytesAsync();
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    private async Task StartMockAsync()
    {
        int mockPort = MockTopology.ReadBasePort(_options.MockAdminUrl);
        Dictionary<string, string?> environment = ProcessMockEnvironment.Build(_options, mockPort);
        ProcessStartInfo info = HarnessProcess.CreateStartInfo(["--mode", "mock"], environment);
        Process process = new() { StartInfo = info };
        try
        {
            if (!process.Start())
            {
                throw new InvalidOperationException("failed to start mock process");
            }
        }
        catch
        {
            process.Dispose();
            throw;
        }

        _mockProcess = process;
        await WaitForMockAsync(mockPort, process);
    }

    private async Task WaitForMockAsync(int mockPort, Process process)
    {
        using HttpClient http = new()
        {
            BaseAddress = new Uri(_options.MockAdminUrl),
            Timeout = TimeSpan.FromSeconds(2),
        };
        DateTimeOffset deadline = DateTimeOffset.UtcNow.AddSeconds(30);
        while (DateTimeOffset.UtcNow < deadline)
        {
            if (process.HasExited)
            {
                throw new InvalidOperationException($"mock process exited with code {process.ExitCode} before becoming ready");
            }

            try
            {
                using HttpResponseMessage response = await http.GetAsync("/stress/category-changes");
                if (response.IsSuccessStatusCode)
                {
                    return;
                }
            }
            catch (HttpRequestException)
            {
                // mock still starting
            }
            catch (TaskCanceledException)
            {
                // mock still starting
            }

            await Task.Delay(100);
        }

        throw new TimeoutException($"mock process on port {mockPort} did not become ready within 30s");
    }

    private void StartApp(string binaryPath)
    {
        if (string.IsNullOrEmpty(_configDir))
        {
            throw new InvalidOperationException("process target has no config directory");
        }

        ProcessStartInfo info = new()
        {
            FileName = binaryPath,
            WorkingDirectory = Path.GetDirectoryName(binaryPath) ?? Environment.CurrentDirectory,
            UseShellExecute = false,
        };
        string logsDir = Path.Combine(_tempRoot ?? throw new InvalidOperationException("process target has no temp root"), "logs");
        Directory.CreateDirectory(logsDir);
        foreach (KeyValuePair<string, string?> pair in BuildAppEnvironment(_options, logsDir, _configDir))
        {
            if (pair.Value is null)
            {
                info.Environment.Remove(pair.Key);
            }
            else
            {
                info.Environment[pair.Key] = pair.Value;
            }
        }

        Process process = new() { StartInfo = info };
        try
        {
            DateTimeOffset startedAt = DateTimeOffset.UtcNow;
            if (!process.Start())
            {
                throw new InvalidOperationException($"failed to start app process {binaryPath}");
            }

            _appProcess = process;
            _appStartedAt = startedAt;
            _metricProbe = new ProcessMetricProbe(process.Id);
        }
        catch
        {
            process.Dispose();
            throw;
        }
    }

    public static Dictionary<string, string?> BuildAppEnvironment(
        DriverOptions options,
        string logsDir,
        string configDir)
    {
        Dictionary<string, string?> environment = new(StringComparer.Ordinal)
        {
            ["CLEANUPARR_CONFIG_PATH"] = configDir,
            // The app schedules jobs in local time, and the long run check expects UTC like the containers.
            ["TZ"] = "UTC",
            ["CLEANUPARR_LOGS_PATH"] = logsDir,
            ["PORT"] = options.AppPort.ToString(CultureInfo.InvariantCulture),
            ["BIND_ADDRESS"] = "127.0.0.1",
            ["Logging__LogLevel__Default"] = "Warning",
            // app image uses polling too; FSEvents can stall in sandboxed runs
            ["DOTNET_USE_POLLING_FILE_WATCHER"] = "true",
            ["DOTNET_RUNNING_IN_CONTAINER"] = null,
        };

        if (options.DatabaseProvider is DatabaseProvider.Postgres)
        {
            environment["DATABASE_PROVIDER"] = "postgres";
            environment["POSTGRES_HOST"] = options.PostgresHost;
            environment["POSTGRES_PORT"] = options.PostgresPort;
            environment["POSTGRES_USER"] = options.PostgresUser;
            environment["POSTGRES_PASS"] = options.PostgresPassword;
            environment["POSTGRES_DB"] = options.PostgresDatabase;
        }
        else
        {
            environment["DATABASE_PROVIDER"] = "sqlite";
        }

        return environment;
    }

    private async Task StopAppAsync()
    {
        Process? process = _appProcess;
        _appProcess = null;
        _metricProbe = null;
        if (process is null)
        {
            return;
        }

        try
        {
            await ProcessTermination.TerminateAsync(process, TimeSpan.FromSeconds(15));
        }
        finally
        {
            process.Dispose();
        }
    }

    private async Task StopMockAsync()
    {
        Process? process = _mockProcess;
        _mockProcess = null;
        if (process is null)
        {
            return;
        }

        try
        {
            await ProcessTermination.TerminateAsync(process, TimeSpan.FromSeconds(10));
        }
        finally
        {
            process.Dispose();
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        for (int attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                if (Directory.Exists(path))
                {
                    Directory.Delete(path, recursive: true);
                }

                return;
            }
            catch (IOException)
            {
                Thread.Sleep(200);
            }
            catch (UnauthorizedAccessException)
            {
                Thread.Sleep(200);
            }
        }
    }
}

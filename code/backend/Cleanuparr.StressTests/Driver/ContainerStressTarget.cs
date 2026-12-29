using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Cleanuparr.StressTests.Files;

namespace Cleanuparr.StressTests.Driver;

public sealed class ContainerStressTarget : IStressTarget
{
    private const string RevisionLabel = "org.opencontainers.image.revision";

    private readonly DriverOptions _options;
    private readonly DockerMemoryProbe _memoryProbe;

    public ContainerStressTarget(DriverOptions options)
    {
        _options = options;
        _memoryProbe = new DockerMemoryProbe(options.AppContainer);
    }

    public string Name => "container";

    public string MemoryMeasurement => "cgroup v2 memory.current and memory.stat anon/file";

    public string DataRoot => "/data";

    public Task StartAsync()
    {
        return Task.CompletedTask;
    }

    public Task StopAsync()
    {
        return Task.CompletedTask;
    }

    public Task<DateTimeOffset> RestartAsync()
    {
        return DockerCli.RestartAndReadStartedAtAsync(_options.AppContainer);
    }

    public Task<DateTimeOffset> ReadStartedAtAsync()
    {
        return DockerCli.ReadStartedAtAsync(_options.AppContainer);
    }

    public Task<long?> ReadAppSizeBytesAsync()
    {
        return DockerCli.ImageSizeBytesAsync(_options.AppImage);
    }

    public Task<string?> TryReadRevisionAsync()
    {
        return DockerCli.TryReadLabelAsync(_options.AppContainer, RevisionLabel);
    }

    public Task ResetPeakAsync()
    {
        return _memoryProbe.ResetPeakAsync();
    }

    public Task<long> ReadAnonBytesAsync()
    {
        return _memoryProbe.ReadAnonBytesAsync();
    }

    public Task<long> ReadCurrentBytesAsync()
    {
        return _memoryProbe.ReadCurrentBytesAsync();
    }

    public Task<long> ReadFileBytesAsync()
    {
        return _memoryProbe.ReadFileBytesAsync();
    }

    public Task<long> ReadCpuUsageUsecAsync()
    {
        return _memoryProbe.ReadCpuUsageUsecAsync();
    }

    public Task<long?> ReadPeakMemoryBytesAsync()
    {
        return Task.FromResult<long?>(null);
    }

    public Task<MemoryTimelinePoint> SampleOnceAsync(Stopwatch clock)
    {
        return _memoryProbe.SampleOnceAsync(clock);
    }

    public async Task<long?> ReadSqliteDatabaseSizeBytesAsync()
    {
        try
        {
            string output = await DockerCli.ExecAsync(
                _options.AppContainer,
                "sh",
                "-c",
                "stat -c %s /config/*.db* 2>/dev/null");
            long? total = SumSizeLines(output);
            if (total is not null)
            {
                return total;
            }
        }
        catch (InvalidOperationException)
        {
            // stat may be unavailable, fall back to python
        }

        try
        {
            const string script = "import glob,os; print(sum(os.path.getsize(p) for p in glob.glob('/config/*.db*')))";
            string output = await DockerCli.ExecAsync(_options.AppContainer, "python3", "-c", script);
            return long.TryParse(output.Trim(), out long size) ? size : null;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    public async Task<IReadOnlyList<string?[]>> QuerySqliteAsync(string sql, IReadOnlyList<object?> parameters)
    {
        const string script = """
            import sqlite3, sys, json
            db = sqlite3.connect('file:/config/events.db?mode=ro', uri=True)
            rows = [[None if v is None else str(v) for v in row] for row in db.execute(sys.argv[1], tuple(sys.argv[2:]))]
            print(json.dumps(rows))
            """;
        string[] execArgs = new string[parameters.Count + 4];
        execArgs[0] = "python3";
        execArgs[1] = "-c";
        execArgs[2] = script;
        execArgs[3] = sql;
        for (int index = 0; index < parameters.Count; index++)
        {
            execArgs[index + 4] = SqliteValueFormatter.Format(parameters[index]);
        }

        try
        {
            string output = await DockerCli.ExecAsync(_options.AppContainer, execArgs);
            return ParseRows(output);
        }
        catch (InvalidOperationException)
        {
            return await QueryCopiedSqliteAsync(sql, parameters);
        }
    }

    public Task RunFilesHelperAsync(FilesOptions files)
    {
        return FilesHelperRunner.RunContainerAsync(_options, files);
    }

    public Task<IReadOnlyDictionary<string, long>> CountFilesAsync(IReadOnlyList<string> paths)
    {
        return ContainerDirectoryCounter.CountFilesAsync(_options.AppContainer, paths);
    }

    private async Task<IReadOnlyList<string?[]>> QueryCopiedSqliteAsync(string sql, IReadOnlyList<object?> parameters)
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"cleanuparr-stress-db-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string eventsPath = Path.Combine(tempDir, "events.db");
            await DockerCli.CopyFromContainerAsync(_options.AppContainer, "/config/events.db", eventsPath);
            await TryCopyOptionalAsync("/config/events.db-wal", Path.Combine(tempDir, "events.db-wal"));
            await TryCopyOptionalAsync("/config/events.db-shm", Path.Combine(tempDir, "events.db-shm"));
            return await LocalSqlite.QueryAsync(eventsPath, sql, parameters);
        }
        finally
        {
            TryDeleteDirectory(tempDir);
        }
    }

    private async Task TryCopyOptionalAsync(string containerPath, string hostPath)
    {
        try
        {
            await DockerCli.CopyFromContainerAsync(_options.AppContainer, containerPath, hostPath);
        }
        catch (InvalidOperationException)
        {
            // optional sqlite companion file may not exist
        }
    }

    private static IReadOnlyList<string?[]> ParseRows(string output)
    {
        List<string?[]> rows = [];
        using JsonDocument document = JsonDocument.Parse(output.Trim());
        foreach (JsonElement rowElement in document.RootElement.EnumerateArray())
        {
            List<string?> row = [];
            foreach (JsonElement cell in rowElement.EnumerateArray())
            {
                row.Add(cell.ValueKind is JsonValueKind.Null ? null : cell.GetString());
            }

            rows.Add(row.ToArray());
        }

        return rows;
    }

    private static long? SumSizeLines(string output)
    {
        long total = 0;
        bool found = false;
        foreach (string line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (long.TryParse(line, NumberStyles.Integer, CultureInfo.InvariantCulture, out long size))
            {
                total += size;
                found = true;
            }
        }

        return found ? total : null;
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            Directory.Delete(path, recursive: true);
        }
        catch (IOException)
        {
            // temp directory cleanup is best effort
        }
    }
}

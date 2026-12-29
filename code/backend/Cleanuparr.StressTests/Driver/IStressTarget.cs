using System.Diagnostics;
using Cleanuparr.StressTests.Files;

namespace Cleanuparr.StressTests.Driver;

public interface IStressTarget
{
    string Name { get; }

    string MemoryMeasurement { get; }

    string DataRoot { get; }

    Task StartAsync();

    Task StopAsync();

    Task<DateTimeOffset> RestartAsync();

    Task<DateTimeOffset> ReadStartedAtAsync();

    Task<long?> ReadAppSizeBytesAsync();

    Task<string?> TryReadRevisionAsync();

    Task ResetPeakAsync();

    Task<long> ReadAnonBytesAsync();

    Task<long> ReadCurrentBytesAsync();

    Task<long> ReadFileBytesAsync();

    Task<long> ReadCpuUsageUsecAsync();

    Task<long?> ReadPeakMemoryBytesAsync();

    Task<MemoryTimelinePoint> SampleOnceAsync(Stopwatch clock);

    Task<long?> ReadSqliteDatabaseSizeBytesAsync();

    Task<IReadOnlyList<string?[]>> QuerySqliteAsync(string sql, IReadOnlyList<object?> parameters);

    Task RunFilesHelperAsync(FilesOptions files);

    Task<IReadOnlyDictionary<string, long>> CountFilesAsync(IReadOnlyList<string> paths);

    async Task<MemoryTimelinePoint?> TrySampleOnceAsync(Stopwatch clock)
    {
        try
        {
            return await SampleOnceAsync(clock);
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    async Task<IReadOnlyList<MemoryTimelinePoint>> SampleUntilAsync(
        Func<Task<bool>> isDone,
        int intervalMs,
        Stopwatch clock)
    {
        List<MemoryTimelinePoint> points = new(1024);
        while (true)
        {
            MemoryTimelinePoint? point = await TrySampleOnceAsync(clock);
            if (point is not null)
            {
                points.Add(point);
            }

            if (await isDone())
            {
                break;
            }

            await Task.Delay(intervalMs);
        }

        return points;
    }

    async Task<MemoryTimelinePoint?> SampleForAsync(
        int durationMs,
        int intervalMs,
        Stopwatch clock,
        List<MemoryTimelinePoint> timeline)
    {
        long deadline = clock.ElapsedMilliseconds + durationMs;
        MemoryTimelinePoint? last = null;
        while (clock.ElapsedMilliseconds < deadline)
        {
            MemoryTimelinePoint? point = await TrySampleOnceAsync(clock);
            if (point is not null)
            {
                timeline.Add(point);
                last = point;
            }

            long remaining = deadline - clock.ElapsedMilliseconds;
            if (remaining <= 0)
            {
                break;
            }

            await Task.Delay((int)Math.Min(intervalMs, remaining));
        }

        MemoryTimelinePoint? final = await TrySampleOnceAsync(clock);
        if (final is not null)
        {
            timeline.Add(final);
            last = final;
        }

        return last;
    }
}

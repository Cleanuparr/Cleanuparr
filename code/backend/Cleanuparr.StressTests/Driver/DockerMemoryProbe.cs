using System.Diagnostics;

namespace Cleanuparr.StressTests.Driver;

public sealed class DockerMemoryProbe
{
    private readonly string _container;

    public DockerMemoryProbe(string containerName)
    {
        _container = containerName;
    }

    public async Task ResetPeakAsync()
    {
        try
        {
            await DockerCli.ExecAsync(_container, "sh", "-c", "echo 0 > /sys/fs/cgroup/memory.peak");
        }
        catch (InvalidOperationException)
        {
        }
    }

    public async Task<long> ReadPeakBytesAsync()
    {
        string output = await DockerCli.ExecAsync(_container, "cat", "/sys/fs/cgroup/memory.peak");
        return long.Parse(output.Trim());
    }

    public async Task<long> ReadCurrentBytesAsync()
    {
        string output = await DockerCli.ExecAsync(_container, "cat", "/sys/fs/cgroup/memory.current");
        return long.Parse(output.Trim());
    }

    public async Task<long> ReadAnonBytesAsync()
    {
        string output = await DockerCli.ExecAsync(_container, "cat", "/sys/fs/cgroup/memory.stat");
        return CgroupStatsParser.ParseMemoryStat(output, "anon");
    }

    public async Task<long> ReadFileBytesAsync()
    {
        string output = await DockerCli.ExecAsync(_container, "cat", "/sys/fs/cgroup/memory.stat");
        return CgroupStatsParser.ParseMemoryStat(output, "file");
    }

    public async Task<long> ReadCpuUsageUsecAsync()
    {
        string output = await DockerCli.ExecAsync(_container, "cat", "/sys/fs/cgroup/cpu.stat");
        return CgroupStatsParser.ParseUsageUsec(output);
    }

    public async Task<MemoryTimelinePoint> SampleOnceAsync(Stopwatch clock)
    {
        long current = await ReadCurrentBytesAsync();
        string stat = await DockerCli.ExecAsync(_container, "cat", "/sys/fs/cgroup/memory.stat");
        long anon = CgroupStatsParser.ParseMemoryStat(stat, "anon");
        long file = CgroupStatsParser.ParseMemoryStat(stat, "file");
        return new MemoryTimelinePoint(clock.ElapsedMilliseconds, current, anon, file);
    }

    public async Task<MemoryTimelinePoint?> TrySampleOnceAsync(Stopwatch clock)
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

    public async Task<IReadOnlyList<MemoryTimelinePoint>> SampleUntilAsync(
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

    public async Task<MemoryTimelinePoint?> SampleForAsync(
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

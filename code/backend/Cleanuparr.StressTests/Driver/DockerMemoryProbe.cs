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
            await RunDockerExecAsync("sh", "-c", "echo 0 > /sys/fs/cgroup/memory.peak");
        }
        catch (InvalidOperationException)
        {
        }
    }

    public async Task<long> ReadPeakBytesAsync()
    {
        string output = await RunDockerExecAsync("cat", "/sys/fs/cgroup/memory.peak");
        return long.Parse(output.Trim());
    }

    public async Task<long> ReadCurrentBytesAsync()
    {
        string output = await RunDockerExecAsync("cat", "/sys/fs/cgroup/memory.current");
        return long.Parse(output.Trim());
    }

    public async Task<long> ReadAnonBytesAsync()
    {
        string output = await RunDockerExecAsync("cat", "/sys/fs/cgroup/memory.stat");
        return ParseStatLine(output, "anon");
    }

    public async Task<long> ReadFileBytesAsync()
    {
        string output = await RunDockerExecAsync("cat", "/sys/fs/cgroup/memory.stat");
        return ParseStatLine(output, "file");
    }

    public async Task<IReadOnlyList<MemoryTimelinePoint>> SampleUntilAsync(
        Func<Task<bool>> isDone,
        int intervalMs,
        Stopwatch clock)
    {
        List<MemoryTimelinePoint> points = new(1024);
        while (true)
        {
            try
            {
                long current = await ReadCurrentBytesAsync();
                string stat = await RunDockerExecAsync("cat", "/sys/fs/cgroup/memory.stat");
                long anon = ParseStatLine(stat, "anon");
                long file = ParseStatLine(stat, "file");
                points.Add(new MemoryTimelinePoint(clock.ElapsedMilliseconds, current, anon, file));
            }
            catch (InvalidOperationException)
            {
            }

            if (await isDone())
            {
                break;
            }

            await Task.Delay(intervalMs);
        }

        return points;
    }

    private static long ParseStatLine(string statOutput, string key)
    {
        foreach (string line in statOutput.Split('\n'))
        {
            string[] parts = line.Split(' ', 2);
            if (parts.Length == 2 && parts[0] == key)
            {
                return long.Parse(parts[1].Trim());
            }
        }

        throw new InvalidOperationException($"memory.stat missing '{key}' line");
    }

    private async Task<string> RunDockerExecAsync(params string[] execArgs)
    {
        ProcessStartInfo psi = new()
        {
            FileName = "docker",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        psi.ArgumentList.Add("exec");
        psi.ArgumentList.Add(_container);
        foreach (string arg in execArgs)
        {
            psi.ArgumentList.Add(arg);
        }

        using Process process = Process.Start(psi)
            ?? throw new InvalidOperationException("failed to start docker");
        string stdout = await process.StandardOutput.ReadToEndAsync();
        string stderr = await process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();

        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"docker exec failed ({process.ExitCode}): {stderr}");
        }

        return stdout;
    }
}

public sealed record MemoryTimelinePoint(long TimestampMs, long CurrentBytes, long AnonBytes, long FileBytes);

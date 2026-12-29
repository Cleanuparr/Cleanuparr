using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

namespace Cleanuparr.StressTests.Driver;

public sealed class ProcessMetricProbe
{
    private static readonly Lazy<long> ClockTicks = new(ReadClockTicks);

    private readonly int _pid;
    private readonly bool _linux = RuntimeInformation.IsOSPlatform(OSPlatform.Linux);
    private readonly bool _mac = RuntimeInformation.IsOSPlatform(OSPlatform.OSX);
    private long _highestSampleBytes;

    public ProcessMetricProbe(int pid)
    {
        _pid = pid;
    }

    public async Task ResetPeakAsync()
    {
        _highestSampleBytes = 0;
        if (_linux)
        {
            try
            {
                await File.WriteAllTextAsync($"/proc/{_pid}/clear_refs", "5\n");
            }
            catch (IOException)
            {
                // clearing the high-water mark is best effort on kernels without clear_refs
            }
            catch (UnauthorizedAccessException)
            {
                // clearing the high-water mark is best effort on kernels without clear_refs
            }
        }
    }

    public async Task<long> ReadRssBytesAsync()
    {
        if (_linux)
        {
            string status = await ReadFileAsync($"/proc/{_pid}/status");
            long rss = ProcessMetricParser.ParseProcStatusBytes(status, "VmRSS");
            UpdateHighest(rss);
            return rss;
        }

        if (_mac)
        {
            ProcessSample sample = await ReadPsAsync();
            UpdateHighest(sample.RssBytes);
            return sample.RssBytes;
        }

        throw new PlatformNotSupportedException("process memory probes support Linux and macOS only");
    }

    public async Task<long> ReadPeakBytesAsync()
    {
        if (_linux)
        {
            string status = await ReadFileAsync($"/proc/{_pid}/status");
            return ProcessMetricParser.ParseProcStatusBytes(status, "VmHWM");
        }

        if (_mac)
        {
            await ReadRssBytesAsync();
            return _highestSampleBytes;
        }

        throw new PlatformNotSupportedException("process memory probes support Linux and macOS only");
    }

    public async Task<long> ReadCpuUsageUsecAsync()
    {
        if (_linux)
        {
            string stat = await ReadFileAsync($"/proc/{_pid}/stat");
            return ProcessMetricParser.ParseProcStatCpuUsec(stat, ClockTicks.Value);
        }

        if (_mac)
        {
            ProcessSample sample = await ReadPsAsync();
            return sample.CpuUsec;
        }

        throw new PlatformNotSupportedException("process CPU probes support Linux and macOS only");
    }

    private void UpdateHighest(long rssBytes)
    {
        if (rssBytes > _highestSampleBytes)
        {
            _highestSampleBytes = rssBytes;
        }
    }

    private static async Task<string> ReadFileAsync(string path)
    {
        try
        {
            return await File.ReadAllTextAsync(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException($"could not read {path}: {ex.Message}", ex);
        }
    }

    private async Task<ProcessSample> ReadPsAsync()
    {
        try
        {
            ProcessStartInfo info = new("ps")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            info.ArgumentList.Add("-o");
            info.ArgumentList.Add("rss=,cputime=");
            info.ArgumentList.Add("-p");
            info.ArgumentList.Add(_pid.ToString(CultureInfo.InvariantCulture));

            using Process process = Process.Start(info)
                ?? throw new InvalidOperationException("failed to start ps");
            Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync();
            Task<string> stderrTask = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            string stdout = await stdoutTask;
            string stderr = await stderrTask;

            if (process.ExitCode != 0)
            {
                throw new InvalidOperationException($"ps exited with {process.ExitCode}: {stderr.Trim()}");
            }

            return ProcessMetricParser.ParsePsOutput(stdout);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            if (_mac)
            {
                return MacProcessInfo.Read(_pid);
            }

            throw;
        }
    }

    private static long ReadClockTicks()
    {
        try
        {
            ProcessStartInfo info = new("getconf")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            info.ArgumentList.Add("CLK_TCK");
            using Process process = Process.Start(info)
                ?? throw new InvalidOperationException("failed to start getconf");
            string output = process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            if (process.ExitCode == 0
                && long.TryParse(output.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long ticks)
                && ticks > 0)
            {
                return ticks;
            }
        }
        catch (InvalidOperationException)
        {
            // getconf is unavailable, fall back to the usual Linux clock tick rate
        }

        return 100;
    }
}

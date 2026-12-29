using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using Cleanuparr.StressTests.Common;
using Cleanuparr.StressTests.Driver;
using Shouldly;

namespace Cleanuparr.StressTests.Tests;

public sealed class ProcessTargetIntegrationTests
{
    [SkippableFact]
    public async Task Samples_and_stops_a_real_mock_process()
    {
        Skip.If(OperatingSystem.IsWindows(), "process metric probes support Linux and macOS only");

        string harnessDll = FindHarnessDll();
        int port = FindFreePort();
        ProcessStartInfo info = new(FindDotnet())
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        info.ArgumentList.Add(harnessDll);
        info.ArgumentList.Add("--mode");
        info.ArgumentList.Add("mock");
        info.Environment["STRESS_MOCK_PORT"] = port.ToString(System.Globalization.CultureInfo.InvariantCulture);
        info.Environment["STRESS_LIBRARY"] = "small";

        using Process process = new() { StartInfo = info };
        try
        {
            process.Start().ShouldBeTrue();
            await WaitForMockAsync(port, process);

            ProcessMetricProbe probe = new(process.Id);
            long firstRss = await probe.ReadRssBytesAsync();
            firstRss.ShouldBeGreaterThan(0);
            long firstCpu = await probe.ReadCpuUsageUsecAsync();

            using HttpClient http = new() { BaseAddress = new Uri($"http://127.0.0.1:{port}") };
            for (int index = 0; index < 20; index++)
            {
                using HttpResponseMessage response = await http.GetAsync("/stress/category-changes");
                response.IsSuccessStatusCode.ShouldBeTrue();
            }

            await Task.Delay(250);
            long secondRss = await probe.ReadRssBytesAsync();
            long secondCpu = await probe.ReadCpuUsageUsecAsync();
            secondRss.ShouldBeGreaterThan(0);
            secondCpu.ShouldBeGreaterThanOrEqualTo(firstCpu);
            secondCpu.ShouldBeGreaterThan(0);

            await probe.ResetPeakAsync();
            long peak = await probe.ReadPeakBytesAsync();
            peak.ShouldBeGreaterThan(0);

            await ProcessTermination.TerminateAsync(process, TimeSpan.FromSeconds(15));

            process.HasExited.ShouldBeTrue();
            Should.Throw<ArgumentException>(() => Process.GetProcessById(process.Id));
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(true);
                process.WaitForExit();
            }
        }
    }

    private static async Task WaitForMockAsync(int port, Process process)
    {
        using HttpClient http = new()
        {
            BaseAddress = new Uri($"http://127.0.0.1:{port}"),
            Timeout = TimeSpan.FromSeconds(1),
        };
        DateTimeOffset deadline = DateTimeOffset.UtcNow.AddSeconds(30);
        while (DateTimeOffset.UtcNow < deadline)
        {
            if (process.HasExited)
            {
                throw new InvalidOperationException($"mock exited early with code {process.ExitCode}");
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

        throw new TimeoutException("mock did not become ready");
    }

    [Fact]
    public void Finds_the_harness_built_in_the_same_configuration()
    {
        string root = Path.Combine(Path.GetTempPath(), $"cleanuparr-harness-config-{Guid.NewGuid():N}");
        string releaseDir = Path.Combine(root, "Cleanuparr.StressTests", "bin", "Release", "net10.0");
        string debugDir = Path.Combine(root, "Cleanuparr.StressTests", "bin", "Debug", "net10.0");
        Directory.CreateDirectory(releaseDir);
        Directory.CreateDirectory(debugDir);
        try
        {
            File.WriteAllText(Path.Combine(releaseDir, "Cleanuparr.StressTests.dll"), "release");
            File.WriteAllText(Path.Combine(releaseDir, "Cleanuparr.StressTests.runtimeconfig.json"), "{}");
            string debugDll = Path.Combine(debugDir, "Cleanuparr.StressTests.dll");
            File.WriteAllText(debugDll, "debug");
            File.WriteAllText(Path.Combine(debugDir, "Cleanuparr.StressTests.runtimeconfig.json"), "{}");

            FindHarnessDllForConfiguration("Debug", root).ShouldBe(debugDll);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static int FindFreePort()
    {
        for (int attempt = 0; attempt < 100; attempt++)
        {
            int candidate;
            using (TcpListener probe = new(IPAddress.Loopback, 0))
            {
                probe.Start();
                candidate = ((IPEndPoint)probe.LocalEndpoint).Port;
            }

            if (candidate + MockTopology.ClientPortOffset > IPEndPoint.MaxPort)
            {
                continue;
            }

            if (IsPortFree(candidate) && IsPortFree(candidate + MockTopology.ClientPortOffset))
            {
                return candidate;
            }
        }

        throw new InvalidOperationException("could not find a free mock port pair");
    }

    private static bool IsPortFree(int port)
    {
        try
        {
            using TcpListener listener = new(IPAddress.Loopback, port);
            listener.Start();
            return true;
        }
        catch (SocketException)
        {
            return false;
        }
    }

    private static string FindDotnet()
    {
        string? processPath = Environment.ProcessPath;
        if (processPath is not null
            && string.Equals(Path.GetFileNameWithoutExtension(processPath), "dotnet", StringComparison.OrdinalIgnoreCase))
        {
            return processPath;
        }

        return "dotnet";
    }

    private static string FindHarnessDll()
    {
        string configuration = typeof(ProcessTargetIntegrationTests)
            .Assembly
            .GetCustomAttribute<AssemblyConfigurationAttribute>()?
            .Configuration ?? "Debug";
        return FindHarnessDllForConfiguration(configuration, AppContext.BaseDirectory);
    }

    public static string FindHarnessDllForConfiguration(string configuration, string startDirectory)
    {
        DirectoryInfo? directory = new(startDirectory);
        while (directory is not null)
        {
            string candidate = Path.Combine(
                directory.FullName,
                "Cleanuparr.StressTests",
                "bin",
                configuration,
                "net10.0",
                "Cleanuparr.StressTests.dll");
            string runtimeConfig = Path.ChangeExtension(candidate, ".runtimeconfig.json");
            if (File.Exists(candidate) && File.Exists(runtimeConfig))
            {
                return candidate;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException($"could not find the built stress harness for configuration {configuration}");
    }
}

using System.Diagnostics;

namespace Cleanuparr.StressTests.Driver;

public static class DockerCli
{
    public static async Task<string> ExecAsync(string container, params string[] execArgs)
    {
        return await ExecWithContainerAsync(container, execArgs);
    }

    public static async Task<bool> TryExecAsync(string container, params string[] execArgs)
    {
        try
        {
            await ExecWithContainerAsync(container, execArgs);
            return true;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    public static async Task<string?> TryReadLabelAsync(string container, string label)
    {
        try
        {
            string output = await RunDockerAsync(
                "inspect",
                "--format",
                $"{{{{index .Config.Labels \"{label}\"}}}}",
                container);
            string value = output.Trim();
            return string.IsNullOrEmpty(value) || string.Equals(value, "<no value>", StringComparison.Ordinal)
                ? null
                : value;
        }
        catch (InvalidOperationException)
        {
            // missing container or label leaves the commit unknown
            return null;
        }
    }

    public static async Task CopyFromContainerAsync(string container, string containerPath, string hostPath)
    {
        ProcessStartInfo psi = new()
        {
            FileName = "docker",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        psi.ArgumentList.Add("cp");
        psi.ArgumentList.Add($"{container}:{containerPath}");
        psi.ArgumentList.Add(hostPath);

        using Process process = Process.Start(psi)
            ?? throw new InvalidOperationException("failed to start docker");
        Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync();
        Task<string> stderrTask = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        await stdoutTask;
        string stderr = await stderrTask;

        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"docker cp failed ({process.ExitCode}): {stderr}");
        }
    }

    public static async Task RunEphemeralAsync(string image, string volumesFromContainer, IReadOnlyList<string> arguments)
    {
        ProcessStartInfo psi = new()
        {
            FileName = "docker",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        psi.ArgumentList.Add("run");
        psi.ArgumentList.Add("--rm");
        psi.ArgumentList.Add("--user");
        psi.ArgumentList.Add("0");
        psi.ArgumentList.Add("--volumes-from");
        psi.ArgumentList.Add(volumesFromContainer);
        psi.ArgumentList.Add("--entrypoint");
        psi.ArgumentList.Add("dotnet");
        psi.ArgumentList.Add(image);
        psi.ArgumentList.Add("Cleanuparr.StressTests.dll");
        foreach (string argument in arguments)
        {
            psi.ArgumentList.Add(argument);
        }

        using Process process = Process.Start(psi)
            ?? throw new InvalidOperationException("failed to start docker");
        Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync();
        Task<string> stderrTask = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        string stdout = await stdoutTask;
        string stderr = await stderrTask;

        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"docker run {image} failed ({process.ExitCode}): {stderr} {stdout}".Trim());
        }
    }

    public static async Task<DateTimeOffset> RestartAndReadStartedAtAsync(string container)
    {
        await RunDockerAsync("restart", container);
        return await ReadStartedAtAsync(container);
    }

    public static async Task<DateTimeOffset> ReadStartedAtAsync(string container)
    {
        string output = await RunDockerAsync("inspect", "--format", "{{.State.StartedAt}}", container);
        return DockerTimestampParser.Parse(output);
    }

    public static async Task<long?> ImageSizeBytesAsync(string image)
    {
        try
        {
            string output = await RunDockerAsync("image", "inspect", "--format", "{{.Size}}", image);
            return long.TryParse(output.Trim(), out long size) ? size : null;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    private static async Task<string> RunDockerAsync(params string[] arguments)
    {
        ProcessStartInfo psi = new()
        {
            FileName = "docker",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (string argument in arguments)
        {
            psi.ArgumentList.Add(argument);
        }

        using Process process = Process.Start(psi)
            ?? throw new InvalidOperationException("failed to start docker");
        Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync();
        Task<string> stderrTask = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        string stdout = await stdoutTask;
        string stderr = await stderrTask;

        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"docker {arguments[0]} failed ({process.ExitCode}): {stderr}");
        }

        return stdout;
    }

    public static async Task WriteContainerFileAsync(string container, string content)
    {
        ProcessStartInfo psi = new()
        {
            FileName = "docker",
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        psi.ArgumentList.Add("exec");
        psi.ArgumentList.Add("-i");
        psi.ArgumentList.Add(container);
        psi.ArgumentList.Add("sh");
        psi.ArgumentList.Add("-c");
        psi.ArgumentList.Add("cat > /sys/fs/cgroup/memory.peak");

        using Process process = Process.Start(psi)
            ?? throw new InvalidOperationException("failed to start docker");
        await process.StandardInput.WriteAsync(content);
        process.StandardInput.Close();
        Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync();
        Task<string> stderrTask = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        await stdoutTask;
        string stderr = await stderrTask;

        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"docker exec failed ({process.ExitCode}): {stderr}");
        }
    }

    private static async Task<string> ExecWithContainerAsync(string container, params string[] execArgs)
    {
        ProcessStartInfo psi = new()
        {
            FileName = "docker",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        psi.ArgumentList.Add("exec");
        psi.ArgumentList.Add(container);
        foreach (string arg in execArgs)
        {
            psi.ArgumentList.Add(arg);
        }

        using Process process = Process.Start(psi)
            ?? throw new InvalidOperationException("failed to start docker");
        Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync();
        Task<string> stderrTask = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        string stdout = await stdoutTask;
        string stderr = await stderrTask;

        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"docker exec failed ({process.ExitCode}): {stderr}");
        }

        return stdout;
    }
}

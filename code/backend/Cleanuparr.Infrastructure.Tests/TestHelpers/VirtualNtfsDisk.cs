using System.Diagnostics;
using System.Security.Principal;

namespace Cleanuparr.Infrastructure.Tests.TestHelpers;

public sealed class VirtualNtfsDisk : IDisposable
{
    private const int SizeMegabytes = 64;
    private const int DiskpartTimeoutMilliseconds = 60_000;

    private readonly string _vhdPath;
    private readonly string _mountPoint;
    private bool _created;
    private bool _disposed;

    private VirtualNtfsDisk(string vhdPath, string mountPoint)
    {
        _vhdPath = vhdPath;
        _mountPoint = mountPoint;
    }

    public string MountPoint => _mountPoint;

    public static bool IsProcessElevated()
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        WindowsPrincipal principal = new(identity);
        return principal.IsInRole(WindowsBuiltInRole.Administrator);
    }

    public static VirtualNtfsDisk Create(string vhdPath, string mountPoint)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("diskpart requires Windows");
        }

        string? vhdDirectory = Path.GetDirectoryName(vhdPath);
        if (!string.IsNullOrEmpty(vhdDirectory))
        {
            Directory.CreateDirectory(vhdDirectory);
        }

        Directory.CreateDirectory(mountPoint);
        if (Directory.EnumerateFileSystemEntries(mountPoint).Any())
        {
            throw new InvalidOperationException($"Mount point is not empty: {mountPoint}");
        }

        VirtualNtfsDisk disk = new(vhdPath, mountPoint);
        try
        {
            RunDiskpart(string.Join(
                Environment.NewLine,
                $"create vdisk file=\"{vhdPath}\" maximum={SizeMegabytes} type=expandable",
                $"select vdisk file=\"{vhdPath}\"",
                "attach vdisk",
                "create partition primary",
                "format fs=ntfs quick",
                $"assign mount=\"{mountPoint}\""));
            disk._created = true;
        }
        catch
        {
            disk.Dispose();
            throw;
        }

        return disk;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        if (_created)
        {
            RunDiskpart(string.Join(
                Environment.NewLine,
                $"select vdisk file=\"{_vhdPath}\"",
                "detach vdisk"));
            File.Delete(_vhdPath);
            return;
        }

        TryCleanUpPartialDisk();
    }

    private void TryCleanUpPartialDisk()
    {
        // A diskpart script that fails halfway may leave the disk attached.
        try
        {
            if (!File.Exists(_vhdPath))
            {
                return;
            }

            try
            {
                RunDiskpart(string.Join(
                    Environment.NewLine,
                    $"select vdisk file=\"{_vhdPath}\"",
                    "detach vdisk"));
            }
            catch
            {
                // The disk never attached.
            }

            File.Delete(_vhdPath);
        }
        catch
        {
            // The creation failure is the one worth reporting.
        }
    }

    private static void RunDiskpart(string script)
    {
        string scriptPath = Path.Combine(Path.GetTempPath(), $"cleanuparr-diskpart-{Guid.NewGuid():N}.txt");
        File.WriteAllText(scriptPath, script);
        try
        {
            using Process process = new();
            process.StartInfo = new ProcessStartInfo
            {
                FileName = "diskpart.exe",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            process.StartInfo.ArgumentList.Add("/s");
            process.StartInfo.ArgumentList.Add(scriptPath);
            process.Start();

            Task<string> standardOutput = process.StandardOutput.ReadToEndAsync();
            Task<string> standardError = process.StandardError.ReadToEndAsync();

            if (!process.WaitForExit(DiskpartTimeoutMilliseconds))
            {
                if (!process.HasExited)
                {
                    try
                    {
                        process.Kill(entireProcessTree: true);
                    }
                    catch (InvalidOperationException)
                    {
                        // The process exited between the check and the kill.
                    }
                }

                process.WaitForExit();
                string timedOutOutput = ReadOutput(standardOutput, standardError);
                throw new TimeoutException(
                    $"diskpart timed out after {DiskpartTimeoutMilliseconds} ms. Output:{Environment.NewLine}{timedOutOutput}");
            }

            string output = ReadOutput(standardOutput, standardError);
            if (process.ExitCode != 0 || output.Contains("encountered an error", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    $"diskpart exited with code {process.ExitCode}. Output:{Environment.NewLine}{output}");
            }
        }
        finally
        {
            File.Delete(scriptPath);
        }
    }

    private static string ReadOutput(Task<string> standardOutput, Task<string> standardError)
    {
        return $"{standardOutput.GetAwaiter().GetResult()}{standardError.GetAwaiter().GetResult()}";
    }
}

using Cleanuparr.Shared.Helpers;
using Microsoft.Extensions.Logging;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Utilities;

public sealed class ConfigFilePermissionsWindowsTests : IDisposable
{
    private readonly string _configDir = Directory.CreateTempSubdirectory("cleanuparr-permissions-windows-").FullName;
    private readonly ILogger _logger = Substitute.For<ILogger>();

    public void Dispose()
    {
        if (Directory.Exists(_configDir))
        {
            Directory.Delete(_configDir, recursive: true);
        }
    }

    [SkippableFact]
    [Trait("Category", "Windows")]
    public void Restrict_OnWindows_LeavesFilesReadableAndWritableAndLogsNothing()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "Windows only");
        string[] fileNames = ["cleanuparr.json", "jwt-key.bin", "cleanuparr.db", "upgrade.lock"];
        foreach (string fileName in fileNames)
        {
            File.WriteAllText(Path.Combine(_configDir, fileName), "content");
        }

        string keysDirectory = Path.Combine(_configDir, "DataProtection-Keys");
        Directory.CreateDirectory(keysDirectory);
        string keyFile = Path.Combine(keysDirectory, "key-1.xml");
        File.WriteAllText(keyFile, "key");

        ConfigFilePermissions.Restrict(_configDir, _logger);

        foreach (string fileName in fileNames)
        {
            string path = Path.Combine(_configDir, fileName);
            File.ReadAllText(path).ShouldBe("content");
            File.AppendAllText(path, "more");
            File.ReadAllText(path).ShouldBe("contentmore");
        }

        File.ReadAllText(keyFile).ShouldBe("key");
        File.AppendAllText(keyFile, "more");
        File.ReadAllText(keyFile).ShouldBe("keymore");
        _logger.ReceivedCalls().ShouldBeEmpty();
    }

    [SkippableFact]
    [Trait("Category", "Windows")]
    public void CreateNewFileOptions_OnWindows_CreatesAFile()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "Windows only");
        string path = Path.Combine(_configDir, "created.txt");

        using (FileStream stream = new(path, ConfigFilePermissions.CreateNewFileOptions()))
        {
            stream.Write("content"u8);
        }

        File.Exists(path).ShouldBeTrue();
        File.ReadAllText(path).ShouldBe("content");
        File.AppendAllText(path, "more");
        File.ReadAllText(path).ShouldBe("contentmore");
    }
}

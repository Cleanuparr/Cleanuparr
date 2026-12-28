using Cleanuparr.Infrastructure.Features.Notifications.Apprise;
using Cleanuparr.Persistence.Models.Configuration.Notification;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.Notifications.Apprise;

[Collection(AppriseCliPathCollection.Name)]
public class AppriseCliProxyProcessTests
{
    [SkippableFact]
    public async Task SendNotification_WhenCliFails_MasksServiceAddressesInOutput()
    {
        Skip.If(OperatingSystem.IsWindows(), "The fake apprise script requires a Unix shell");

        string originalPath = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        string tempDirectory = Path.Combine(Path.GetTempPath(), $"apprise-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDirectory);

        try
        {
            await WriteFakeAppriseScriptAsync(tempDirectory, makeExecutable: true);
            Environment.SetEnvironmentVariable(
                "PATH",
                $"{tempDirectory}{Path.PathSeparator}{originalPath}");

            AppriseCliProxy proxy = new();
            ApprisePayload payload = new()
            {
                Title = "Test Title",
                Body = "Test Body",
                Type = "info"
            };
            AppriseConfig config = new()
            {
                ServiceUrls = "discord://webhook_id/secret-token"
            };

            AppriseException exception = await Should.ThrowAsync<AppriseException>(() =>
                proxy.SendNotification(payload, config));

            exception.Message.ShouldNotContain("secret-token");
            exception.Message.ShouldNotContain("webhook_id");
            exception.Message.ShouldContain("discord://***");
            exception.Message.ShouldContain("--verbose");
            exception.Message.ShouldContain("Test Body");
        }
        finally
        {
            Environment.SetEnvironmentVariable("PATH", originalPath);
            Directory.Delete(tempDirectory, recursive: true);
        }
    }

    [SkippableFact]
    public async Task SendNotification_WhenStartErrorNamesServiceAddress_MasksAddress()
    {
        Skip.If(OperatingSystem.IsWindows(), "The fake apprise script requires a Unix shell");

        string originalPath = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        string originalDirectory = Environment.CurrentDirectory;
        string tempDirectory = Path.Combine(Path.GetTempPath(), $"apprise-test-{Guid.NewGuid():N}");
        // A directory name cannot hold "://", so the address sits in its percent-encoded form.
        string workingDirectory = Path.Combine(
            tempDirectory,
            "discord%3a%2f%2fwebhook_id%2fsecret-token");
        Directory.CreateDirectory(workingDirectory);

        try
        {
            await WriteFakeAppriseScriptAsync(tempDirectory, makeExecutable: false);
            Directory.SetCurrentDirectory(workingDirectory);
            Environment.SetEnvironmentVariable("PATH", tempDirectory);

            AppriseCliProxy proxy = new();
            ApprisePayload payload = new()
            {
                Title = "Test Title",
                Body = "Test Body",
                Type = "info"
            };
            AppriseConfig config = new()
            {
                ServiceUrls = "discord://webhook_id/secret-token"
            };

            AppriseException exception = await Should.ThrowAsync<AppriseException>(() =>
                proxy.SendNotification(payload, config));

            exception.Message.ShouldNotContain("secret-token");
            exception.Message.ShouldNotContain("webhook_id");
            exception.Message.ShouldContain("discord://***");
            exception.Message.ShouldContain("Apprise CLI failed");
            exception.Message.ShouldContain("No such file or directory");
            exception.ToString().ShouldNotContain("secret-token");
            exception.ToString().ShouldNotContain("webhook_id");
            exception.ToString().ShouldContain("discord://***");
        }
        finally
        {
            Directory.SetCurrentDirectory(originalDirectory);
            Environment.SetEnvironmentVariable("PATH", originalPath);
            Directory.Delete(tempDirectory, recursive: true);
        }
    }

    private static async Task WriteFakeAppriseScriptAsync(string directory, bool makeExecutable)
    {
        string scriptPath = Path.Combine(directory, "apprise");
        await File.WriteAllTextAsync(scriptPath, "#!/bin/sh\nprintf '%s\\n' \"$@\"\nexit 1\n");
        File.SetUnixFileMode(
            scriptPath,
            makeExecutable
                ? UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
                : UnixFileMode.UserRead | UnixFileMode.UserWrite);
    }
}

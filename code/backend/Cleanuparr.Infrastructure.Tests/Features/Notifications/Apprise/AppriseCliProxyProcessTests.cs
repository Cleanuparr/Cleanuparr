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
            string scriptPath = Path.Combine(tempDirectory, "apprise");
            await File.WriteAllTextAsync(scriptPath, "#!/bin/sh\nprintf '%s\\n' \"$@\"\nexit 1\n");
            File.SetUnixFileMode(
                scriptPath,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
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
}

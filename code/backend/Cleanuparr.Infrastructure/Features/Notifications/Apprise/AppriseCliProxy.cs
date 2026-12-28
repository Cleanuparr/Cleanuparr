using System.Text;
using Cleanuparr.Persistence.Models.Configuration.Notification;
using Cleanuparr.Shared.Helpers;
using CliWrap;

namespace Cleanuparr.Infrastructure.Features.Notifications.Apprise;

public sealed class AppriseCliProxy : IAppriseCliProxy
{
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(30);

    public async Task SendNotification(ApprisePayload payload, AppriseConfig config)
    {
        string[]? serviceUrls = config.ServiceUrls?
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(url => url.Trim())
            .Where(url => !string.IsNullOrEmpty(url))
            .ToArray();

        if (serviceUrls == null || serviceUrls.Length == 0)
        {
            throw new AppriseException("No service URLs configured");
        }

        List<string> args = ["--verbose"];

        if (!string.IsNullOrEmpty(payload.Title))
        {
            args.AddRange(["--title", payload.Title]);
        }

        args.AddRange(["--body", payload.Body, "--notification-type", payload.Type]);

        if (!string.IsNullOrEmpty(payload.ImageUrl))
        {
            args.AddRange(["--attach", payload.ImageUrl]);
        }

        args.AddRange(serviceUrls);

        await ExecuteAppriseAsync(args, serviceUrls);
    }

    private static async Task ExecuteAppriseAsync(IReadOnlyCollection<string> arguments, IReadOnlyCollection<string> serviceUrls)
    {
        using CancellationTokenSource cts = new(DefaultTimeout);
        StringBuilder message = new();

        try
        {
            CommandResult result = await Cli.Wrap("apprise")
                .WithArguments(arguments)
                .WithStandardOutputPipe(PipeTarget.ToStringBuilder(message))
                .WithStandardErrorPipe(PipeTarget.ToStringBuilder(message))
                .WithValidation(CommandResultValidation.None)
                .ExecuteAsync(cts.Token);

            if (!result.IsSuccess)
            {
                string output = SensitiveDataHelper.MaskAppriseServiceAddresses(message.ToString(), serviceUrls);
                throw new AppriseException($"Apprise CLI failed with: {output}");
            }
        }
        catch (AppriseException)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            throw new AppriseException($"Apprise CLI timed out after {DefaultTimeout.TotalSeconds} seconds.");
        }
        catch (Exception exception)
        {
            string? sanitizedMessage = SanitizedExceptionMessage(exception, serviceUrls);
            if (sanitizedMessage is null)
            {
                throw new AppriseException("Apprise CLI failed", exception);
            }

            throw new AppriseException($"Apprise CLI failed: {sanitizedMessage}");
        }
    }

    private static string? SanitizedExceptionMessage(Exception exception, IReadOnlyCollection<string> serviceUrls)
    {
        List<string> messages = new();
        bool changed = false;

        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            string message = SensitiveDataHelper.MaskAppriseServiceAddresses(current.Message, serviceUrls);
            changed |= message != current.Message;
            messages.Add(message);
        }

        return changed ? string.Join(" -> ", messages) : null;
    }
}

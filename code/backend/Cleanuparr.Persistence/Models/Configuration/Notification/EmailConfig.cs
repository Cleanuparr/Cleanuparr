using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using System.Text.RegularExpressions;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Domain.Exceptions;
using Cleanuparr.Shared.Attributes;

namespace Cleanuparr.Persistence.Models.Configuration.Notification;

public sealed partial record EmailConfig : IConfig
{
    [Key]
    [DatabaseGenerated(DatabaseGeneratedOption.Identity)]
    public Guid Id { get; init; } = Guid.NewGuid();

    [Required]
    public Guid NotificationConfigId { get; init; }

    [ForeignKey(nameof(NotificationConfigId))]
    public NotificationConfig NotificationConfig { get; init; } = null!;

    [Required]
    [MaxLength(255)]
    public string Host { get; init; } = string.Empty;

    public int Port { get; init; } = 587;

    public EmailEncryption Encryption { get; init; } = EmailEncryption.Preferred;

    [MaxLength(255)]
    public string? Username { get; init; }

    [MaxLength(255)]
    [SensitiveData]
    public string? Password { get; init; }

    /// <summary>
    /// Sender address, either "address" or "Name &lt;address&gt;".
    /// </summary>
    [Required]
    [MaxLength(255)]
    public string From { get; init; } = string.Empty;

    /// <summary>
    /// Recipient addresses, each either "address" or "Name &lt;address&gt;".
    /// </summary>
    public List<string> To { get; init; } = [];

    public bool IsValid()
    {
        return !string.IsNullOrWhiteSpace(Host) &&
               !string.IsNullOrWhiteSpace(From) &&
               To.Any(recipient => !string.IsNullOrWhiteSpace(recipient));
    }

    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Host))
        {
            throw new CustomValidationException("Email host is required");
        }

        if (Port is < 1 or > 65535)
        {
            throw new CustomValidationException("Email port must be between 1 and 65535");
        }

        if (!AddressPattern().IsMatch(From.Trim()))
        {
            throw new CustomValidationException($"Email sender '{From}' is not a valid address");
        }

        if (To.Count == 0)
        {
            throw new CustomValidationException("At least one email recipient is required");
        }

        HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);

        foreach (string recipient in To)
        {
            if (!AddressPattern().IsMatch(recipient.Trim()))
            {
                throw new CustomValidationException($"Email recipient '{recipient}' is not a valid address");
            }

            if (!seen.Add(recipient.Trim()))
            {
                throw new CustomValidationException($"Email recipient '{recipient}' is listed more than once");
            }
        }

        if (!string.IsNullOrEmpty(Password) && string.IsNullOrWhiteSpace(Username))
        {
            throw new CustomValidationException("Email password requires a username");
        }
    }

    [GeneratedRegex(@"^(?:[^<>]*<[^@\s<>]+@[^@\s<>]+>|[^@\s<>]+@[^@\s<>]+)$")]
    private static partial Regex AddressPattern();
}

namespace Cleanuparr.Domain.Enums;

public enum EmailEncryption
{
    /// <summary>
    /// Uses SSL on port 465 and STARTTLS elsewhere when the server offers it, else plain text.
    /// </summary>
    Preferred,

    /// <summary>
    /// Requires TLS: SSL on port 465, STARTTLS elsewhere.
    /// </summary>
    Always,

    /// <summary>
    /// Sends in plain text.
    /// </summary>
    Never
}

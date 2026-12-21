using Cleanuparr.Persistence.Models.Auth;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Cleanuparr.Persistence.Startup;

/// <summary>
/// Writes the API key from <c>CLEANUPARR_API_KEY</c> onto the existing user at startup.
/// </summary>
public sealed class ConfiguredApiKeyApplier
{
    private readonly ILogger<ConfiguredApiKeyApplier> _logger;
    private readonly TimeProvider _timeProvider;

    /// <summary>
    /// Creates the applier.
    /// </summary>
    /// <param name="logger">Logs when the stored key changes.</param>
    /// <param name="timeProvider">Stamps the user's update time.</param>
    public ConfiguredApiKeyApplier(ILogger<ConfiguredApiKeyApplier> logger, TimeProvider timeProvider)
    {
        _logger = logger;
        _timeProvider = timeProvider;
    }

    /// <summary>
    /// Replaces the stored key when it differs from <paramref name="configuredKey"/>.
    /// Does nothing when no key is configured or no user exists yet.
    /// </summary>
    public async Task ApplyAsync(UsersContext context, string? configuredKey, CancellationToken cancellationToken)
    {
        if (configuredKey is null)
        {
            return;
        }

        User? user = await context.Users.FirstOrDefaultAsync(cancellationToken);

        if (user is null || user.ApiKey == configuredKey)
        {
            return;
        }

        user.ApiKey = configuredKey;
        user.UpdatedAt = _timeProvider.GetUtcNow();
        await context.SaveChangesAsync(cancellationToken);

        _logger.LogInformation("API key set from CLEANUPARR_API_KEY");
    }
}

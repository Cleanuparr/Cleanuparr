using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.Notifications.Apprise;

/// <summary>
/// PATH changes would leak into specs running in parallel.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public class AppriseCliPathCollection
{
    public const string Name = "AppriseCliPath";
}

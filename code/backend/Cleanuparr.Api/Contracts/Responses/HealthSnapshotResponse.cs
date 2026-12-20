using Cleanuparr.Infrastructure.Health;

namespace Cleanuparr.Api.Contracts.Responses;

/// <summary>
/// Cached health of every checked download client and arr instance, keyed by id
/// </summary>
public sealed record HealthSnapshotResponse(
    IDictionary<Guid, HealthStatus> Clients,
    IDictionary<Guid, ArrHealthStatus> Arrs);

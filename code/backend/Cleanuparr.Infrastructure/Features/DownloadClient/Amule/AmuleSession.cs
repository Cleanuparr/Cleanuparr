namespace Cleanuparr.Infrastructure.Features.DownloadClient.Amule;

internal sealed record AmuleSession(string Token, DateTimeOffset ExpiresAt);

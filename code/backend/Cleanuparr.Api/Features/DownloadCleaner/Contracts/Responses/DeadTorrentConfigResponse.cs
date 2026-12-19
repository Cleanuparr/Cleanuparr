using Cleanuparr.Persistence.Models.Configuration.DownloadCleaner;

namespace Cleanuparr.Api.Features.DownloadCleaner.Contracts.Responses;

public sealed record DeadTorrentConfigResponse
{
    public bool Enabled { get; init; }

    public required string TargetCategory { get; init; }

    public bool UseTag { get; init; }

    public bool IgnoreSeeders { get; init; }

    public ushort MaxStrikes { get; init; }

    public required List<string> Categories { get; init; }

    public static DeadTorrentConfigResponse From(DeadTorrentConfig config) => new()
    {
        Enabled = config.Enabled,
        TargetCategory = config.TargetCategory,
        UseTag = config.UseTag,
        IgnoreSeeders = config.IgnoreSeeders,
        MaxStrikes = config.MaxStrikes,
        Categories = config.Categories,
    };
}

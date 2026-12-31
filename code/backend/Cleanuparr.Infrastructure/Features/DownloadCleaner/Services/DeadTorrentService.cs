using Cleanuparr.Domain.Entities;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Domain.Exceptions;
using Cleanuparr.Infrastructure.Features.Context;
using Cleanuparr.Infrastructure.Features.DownloadClient;
using Cleanuparr.Infrastructure.Features.ItemStriker;
using Cleanuparr.Persistence;
using Cleanuparr.Persistence.Models.Configuration.DownloadCleaner;
using Microsoft.Extensions.Logging;

namespace Cleanuparr.Infrastructure.Features.DownloadCleaner.Services;

/// <inheritdoc cref="IDeadTorrentService" />
public sealed class DeadTorrentService : IDeadTorrentService
{
    private static readonly TimeSpan UnregisteredGracePeriod = TimeSpan.FromHours(1);

    private readonly ILogger<DeadTorrentService> _logger;
    private readonly DataContext _dataContext;
    private readonly TimeProvider _timeProvider;
    private readonly IStriker _striker;
    private readonly ICategoryChangeService _categoryChangeService;

    public DeadTorrentService(
        ILogger<DeadTorrentService> logger,
        DataContext dataContext,
        TimeProvider timeProvider,
        IStriker striker,
        ICategoryChangeService categoryChangeService)
    {
        _logger = logger;
        _dataContext = dataContext;
        _timeProvider = timeProvider;
        _striker = striker;
        _categoryChangeService = categoryChangeService;
    }

    public async Task ProcessAsync(IDeadTorrentCapable downloadService, List<ITorrentItemWrapper> clientDownloads, CancellationToken cancellationToken = default)
    {
        DeadTorrentConfig? config = await DownloadCleanerClientSettings.GetEnabledDeadTorrentConfigAsync(
            _dataContext, downloadService.ClientConfig.Id, cancellationToken);
        await ProcessAsync(downloadService, clientDownloads, config, cancellationToken);
    }

    public async Task ProcessAsync(
        IDeadTorrentCapable downloadService,
        List<ITorrentItemWrapper> clientDownloads,
        DownloadCleanerClientSettingsSnapshot settings,
        CancellationToken cancellationToken = default)
    {
        await ProcessAsync(downloadService, clientDownloads, settings.DeadTorrentConfig, cancellationToken);
    }

    private async Task ProcessAsync(
        IDeadTorrentCapable downloadService,
        List<ITorrentItemWrapper> clientDownloads,
        DeadTorrentConfig? config,
        CancellationToken cancellationToken)
    {
        if (config is null)
        {
            return;
        }

        if (config.Categories.Count is 0)
        {
            _logger.LogWarning("Dead torrent config is enabled but no categories are configured for {Name}", downloadService.ClientConfig.Name);
            return;
        }

        bool ignoreSeeders = config.IgnoreSeeders && downloadService is IIgnoreSeedersCapable;
        bool useTag = config.UseTag && downloadService is ITaggingCapable;

        List<ITorrentItemWrapper> candidates = clientDownloads
            .Where(t => !string.IsNullOrEmpty(t.DownloadId))
            .Where(t => config.Categories.Any(cat => cat.Equals(t.Category, StringComparison.OrdinalIgnoreCase)))
            .Where(t => useTag
                ? !t.Tags.Contains(config.TargetCategory, StringComparer.OrdinalIgnoreCase)
                : !config.TargetCategory.Equals(t.Category, StringComparison.OrdinalIgnoreCase))
            .ToList();

        _logger.LogDebug(
            "dead torrent scan | {Candidates}/{Total} candidates | categories: {Categories} | ignore seeders: {IgnoreSeeders}",
            candidates.Count,
            clientDownloads.Count,
            string.Join(", ", config.Categories),
            ignoreSeeders);

        if (candidates.Count is 0)
        {
            return;
        }

        try
        {
            await downloadService.CreateCategoryAsync(config.TargetCategory);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to create category {Category}", config.TargetCategory);
        }

        foreach (ITorrentItemWrapper torrent in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();

            ContextProvider.SetDownloadClient(downloadService.ClientConfig);
            ContextProvider.Set(ContextProvider.Keys.ItemName, torrent.Name);
            ContextProvider.Set(ContextProvider.Keys.Hash, torrent.DownloadId);

            bool unregistered = torrent.TrackerHealth is TrackerHealth.Unregistered
                                && !WithinGracePeriod(torrent);

            if (ignoreSeeders && !unregistered)
            {
                if (torrent.TrackerHealth is TrackerHealth.Working)
                {
                    await _striker.ResetStrikeAsync(torrent.DownloadId, torrent.Name, StrikeType.DeadTorrent);
                }

                continue;
            }

            if (torrent.SeederCount > 0 && !unregistered)
            {
                await _striker.ResetStrikeAsync(torrent.DownloadId, torrent.Name, StrikeType.DeadTorrent);
                continue;
            }

            string reason = unregistered ? "tracker reports unregistered" : "no seeders";

            _logger.LogDebug(
                "dead torrent candidate | {Reason} | seeders: {Seeders} | tracker: {Health} | {Name}",
                reason,
                torrent.SeederCount,
                torrent.TrackerHealth,
                torrent.Name);

            bool shouldMove = await _striker.StrikeAndCheckLimit(
                torrent.DownloadId,
                torrent.Name,
                config.MaxStrikes,
                StrikeType.DeadTorrent);

            if (!shouldMove)
            {
                continue;
            }

            try
            {
                bool usedTag = await _categoryChangeService.ChangeCategoryAsync(downloadService, torrent, config.TargetCategory, config.UseTag);

                _logger.LogInformation(
                    "dead torrent moved to {Target} | {Reason} | tag: {UseTag} | {Name}",
                    config.TargetCategory,
                    reason,
                    usedTag,
                    torrent.Name);
            }
            catch (DownloadNotFoundException)
            {
                _logger.LogDebug("skip | torrent no longer exists in the download client | {Name}", torrent.Name);
            }
        }
    }

    private bool WithinGracePeriod(ITorrentItemWrapper torrent)
    {
        if (torrent.AddedOn is null)
        {
            return false;
        }

        TimeSpan age = _timeProvider.GetUtcNow() - torrent.AddedOn.Value;

        // A client clock ahead of local time yields a negative age, not newly added.
        return age >= TimeSpan.Zero && age < UnregisteredGracePeriod;
    }
}

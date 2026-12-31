using Cleanuparr.Domain.Enums;
using Cleanuparr.Infrastructure.Features.DownloadCleaner.Services;
using Cleanuparr.Infrastructure.Features.DownloadClient;
using Cleanuparr.Infrastructure.Tests.Features.Jobs.TestHelpers;
using Cleanuparr.Persistence;
using Cleanuparr.Persistence.Models.Configuration;
using Cleanuparr.Persistence.Models.Configuration.DownloadCleaner;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.Jobs;

public sealed class DownloadCleanerClientSettingsTests : IDisposable
{
    private readonly DataContext _dataContext = TestDataContextFactory.Create();

    public void Dispose()
    {
        _dataContext.Dispose();
    }

    [Theory]
    [InlineData(DownloadClientTypeName.qBittorrent)]
    [InlineData(DownloadClientTypeName.Deluge)]
    [InlineData(DownloadClientTypeName.Transmission)]
    [InlineData(DownloadClientTypeName.uTorrent)]
    [InlineData(DownloadClientTypeName.rTorrent)]
    [InlineData(DownloadClientTypeName.Amule)]
    public async Task HasEnabledSettings_WithSeedingRule_OnlyCoversItsOwnClient(DownloadClientTypeName typeName)
    {
        DownloadClientConfig owner = TestDataContextFactory.AddDownloadClient(_dataContext, "Owner", typeName);
        DownloadClientConfig other = TestDataContextFactory.AddDownloadClient(_dataContext, "Other", typeName);
        _dataContext.Add(CreateRule(typeName, owner.Id));
        await _dataContext.SaveChangesAsync();

        (await LoadAsync(owner)).HasEnabledSettings.ShouldBeTrue();
        (await LoadAsync(other)).HasEnabledSettings.ShouldBeFalse();
    }

    [Fact]
    public async Task HasEnabledSettings_WithUnlinkedConfig_OnlyCoversItsOwnClient()
    {
        DownloadClientConfig first = TestDataContextFactory.AddDownloadClient(_dataContext, "First");
        DownloadClientConfig second = TestDataContextFactory.AddDownloadClient(_dataContext, "Second");
        UnlinkedConfig config = TestDataContextFactory.AddUnlinkedConfig(_dataContext);

        (await LoadAsync(first)).HasEnabledSettings.ShouldBe(config.DownloadClientConfigId == first.Id);
        (await LoadAsync(second)).HasEnabledSettings.ShouldBe(config.DownloadClientConfigId == second.Id);
    }

    [Fact]
    public async Task HasEnabledSettings_WithDeadTorrentConfig_OnlyCoversItsOwnClient()
    {
        DownloadClientConfig first = TestDataContextFactory.AddDownloadClient(_dataContext, "First");
        DownloadClientConfig second = TestDataContextFactory.AddDownloadClient(_dataContext, "Second");
        DeadTorrentConfig config = TestDataContextFactory.AddDeadTorrentConfig(_dataContext);

        (await LoadAsync(first)).HasEnabledSettings.ShouldBe(config.DownloadClientConfigId == first.Id);
        (await LoadAsync(second)).HasEnabledSettings.ShouldBe(config.DownloadClientConfigId == second.Id);
    }

    [Fact]
    public async Task HasEnabledSettings_WithSettingsTheClientCannotUse_IsFalse()
    {
        DownloadClientConfig client = TestDataContextFactory.AddDownloadClient(_dataContext);
        TestDataContextFactory.AddUnlinkedConfig(_dataContext);
        TestDataContextFactory.AddDeadTorrentConfig(_dataContext);
        ISeedingCleanupCapable downloadService = Substitute.For<ISeedingCleanupCapable>();
        downloadService.ClientConfig.Returns(client);

        (await DownloadCleanerClientSettings.LoadAsync(_dataContext, downloadService)).HasEnabledSettings.ShouldBeFalse();
    }

    [Fact]
    public async Task NeedsTrackers_WithNothingSet_IsFalse()
    {
        DownloadClientConfig client = TestDataContextFactory.AddDownloadClient(_dataContext);

        (await LoadAsync(client)).NeedsTrackers(false).ShouldBeFalse();
    }

    [Fact]
    public async Task NeedsTrackers_WithIgnoredDownloads_IsTrue()
    {
        DownloadClientConfig client = TestDataContextFactory.AddDownloadClient(_dataContext);

        (await LoadAsync(client)).NeedsTrackers(true).ShouldBeTrue();
    }

    [Fact]
    public async Task NeedsTrackers_WithDeadTorrentConfig_IsTrue()
    {
        DownloadClientConfig client = TestDataContextFactory.AddDownloadClient(_dataContext);
        TestDataContextFactory.AddDeadTorrentConfig(_dataContext);

        (await LoadAsync(client)).NeedsTrackers(false).ShouldBeTrue();
    }

    [Fact]
    public async Task NeedsTrackers_WithTrackerPatternRuleNextToRuleWithout_IsTrue()
    {
        DownloadClientConfig client = TestDataContextFactory.AddDownloadClient(_dataContext);
        ISeedingRule withoutTrackerPatterns = CreateRule(client.TypeName, client.Id);
        ISeedingRule withTrackerPatterns = CreateRule(client.TypeName, client.Id);
        withTrackerPatterns.TrackerPatterns = ["tracker.example"];
        _dataContext.AddRange(withoutTrackerPatterns, withTrackerPatterns);
        await _dataContext.SaveChangesAsync();

        (await LoadAsync(client)).NeedsTrackers(false).ShouldBeTrue();
    }

    [Fact]
    public async Task NeedsTrackers_WithUnlinkedConfigOnly_IsFalse()
    {
        DownloadClientConfig client = TestDataContextFactory.AddDownloadClient(_dataContext);
        TestDataContextFactory.AddUnlinkedConfig(_dataContext);

        (await LoadAsync(client)).NeedsTrackers(false).ShouldBeFalse();
    }

    private async Task<DownloadCleanerClientSettingsSnapshot> LoadAsync(DownloadClientConfig client)
    {
        IMockDownloadService downloadService = Substitute.For<IMockDownloadService>();
        downloadService.ClientConfig.Returns(client);

        return await DownloadCleanerClientSettings.LoadAsync(_dataContext, downloadService);
    }

    private static ISeedingRule CreateRule(DownloadClientTypeName typeName, Guid clientId) => typeName switch
    {
        DownloadClientTypeName.qBittorrent => new QBitSeedingRule { Name = "rule", DownloadClientConfigId = clientId },
        DownloadClientTypeName.Deluge => new DelugeSeedingRule { Name = "rule", DownloadClientConfigId = clientId },
        DownloadClientTypeName.Transmission => new TransmissionSeedingRule { Name = "rule", DownloadClientConfigId = clientId },
        DownloadClientTypeName.uTorrent => new UTorrentSeedingRule { Name = "rule", DownloadClientConfigId = clientId },
        DownloadClientTypeName.rTorrent => new RTorrentSeedingRule { Name = "rule", DownloadClientConfigId = clientId },
        DownloadClientTypeName.Amule => new AmuleSeedingRule { Name = "rule", DownloadClientConfigId = clientId },
        _ => throw new ArgumentOutOfRangeException(nameof(typeName), typeName, null)
    };
}

using Cleanuparr.StressTests.Driver;
using Cleanuparr.StressTests.Generators;
using Shouldly;

namespace Cleanuparr.StressTests.Tests;

public sealed class StressTorrentRulesTests
{
    [Fact]
    public void Default_generator_has_a_partial_stall_and_slow_share()
    {
        TorrentDataGenerator generator = CreateGenerator();

        int limit = StressTorrentRules.CountQueueLimitItems(generator, 100);
        int strikes = StressTorrentRules.CountQueueStrikes(generator, 100);

        limit.ShouldBeGreaterThan(0);
        limit.ShouldBeLessThan(100);
        strikes.ShouldBe(limit * StressTorrentRules.QueueMaxStrikes);
    }

    [Fact]
    public void Default_generator_blocks_a_partial_share_of_files()
    {
        TorrentDataGenerator generator = CreateGenerator();

        int blockedTorrents = StressTorrentRules.CountBlockedTorrents(generator, 100);
        int blockedFiles = StressTorrentRules.CountBlockedFiles(generator, 100);
        int unblockedFiles = StressTorrentRules.CountUnblockedFiles(generator, 100);

        blockedTorrents.ShouldBeGreaterThan(0);
        blockedTorrents.ShouldBeLessThan(100);
        blockedFiles.ShouldBeGreaterThan(0);
        unblockedFiles.ShouldBeGreaterThan(0);
        blockedFiles.ShouldBeLessThan(blockedFiles + unblockedFiles);
    }

    [Fact]
    public void Default_generator_produces_seeding_cleanups()
    {
        TorrentDataGenerator generator = CreateGenerator();

        int cleanups = StressTorrentRules.CountSeedingCleanups(generator);
        int completed = generator.GenerateTorrents().Count(torrent => torrent.IsCompleted);

        cleanups.ShouldBeGreaterThan(0);
        cleanups.ShouldBeLessThanOrEqualTo(completed);
    }

    private static TorrentDataGenerator CreateGenerator()
    {
        QueueDataGenerator queue = new(42, 100, isSonarr: true, 1000, 20);
        return new TorrentDataGenerator(42, 100, 4, 0.25, queue);
    }
}

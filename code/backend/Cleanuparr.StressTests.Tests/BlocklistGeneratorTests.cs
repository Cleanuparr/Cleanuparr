using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Infrastructure.Features.MalwareBlocker;
using Cleanuparr.Infrastructure.Helpers;
using Cleanuparr.Persistence;
using Cleanuparr.Persistence.Models.Configuration.MalwareBlocker;
using Cleanuparr.StressTests.Generators;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Shouldly;

namespace Cleanuparr.StressTests.Tests;

public sealed class BlocklistGeneratorTests
{
    [Fact]
    public async Task Generated_blocklist_parses_to_the_requested_count_and_matches_the_same_files()
    {
        const int seed = 42;
        const int torrentCount = 20;
        const int filesPerTorrent = 4;
        const double blockedShare = 0.25;
        IReadOnlyList<string> lines = BlocklistGenerator.Generate(seed, torrentCount, filesPerTorrent, blockedShare, 5000);
        string blocklistPath = Path.Combine(Path.GetTempPath(), $"cleanuparr-stress-blocklist-{Guid.NewGuid():N}.txt");
        await File.WriteAllTextAsync(blocklistPath, string.Join('\n', lines));

        try
        {
            using MemoryCache cache = new(new MemoryCacheOptions());
            await using ServiceProvider services = await BuildServicesAsync(blocklistPath);
            BlocklistProvider provider = new(
                NullLogger<BlocklistProvider>.Instance,
                services.GetRequiredService<IServiceScopeFactory>(),
                cache,
                TimeProvider.System);
            await provider.LoadBlocklistsAsync(CancellationToken.None);

            ConcurrentBag<string> patterns = provider.GetPatterns(InstanceType.Sonarr);
            ConcurrentBag<Regex> regexes = provider.GetRegexes(InstanceType.Sonarr);
            (patterns.Count + regexes.Count).ShouldBe(5000);
            regexes.Count.ShouldBe(500);
            lines.Count(line => line.StartsWith("regex:", StringComparison.Ordinal)).ShouldBe(500);
            lines.Count(line => !line.StartsWith("regex:", StringComparison.Ordinal)).ShouldBe(4500);

            QueueDataGenerator queue = new(seed, 0, true, 0, 1);
            TorrentDataGenerator generator = new(seed, torrentCount, filesPerTorrent, blockedShare, queue);
            FilenameEvaluator evaluator = new(NullLogger<FilenameEvaluator>.Instance);
            int blocked = 0;
            int unblocked = 0;
            for (long torrentIndex = 0; torrentIndex < torrentCount; torrentIndex++)
            {
                foreach (TorrentFileData file in generator.GenerateFiles(torrentIndex))
                {
                    bool valid = evaluator.IsValid(file.Name, BlocklistType.Blacklist, patterns, regexes);
                    bool containsToken = file.Name.Contains("sample", StringComparison.Ordinal);
                    valid.ShouldBe(!containsToken, file.Name);
                    if (containsToken)
                    {
                        blocked++;
                    }
                    else
                    {
                        unblocked++;
                    }
                }
            }

            blocked.ShouldBeGreaterThan(0);
            unblocked.ShouldBeGreaterThan(0);
        }
        finally
        {
            File.Delete(blocklistPath);
        }
    }

    [Fact]
    public void Generation_is_deterministic_and_has_no_wildcard_only_lines()
    {
        IReadOnlyList<string> first = BlocklistGenerator.Generate(42, 30, 4, 0.25, 500);
        IReadOnlyList<string> second = BlocklistGenerator.Generate(42, 30, 4, 0.25, 500);

        first.ShouldBe(second);
        first.Count.ShouldBe(500);
        first.ShouldAllBe(line => line.Trim().All(character => character == '*') == false);
        first.Count(line => line.StartsWith("regex:", StringComparison.Ordinal)).ShouldBe(50);
    }

    private static async Task<ServiceProvider> BuildServicesAsync(string blocklistPath)
    {
        SqliteConnection connection = new("DataSource=:memory:");
        connection.Open();
        DbContextOptions<DataContext> options = new DbContextOptionsBuilder<DataContext>()
            .UseSqlite(connection)
            .Options;
        await using (DataContext seedContext = new(options))
        {
            await seedContext.Database.EnsureCreatedAsync();
            seedContext.ContentBlockerConfigs.Add(new ContentBlockerConfig
            {
                Id = Guid.NewGuid(),
                Enabled = true,
                IgnoredDownloads = [],
                Sonarr = new BlocklistSettings
                {
                    Enabled = true,
                    BlocklistPath = blocklistPath,
                    BlocklistType = BlocklistType.Blacklist,
                },
                Radarr = new BlocklistSettings { Enabled = false },
                Lidarr = new BlocklistSettings { Enabled = false },
                Readarr = new BlocklistSettings { Enabled = false },
                Whisparr = new BlocklistSettings { Enabled = false },
                Sportarr = new BlocklistSettings { Enabled = false },
                LazyLibrarian = new BlocklistSettings { Enabled = false },
                Chaptarr = new BlocklistSettings { Enabled = false },
            });
            await seedContext.SaveChangesAsync();
        }

        ServiceCollection services = new();
        services.AddSingleton(connection);
        services.AddScoped(_ => new DataContext(options));
        services.AddScoped(_ => new FileReader(new EmptyHttpClientFactory()));
        return services.BuildServiceProvider();
    }

    private sealed class EmptyHttpClientFactory : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new();
    }
}

using Cleanuparr.Domain.Entities;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Infrastructure.Extensions;
using Cleanuparr.Infrastructure.Features.DownloadClient;
using Cleanuparr.Infrastructure.Features.DownloadClient.Amule;
using Cleanuparr.Infrastructure.Features.DownloadClient.Deluge;
using Cleanuparr.Infrastructure.Features.DownloadClient.QBittorrent;
using Cleanuparr.Infrastructure.Features.DownloadClient.RTorrent;
using Cleanuparr.Infrastructure.Features.DownloadClient.Sabnzbd;
using Cleanuparr.Infrastructure.Features.DownloadClient.Transmission;
using Cleanuparr.Infrastructure.Features.DownloadClient.UTorrent;
using Cleanuparr.Infrastructure.Http;
using Cleanuparr.Infrastructure.Interceptors;
using Cleanuparr.Persistence.Models.Configuration;
using Cleanuparr.StressTests.Common;
using Cleanuparr.StressTests.Files;
using Cleanuparr.StressTests.Generators;
using Cleanuparr.StressTests.Mock;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Shouldly;

namespace Cleanuparr.StressTests.Tests;

public sealed class OrphanedFilesLayoutTests
{
    private const int Seed = 42;
    private const int TorrentCount = 12;
    private const int FilesPerTorrent = 4;
    private const int Items = 100;
    private const int EpisodesPerSeries = 20;

    [Theory]
    [InlineData(DownloadClientTypeName.qBittorrent)]
    [InlineData(DownloadClientTypeName.Transmission)]
    [InlineData(DownloadClientTypeName.Deluge)]
    [InlineData(DownloadClientTypeName.uTorrent)]
    [InlineData(DownloadClientTypeName.rTorrent)]
    [InlineData(DownloadClientTypeName.Sabnzbd)]
    [InlineData(DownloadClientTypeName.Amule)]
    public async Task Seeded_files_match_mock_claims_for_orphaned_files(DownloadClientTypeName client)
    {
        client.SupportsCapability(DownloadClientCapability.OrphanClaims).ShouldBeTrue();
        string root = Path.Combine(Path.GetTempPath(), $"cleanuparr-orphan-layout-{Guid.NewGuid():N}");
        string downloads = Path.Combine(root, "downloads");
        try
        {
            FilesOptions files = new(
                FilesLayout.Orphaned,
                client,
                root,
                Seed,
                TorrentCount,
                FilesPerTorrent,
                0.25,
                100,
                0,
                1,
                1000,
                1000,
                Items,
                EpisodesPerSeries);
            FilesRunner.Run(files, chown: false);
            FilePlan plan = FilesRunner.CreateOrphanPlan(files);
            FilePlan laidOut = FileSeedLayout.Apply(plan, files);
            laidOut.EntryCount.ShouldBe(plan.EntryCount);
            laidOut.OrphanCount.ShouldBe(plan.OrphanCount);
            Directory.EnumerateFiles(downloads, "*", SearchOption.AllDirectories).Count().ShouldBe(plan.EntryCount);

            QueueDataGenerator queue = new(Seed, TorrentCount, isSonarr: true, Items, EpisodesPerSeries, client);
            TorrentDataGenerator generator = new(Seed, TorrentCount, FilesPerTorrent, 0.25, queue);
            await using MockArrServer server = await MockArrServer.StartClientAsync(generator, client, 0);
            DownloadClientConfig config = BuildConfig(client, server.BaseAddress, downloads);
            using DownloadService service = CreateService(client, config);
            await service.LoginAsync();

            List<IDownloadItem> downloadsItems = await ((IOrphanClaimsCapable)service).GetAllDownloadsLite();
            downloadsItems.ShouldNotBeEmpty();
            foreach (IDownloadItem item in downloadsItems)
            {
                if (!string.IsNullOrEmpty(item.SavePath))
                {
                    string savePath = config.RemapAndTrim(item.SavePath);
                    (Directory.Exists(savePath) || File.Exists(savePath)).ShouldBeTrue($"item save path missing: {savePath}");
                }
                else if (client is DownloadClientTypeName.Sabnzbd)
                {
                    Directory.Exists(Path.Combine(downloads, "incomplete", item.Name)).ShouldBeTrue($"missing incomplete job folder for {item.Name}");
                }
            }

            HashSet<string> claims = await CollectClaimsAsync(service, config, downloadsItems);
            foreach (PlannedFile file in laidOut.Files)
            {
                string path = Path.Combine(downloads, file.RelativePath);
                File.Exists(path).ShouldBeTrue(path);
                bool kept = IsTopLevelEntryKept(claims, downloads, path);
                if (file.IsOrphan)
                {
                    kept.ShouldBeFalse($"orphan is claimed: {file.RelativePath}");
                }
                else
                {
                    kept.ShouldBeTrue($"torrent file is not claimed: {file.RelativePath}");
                }
            }
        }
        finally
        {
            TryDelete(root);
        }
    }

    private static DownloadClientConfig BuildConfig(DownloadClientTypeName client, Uri baseAddress, string downloads)
    {
        UriBuilder builder = new(baseAddress)
        {
            Host = "127.0.0.1",
        };
        Uri host = builder.Uri;
        return new DownloadClientConfig
        {
            Name = client.ToString(),
            TypeName = client,
            Type = client.ClientType(),
            Host = host,
            UrlBase = client is DownloadClientTypeName.rTorrent ? "RPC2" : null,
            Username = client is DownloadClientTypeName.Deluge or DownloadClientTypeName.Sabnzbd ? null : "stress",
            Password = client is DownloadClientTypeName.Sabnzbd ? null : "stress",
            ApiKey = client is DownloadClientTypeName.Sabnzbd ? "stress" : null,
            DownloadDirectorySource = "/downloads",
            DownloadDirectoryTarget = downloads,
        };
    }

    private static DownloadService CreateService(DownloadClientTypeName client, DownloadClientConfig config)
    {
        DirectHttpClientProvider provider = new();
        NoOpDryRunInterceptor dryRun = new();
        return client switch
        {
            DownloadClientTypeName.qBittorrent => new QBitService(NullLogger<QBitService>.Instance, dryRun, provider, config),
            DownloadClientTypeName.Transmission => new TransmissionService(NullLogger<TransmissionService>.Instance, provider, config),
            DownloadClientTypeName.Deluge => new DelugeService(NullLogger<DelugeService>.Instance, dryRun, provider, config),
            DownloadClientTypeName.uTorrent => new UTorrentService(
                NullLogger<UTorrentService>.Instance,
                new MemoryCache(new MemoryCacheOptions()),
                provider,
                config,
                NullLoggerFactory.Instance,
                TimeProvider.System),
            DownloadClientTypeName.rTorrent => new RTorrentService(NullLogger<RTorrentService>.Instance, provider, config, TimeProvider.System),
            DownloadClientTypeName.Sabnzbd => new SabnzbdService(NullLogger<SabnzbdService>.Instance, dryRun, provider, config),
            DownloadClientTypeName.Amule => new AmuleService(NullLogger<AmuleService>.Instance, provider, config, TimeProvider.System),
            _ => throw new ArgumentOutOfRangeException(nameof(client), client, null),
        };
    }

    private static async Task<HashSet<string>> CollectClaimsAsync(
        DownloadService service,
        DownloadClientConfig config,
        IReadOnlyList<IDownloadItem> downloads)
    {
        HashSet<string> claimed = new(StringComparer.OrdinalIgnoreCase);
        if (service is IFileListingCapable listing)
        {
            foreach (IDownloadItem item in downloads)
            {
                IReadOnlyCollection<string> relativePaths;
                try
                {
                    relativePaths = await listing.GetRelativeFilePathsAsync(item);
                }
                catch
                {
                    relativePaths = [];
                }

                if (string.IsNullOrEmpty(item.SavePath))
                {
                    continue;
                }

                claimed.Add(config.RemapAndTrim(item.SavePath));
                IReadOnlyCollection<string> sources = relativePaths.Count == 0 && !string.IsNullOrEmpty(item.Name)
                    ? [item.Name]
                    : relativePaths;
                foreach (string relativePath in sources)
                {
                    string[] parts = relativePath.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length > 0)
                    {
                        claimed.Add(config.RemapAndTrim(Path.Combine(item.SavePath, parts[0])));
                    }
                }
            }
        }

        if (service is IClientClaimedPathsCapable clientClaims)
        {
            foreach (string path in await clientClaims.GetClientClaimedPathsAsync(downloads))
            {
                claimed.Add(path);
            }
        }

        return claimed;
    }

    private static bool IsTopLevelEntryKept(HashSet<string> claims, string downloads, string filePath)
    {
        string relative = Path.GetRelativePath(downloads, filePath);
        string first = relative.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries)[0];
        string entry = Path.GetFullPath(Path.Combine(downloads, first)).TrimEnd(Path.DirectorySeparatorChar);
        if (claims.Contains(entry))
        {
            return true;
        }

        string prefix = entry + Path.DirectorySeparatorChar;
        return claims.Any(claim => claim.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
    }

    private static void TryDelete(string path)
    {
        try
        {
            Directory.Delete(path, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private sealed class DirectHttpClientProvider : IDynamicHttpClientProvider
    {
        public HttpClient CreateClient(DownloadClientConfig downloadClientConfig)
        {
            return new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        }
    }

    private sealed class NoOpDryRunInterceptor : IDryRunInterceptor
    {
        public void Intercept(Action action, [System.Runtime.CompilerServices.CallerArgumentExpression("action")] string? expression = null)
        {
            action();
        }

        public Task InterceptAsync(Func<Task> action, [System.Runtime.CompilerServices.CallerArgumentExpression("action")] string? expression = null)
        {
            return action();
        }

        public Task<T?> InterceptAsync<T>(Func<Task<T>> action, [System.Runtime.CompilerServices.CallerArgumentExpression("action")] string? expression = null)
        {
            return action()!;
        }

        public Task<bool> IsDryRunEnabled()
        {
            return Task.FromResult(false);
        }
    }
}

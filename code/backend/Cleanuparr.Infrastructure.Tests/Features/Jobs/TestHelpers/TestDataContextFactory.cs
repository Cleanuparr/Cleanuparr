using Cleanuparr.Domain.Enums;
using Cleanuparr.Persistence;
using Cleanuparr.Persistence.Models.Configuration;
using Cleanuparr.Persistence.Models.Configuration.Arr;
using Cleanuparr.Persistence.Models.Configuration.DownloadCleaner;
using Cleanuparr.Persistence.Models.Configuration.General;
using Cleanuparr.Persistence.Models.Configuration.MalwareBlocker;
using Cleanuparr.Persistence.Models.Configuration.QueueCleaner;
using Cleanuparr.Persistence.Models.Configuration.Seeker;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Cleanuparr.Infrastructure.Tests.Features.Jobs.TestHelpers;

/// <summary>
/// Factory for creating SQLite in-memory DataContext instances for testing
/// </summary>
public static class TestDataContextFactory
{
    /// <summary>
    /// Creates a new SQLite in-memory DataContext with default seed data
    /// </summary>
    public static DataContext Create(bool seedData = true)
    {
        var connection = new SqliteConnection("DataSource=:memory:");
        connection.Open();

        var options = new DbContextOptionsBuilder<DataContext>()
            .UseSqlite(connection)
            .Options;

        var context = new DataContext(options);
        context.Database.EnsureCreated();

        if (seedData)
        {
            SeedDefaultData(context);
        }

        return context;
    }

    /// <summary>
    /// Creates a new SQLite in-memory EventsContext for testing the Seeker/CF-score
    /// state tables (and other event data) that live in events.db.
    /// </summary>
    public static EventsContext CreateEvents()
    {
        var connection = new SqliteConnection("DataSource=:memory:");
        connection.Open();

        var options = new DbContextOptionsBuilder<EventsContext>()
            .UseSqlite(connection)
            .UseSnakeCaseNamingConvention()
            .Options;

        var context = new EventsContext(options);
        context.Database.EnsureCreated();

        return context;
    }

    /// <summary>
    /// Seeds the minimum required data for GenericHandler.ExecuteAsync() to work
    /// </summary>
    private static void SeedDefaultData(DataContext context)
    {
        // General config
        context.GeneralConfigs.Add(new GeneralConfig
        {
            Id = Guid.NewGuid(),
            DryRun = false,
            IgnoredDownloads = [],
            Log = new LoggingConfig()
        });

        // Arr configs for all instance types
        context.ArrConfigs.AddRange(
            new ArrConfig { Id = Guid.NewGuid(), Type = InstanceType.Sonarr, Instances = [], FailedImportMaxStrikes = 3 },
            new ArrConfig { Id = Guid.NewGuid(), Type = InstanceType.Radarr, Instances = [], FailedImportMaxStrikes = 3 },
            new ArrConfig { Id = Guid.NewGuid(), Type = InstanceType.Lidarr, Instances = [], FailedImportMaxStrikes = 3 },
            new ArrConfig { Id = Guid.NewGuid(), Type = InstanceType.Readarr, Instances = [], FailedImportMaxStrikes = 3 },
            new ArrConfig { Id = Guid.NewGuid(), Type = InstanceType.Whisparr, Instances = [], FailedImportMaxStrikes = 3 },
            new ArrConfig { Id = Guid.NewGuid(), Type = InstanceType.Sportarr, Instances = [], FailedImportMaxStrikes = 3 },
            new ArrConfig { Id = Guid.NewGuid(), Type = InstanceType.LazyLibrarian, Instances = [], FailedImportMaxStrikes = 3 },
            new ArrConfig { Id = Guid.NewGuid(), Type = InstanceType.Chaptarr, Instances = [], FailedImportMaxStrikes = 3 }
        );

        // Queue cleaner config
        context.QueueCleanerConfigs.Add(new QueueCleanerConfig
        {
            Id = Guid.NewGuid(),
            IgnoredDownloads = [],
            FailedImport = new FailedImportConfig()
        });

        // Content blocker config
        context.ContentBlockerConfigs.Add(new ContentBlockerConfig
        {
            Id = Guid.NewGuid(),
            IgnoredDownloads = [],
            DeletePrivate = false,
            Sonarr = new BlocklistSettings { Enabled = false },
            Radarr = new BlocklistSettings { Enabled = false },
            Lidarr = new BlocklistSettings { Enabled = false },
            Readarr = new BlocklistSettings { Enabled = false },
            Whisparr = new BlocklistSettings { Enabled = false },
            Sportarr = new BlocklistSettings { Enabled = false },
            LazyLibrarian = new BlocklistSettings { Enabled = false },
            Chaptarr = new BlocklistSettings { Enabled = false }
        });

        // Download cleaner config
        context.DownloadCleanerConfigs.Add(new DownloadCleanerConfig
        {
            Id = Guid.NewGuid(),
            IgnoredDownloads = []
        });

        // Seeker config
        context.SeekerConfigs.Add(new SeekerConfig
        {
            Id = Guid.NewGuid(),
            SearchEnabled = true,
            ProactiveSearchEnabled = false
        });

        context.SaveChanges();
    }

    /// <summary>
    /// Adds an enabled Sonarr instance to the context
    /// </summary>
    public static ArrInstance AddSonarrInstance(DataContext context, string url = "http://sonarr:8989", bool enabled = true)
    {
        var arrConfig = context.ArrConfigs.First(x => x.Type == InstanceType.Sonarr);
        var instance = new ArrInstance
        {
            Id = Guid.NewGuid(),
            Name = "Test Sonarr",
            Url = new Uri(url),
            ApiKey = "test-api-key",
            Enabled = enabled,
            ArrConfigId = arrConfig.Id,
            ArrConfig = arrConfig
        };

        arrConfig.Instances.Add(instance);
        context.ArrInstances.Add(instance);
        context.SaveChanges();

        return instance;
    }

    /// <summary>
    /// Adds an enabled Radarr instance to the context
    /// </summary>
    public static ArrInstance AddRadarrInstance(DataContext context, string url = "http://radarr:7878", bool enabled = true)
    {
        var arrConfig = context.ArrConfigs.First(x => x.Type == InstanceType.Radarr);
        var instance = new ArrInstance
        {
            Id = Guid.NewGuid(),
            Name = "Test Radarr",
            Url = new Uri(url),
            ApiKey = "test-api-key",
            Enabled = enabled,
            ArrConfigId = arrConfig.Id,
            ArrConfig = arrConfig
        };

        arrConfig.Instances.Add(instance);
        context.ArrInstances.Add(instance);
        context.SaveChanges();

        return instance;
    }

    /// <summary>
    /// Adds an enabled Lidarr instance to the context
    /// </summary>
    public static ArrInstance AddLidarrInstance(DataContext context, string url = "http://lidarr:8686", bool enabled = true)
    {
        var arrConfig = context.ArrConfigs.First(x => x.Type == InstanceType.Lidarr);
        var instance = new ArrInstance
        {
            Id = Guid.NewGuid(),
            Name = "Test Lidarr",
            Url = new Uri(url),
            ApiKey = "test-api-key",
            Enabled = enabled,
            ArrConfigId = arrConfig.Id,
            ArrConfig = arrConfig
        };

        arrConfig.Instances.Add(instance);
        context.ArrInstances.Add(instance);
        context.SaveChanges();

        return instance;
    }

    /// <summary>
    /// Adds an enabled Readarr instance to the context
    /// </summary>
    public static ArrInstance AddReadarrInstance(DataContext context, string url = "http://readarr:8787", bool enabled = true)
    {
        var arrConfig = context.ArrConfigs.First(x => x.Type == InstanceType.Readarr);
        var instance = new ArrInstance
        {
            Id = Guid.NewGuid(),
            Name = "Test Readarr",
            Url = new Uri(url),
            ApiKey = "test-api-key",
            Enabled = enabled,
            ArrConfigId = arrConfig.Id,
            ArrConfig = arrConfig
        };

        arrConfig.Instances.Add(instance);
        context.ArrInstances.Add(instance);
        context.SaveChanges();

        return instance;
    }

    /// <summary>
    /// Adds an enabled Chaptarr instance to the context
    /// </summary>
    public static ArrInstance AddChaptarrInstance(DataContext context, string url = "http://chaptarr:8789", bool enabled = true)
    {
        ArrConfig arrConfig = context.ArrConfigs.First(x => x.Type == InstanceType.Chaptarr);
        ArrInstance instance = new()
        {
            Id = Guid.NewGuid(),
            Name = "Test Chaptarr",
            Url = new Uri(url),
            ApiKey = "test-api-key",
            Version = 0.9f,
            Enabled = enabled,
            ArrConfigId = arrConfig.Id,
            ArrConfig = arrConfig
        };

        arrConfig.Instances.Add(instance);
        context.ArrInstances.Add(instance);
        context.SaveChanges();

        return instance;
    }

    /// <summary>
    /// Adds an enabled Sportarr instance to the context
    /// </summary>
    public static ArrInstance AddSportarrInstance(DataContext context, string url = "http://sportarr:1867", bool enabled = true)
    {
        ArrConfig arrConfig = context.ArrConfigs.First(x => x.Type == InstanceType.Sportarr);
        ArrInstance instance = new()
        {
            Id = Guid.NewGuid(),
            Name = "Test Sportarr",
            Url = new Uri(url),
            ApiKey = "test-api-key",
            Version = 4.1f,
            Enabled = enabled,
            ArrConfigId = arrConfig.Id,
            ArrConfig = arrConfig
        };

        arrConfig.Instances.Add(instance);
        context.ArrInstances.Add(instance);
        context.SaveChanges();

        return instance;
    }

    /// <summary>
    /// Adds an enabled Whisparr instance to the context
    /// </summary>
    public static ArrInstance AddWhisparrInstance(DataContext context, string url = "http://whisparr:6969", bool enabled = true, float version = 2)
    {
        var arrConfig = context.ArrConfigs.First(x => x.Type == InstanceType.Whisparr);
        var instance = new ArrInstance
        {
            Id = Guid.NewGuid(),
            Name = $"Test Whisparr v{version}",
            Url = new Uri(url),
            ApiKey = "test-api-key",
            Enabled = enabled,
            Version = version,
            ArrConfigId = arrConfig.Id,
            ArrConfig = arrConfig
        };

        arrConfig.Instances.Add(instance);
        context.ArrInstances.Add(instance);
        context.SaveChanges();

        return instance;
    }

    /// <summary>
    /// Adds an enabled LazyLibrarian instance to the context
    /// </summary>
    public static ArrInstance AddLazyLibrarianInstance(DataContext context, string url = "http://lazylibrarian:5299", bool enabled = true)
    {
        var arrConfig = context.ArrConfigs.First(x => x.Type == InstanceType.LazyLibrarian);
        var instance = new ArrInstance
        {
            Id = Guid.NewGuid(),
            Name = "Test LazyLibrarian",
            Url = new Uri(url),
            ApiKey = "test-api-key",
            Enabled = enabled,
            ArrConfigId = arrConfig.Id,
            ArrConfig = arrConfig
        };

        arrConfig.Instances.Add(instance);
        context.ArrInstances.Add(instance);
        context.SaveChanges();

        return instance;
    }

    /// <summary>
    /// Adds an enabled download client to the context
    /// </summary>
    public static DownloadClientConfig AddDownloadClient(
        DataContext context,
        string name = "Test qBittorrent",
        DownloadClientTypeName typeName = DownloadClientTypeName.qBittorrent,
        bool enabled = true)
    {
        var config = new DownloadClientConfig
        {
            Id = Guid.NewGuid(),
            Name = name,
            TypeName = typeName,
            Type = typeName.ClientType(),
            Enabled = enabled,
            Host = new Uri("http://localhost:8080"),
            Username = "admin",
            Password = "admin"
        };

        context.DownloadClients.Add(config);
        context.SaveChanges();

        return config;
    }

    /// <summary>
    /// Adds a stall rule to the context
    /// </summary>
    public static StallRule AddStallRule(
        DataContext context,
        string name = "Test Stall Rule",
        bool enabled = true,
        ushort minCompletionPercentage = 0,
        ushort maxCompletionPercentage = 100,
        int maxStrikes = 3)
    {
        var queueCleanerConfig = context.QueueCleanerConfigs.First();
        var rule = new StallRule
        {
            Id = Guid.NewGuid(),
            Name = name,
            Enabled = enabled,
            MinCompletionPercentage = minCompletionPercentage,
            MaxCompletionPercentage = maxCompletionPercentage,
            MaxStrikes = maxStrikes,
            QueueCleanerConfigId = queueCleanerConfig.Id
        };

        context.StallRules.Add(rule);
        context.SaveChanges();

        return rule;
    }

    /// <summary>
    /// Adds a slow rule to the context
    /// </summary>
    public static SlowRule AddSlowRule(
        DataContext context,
        string name = "Test Slow Rule",
        bool enabled = true,
        ushort minCompletionPercentage = 0,
        ushort maxCompletionPercentage = 100,
        int maxStrikes = 3,
        string minSpeed = "1 KB/s")
    {
        var queueCleanerConfig = context.QueueCleanerConfigs.First();
        var rule = new SlowRule
        {
            Id = Guid.NewGuid(),
            Name = name,
            Enabled = enabled,
            MinCompletionPercentage = minCompletionPercentage,
            MaxCompletionPercentage = maxCompletionPercentage,
            MaxStrikes = maxStrikes,
            MinSpeed = minSpeed,
            QueueCleanerConfigId = queueCleanerConfig.Id
        };

        context.SlowRules.Add(rule);
        context.SaveChanges();

        return rule;
    }

    /// <summary>
    /// Adds a seeding rule to a download client
    /// </summary>
    public static QBitSeedingRule AddSeedingRule(
        DataContext context,
        string name = "completed",
        double maxRatio = 1.0,
        double minSeedTime = 1.0,
        double maxSeedTime = -1,
        TorrentPrivacyType privacyType = TorrentPrivacyType.Both,
        List<string>? categories = null,
        SeedingRuleAction action = SeedingRuleAction.Delete,
        Guid? downloadClientId = null,
        List<string>? trackerPatterns = null,
        bool deleteSourceFiles = true)
    {
        var rule = new QBitSeedingRule
        {
            Id = Guid.NewGuid(),
            Name = name,
            Categories = categories ?? ["completed"],
            TrackerPatterns = trackerPatterns ?? [],
            MaxRatio = maxRatio,
            MinSeedTime = minSeedTime,
            MaxSeedTime = maxSeedTime,
            PrivacyType = privacyType,
            DeleteSourceFiles = deleteSourceFiles,
            Action = action,
            DownloadClientConfigId = downloadClientId ?? context.DownloadClients.First().Id
        };

        context.QBitSeedingRules.Add(rule);
        context.SaveChanges();

        return rule;
    }

    /// <summary>
    /// Adds an unlinked config for a download client
    /// </summary>
    public static UnlinkedConfig AddUnlinkedConfig(
        DataContext context,
        bool enabled = true,
        string targetCategory = "unlinked",
        List<string>? categories = null,
        List<string>? ignoredRootDirs = null,
        bool useTag = false)
    {
        var downloadClient = context.DownloadClients.First();
        var config = new UnlinkedConfig
        {
            Id = Guid.NewGuid(),
            DownloadClientConfigId = downloadClient.Id,
            Enabled = enabled,
            TargetCategory = targetCategory,
            UseTag = useTag,
            Categories = categories ?? ["completed"],
            IgnoredRootDirs = ignoredRootDirs ?? []
        };

        context.UnlinkedConfigs.Add(config);
        context.SaveChanges();

        return config;
    }

    /// <summary>
    /// Adds a dead torrent config for a download client
    /// </summary>
    public static DeadTorrentConfig AddDeadTorrentConfig(
        DataContext context,
        bool enabled = true,
        string targetCategory = "cleanuparr-dead",
        List<string>? categories = null,
        ushort maxStrikes = 3)
    {
        DownloadClientConfig downloadClient = context.DownloadClients.First();
        DeadTorrentConfig config = new()
        {
            Id = Guid.NewGuid(),
            DownloadClientConfigId = downloadClient.Id,
            Enabled = enabled,
            TargetCategory = targetCategory,
            MaxStrikes = maxStrikes,
            Categories = categories ?? ["completed"]
        };

        context.DeadTorrentConfigs.Add(config);
        context.SaveChanges();

        return config;
    }

    public static OrphanedFilesConfig AddOrphanedFilesConfig(
        DataContext context,
        DownloadClientConfig downloadClient,
        bool enabled = true,
        List<string>? scanDirectories = null,
        string orphanedDirectory = "",
        List<string>? excludePatterns = null,
        int minFileAgeHours = 0,
        int? purgeAfterHours = null)
    {
        var config = new OrphanedFilesConfig
        {
            Id = Guid.NewGuid(),
            DownloadClientConfigId = downloadClient.Id,
            Enabled = enabled,
            ScanDirectories = scanDirectories ?? [],
            OrphanedDirectory = orphanedDirectory,
            ExcludePatterns = excludePatterns ?? [],
            MinFileAgeHours = minFileAgeHours,
            PurgeAfterHours = purgeAfterHours,
        };

        context.OrphanedFilesConfigs.Add(config);
        context.SaveChanges();

        return config;
    }
}

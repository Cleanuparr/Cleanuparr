using Cleanuparr.StressTests.Driver;
using Shouldly;

namespace Cleanuparr.StressTests.Tests;

public sealed class ScenarioDescriptorTests
{
    [Theory]
    [InlineData("seeker-sonarr", ScenarioKind.Seeker, "Seeker", 1)]
    [InlineData("seeker-radarr", ScenarioKind.Seeker, "Seeker", 1)]
    [InlineData("cfsync-sonarr", ScenarioKind.CustomFormatScoreSync, "CustomFormatScoreSyncer", 1)]
    [InlineData("cfsync-radarr", ScenarioKind.CustomFormatScoreSync, "CustomFormatScoreSyncer", 1)]
    [InlineData("queue-cleaner", ScenarioKind.QueueCleaner, "QueueCleaner", 3)]
    [InlineData("malware-blocker", ScenarioKind.MalwareBlocker, "MalwareBlocker", 1)]
    [InlineData("malware-blocker-patterns", ScenarioKind.MalwareBlockerPatterns, "MalwareBlocker", 1)]
    [InlineData("download-cleaner", ScenarioKind.DownloadCleaner, "DownloadCleaner", 1)]
    [InlineData("orphaned-files", ScenarioKind.OrphanedFiles, "DownloadCleaner", 1)]
    [InlineData("hardlinks", ScenarioKind.Hardlinks, "DownloadCleaner", 1)]
    [InlineData("all-features", ScenarioKind.AllFeatures, null, 1)]
    [InlineData("idle", ScenarioKind.Idle, null, 1)]
    [InlineData("long-run", ScenarioKind.LongRun, null, 1)]
    [InlineData("api-pages", ScenarioKind.ApiPages, null, 1)]
    [InlineData("event-cleanup", ScenarioKind.EventCleanup, null, 1)]
    [InlineData("startup", ScenarioKind.Startup, null, 1)]
    public void Resolves_every_scenario_descriptor(
        string name,
        ScenarioKind expectedKind,
        string? expectedJob,
        int expectedPasses)
    {
        ScenarioDescriptor descriptor = ScenarioDescriptor.Resolve(name);

        descriptor.Name.ShouldBe(name);
        descriptor.Kind.ShouldBe(expectedKind);
        descriptor.JobType.ShouldBe(expectedJob);
        descriptor.JobPasses.ShouldBe(expectedPasses);
    }
}

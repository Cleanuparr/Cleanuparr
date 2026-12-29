namespace Cleanuparr.StressTests.Driver;

public sealed record ScenarioDescriptor(
    string Name,
    ScenarioKind Kind,
    string ArrType,
    string? JobType,
    bool SearchEnabled,
    bool ProactiveSearchEnabled,
    bool UseCustomFormatScore,
    bool UseCutoff,
    int JobPasses)
{
    public static ScenarioDescriptor Resolve(string scenario) => scenario switch
    {
        "seeker-sonarr" => new ScenarioDescriptor(scenario, ScenarioKind.Seeker, "sonarr", "Seeker", true, true, false, true, 1),
        "seeker-radarr" => new ScenarioDescriptor(scenario, ScenarioKind.Seeker, "radarr", "Seeker", true, true, false, true, 1),
        "cfsync-sonarr" => new ScenarioDescriptor(scenario, ScenarioKind.CustomFormatScoreSync, "sonarr", "CustomFormatScoreSyncer", false, false, true, false, 1),
        "cfsync-radarr" => new ScenarioDescriptor(scenario, ScenarioKind.CustomFormatScoreSync, "radarr", "CustomFormatScoreSyncer", false, false, true, false, 1),
        "queue-cleaner" => new ScenarioDescriptor(scenario, ScenarioKind.QueueCleaner, "sonarr", "QueueCleaner", false, false, false, false, 3),
        "malware-blocker" => new ScenarioDescriptor(scenario, ScenarioKind.MalwareBlocker, "sonarr", "MalwareBlocker", false, false, false, false, 1),
        "malware-blocker-patterns" => new ScenarioDescriptor(scenario, ScenarioKind.MalwareBlockerPatterns, "sonarr", "MalwareBlocker", false, false, false, false, 1),
        "download-cleaner" => new ScenarioDescriptor(scenario, ScenarioKind.DownloadCleaner, "", "DownloadCleaner", false, false, false, false, 1),
        "orphaned-files" => new ScenarioDescriptor(scenario, ScenarioKind.OrphanedFiles, "", "DownloadCleaner", false, false, false, false, 1),
        "hardlinks" => new ScenarioDescriptor(scenario, ScenarioKind.Hardlinks, "", "DownloadCleaner", false, false, false, false, 1),
        "all-features" => new ScenarioDescriptor(scenario, ScenarioKind.AllFeatures, "sonarr", null, false, false, false, false, 1),
        "idle" => new ScenarioDescriptor(scenario, ScenarioKind.Idle, "sonarr", null, false, false, false, false, 1),
        "long-run" => new ScenarioDescriptor(scenario, ScenarioKind.LongRun, "sonarr", null, false, false, false, false, 1),
        "api-pages" => new ScenarioDescriptor(scenario, ScenarioKind.ApiPages, "", null, false, false, false, false, 1),
        "event-cleanup" => new ScenarioDescriptor(scenario, ScenarioKind.EventCleanup, "", null, false, false, false, false, 1),
        "startup" => new ScenarioDescriptor(scenario, ScenarioKind.Startup, "", null, false, false, false, false, 1),
        _ => throw new ArgumentException($"unknown scenario '{scenario}'"),
    };
}

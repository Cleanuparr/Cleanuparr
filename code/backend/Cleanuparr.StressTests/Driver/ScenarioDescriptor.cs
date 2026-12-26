namespace Cleanuparr.StressTests.Driver;

public sealed record ScenarioDescriptor(
    string Name,
    string ArrType,
    string JobType,
    bool SearchEnabled,
    bool ProactiveSearchEnabled,
    bool UseCustomFormatScore,
    bool UseCutoff)
{
    public static ScenarioDescriptor Resolve(string scenario) => scenario switch
    {
        "seeker-sonarr" => new ScenarioDescriptor(scenario, "sonarr", "Seeker", true, true, false, true),
        "seeker-radarr" => new ScenarioDescriptor(scenario, "radarr", "Seeker", true, true, false, true),
        "cfsync-sonarr" => new ScenarioDescriptor(scenario, "sonarr", "CustomFormatScoreSyncer", false, false, true, false),
        "cfsync-radarr" => new ScenarioDescriptor(scenario, "radarr", "CustomFormatScoreSyncer", false, false, true, false),
        _ => throw new ArgumentException($"unknown scenario '{scenario}'"),
    };
}

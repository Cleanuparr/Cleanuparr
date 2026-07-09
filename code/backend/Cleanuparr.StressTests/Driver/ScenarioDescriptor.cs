namespace Cleanuparr.StressTests.Driver;

public sealed record ScenarioDescriptor(
    string Name,
    string ArrType,
    string JobType,
    bool UseCustomFormatScore,
    bool UseCutoff)
{
    public static ScenarioDescriptor Resolve(string scenario) => scenario switch
    {
        "seeker-sonarr" => new ScenarioDescriptor(scenario, "sonarr", "Seeker", false, true),
        "seeker-radarr" => new ScenarioDescriptor(scenario, "radarr", "Seeker", false, true),
        "cfsync-sonarr" => new ScenarioDescriptor(scenario, "sonarr", "CustomFormatScoreSyncer", true, false),
        "cfsync-radarr" => new ScenarioDescriptor(scenario, "radarr", "CustomFormatScoreSyncer", true, false),
        _ => throw new ArgumentException($"unknown scenario '{scenario}'"),
    };
}

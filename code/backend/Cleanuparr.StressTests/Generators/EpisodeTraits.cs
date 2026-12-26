namespace Cleanuparr.StressTests.Generators;

internal readonly record struct EpisodeTraits(
    bool Monitored,
    bool HasFile,
    bool QualityCutoffNotMet,
    int SeasonNumber,
    DateTimeOffset AirDateUtc);

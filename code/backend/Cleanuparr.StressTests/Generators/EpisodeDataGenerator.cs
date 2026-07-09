using Bogus;
using Cleanuparr.Domain.Entities.Arr;

namespace Cleanuparr.StressTests.Generators;

/// <summary>
/// Deterministic generator for per-series episodes and episode files.
/// The seed is derived from the series id so each series gets the same
/// episode set across requests within a single harness run.
/// </summary>
public sealed class EpisodeDataGenerator
{
    private readonly int _baseSeed;
    private readonly int _episodesPerSeries;

    public EpisodeDataGenerator(int baseSeed, int episodesPerSeries)
    {
        _baseSeed = baseSeed;
        _episodesPerSeries = episodesPerSeries;
    }

    public int EpisodesPerSeries => _episodesPerSeries;

    public async IAsyncEnumerable<SearchableEpisode> GenerateEpisodesAsync(long seriesId)
    {
        int seed = unchecked(_baseSeed ^ (int)seriesId);
        var faker = new Faker<SearchableEpisode>()
            .UseSeed(seed)
            .RuleFor(e => e.Id, f => (long)seriesId * 10000 + f.IndexFaker + 1)
            .RuleFor(e => e.SeasonNumber, f => f.Random.Int(1, 5))
            .RuleFor(e => e.EpisodeNumber, f => f.IndexFaker + 1)
            .RuleFor(e => e.Monitored, f => f.Random.Bool(0.9f))
            .RuleFor(e => e.HasFile, f => f.Random.Bool(0.8f))
            .RuleFor(e => e.AirDateUtc, f => f.Date.PastOffset(5).UtcDateTime)
            .RuleFor(e => e.EpisodeFileId, (f, e) => e.HasFile ? (long)seriesId * 100000 + f.IndexFaker + 1 : 0);

        for (int i = 0; i < _episodesPerSeries; i++)
        {
            yield return faker.Generate();
            if ((i & 0xFF) == 0)
            {
                await Task.Yield();
            }
        }
    }

    public async IAsyncEnumerable<ArrEpisodeFile> GenerateEpisodeFilesAsync(long seriesId)
    {
        int seed = unchecked(_baseSeed ^ (int)seriesId ^ 0x5F5F5F5F);
        var faker = new Faker<ArrEpisodeFile>()
            .UseSeed(seed)
            .RuleFor(f => f.Id, f => (long)seriesId * 100000 + f.IndexFaker + 1)
            .RuleFor(f => f.QualityCutoffNotMet, f => f.Random.Bool(0.25f))
            .RuleFor(f => f.CustomFormatScore, f => f.Random.Int(-50, 300));

        for (int i = 0; i < _episodesPerSeries; i++)
        {
            yield return faker.Generate();
            if ((i & 0xFF) == 0)
            {
                await Task.Yield();
            }
        }
    }
}

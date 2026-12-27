using Bogus;
using Cleanuparr.Domain.Entities.Arr;
using Cleanuparr.StressTests.Common;

namespace Cleanuparr.StressTests.Generators;

/// <summary>
/// Deterministic generator for Sonarr library data.
/// </summary>
public sealed class SonarrDataGenerator
{
    private readonly int _seed;
    private readonly int _seriesCount;

    public SonarrDataGenerator(int seed, int seriesCount)
    {
        _seed = seed;
        _seriesCount = seriesCount;
    }

    public int SeriesCount => _seriesCount;

    public IEnumerable<SearchableSeries> GenerateSeries()
    {
        for (long id = 1; id <= _seriesCount; id++)
        {
            yield return GenerateSeries(id);
        }
    }

    public SearchableSeries GenerateSeries(long id)
    {
        DeterministicRandom random = DeterministicRandom.Create(_seed, "series", id);
        Faker faker = new();
        faker.Random = new Randomizer((int)(random.NextUInt64() & 0x7FFFFFFF));

        return new SearchableSeries
        {
            Id = id,
            Title = faker.Lorem.Sentence(3),
            QualityProfileId = random.NextInt(1, 4),
            Monitored = random.NextBool(0.85),
            Tags = [],
            Added = GeneratorTimeline.PastDate(ref random, 5 * 365),
            Status = Pick(ref random, "continuing", "ended", "released"),
            SeriesType = "standard",
            Statistics = new SeriesStatistics
            {
                EpisodeCount = random.NextInt(5, 101),
                EpisodeFileCount = random.NextInt(0, 101),
            },
        };
    }

    public SearchableSeries? FindSeriesById(long id)
    {
        return id < 1 || id > _seriesCount ? null : GenerateSeries(id);
    }

    public static IReadOnlyList<Tag> GenerateTags()
    {
        return [];
    }

    public static IReadOnlyList<ArrQualityProfile> GenerateQualityProfiles()
    {
        return QualityProfileData.Generate();
    }

    private static string Pick(ref DeterministicRandom random, params string[] values)
    {
        return values[random.NextInt(values.Length)];
    }
}

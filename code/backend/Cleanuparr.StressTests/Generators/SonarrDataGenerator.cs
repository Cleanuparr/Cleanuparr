using Bogus;
using Cleanuparr.Domain.Entities.Arr;

namespace Cleanuparr.StressTests.Generators;

/// <summary>
/// Deterministic generator for Sonarr library data. Seeding the underlying Faker
/// guarantees that two runs with the same seed produce identical JSON payloads.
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

    public async IAsyncEnumerable<SearchableSeries> GenerateSeriesAsync()
    {
        var faker = new Faker<SearchableSeries>()
            .UseSeed(_seed)
            .RuleFor(s => s.Id, f => f.IndexFaker + 1)
            .RuleFor(s => s.Title, f => f.Lorem.Sentence(3))
            .RuleFor(s => s.QualityProfileId, f => f.PickRandom(1, 2, 3))
            .RuleFor(s => s.Monitored, f => f.Random.Bool(0.85f))
            .RuleFor(s => s.Tags, _ => new List<long>())
            .RuleFor(s => s.Added, f => f.Date.PastOffset(5).UtcDateTime)
            .RuleFor(s => s.Status, f => f.PickRandom("continuing", "ended", "released"))
            .RuleFor(s => s.Statistics, f => new SeriesStatistics
            {
                EpisodeCount = f.Random.Int(5, 100),
                EpisodeFileCount = f.Random.Int(0, 100),
            });

        for (int i = 0; i < _seriesCount; i++)
        {
            yield return faker.Generate();
            if ((i & 0x3FF) == 0)
            {
                await Task.Yield();
            }
        }
    }

    public IAsyncEnumerable<Tag> GenerateTagsAsync()
    {
        static async IAsyncEnumerable<Tag> Empty()
        {
            await Task.CompletedTask;
            yield break;
        }

        return Empty();
    }

    public IAsyncEnumerable<ArrQualityProfile> GenerateQualityProfilesAsync()
    {
        static async IAsyncEnumerable<ArrQualityProfile> Profiles()
        {
            await Task.CompletedTask;
            yield return new ArrQualityProfile { Id = 1, Name = "Any", CutoffFormatScore = 0 };
            yield return new ArrQualityProfile { Id = 2, Name = "HD-1080p", CutoffFormatScore = 100 };
            yield return new ArrQualityProfile { Id = 3, Name = "UHD-2160p", CutoffFormatScore = 200 };
        }

        return Profiles();
    }
}

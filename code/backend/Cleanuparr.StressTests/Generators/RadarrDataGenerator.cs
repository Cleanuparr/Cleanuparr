using Bogus;
using Cleanuparr.Domain.Entities.Arr;

namespace Cleanuparr.StressTests.Generators;

/// <summary>
/// Deterministic generator for Radarr library data.
/// </summary>
public sealed class RadarrDataGenerator
{
    private readonly int _seed;
    private readonly int _movieCount;

    public RadarrDataGenerator(int seed, int movieCount)
    {
        _seed = seed;
        _movieCount = movieCount;
    }

    public int MovieCount => _movieCount;

    public async IAsyncEnumerable<SearchableMovie> GenerateMoviesAsync()
    {
        var fileFaker = new Faker<MovieFileInfo>()
            .RuleFor(f => f.Id, f => f.IndexFaker + 1)
            .RuleFor(f => f.QualityCutoffNotMet, f => f.Random.Bool(0.3f));

        var faker = new Faker<SearchableMovie>()
            .UseSeed(_seed)
            .RuleFor(m => m.Id, f => f.IndexFaker + 1)
            .RuleFor(m => m.Title, f => f.Lorem.Sentence(3))
            .RuleFor(m => m.Monitored, f => f.Random.Bool(0.85f))
            .RuleFor(m => m.HasFile, f => f.Random.Bool(0.7f))
            .RuleFor(m => m.QualityProfileId, f => f.PickRandom(1, 2, 3))
            .RuleFor(m => m.Status, _ => "released")
            .RuleFor(m => m.Tags, _ => new List<long>())
            .RuleFor(m => m.Added, f => f.Date.PastOffset(5).UtcDateTime)
            .RuleFor(m => m.DigitalRelease, f => f.Date.PastOffset(3).UtcDateTime)
            .RuleFor(m => m.PhysicalRelease, (f, m) => m.DigitalRelease)
            .RuleFor(m => m.InCinemas, (f, m) => m.DigitalRelease?.AddMonths(-2))
            .RuleFor(m => m.MovieFile, (f, m) => m.HasFile ? fileFaker.Generate() : null);

        for (int i = 0; i < _movieCount; i++)
        {
            yield return faker.Generate();
            if ((i & 0x3FF) == 0)
            {
                await Task.Yield();
            }
        }
    }
}

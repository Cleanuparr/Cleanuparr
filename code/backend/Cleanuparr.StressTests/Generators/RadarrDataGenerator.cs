using Bogus;
using Cleanuparr.Domain.Entities.Arr;
using Cleanuparr.StressTests.Common;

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

    public IEnumerable<SearchableMovie> GenerateMovies()
    {
        for (long id = 1; id <= _movieCount; id++)
        {
            yield return GenerateMovie(id);
        }
    }

    public SearchableMovie? FindMovieById(long id)
    {
        return id < 1 || id > _movieCount ? null : GenerateMovie(id);
    }

    public SearchableMovie GenerateMovie(long id)
    {
        MovieTraits traits = GetTraits(id);
        DeterministicRandom random = DeterministicRandom.Create(_seed, "movie-text", id);
        Faker faker = new();
        faker.Random = new Randomizer((int)(random.NextUInt64() & 0x7FFFFFFF));
        DateTimeOffset added = GeneratorTimeline.PastDate(ref random, 5 * 365);
        DateTimeOffset digitalRelease = GeneratorTimeline.PastDate(ref random, 3 * 365);

        return new SearchableMovie
        {
            Id = id,
            Title = faker.Lorem.Sentence(3),
            Monitored = traits.Monitored,
            HasFile = traits.HasFile,
            MovieFile = traits.HasFile
                ? new MovieFileInfo { Id = id, QualityCutoffNotMet = traits.QualityCutoffNotMet }
                : null,
            Tags = [],
            QualityProfileId = random.NextInt(1, 4),
            Status = "released",
            Added = added,
            DigitalRelease = digitalRelease,
            PhysicalRelease = digitalRelease,
            InCinemas = digitalRelease.AddMonths(-2),
            IsAvailable = random.NextBool(0.8),
        };
    }

    public int CountWanted(string kind, bool monitored)
    {
        int count = 0;
        for (long id = 1; id <= _movieCount; id++)
        {
            if (IsWanted(id, kind, monitored))
            {
                count++;
            }
        }

        return count;
    }

    public IEnumerable<SearchableMovie> EnumerateWanted(string kind, bool monitored)
    {
        for (long id = 1; id <= _movieCount; id++)
        {
            if (IsWanted(id, kind, monitored))
            {
                yield return GenerateMovie(id);
            }
        }
    }

    public static int GetMovieFileScore(long movieFileId)
    {
        return (int)(movieFileId % 300) - 50;
    }

    private bool IsWanted(long id, string kind, bool monitored)
    {
        MovieTraits traits = GetTraits(id);
        if (traits.Monitored != monitored)
        {
            return false;
        }

        return kind == "missing"
            ? !traits.HasFile
            : traits.HasFile && traits.QualityCutoffNotMet;
    }

    private MovieTraits GetTraits(long id)
    {
        DeterministicRandom random = DeterministicRandom.Create(_seed, "movie-traits", id);
        bool monitored = random.NextBool(0.85);
        bool hasFile = random.NextBool(0.7);
        bool cutoffNotMet = hasFile && random.NextBool(0.3);
        return new MovieTraits(monitored, hasFile, cutoffNotMet);
    }
}

using Bogus;
using Cleanuparr.Domain.Entities.Arr;
using Cleanuparr.StressTests.Common;

namespace Cleanuparr.StressTests.Generators;

/// <summary>
/// Deterministic generator for per-series episodes and episode files.
/// Every item is generated from its own seed so random access by id stays stable.
/// </summary>
public sealed class EpisodeDataGenerator
{
    private readonly int _seed;
    private readonly int _episodesPerSeries;
    private readonly int _seriesCount;

    public EpisodeDataGenerator(int baseSeed, int episodesPerSeries, int seriesCount)
    {
        if (episodesPerSeries > 9999)
        {
            throw new ArgumentOutOfRangeException(nameof(episodesPerSeries), episodesPerSeries, "Episodes per series cannot exceed 9999 because episode ids encode the index in four digits.");
        }

        _seed = baseSeed;
        _episodesPerSeries = episodesPerSeries;
        _seriesCount = seriesCount;
    }

    public int EpisodesPerSeries => _episodesPerSeries;

    public int SeriesCount => _seriesCount;

    public SearchableEpisode GenerateEpisode(long seriesId, int index)
    {
        EpisodeTraits traits = GetTraits(seriesId, index);
        DeterministicRandom random = DeterministicRandom.Create(_seed, "episode-text", seriesId, index);
        Faker faker = new();
        faker.Random = new Randomizer((int)(random.NextUInt64() & 0x7FFFFFFF));

        return new SearchableEpisode
        {
            Id = EpisodeId(seriesId, index),
            SeriesId = seriesId,
            SeasonNumber = GetSeasonNumber(seriesId, index),
            EpisodeNumber = index + 1,
            Title = faker.Lorem.Sentence(2),
            Monitored = traits.Monitored,
            HasFile = traits.HasFile,
            AirDateUtc = GetAirDate(seriesId, index),
            EpisodeFileId = traits.HasFile ? EpisodeFileId(seriesId, index) : 0,
        };
    }

    public ArrEpisodeFile GenerateEpisodeFile(long seriesId, int index)
    {
        EpisodeTraits traits = GetTraits(seriesId, index);
        DeterministicRandom random = DeterministicRandom.Create(_seed, "episode-file", seriesId, index);

        return new ArrEpisodeFile
        {
            Id = EpisodeFileId(seriesId, index),
            QualityCutoffNotMet = traits.QualityCutoffNotMet,
            CustomFormatScore = random.NextInt(-50, 301),
        };
    }

    public IEnumerable<SearchableEpisode> GenerateEpisodes(long seriesId)
    {
        if (seriesId < 1 || seriesId > _seriesCount)
        {
            yield break;
        }

        for (int i = 0; i < _episodesPerSeries; i++)
        {
            yield return GenerateEpisode(seriesId, i);
        }
    }

    public IEnumerable<ArrEpisodeFile> GenerateEpisodeFiles(long seriesId)
    {
        if (seriesId < 1 || seriesId > _seriesCount)
        {
            yield break;
        }

        for (int i = 0; i < _episodesPerSeries; i++)
        {
            if (GetTraits(seriesId, i).HasFile)
            {
                yield return GenerateEpisodeFile(seriesId, i);
            }
        }
    }

    public SearchableEpisode? FindEpisodeById(long episodeId)
    {
        long seriesId = episodeId / 10000;
        int index = (int)(episodeId % 10000) - 1;

        if (seriesId < 1 || seriesId > _seriesCount || index < 0 || index >= _episodesPerSeries)
        {
            return null;
        }

        return GenerateEpisode(seriesId, index);
    }

    public ArrEpisodeFile? FindEpisodeFileById(long fileId)
    {
        long seriesId = fileId / 100000;
        int index = (int)(fileId % 100000) - 1;

        if (seriesId < 1 || seriesId > _seriesCount || index < 0 || index >= _episodesPerSeries)
        {
            return null;
        }

        if (!GetTraits(seriesId, index).HasFile)
        {
            return null;
        }

        return GenerateEpisodeFile(seriesId, index);
    }

    public int CountWanted(string kind, bool monitored)
    {
        int count = 0;
        foreach ((long seriesId, int index) in AllIndexes())
        {
            if (IsWanted(seriesId, index, kind, monitored))
            {
                count++;
            }
        }

        return count;
    }

    public IEnumerable<SearchableEpisode> EnumerateWanted(string kind, bool monitored)
    {
        foreach ((long seriesId, int index) in AllIndexes())
        {
            if (IsWanted(seriesId, index, kind, monitored))
            {
                yield return GenerateEpisode(seriesId, index);
            }
        }
    }

    private IEnumerable<(long SeriesId, int Index)> AllIndexes()
    {
        for (long seriesId = 1; seriesId <= _seriesCount; seriesId++)
        {
            for (int index = 0; index < _episodesPerSeries; index++)
            {
                yield return (seriesId, index);
            }
        }
    }

    private bool IsWanted(long seriesId, int index, string kind, bool monitored)
    {
        EpisodeTraits traits = GetTraits(seriesId, index);
        if (traits.Monitored != monitored)
        {
            return false;
        }

        return kind == "missing"
            ? !traits.HasFile
            : traits.HasFile && traits.QualityCutoffNotMet;
    }

    private EpisodeTraits GetTraits(long seriesId, int index)
    {
        DeterministicRandom random = DeterministicRandom.Create(_seed, "episode-traits", seriesId, index);
        bool monitored = random.NextBool(0.9);
        bool hasFile = random.NextBool(0.8);
        bool cutoffNotMet = hasFile && random.NextBool(0.25);
        DateTimeOffset airDate = GeneratorTimeline.PastDate(ref random, 5 * 365);
        int seasonNumber = random.NextInt(1, 6);
        return new EpisodeTraits(monitored, hasFile, cutoffNotMet, seasonNumber, airDate);
    }

    private int GetSeasonNumber(long seriesId, int index)
    {
        return GetTraits(seriesId, index).SeasonNumber;
    }

    private DateTimeOffset GetAirDate(long seriesId, int index)
    {
        return GetTraits(seriesId, index).AirDateUtc;
    }

    private static long EpisodeId(long seriesId, int index)
    {
        return seriesId * 10000 + index + 1;
    }

    private static long EpisodeFileId(long seriesId, int index)
    {
        return seriesId * 100000 + index + 1;
    }
}

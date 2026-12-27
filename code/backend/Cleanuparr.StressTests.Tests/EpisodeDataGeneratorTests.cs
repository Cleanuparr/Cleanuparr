using Cleanuparr.Domain.Entities.Arr;
using Cleanuparr.StressTests.Generators;
using Shouldly;

namespace Cleanuparr.StressTests.Tests;

public sealed class EpisodeDataGeneratorTests
{
    [Fact]
    public void Episodes_without_files_are_absent_from_enumeration_and_lookup()
    {
        EpisodeDataGenerator generator = new(42, 20, 10);
        List<SearchableEpisode> episodes = generator.GenerateEpisodes(1).ToList();

        episodes.ShouldContain(episode => episode.HasFile);
        episodes.ShouldContain(episode => !episode.HasFile);
        HashSet<long> fileIds = generator.GenerateEpisodeFiles(1).Select(file => file.Id).ToHashSet();
        fileIds.Count.ShouldBe(episodes.Count(episode => episode.HasFile));
        foreach (SearchableEpisode episode in episodes)
        {
            long fileId = 100000L + episode.EpisodeNumber;
            if (episode.HasFile)
            {
                fileIds.ShouldContain(fileId);
                generator.FindEpisodeFileById(fileId).ShouldNotBeNull();
            }
            else
            {
                fileIds.ShouldNotContain(fileId);
                generator.FindEpisodeFileById(fileId).ShouldBeNull();
            }
        }
    }

    [Fact]
    public void Episodes_per_series_above_four_digit_ids_are_rejected()
    {
        ArgumentOutOfRangeException error = Should.Throw<ArgumentOutOfRangeException>(
            () => new EpisodeDataGenerator(42, 10000, 10));

        error.Message.ShouldContain("9999");
        Should.NotThrow(() => new EpisodeDataGenerator(42, 9999, 1));
    }
}

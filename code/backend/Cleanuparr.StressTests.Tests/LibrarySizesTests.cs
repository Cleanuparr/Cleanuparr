using Cleanuparr.StressTests.Common;
using Cleanuparr.StressTests.Seeder;
using Shouldly;

namespace Cleanuparr.StressTests.Tests;

[Collection("DriverOptions")]
public sealed class LibrarySizesTests
{
    [Theory]
    [InlineData("small", 100, 10, 500, 2500, 10, 10_000)]
    [InlineData("medium", 1000, 10, 2000, 20_000, 50, 100_000)]
    [InlineData("large", 10_000, 10, 10_000, 100_000, 500, 1_000_000)]
    public void Preset_fills_every_size(
        string library,
        int torrents,
        int filesPerTorrent,
        int movies,
        int episodesTotal,
        int queueRecords,
        long seededEvents)
    {
        LibrarySizes sizes = LibrarySizes.Resolve(library);

        sizes.Torrents.ShouldBe(torrents);
        sizes.FilesPerTorrent.ShouldBe(filesPerTorrent);
        sizes.Movies.ShouldBe(movies);
        sizes.EpisodesTotal.ShouldBe(episodesTotal);
        sizes.QueueRecords.ShouldBe(queueRecords);
        sizes.SeededEvents.ShouldBe(seededEvents);
    }

    [Fact]
    public void Defaults_stay_when_no_library_is_set()
    {
        LibrarySizes sizes = LibrarySizes.Resolve(null);

        sizes.Torrents.ShouldBe(100);
        sizes.FilesPerTorrent.ShouldBe(4);
        sizes.Movies.ShouldBe(1000);
        sizes.Series.ShouldBe(1000);
        sizes.EpisodesPerSeries.ShouldBe(20);
        sizes.QueueRecords.ShouldBe(100);
        sizes.SeededEvents.ShouldBe(10_000);
    }

    [Fact]
    public void One_explicit_size_wins_over_the_library_preset()
    {
        LibrarySizes sizes = LibrarySizes.Resolve("medium", movies: 7);

        sizes.Movies.ShouldBe(7);
        sizes.Torrents.ShouldBe(1000);
        sizes.EpisodesTotal.ShouldBe(20_000);
        sizes.QueueRecords.ShouldBe(50);
    }

    [Fact]
    public void Episodes_per_series_keeps_the_library_episode_total()
    {
        LibrarySizes sizes = LibrarySizes.Resolve("small", episodesPerSeries: 10);

        sizes.Series.ShouldBe(250);
        sizes.EpisodesPerSeries.ShouldBe(10);
        sizes.EpisodesTotal.ShouldBe(2500);
    }

    [Fact]
    public void Seeder_sizes_follow_the_library_preset_and_an_explicit_events_value_wins()
    {
        string? library = Environment.GetEnvironmentVariable("STRESS_LIBRARY");
        string? preset = Environment.GetEnvironmentVariable("STRESS_SEED_PRESET");
        string? events = Environment.GetEnvironmentVariable("STRESS_ITEMS_EVENTS");
        try
        {
            Environment.SetEnvironmentVariable("STRESS_LIBRARY", "large");
            Environment.SetEnvironmentVariable("STRESS_SEED_PRESET", null);
            Environment.SetEnvironmentVariable("STRESS_ITEMS_EVENTS", null);

            SeederOptions? fromLibrary = SeederOptions.Parse(["--seed=1"]);
            Environment.SetEnvironmentVariable("STRESS_ITEMS_EVENTS", "77");
            SeederOptions? fromEvents = SeederOptions.Parse(["--seed=1"]);

            fromLibrary.ShouldNotBeNull();
            fromLibrary.Sizes.Events.ShouldBe(1_000_000);
            fromEvents.ShouldNotBeNull();
            fromEvents.Sizes.Events.ShouldBe(77);
        }
        finally
        {
            Environment.SetEnvironmentVariable("STRESS_LIBRARY", library);
            Environment.SetEnvironmentVariable("STRESS_SEED_PRESET", preset);
            Environment.SetEnvironmentVariable("STRESS_ITEMS_EVENTS", events);
        }
    }
}

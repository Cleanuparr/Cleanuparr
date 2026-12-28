namespace Cleanuparr.StressTests.Common;

/// <summary>
/// Library and queue sizes shared by the mock, the driver and the seeder.
/// A named library preset fills every size; an explicit value for one size still wins.
/// </summary>
public sealed record LibrarySizes(
    int Torrents,
    int FilesPerTorrent,
    int Movies,
    int Series,
    int EpisodesPerSeries,
    int QueueRecords,
    long SeededEvents)
{
    public const int DefaultEpisodesPerSeries = 20;

    public static LibrarySizes Default { get; } = new(
        Torrents: 100,
        FilesPerTorrent: 4,
        Movies: 1000,
        Series: 1000,
        EpisodesPerSeries: DefaultEpisodesPerSeries,
        QueueRecords: 100,
        SeededEvents: 10_000);

    public int EpisodesTotal => Series * EpisodesPerSeries;

    public static LibrarySizes Resolve(
        string? library,
        int? torrents = null,
        int? filesPerTorrent = null,
        int? movies = null,
        int? series = null,
        int? episodesPerSeries = null,
        int? queueRecords = null,
        long? seededEvents = null)
    {
        bool hasLibrary = !string.IsNullOrWhiteSpace(library);
        (LibrarySizes baseline, int episodesTotal) = hasLibrary
            ? ResolveLibrary(library!)
            : (Default, Default.Series * Default.EpisodesPerSeries);

        int resolvedEpisodesPerSeries = episodesPerSeries ?? baseline.EpisodesPerSeries;
        int resolvedSeries = series
            ?? (hasLibrary && resolvedEpisodesPerSeries > 0
                ? episodesTotal / resolvedEpisodesPerSeries
                : baseline.Series);

        return new LibrarySizes(
            torrents ?? baseline.Torrents,
            filesPerTorrent ?? baseline.FilesPerTorrent,
            movies ?? baseline.Movies,
            resolvedSeries,
            resolvedEpisodesPerSeries,
            queueRecords ?? baseline.QueueRecords,
            seededEvents ?? baseline.SeededEvents);
    }

    private static (LibrarySizes Sizes, int EpisodesTotal) ResolveLibrary(string library)
    {
        return library.Trim().ToLowerInvariant() switch
        {
            "small" => (new LibrarySizes(100, 10, 500, 2500 / DefaultEpisodesPerSeries, DefaultEpisodesPerSeries, 10, 10_000), 2500),
            "medium" => (new LibrarySizes(1000, 10, 2000, 20_000 / DefaultEpisodesPerSeries, DefaultEpisodesPerSeries, 50, 100_000), 20_000),
            "large" => (new LibrarySizes(10_000, 10, 10_000, 100_000 / DefaultEpisodesPerSeries, DefaultEpisodesPerSeries, 500, 1_000_000), 100_000),
            _ => throw new ArgumentException($"unknown library size '{library}'. Expected small, medium or large."),
        };
    }
}

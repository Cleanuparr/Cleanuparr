using System.Globalization;
using Cleanuparr.StressTests.Files;

namespace Cleanuparr.StressTests.Driver;

public static class FilesHelperRunner
{
    public static FilesOptions BuildOptions(
        DriverOptions options,
        string dataRoot,
        FilesLayout layout,
        int clientIndex = 0,
        int clientCount = 1)
    {
        return new FilesOptions(
            layout,
            options.Client,
            dataRoot,
            options.Seed,
            options.TorrentCount,
            options.TorrentFiles,
            options.BlockedFileShare,
            options.DiskEntries,
            clientIndex,
            clientCount,
            options.Puid,
            options.Pgid,
            options.Items,
            options.EpisodesPerSeries);
    }

    public static IReadOnlyList<string> BuildArguments(FilesOptions files)
    {
        return
        [
            "--mode", "files",
            "--layout", files.Layout == FilesLayout.Orphaned ? "orphaned" : "hardlinks",
            "--client", files.Client.ToString(),
            "--root", files.Root,
            "--seed", files.Seed.ToString(CultureInfo.InvariantCulture),
            "--torrents", files.TorrentCount.ToString(CultureInfo.InvariantCulture),
            "--files-per-torrent", files.FilesPerTorrent.ToString(CultureInfo.InvariantCulture),
            "--blocked-file-share", files.BlockedFileShare.ToString(CultureInfo.InvariantCulture),
            "--disk-entries", files.DiskEntries.ToString(CultureInfo.InvariantCulture),
            "--client-index", files.ClientIndex.ToString(CultureInfo.InvariantCulture),
            "--client-count", files.ClientCount.ToString(CultureInfo.InvariantCulture),
            "--puid", files.Puid.ToString(CultureInfo.InvariantCulture),
            "--pgid", files.Pgid.ToString(CultureInfo.InvariantCulture),
            "--items", files.Items.ToString(CultureInfo.InvariantCulture),
            "--episodes-per-series", files.EpisodesPerSeries.ToString(CultureInfo.InvariantCulture),
        ];
    }

    public static Task RunContainerAsync(DriverOptions options, FilesOptions files)
    {
        return DockerCli.RunEphemeralAsync(options.MockImage, options.AppContainer, BuildArguments(files));
    }
}

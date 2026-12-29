using Cleanuparr.StressTests.Files;

namespace Cleanuparr.StressTests.Driver;

public static class FilesHelperRunner
{
    public static FilesOptions BuildOptions(
        DriverOptions options,
        FilesLayout layout,
        int clientIndex = 0,
        int clientCount = 1)
    {
        return new FilesOptions(
            layout,
            "/data",
            options.Seed,
            options.TorrentCount,
            options.TorrentFiles,
            options.BlockedFileShare,
            options.DiskEntries,
            clientIndex,
            clientCount,
            options.Puid,
            options.Pgid);
    }

    public static Task RunAsync(
        DriverOptions options,
        FilesLayout layout,
        int clientIndex = 0,
        int clientCount = 1)
    {
        FilesOptions files = BuildOptions(options, layout, clientIndex, clientCount);
        List<string> arguments =
        [
            "--mode", "files",
            "--layout", layout == FilesLayout.Orphaned ? "orphaned" : "hardlinks",
            "--root", files.Root,
            "--seed", files.Seed.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "--torrents", files.TorrentCount.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "--files-per-torrent", files.FilesPerTorrent.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "--blocked-file-share", files.BlockedFileShare.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "--disk-entries", files.DiskEntries.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "--client-index", files.ClientIndex.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "--client-count", files.ClientCount.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "--puid", files.Puid.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "--pgid", files.Pgid.ToString(System.Globalization.CultureInfo.InvariantCulture),
        ];
        return DockerCli.RunEphemeralAsync(options.MockImage, options.AppContainer, arguments);
    }
}

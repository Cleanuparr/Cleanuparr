using Cleanuparr.Persistence.Models.Configuration;
using Cleanuparr.Shared.Helpers;

namespace Cleanuparr.Infrastructure.Extensions;

public static class DownloadClientConfigExtensions
{
    /// <summary>
    /// Maps a path from the download client's view to Cleanuparr's view and trims the trailing separator.
    /// </summary>
    /// <param name="config">The download client whose directory mapping applies.</param>
    /// <param name="path">The path as the client reports it.</param>
    /// <returns>The remapped path without a trailing directory separator.</returns>
    public static string RemapAndTrim(this DownloadClientConfig config, string path) =>
        PathHelper
            .NormalizeAndRemap(path, config.DownloadDirectorySource, config.DownloadDirectoryTarget)
            .TrimEnd(Path.DirectorySeparatorChar);
}

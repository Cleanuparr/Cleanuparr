using Cleanuparr.Domain.Entities;
using Cleanuparr.Infrastructure.Features.DownloadClient.RTorrent;

namespace Cleanuparr.Infrastructure.Extensions;

public static class TorrentItemWrapperExtensions
{
    /// <summary>
    /// Whether the torrent's category equals <paramref name="category"/>.
    /// An rTorrent torrent also matches when one of its Flood tags equals it.
    /// </summary>
    public static bool MatchesCategory(this ITorrentItemWrapper item, string category)
    {
        if (string.IsNullOrWhiteSpace(category))
        {
            return false;
        }

        if (category.Equals(item.Category ?? string.Empty, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return item is RTorrentItemWrapper && item.Tags.Contains(category, StringComparer.OrdinalIgnoreCase);
    }
}

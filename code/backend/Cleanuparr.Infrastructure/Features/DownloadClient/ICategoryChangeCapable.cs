using Cleanuparr.Domain.Entities;

namespace Cleanuparr.Infrastructure.Features.DownloadClient;

/// <summary>
/// Torrent clients that can move a download to another category, label or tag.
/// </summary>
public interface ICategoryChangeCapable : IDownloadService
{
    /// <summary>
    /// Creates a category.
    /// </summary>
    /// <param name="name">The category name.</param>
    Task CreateCategoryAsync(string name);

    /// <summary>
    /// Applies the category, or the tag when <paramref name="useTag"/> is set, in the client.
    /// </summary>
    /// <param name="torrent">The torrent to move.</param>
    /// <param name="targetCategory">The target category/tag.</param>
    /// <param name="useTag">Add a tag/label instead of changing the category. Only clients that are <see cref="ITaggingCapable"/> honour it.</param>
    Task ChangeCategoryInClientAsync(ITorrentItemWrapper torrent, string targetCategory, bool useTag);
}

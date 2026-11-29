namespace Cleanuparr.Infrastructure.Features.DownloadClient;

/// <summary>
/// rTorrent, whose Flood tags setting makes every category change add a tag.
/// </summary>
public interface IFloodTagsCapable : ICategoryChangeCapable
{
    /// <summary>
    /// Whether a category change always adds a tag, whatever the "use tag" setting says.
    /// </summary>
    bool UsesFloodTags { get; }
}

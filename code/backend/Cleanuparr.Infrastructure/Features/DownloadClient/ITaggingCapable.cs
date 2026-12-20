namespace Cleanuparr.Infrastructure.Features.DownloadClient;

/// <summary>
/// Category-change clients that can add a tag instead of changing the category.
/// Clients without it fall back to a category change when asked for a tag.
/// </summary>
public interface ITaggingCapable : ICategoryChangeCapable
{
}

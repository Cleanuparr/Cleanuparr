using Cleanuparr.Domain.Entities.Amule.Request;
using Cleanuparr.Domain.Entities.Amule.Response;

namespace Cleanuparr.Infrastructure.Features.DownloadClient.Amule;

public interface IAmuleClientWrapper
{
    Task<AmuleHealthResponse?> GetHealthAsync();
    Task LoginAsync();
    Task<List<AmuleDownload>?> GetDownloadsAsync();
    Task<List<AmuleSharedFile>?> GetSharedAsync();
    Task<AmuleSharedFileDetail?> GetSharedFileAsync(string hash);
    Task<AmulePreferencesResponse?> GetPreferencesAsync();
    Task<List<AmuleCategory>?> GetCategoriesAsync();
    Task CreateCategoryAsync(string name);
    Task SetActionAsync(string hash, string action);
    Task SetCategoryAsync(string hash, int categoryIndex);
    Task DeleteDownloadAsync(string hash);
    Task DeleteSharedFileAsync(string hash, AmuleSharedConfirmedTarget target);
}

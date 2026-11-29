using Cleanuparr.Domain.Entities.Amule.Request;
using Cleanuparr.Domain.Entities.Amule.Response;

namespace Cleanuparr.Infrastructure.Features.DownloadClient.Amule;

public sealed class AmuleClientWrapper : IAmuleClientWrapper
{
    private readonly AmuleClient _client;

    public AmuleClientWrapper(AmuleClient client)
    {
        _client = client;
    }

    public Task<AmuleHealthResponse?> GetHealthAsync()
        => _client.GetHealthAsync();

    public Task LoginAsync()
        => _client.LoginAsync();

    public Task<List<AmuleDownload>?> GetDownloadsAsync()
        => _client.GetDownloadsAsync();

    public Task<List<AmuleSharedFile>?> GetSharedAsync()
        => _client.GetSharedAsync();

    public Task<AmuleSharedFileDetail?> GetSharedFileAsync(string hash)
        => _client.GetSharedFileAsync(hash);

    public Task<AmulePreferencesResponse?> GetPreferencesAsync()
        => _client.GetPreferencesAsync();

    public Task<List<AmuleCategory>?> GetCategoriesAsync()
        => _client.GetCategoriesAsync();

    public Task CreateCategoryAsync(string name)
        => _client.CreateCategoryAsync(name);

    public Task SetActionAsync(string hash, string action)
        => _client.SetActionAsync(hash, action);

    public Task SetCategoryAsync(string hash, int categoryIndex)
        => _client.SetCategoryAsync(hash, categoryIndex);

    public Task DeleteDownloadAsync(string hash)
        => _client.DeleteDownloadAsync(hash);

    public Task DeleteSharedFileAsync(string hash, AmuleSharedConfirmedTarget target)
        => _client.DeleteSharedFileAsync(hash, target);
}

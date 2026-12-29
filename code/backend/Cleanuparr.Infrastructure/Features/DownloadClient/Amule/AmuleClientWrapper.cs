using Cleanuparr.Domain.Entities.Amule.Request;
using Cleanuparr.Domain.Entities.Amule.Response;
using Cleanuparr.Infrastructure.Interceptors;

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

    public Task<AmuleVersionResponse?> GetVersionAsync()
        => _client.GetVersionAsync();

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

    public Task SetActionAsync(string hash, string action)
    {
        DryRunGuard.ThrowIfDryRun();
        return _client.SetActionAsync(hash, action);
    }

    public Task DeleteDownloadAsync(string hash)
    {
        DryRunGuard.ThrowIfDryRun();
        return _client.DeleteDownloadAsync(hash);
    }

    public Task DeleteSharedFileAsync(string hash, AmuleSharedConfirmedTarget target)
    {
        DryRunGuard.ThrowIfDryRun();
        return _client.DeleteSharedFileAsync(hash, target);
    }
}

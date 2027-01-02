using System.Security.Cryptography;
using System.Text;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Domain.Exceptions;
using Cleanuparr.Infrastructure.Features.Context;
using Cleanuparr.Infrastructure.Features.DownloadClient;
using Cleanuparr.Infrastructure.Features.DownloadClient.QBittorrent;
using Cleanuparr.Infrastructure.Features.Jobs;
using Cleanuparr.Infrastructure.Features.MalwareBlocker;
using Cleanuparr.Infrastructure.Helpers;
using Cleanuparr.Infrastructure.Interceptors;
using Cleanuparr.Persistence;
using Cleanuparr.Persistence.Models.Configuration;
using Cleanuparr.Persistence.Models.Configuration.BlacklistSync;
using Cleanuparr.Persistence.Models.State;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Cleanuparr.Infrastructure.Features.BlacklistSync;

public sealed class BlacklistSynchronizer : IHandler
{
    private readonly ILogger<BlacklistSynchronizer> _logger;
    private readonly DataContext _dataContext;
    private readonly IDownloadServiceFactory _downloadServiceFactory;
    private readonly FileReader _fileReader;
    private readonly IDryRunInterceptor _dryRunInterceptor;
    
    public BlacklistSynchronizer(
        ILogger<BlacklistSynchronizer> logger,
        DataContext dataContext,
        IDownloadServiceFactory downloadServiceFactory,
        FileReader fileReader,
        IDryRunInterceptor dryRunInterceptor
    )
    {
        _logger = logger;
        _dataContext = dataContext;
        _downloadServiceFactory = downloadServiceFactory;
        _fileReader = fileReader;
        _dryRunInterceptor = dryRunInterceptor;
    }

    public async Task ExecuteAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        BlacklistSyncConfig config = await _dataContext.BlacklistSyncConfigs
            .AsNoTracking()
            .FirstAsync(cancellationToken);
        
        if (!config.Enabled && !ContextProvider.IsManualRun())
        {
            _logger.LogDebug("Blacklist sync is disabled");
            return;
        }

        if (string.IsNullOrWhiteSpace(config.BlacklistPath))
        {
            throw new CustomValidationException("Blacklist sync path is not configured");
        }
        
        string[] patterns = await _fileReader.ReadContentAsync(config.BlacklistPath, cancellationToken);
        List<string> excludedPatterns = [];
        foreach (string pattern in patterns)
        {
            if (string.IsNullOrWhiteSpace(pattern))
            {
                continue;
            }

            if (FilenameEvaluator.IsWildcardOnlyPattern(pattern))
            {
                _logger.LogWarning("invalid pattern | {pattern}", pattern);
                continue;
            }

            excludedPatterns.Add(pattern);
        }

        string excludedFileNames = string.Join('\n', excludedPatterns);

        string currentHash = ComputeHash(excludedFileNames);
        
        await _dryRunInterceptor.InterceptAsync(() => SyncBlacklist(currentHash, excludedFileNames, cancellationToken));
        await _dryRunInterceptor.InterceptAsync(() => RemoveOldSyncDataAsync(currentHash));

        _logger.LogDebug("Blacklist synchronization completed");
    }

    private async Task SyncBlacklist(string currentHash, string excludedFileNames, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        List<DownloadClientConfig> qBittorrentClients = await _dataContext.DownloadClients
            .AsNoTracking()
            .Where(c => c.Enabled && c.TypeName == DownloadClientTypeName.qBittorrent)
            .ToListAsync(cancellationToken);
        
        if (qBittorrentClients.Count is 0)
        {
            _logger.LogDebug("No enabled qBittorrent clients found for blacklist sync");
            return;
        }

        _logger.LogDebug("Starting blacklist synchronization for {Count} qBittorrent clients", qBittorrentClients.Count);

        // Pull existing sync history for this hash
        var alreadySynced = await _dataContext.BlacklistSyncHistory
            .AsNoTracking()
            .Where(s => s.Hash == currentHash)
            .Select(x => x.DownloadClientId)
            .ToListAsync(cancellationToken);

        // Only update clients not present in history for current hash
        foreach (var clientConfig in qBittorrentClients)
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                if (alreadySynced.Contains(clientConfig.Id))
                {
                    _logger.LogDebug("Client {ClientName} already synced for current blacklist, skipping", clientConfig.Name);
                    continue;
                }
                
                var downloadService = _downloadServiceFactory.GetDownloadService(clientConfig);
                if (downloadService is not QBitService qBitService)
                {
                    _logger.LogError("Expected QBitService but got {ServiceType} for client {ClientName}", downloadService.GetType().Name, clientConfig.Name);
                    continue;
                }

                try
                {
                    await qBitService.LoginAsync().WaitAsync(cancellationToken);
                    await qBitService.UpdateBlacklistAsync(excludedFileNames);
                    
                    _logger.LogDebug("Successfully updated blacklist for qBittorrent client {ClientName}", clientConfig.Name);

                    // Insert history row marking this client as synced for current hash
                    _dataContext.BlacklistSyncHistory.Add(new BlacklistSyncHistory
                    {
                        Hash = currentHash,
                        DownloadClientId = clientConfig.Id
                    });
                    await _dataContext.SaveChangesAsync();
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Failed to update blacklist for qBittorrent client {ClientName}", clientConfig.Name);
                }
                finally
                {
                    qBitService.Dispose();
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to create download service for client {ClientName}", clientConfig.Name);
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
    }

    private static string ComputeHash(string excludedFileNames)
    {
        using var sha = SHA256.Create();
        byte[] bytes = Encoding.UTF8.GetBytes(excludedFileNames);
        byte[] hash = sha.ComputeHash(bytes);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private async Task RemoveOldSyncDataAsync(string currentHash)
    {
        try
        {
            await _dataContext.BlacklistSyncHistory
                .Where(s => s.Hash != currentHash)
                .ExecuteDeleteAsync();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to cleanup old blacklist sync history");
        }
    }
}

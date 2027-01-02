using Cleanuparr.Domain.Enums;
using Cleanuparr.Domain.Exceptions;
using Cleanuparr.Infrastructure.Features.BlacklistSync;
using Cleanuparr.Infrastructure.Features.Context;
using Cleanuparr.Infrastructure.Features.DownloadClient;
using Cleanuparr.Infrastructure.Features.DownloadClient.QBittorrent;
using Cleanuparr.Infrastructure.Helpers;
using Cleanuparr.Infrastructure.Http;
using Cleanuparr.Infrastructure.Interceptors;
using Cleanuparr.Infrastructure.Tests.TestHelpers;
using Cleanuparr.Persistence;
using Cleanuparr.Persistence.Models.Configuration;
using Cleanuparr.Persistence.Models.Configuration.BlacklistSync;
using Cleanuparr.Persistence.Models.State;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NSubstitute;
using QBittorrent.Client;
using System.Net;
using Xunit;
using Shouldly;

namespace Cleanuparr.Infrastructure.Tests.Features.BlacklistSync;

public class BlacklistSynchronizerTests : IDisposable
{
    private readonly ILogger<BlacklistSynchronizer> _logger;
    private readonly DataContext _dataContext;
    private readonly IDownloadServiceFactory _downloadServiceFactory;
    private readonly IDryRunInterceptor _dryRunInterceptor;
    private readonly FileReader _fileReader;
    private readonly BlacklistSynchronizer _synchronizer;
    private readonly FakeHttpMessageHandler _httpMessageHandler;
    private readonly SqliteConnection _connection;

    public BlacklistSynchronizerTests()
    {
        _logger = Substitute.For<ILogger<BlacklistSynchronizer>>();

        // Use SQLite in-memory with shared connection to support complex types
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();

        var options = new DbContextOptionsBuilder<DataContext>()
            .UseSqlite(_connection)
            .Options;

        _dataContext = new DataContext(options);
        _dataContext.Database.EnsureCreated();

        _downloadServiceFactory = Substitute.For<IDownloadServiceFactory>();

        _dryRunInterceptor = Substitute.For<IDryRunInterceptor>();
        _dryRunInterceptor.InterceptAsync(Arg.Any<Func<Task>>(), Arg.Any<string?>())
            .ReturnsForAnyArgs(ci => ci.ArgAt<Func<Task>>(0).Invoke());

        // Setup FakeHttpMessageHandler for FileReader
        _httpMessageHandler = new FakeHttpMessageHandler();
        var httpClient = new HttpClient(_httpMessageHandler);

        var httpClientFactory = Substitute.For<IHttpClientFactory>();
        httpClientFactory.CreateClient(Arg.Any<string>()).Returns(httpClient);

        _fileReader = new FileReader(httpClientFactory);

        _synchronizer = new BlacklistSynchronizer(
            _logger,
            _dataContext,
            _downloadServiceFactory,
            _fileReader,
            _dryRunInterceptor
        );
    }

    public void Dispose()
    {
        _dataContext.Dispose();
        _connection.Dispose();
    }

    #region ExecuteAsync - Disabled Tests

    [Theory]
    [InlineData("https://example.com/blocklist.txt")]
    [InlineData(null)]
    public async Task ExecuteAsync_WhenDisabledAndNotManual_ReturnsEarlyWithoutProcessing_Control(string? blacklistPath)
    {
        await SetupBlacklistSyncConfig(enabled: false, blacklistPath: blacklistPath);

        await _synchronizer.ExecuteAsync();

        _downloadServiceFactory.DidNotReceive().GetDownloadService(Arg.Any<DownloadClientConfig>());

        _logger.HasLogContaining(LogLevel.Debug, "disabled").ShouldBeTrue();
    }

    [Fact]
    public async Task ExecuteAsync_WhenDisabledAndManualWithPath_Syncs()
    {
        await SetupBlacklistSyncConfig(enabled: false, blacklistPath: "https://example.com/blacklist.txt");
        SetupHttpResponse("pattern1\npattern2");
        SetupQBitService(out IQBittorrentClientWrapper clientWrapper);
        List<Preferences> sentPreferences = [];
        clientWrapper.SetPreferencesAsync(Arg.Do<Preferences>(preferences => sentPreferences.Add(preferences)))
            .Returns(Task.CompletedTask);

        ContextProvider.SetManualRun(true);
        try
        {
            await _synchronizer.ExecuteAsync();
        }
        finally
        {
            ContextProvider.SetManualRun(false);
        }

        Preferences preferences = sentPreferences.ShouldHaveSingleItem();
        preferences.AdditionalData["excluded_file_names"]!.ToString().ShouldBe("pattern1\npattern2");
        (await _dataContext.BlacklistSyncHistory.CountAsync()).ShouldBe(1);
    }

    [Fact]
    public async Task ExecuteAsync_WhenDisabledAndManualInDryRun_SendsNothing()
    {
        await SetupBlacklistSyncConfig(enabled: false, blacklistPath: "https://example.com/blacklist.txt");
        SetupHttpResponse("pattern1\npattern2");
        SetupQBitService(out IQBittorrentClientWrapper clientWrapper);
        List<Preferences> sentPreferences = [];
        clientWrapper.SetPreferencesAsync(Arg.Do<Preferences>(preferences => sentPreferences.Add(preferences)))
            .Returns(Task.CompletedTask);
        _dryRunInterceptor.InterceptAsync(Arg.Any<Func<Task>>(), Arg.Any<string?>())
            .ReturnsForAnyArgs(_ => Task.CompletedTask);

        ContextProvider.SetManualRun(true);
        try
        {
            await _synchronizer.ExecuteAsync();
        }
        finally
        {
            ContextProvider.SetManualRun(false);
        }

        await _dryRunInterceptor.Received(2).InterceptAsync(Arg.Any<Func<Task>>(), Arg.Any<string?>());
        _downloadServiceFactory.DidNotReceive().GetDownloadService(Arg.Any<DownloadClientConfig>());
        sentPreferences.ShouldBeEmpty();
        (await _dataContext.BlacklistSyncHistory.CountAsync()).ShouldBe(0);
    }

    #endregion

    #region ExecuteAsync - Path Not Configured Tests

    [Fact]
    public async Task ExecuteAsync_WhenPathNotConfigured_ThrowsValidationError()
    {
        await SetupBlacklistSyncConfig(enabled: true, blacklistPath: null);

        CustomValidationException exception = await Should.ThrowAsync<CustomValidationException>(
            () => _synchronizer.ExecuteAsync());

        exception.Message.ShouldBe("Blacklist sync path is not configured");
        _downloadServiceFactory.DidNotReceive().GetDownloadService(Arg.Any<DownloadClientConfig>());
    }

    [Fact]
    public async Task ExecuteAsync_WhenPathIsWhitespace_ThrowsValidationError()
    {
        await SetupBlacklistSyncConfig(enabled: true, blacklistPath: "   ");

        CustomValidationException exception = await Should.ThrowAsync<CustomValidationException>(
            () => _synchronizer.ExecuteAsync());

        exception.Message.ShouldBe("Blacklist sync path is not configured");
        _downloadServiceFactory.DidNotReceive().GetDownloadService(Arg.Any<DownloadClientConfig>());
    }

    [Fact]
    public async Task ExecuteAsync_WhenDisabledAndManualWithPathNotConfigured_ThrowsValidationError()
    {
        await SetupBlacklistSyncConfig(enabled: false, blacklistPath: null);

        ContextProvider.SetManualRun(true);
        try
        {
            CustomValidationException exception = await Should.ThrowAsync<CustomValidationException>(
                () => _synchronizer.ExecuteAsync());

            exception.Message.ShouldBe("Blacklist sync path is not configured");
            _downloadServiceFactory.DidNotReceive().GetDownloadService(Arg.Any<DownloadClientConfig>());
        }
        finally
        {
            ContextProvider.SetManualRun(false);
        }
    }

    #endregion

    #region ExecuteAsync - No Clients Tests

    [Fact]
    public async Task ExecuteAsync_WhenNoQBittorrentClients_LogsDebugAndReturns()
    {
        // Arrange
        await SetupBlacklistSyncConfig(enabled: true, blacklistPath: "https://example.com/blocklist.txt");
        SetupHttpResponse("pattern1\npattern2");

        // Don't add any download clients

        // Act
        await _synchronizer.ExecuteAsync();

        // Assert
        _logger.HasLogContaining(LogLevel.Debug, "No enabled qBittorrent clients").ShouldBeTrue();
    }

    [Fact]
    public async Task ExecuteAsync_WhenOnlyDelugeClients_LogsDebugAndReturns()
    {
        // Arrange
        await SetupBlacklistSyncConfig(enabled: true, blacklistPath: "https://example.com/blocklist.txt");
        SetupHttpResponse("pattern1\npattern2");

        // Add only a Deluge client
        await AddDownloadClient(DownloadClientTypeName.Deluge, enabled: true);

        // Act
        await _synchronizer.ExecuteAsync();

        // Assert
        _logger.HasLogContaining(LogLevel.Debug, "No enabled qBittorrent clients").ShouldBeTrue();
    }

    [Fact]
    public async Task ExecuteAsync_WhenDisabledQBittorrentClient_DoesNotProcess()
    {
        // Arrange
        await SetupBlacklistSyncConfig(enabled: true, blacklistPath: "https://example.com/blocklist.txt");
        SetupHttpResponse("pattern1\npattern2");

        // Add a disabled qBittorrent client
        await AddDownloadClient(DownloadClientTypeName.qBittorrent, enabled: false);

        // Act
        await _synchronizer.ExecuteAsync();

        // Assert
        _logger.HasLogContaining(LogLevel.Debug, "No enabled qBittorrent clients").ShouldBeTrue();
    }

    #endregion

    #region ExecuteAsync - Already Synced Tests

    [Fact]
    public async Task ExecuteAsync_WhenClientAlreadySynced_SkipsClient()
    {
        // Arrange
        var patterns = "pattern1\npattern2";
        await SetupBlacklistSyncConfig(enabled: true, blacklistPath: "https://example.com/blocklist.txt");
        SetupHttpResponse(patterns);

        var clientId = await AddDownloadClient(DownloadClientTypeName.qBittorrent, enabled: true);

        // Calculate the expected hash (same as ComputeHash in BlacklistSynchronizer)
        var cleanPatterns = string.Join('\n', patterns.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Where(p => !string.IsNullOrWhiteSpace(p)));
        var hash = ComputeHash(cleanPatterns);

        // Add sync history for this client with the same hash
        _dataContext.BlacklistSyncHistory.Add(new BlacklistSyncHistory
        {
            Hash = hash,
            DownloadClientId = clientId
        });
        await _dataContext.SaveChangesAsync();

        // Act
        await _synchronizer.ExecuteAsync();

        // Assert
        _downloadServiceFactory.DidNotReceive().GetDownloadService(Arg.Any<DownloadClientConfig>());

        _logger.HasLogContaining(LogLevel.Debug, "already synced").ShouldBeTrue();
    }

    #endregion

    #region ExecuteAsync - Dry Run Tests

    [Fact]
    public async Task ExecuteAsync_UsesDryRunInterceptor()
    {
        // Arrange
        await SetupBlacklistSyncConfig(enabled: true, blacklistPath: "https://example.com/blocklist.txt");
        SetupHttpResponse("pattern1\npattern2");

        // Act
        await _synchronizer.ExecuteAsync();

        await _dryRunInterceptor.Received()
            .InterceptAsync(Arg.Any<Func<Task>>(), Arg.Any<string?>());
    }

    #endregion

    #region Cancellation Tests

    private async Task<List<DownloadClientConfig>> SetupTwoQBittorrentClientsAsync()
    {
        await SetupBlacklistSyncConfig(enabled: true, blacklistPath: "https://example.com/blocklist.txt");
        SetupHttpResponse("pattern1\npattern2");
        await AddDownloadClient(DownloadClientTypeName.qBittorrent, enabled: true);
        await AddDownloadClient(DownloadClientTypeName.qBittorrent, enabled: true);

        return await _dataContext.DownloadClients
            .AsNoTracking()
            .Where(c => c.TypeName == DownloadClientTypeName.qBittorrent && c.Enabled)
            .ToListAsync();
    }

    private QBitService CreateQBitService(DownloadClientConfig config, IQBittorrentClientWrapper wrapper)
    {
        IDynamicHttpClientProvider provider = Substitute.For<IDynamicHttpClientProvider>();
        provider.CreateClient(Arg.Any<DownloadClientConfig>()).Returns(new HttpClient());

        return new QBitService(
            Substitute.For<ILogger<QBitService>>(),
            _dryRunInterceptor,
            provider,
            config,
            wrapper);
    }

    [Fact]
    public async Task ExecuteAsync_CancelledDuringRemoteRead_ThrowsWithoutRecordingHistory()
    {
        TaskCompletionSource requestReceived = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _httpMessageHandler.SetupResponse(async (_, cancellationToken) =>
        {
            requestReceived.TrySetResult();
            await Task.Delay(Timeout.Infinite, cancellationToken);
            throw new InvalidOperationException("the handler should only complete by cancellation");
        });
        await SetupBlacklistSyncConfig(enabled: true, blacklistPath: "https://example.com/blocklist.txt");
        await AddDownloadClient(DownloadClientTypeName.qBittorrent, enabled: true);

        using CancellationTokenSource cts = new();
        Task execute = _synchronizer.ExecuteAsync(cts.Token);
        await requestReceived.Task.WaitAsync(TimeSpan.FromSeconds(30));
        cts.Cancel();

        await Should.ThrowAsync<OperationCanceledException>(() => execute.WaitAsync(TimeSpan.FromSeconds(30)));
        (await _dataContext.BlacklistSyncHistory.CountAsync()).ShouldBe(0);
    }

    [Fact]
    public async Task ExecuteAsync_CancelledDuringLogin_ThrowsWithoutUpdatingTheClient()
    {
        await SetupBlacklistSyncConfig(enabled: true, blacklistPath: "https://example.com/blocklist.txt");
        SetupHttpResponse("pattern1");
        await AddDownloadClient(DownloadClientTypeName.qBittorrent, enabled: true);
        DownloadClientConfig config = await _dataContext.DownloadClients.AsNoTracking().SingleAsync();

        TaskCompletionSource loginStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource pendingLogin = new();
        IQBittorrentClientWrapper wrapper = Substitute.For<IQBittorrentClientWrapper>();
        wrapper.LoginAsync(Arg.Any<string>(), Arg.Any<string>())
            .Returns(_ =>
            {
                loginStarted.TrySetResult();
                return pendingLogin.Task;
            });
        QBitService service = CreateQBitService(config with { Username = "admin", Password = "admin" }, wrapper);
        _downloadServiceFactory.GetDownloadService(Arg.Any<DownloadClientConfig>()).Returns(service);

        using CancellationTokenSource cts = new();
        Task execute = _synchronizer.ExecuteAsync(cts.Token);
        await loginStarted.Task.WaitAsync(TimeSpan.FromSeconds(30));
        cts.Cancel();

        await Should.ThrowAsync<OperationCanceledException>(() => execute.WaitAsync(TimeSpan.FromSeconds(30)));
        await wrapper.DidNotReceive().SetPreferencesAsync(Arg.Any<Preferences>());
        (await _dataContext.BlacklistSyncHistory.CountAsync()).ShouldBe(0);
    }

    [Fact]
    public async Task ExecuteAsync_CancelledDuringFirstClient_CompletesFirstAndSkipsSecond()
    {
        List<DownloadClientConfig> clients = await SetupTwoQBittorrentClientsAsync();
        using CancellationTokenSource cts = new();
        List<Guid> updated = [];

        foreach (DownloadClientConfig config in clients)
        {
            IQBittorrentClientWrapper wrapper = Substitute.For<IQBittorrentClientWrapper>();
            wrapper.SetPreferencesAsync(Arg.Any<Preferences>())
                .Returns(_ =>
                {
                    updated.Add(config.Id);
                    if (updated.Count == 1)
                    {
                        cts.Cancel();
                    }

                    return Task.CompletedTask;
                });
            QBitService service = CreateQBitService(config, wrapper);
            _downloadServiceFactory.GetDownloadService(Arg.Is<DownloadClientConfig>(c => c.Id == config.Id))
                .Returns(service);
        }

        await Should.ThrowAsync<OperationCanceledException>(() => _synchronizer.ExecuteAsync(cts.Token));

        updated.Count.ShouldBe(1);
        (await _dataContext.BlacklistSyncHistory.CountAsync()).ShouldBe(1);
    }

    [Fact]
    public async Task ExecuteAsync_TimeoutOnFirstClient_StillProcessesSecond()
    {
        List<DownloadClientConfig> clients = await SetupTwoQBittorrentClientsAsync();
        int calls = 0;

        foreach (DownloadClientConfig config in clients)
        {
            IQBittorrentClientWrapper wrapper = Substitute.For<IQBittorrentClientWrapper>();
            wrapper.SetPreferencesAsync(Arg.Any<Preferences>())
                .Returns(_ =>
                {
                    if (Interlocked.Increment(ref calls) == 1)
                    {
                        return Task.FromException(new TaskCanceledException("http timeout"));
                    }

                    return Task.CompletedTask;
                });
            QBitService service = CreateQBitService(config, wrapper);
            _downloadServiceFactory.GetDownloadService(Arg.Is<DownloadClientConfig>(c => c.Id == config.Id))
                .Returns(service);
        }

        await _synchronizer.ExecuteAsync();

        calls.ShouldBe(2);
        (await _dataContext.BlacklistSyncHistory.CountAsync()).ShouldBe(1);
    }

    #endregion

    #region ExecuteAsync - Wildcard-Only Patterns Tests

    [Fact]
    public async Task ExecuteAsync_SkipsWildcardOnlyPatternsBeforeHashingAndSyncing()
    {
        // Arrange
        await SetupBlacklistSyncConfig(enabled: true, blacklistPath: "https://example.com/blacklist.txt");
        SetupHttpResponse("*\n**\n * \nregex:\\.exe$\n*.exe\npattern\n");
        SetupQBitService(out IQBittorrentClientWrapper clientWrapper);
        List<Preferences> sentPreferences = [];
        clientWrapper.SetPreferencesAsync(Arg.Do<Preferences>(preferences => sentPreferences.Add(preferences)))
            .Returns(Task.CompletedTask);

        // Act
        await _synchronizer.ExecuteAsync();

        // Assert
        string expected = "regex:\\.exe$\n*.exe\npattern";
        Preferences preferences = sentPreferences.ShouldHaveSingleItem();
        preferences.AdditionalData["excluded_file_names"]!.ToString().ShouldBe(expected);

        BlacklistSyncHistory history = (await _dataContext.BlacklistSyncHistory.ToListAsync()).ShouldHaveSingleItem();
        history.Hash.ShouldBe(ComputeHash(expected));
        _logger.HasLogContaining(LogLevel.Warning, "invalid pattern", 3).ShouldBeTrue();
    }

    [Fact]
    public async Task ExecuteAsync_AllWildcardOnlyPatterns_SyncsAnEmptyListLikeAnEmptyFile()
    {
        // Arrange
        await SetupBlacklistSyncConfig(enabled: true, blacklistPath: "https://example.com/blacklist.txt");
        SetupHttpResponse("*\n**\n * \n");
        SetupQBitService(out IQBittorrentClientWrapper clientWrapper);
        List<string?> sentValues = [];
        clientWrapper.SetPreferencesAsync(Arg.Do<Preferences>(preferences =>
        {
            sentValues.Add(preferences.AdditionalData["excluded_file_names"]?.ToString());
        })).Returns(Task.CompletedTask);

        // Act
        await _synchronizer.ExecuteAsync();

        // Assert
        sentValues.ShouldHaveSingleItem().ShouldBe(string.Empty);
        BlacklistSyncHistory history = (await _dataContext.BlacklistSyncHistory.ToListAsync()).ShouldHaveSingleItem();
        history.Hash.ShouldBe(ComputeHash(string.Empty));
        _logger.HasLogContaining(LogLevel.Warning, "invalid pattern", 3).ShouldBeTrue();
    }

    #endregion

    #region Helper Methods

    private QBitService SetupQBitService(out IQBittorrentClientWrapper clientWrapper)
    {
        clientWrapper = Substitute.For<IQBittorrentClientWrapper>();

        DownloadClientConfig clientConfig = new()
        {
            Id = Guid.NewGuid(),
            Name = "Test qBittorrent Client",
            TypeName = DownloadClientTypeName.qBittorrent,
            Type = DownloadClientType.Torrent,
            Host = new Uri("http://test.example.com"),
            Enabled = true
        };

        _dataContext.DownloadClients.Add(clientConfig);
        _dataContext.SaveChanges();

        IDynamicHttpClientProvider httpClientProvider = Substitute.For<IDynamicHttpClientProvider>();
        httpClientProvider.CreateClient(Arg.Any<DownloadClientConfig>()).Returns(new HttpClient());

        QBitService qBitService = new(
            Substitute.For<ILogger<QBitService>>(),
            _dryRunInterceptor,
            httpClientProvider,
            clientConfig,
            clientWrapper);

        _downloadServiceFactory.GetDownloadService(Arg.Any<DownloadClientConfig>()).Returns(qBitService);
        return qBitService;
    }

    private async Task SetupBlacklistSyncConfig(bool enabled, string? blacklistPath = null)
    {
        var config = new BlacklistSyncConfig
        {
            Enabled = enabled,
            BlacklistPath = blacklistPath
        };

        _dataContext.BlacklistSyncConfigs.Add(config);
        await _dataContext.SaveChangesAsync();
    }

    private async Task<Guid> AddDownloadClient(DownloadClientTypeName typeName, bool enabled)
    {
        var client = new DownloadClientConfig
        {
            Id = Guid.NewGuid(),
            Name = $"Test {typeName} Client",
            TypeName = typeName,
            Type = DownloadClientType.Torrent,
            Host = new Uri("http://test.example.com"),
            Enabled = enabled
        };

        _dataContext.DownloadClients.Add(client);
        await _dataContext.SaveChangesAsync();

        return client.Id;
    }

    private void SetupHttpResponse(string content)
    {
        _httpMessageHandler.SetupResponse((req, ct) => Task.FromResult(new HttpResponseMessage
        {
            StatusCode = HttpStatusCode.OK,
            Content = new StringContent(content)
        }));
    }

    private static string ComputeHash(string content)
    {
        using var sha = System.Security.Cryptography.SHA256.Create();
        byte[] bytes = System.Text.Encoding.UTF8.GetBytes(content);
        byte[] hash = sha.ComputeHash(bytes);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    #endregion
}

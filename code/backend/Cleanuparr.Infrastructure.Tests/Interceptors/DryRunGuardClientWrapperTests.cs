using System.Net;
using System.Reflection;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Domain.Exceptions;
using Cleanuparr.Infrastructure.Features.Context;
using Cleanuparr.Infrastructure.Features.DownloadClient.Amule;
using Cleanuparr.Infrastructure.Features.DownloadClient.Deluge;
using Cleanuparr.Infrastructure.Features.DownloadClient.QBittorrent;
using Cleanuparr.Infrastructure.Features.DownloadClient.RTorrent;
using Cleanuparr.Infrastructure.Features.DownloadClient.Sabnzbd;
using Cleanuparr.Infrastructure.Features.DownloadClient.Transmission;
using Cleanuparr.Infrastructure.Features.DownloadClient.UTorrent;
using Cleanuparr.Persistence.Models.Configuration;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using NSubstitute;
using QBittorrent.Client;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Interceptors;

public sealed class DryRunGuardClientWrapperTests
{
    private const string Hash = "0123456789abcdef0123456789abcdef01234567";

    [Fact]
    public void WritesWithPinnedDryRun_ThrowBeforeSendingARequest()
    {
        RecordingHandler handler = new();
        (Type Interface, object Wrapper, HashSet<string> Reads)[] cases = CreateCases(handler);

        List<Type> interfaceTypes = typeof(IAmuleClientWrapper).Assembly
            .GetTypes()
            .Where(type => type.IsInterface && type.Name.StartsWith('I') && type.Name.EndsWith("ClientWrapper", StringComparison.Ordinal))
            .OrderBy(type => type.Name)
            .ToList();

        try
        {
            ContextProvider.SetDryRun(true);

            foreach (Type interfaceType in interfaceTypes)
            {
                cases.Any(item => item.Interface == interfaceType)
                    .ShouldBeTrue($"{interfaceType.Name} has no write classification");
            }

            foreach ((Type interfaceType, object wrapper, HashSet<string> reads) in cases)
            {
                MethodInfo[] methods = interfaceType
                    .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly);
                HashSet<string> declared = methods.Select(method => method.Name).ToHashSet();

                foreach (string read in reads)
                {
                    declared.ShouldContain(
                        read,
                        $"{interfaceType.Name} lists {read} as a read but the method no longer exists");
                }

                foreach (MethodInfo method in methods)
                {
                    if (reads.Contains(method.Name))
                    {
                        continue;
                    }

                    object?[] arguments = method.GetParameters().Select(CreateArgument).ToArray();

                    TargetInvocationException exception = Should.Throw<TargetInvocationException>(() =>
                    {
                        method.Invoke(wrapper, arguments);
                    });

                    exception.InnerException.ShouldBeOfType<DryRunViolationException>();
                }
            }

            handler.RequestCount.ShouldBe(0);
        }
        finally
        {
            ContextProvider.SetDryRun(false);
        }
    }

    [Fact]
    public async Task WritesInLiveRun_SendARequest()
    {
        RecordingHandler handler = new() { AnswerSetupRequests = true };
        ContextProvider.SetDryRun(false);

        foreach ((Type interfaceType, object wrapper, HashSet<string> reads) in CreateCases(handler))
        {
            MethodInfo[] writes = interfaceType
                .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                .Where(method => !reads.Contains(method.Name))
                .ToArray();

            foreach (MethodInfo method in writes)
            {
                int requestsBefore = handler.RequestCount;
                object?[] arguments = method.GetParameters().Select(CreateArgument).ToArray();

                await Record.ExceptionAsync(() => (Task)method.Invoke(wrapper, arguments)!);

                handler.RequestCount.ShouldBeGreaterThan(
                    requestsBefore,
                    $"{interfaceType.Name}.{method.Name} sent no request in a live run");
            }
        }
    }

    private static (Type Interface, object Wrapper, HashSet<string> Reads)[] CreateCases(RecordingHandler handler)
    {
        HttpClient httpClient = new(handler);
        DownloadClientConfig config = new()
        {
            Name = "test",
            TypeName = DownloadClientTypeName.qBittorrent,
            Type = DownloadClientType.Torrent,
            Host = new Uri("http://localhost:8090"),
            Username = "admin",
            Password = "admin",
        };

        UTorrentHttpService httpService = new(
            httpClient,
            config,
            Substitute.For<ILogger<UTorrentHttpService>>());
        UTorrentAuthenticator authenticator = new(
            new MemoryCache(new MemoryCacheOptions()),
            httpService,
            config,
            Substitute.For<ILogger<UTorrentAuthenticator>>(),
            TimeProvider.System);
        UTorrentClient utorrentClient = new(
            config,
            authenticator,
            httpService,
            new UTorrentResponseParser(Substitute.For<ILogger<UTorrentResponseParser>>()),
            Substitute.For<ILogger<UTorrentClient>>());

        return
        [
            (typeof(IAmuleClientWrapper), new AmuleClientWrapper(new AmuleClient(config, httpClient)), new HashSet<string>
            {
                "GetHealthAsync", "GetVersionAsync", "LoginAsync", "GetDownloadsAsync", "GetSharedAsync",
                "GetSharedFileAsync", "GetPreferencesAsync", "GetCategoriesAsync",
            }),
            (typeof(IDelugeClientWrapper), new DelugeClientWrapper(new DelugeClient(config, httpClient)), new HashSet<string>
            {
                "LoginAsync", "IsConnected", "Connect", "GetTorrentStatus", "GetTorrentFiles",
                "GetStatusForAllTorrents", "GetLabels",
            }),
            (typeof(IQBittorrentClientWrapper), new QBittorrentClientWrapper(new QBittorrentClient(httpClient, config.Url)), new HashSet<string>
            {
                "LoginAsync", "GetApiVersionAsync", "GetTorrentListAsync", "GetTorrentPropertiesAsync",
                "GetTorrentContentsAsync", "GetTorrentTrackersAsync", "GetCategoriesAsync",
                "GetAlternativeSpeedLimitsEnabledAsync",
            }),
            (typeof(IRTorrentClientWrapper), new RTorrentClientWrapper(new RTorrentClient(config, httpClient)), new HashSet<string>
            {
                "GetVersionAsync", "GetAllTorrentsAsync", "GetTorrentAsync", "GetTorrentFilesAsync",
                "GetTrackersAsync", "GetLabelAsync",
            }),
            (typeof(ISabnzbdClientWrapper), new SabnzbdClientWrapper(new SabnzbdClient(config, httpClient)), new HashSet<string>
            {
                "ValidateApiKeyAsync", "GetQueueAsync", "GetHistoryAsync", "GetDownloadDirAsync", "GetCompleteDirAsync",
            }),
            (typeof(ITransmissionClientWrapper), new TransmissionClientWrapper(
                new Transmission.API.RPC.Client(httpClient, "http://localhost:9091/transmission/rpc")), new HashSet<string>
            {
                "GetSessionInformationAsync", "TorrentGetAsync",
            }),
            (typeof(IUTorrentClientWrapper), new UTorrentClientWrapper(utorrentClient), new HashSet<string>
            {
                "LoginAsync", "TestConnectionAsync", "GetTorrentsAsync", "GetTorrentFilesAsync",
                "GetTorrentPropertiesAsync", "GetLabelsAsync",
            }),
        ];
    }

    private static object? CreateArgument(ParameterInfo parameter)
    {
        Type type = parameter.ParameterType;

        if (type == typeof(string))
        {
            return Hash;
        }

        if (typeof(IEnumerable<string>).IsAssignableFrom(type))
        {
            return new List<string> { Hash };
        }

        if (type == typeof(List<int>))
        {
            return new List<int> { 1 };
        }

        if (type == typeof(long[]))
        {
            return new long[] { 1 };
        }

        if (type.IsValueType)
        {
            return Activator.CreateInstance(type);
        }

        if (type.GetConstructor(Type.EmptyTypes) is not null)
        {
            return Activator.CreateInstance(type);
        }

        return null;
    }

    private sealed class RecordingHandler : HttpMessageHandler
    {
        public bool AnswerSetupRequests { get; init; }

        public int RequestCount { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            if (AnswerSetupRequests && CreateSetupResponse(request.RequestUri!.AbsolutePath) is { } response)
            {
                return Task.FromResult(response);
            }

            RequestCount++;
            throw new InvalidOperationException("a request was sent");
        }

        private static HttpResponseMessage? CreateSetupResponse(string path)
        {
            // The qBittorrent library asks the old API first, and a 404 sends it to the current one.
            if (path.EndsWith("/version/api", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            }

            if (path.EndsWith("/app/webapiVersion", StringComparison.Ordinal))
            {
                return new HttpResponseMessage { Content = new StringContent("2.11.4") };
            }

            if (path.EndsWith("/auth/login", StringComparison.Ordinal))
            {
                return new HttpResponseMessage { Content = new StringContent("""{"token":"token","role":"admin"}""") };
            }

            if (path.EndsWith("/gui/token.html", StringComparison.Ordinal))
            {
                HttpResponseMessage response = new() { Content = new StringContent("<div id='token'>token</div>") };
                response.Headers.Add("Set-Cookie", "GUID=guid; path=/");
                return response;
            }

            return null;
        }
    }
}

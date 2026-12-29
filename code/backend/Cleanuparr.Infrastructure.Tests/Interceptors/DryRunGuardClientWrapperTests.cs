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
    [Fact]
    public void WritesWithPinnedDryRun_ThrowBeforeSendingARequest()
    {
        RecordingHandler handler = new();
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

        (Type Interface, object Wrapper, HashSet<string> Reads)[] cases =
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

    private static object? CreateArgument(ParameterInfo parameter)
    {
        Type type = parameter.ParameterType;

        if (type == typeof(string))
        {
            return string.Empty;
        }

        if (type.IsArray)
        {
            return Array.CreateInstance(type.GetElementType()!, 0);
        }

        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(List<>))
        {
            return Activator.CreateInstance(type);
        }

        if (typeof(IEnumerable<string>).IsAssignableFrom(type))
        {
            return Array.Empty<string>();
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
        public int RequestCount { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            RequestCount++;
            throw new InvalidOperationException("a request was sent during a dry run");
        }
    }
}

using System.Net;
using System.Reflection;
using System.Text;
using Cleanuparr.Domain.Entities.Arr;
using Cleanuparr.Domain.Entities.Arr.ManualImport;
using Cleanuparr.Domain.Entities.Arr.Queue;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Domain.Exceptions;
using Cleanuparr.Infrastructure.Features.Arr;
using Cleanuparr.Infrastructure.Features.Context;
using Cleanuparr.Infrastructure.Features.ItemStriker;
using Cleanuparr.Infrastructure.Tests.TestHelpers;
using Cleanuparr.Persistence.Models.Configuration.Arr;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.Arr;

public sealed class DryRunGuardArrClientTests
{
    public static TheoryData<Type> ArrClientTypes =>
    [
        typeof(ChaptarrClient),
        typeof(LidarrClient),
        typeof(RadarrClient),
        typeof(ReadarrClient),
        typeof(SonarrClient),
        typeof(SportarrClient),
        typeof(WhisparrV2Client),
        typeof(WhisparrV3Client),
    ];

    [Theory]
    [MemberData(nameof(ArrClientTypes))]
    public async Task WritesWithPinnedDryRun_ThrowAndSendNoWrite(Type clientType)
    {
        FakeHttpMessageHandler handler = new();
        handler.SetupResponse((request, _) =>
        {
            if (request.Method != HttpMethod.Get)
            {
                throw new InvalidOperationException($"write request sent: {request.Method} {request.RequestUri}");
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("null", Encoding.UTF8, "application/json"),
            });
        });

        try
        {
            ContextProvider.SetDryRun(true);

            ArrClient client = CreateClient(clientType, new HttpClient(handler));
            ArrInstance instance = new()
            {
                Name = "test",
                Url = new Uri("http://localhost:8989/"),
                ApiKey = "api-key",
            };
            SearchItem searchItem = client is SonarrClientBase
                ? new SeriesSearchItem { Id = 1, SeriesId = 1, SearchType = SeriesSearchType.Episode }
                : new SearchItem { Id = 1 };

            await Should.ThrowAsync<DryRunViolationException>(() =>
                client.DeleteQueueItemAsync(
                    instance,
                    new QueueRecord { Id = 1, Title = "item" },
                    removeFromClient: true,
                    changeCategory: false,
                    DeleteReason.Stalled));
            await Should.ThrowAsync<DryRunViolationException>(() =>
                client.SearchItemsAsync(instance, new HashSet<SearchItem> { searchItem }));
            await Should.ThrowAsync<DryRunViolationException>(() =>
                client.ForceImportAsync(instance, [new ManualImportFile { Path = "/downloads/file.mkv" }]));

            handler.CapturedRequests.Where(request => request.Method != HttpMethod.Get).ShouldBeEmpty();
        }
        finally
        {
            ContextProvider.SetDryRun(false);
        }
    }

    private static ArrClient CreateClient(Type clientType, HttpClient httpClient)
    {
        IHttpClientFactory httpClientFactory = Substitute.For<IHttpClientFactory>();
        httpClientFactory.CreateClient(Arg.Any<string>()).Returns(httpClient);

        object logger = Activator.CreateInstance(typeof(NullLogger<>).MakeGenericType(clientType))!;
        ConstructorInfo constructor = clientType.GetConstructors().Single();

        return (ArrClient)constructor.Invoke(
        [
            logger,
            httpClientFactory,
            Substitute.For<IStriker>(),
            new PassThroughDryRunInterceptor(),
        ]);
    }
}

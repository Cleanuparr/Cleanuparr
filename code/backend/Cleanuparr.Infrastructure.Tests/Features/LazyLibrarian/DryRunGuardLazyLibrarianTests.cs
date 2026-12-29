using Cleanuparr.Domain.Entities.LazyLibrarian;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Domain.Exceptions;
using Cleanuparr.Infrastructure.Features.Context;
using Cleanuparr.Infrastructure.Features.LazyLibrarian;
using Cleanuparr.Infrastructure.Tests.TestHelpers;
using Cleanuparr.Persistence.Models.Configuration.Arr;
using Microsoft.Extensions.Logging;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.LazyLibrarian;

public sealed class DryRunGuardLazyLibrarianTests
{
    [Theory]
    [InlineData("Reset")]
    [InlineData("Search")]
    public async Task CommandsWithPinnedDryRun_ThrowAndSendNothing(string operation)
    {
        FakeHttpMessageHandler handler = new();
        handler.SetupThrow(new InvalidOperationException("a request was sent during a dry run"));
        IHttpClientFactory httpClientFactory = Substitute.For<IHttpClientFactory>();
        httpClientFactory.CreateClient(Arg.Any<string>()).Returns(new HttpClient(handler));

        LazyLibrarianService service = new(
            Substitute.For<ILogger<LazyLibrarianService>>(),
            httpClientFactory,
            new PassThroughDryRunInterceptor());
        ArrInstance instance = new()
        {
            Name = "lazy",
            Url = new Uri("http://localhost:5299/"),
            ApiKey = "api-key",
        };
        LazyLibrarianQueueItem item = new()
        {
            DownloadId = "abc",
            Title = "title",
            Books = [new LazyLibrarianBookRef { BookId = "1", Library = BookLibrary.EBook }],
            Source = LazyLibrarianSource.QBittorrent,
            Origin = LazyLibrarianOrigin.New,
        };

        try
        {
            ContextProvider.SetDryRun(true);

            if (operation == "Reset")
            {
                await Should.ThrowAsync<DryRunViolationException>(() => service.ResetItemAsync(instance, item));
            }
            else
            {
                await Should.ThrowAsync<DryRunViolationException>(() => service.TriggerSearchAsync(instance, item));
            }

            handler.CapturedRequests.ShouldBeEmpty();
        }
        finally
        {
            ContextProvider.SetDryRun(false);
        }
    }
}

using System.Text.Json;
using Cleanuparr.Api.Features.Notifications.Contracts.Requests;
using Cleanuparr.Api.Features.Notifications.Contracts.Responses;
using Cleanuparr.Api.Features.Notifications.Controllers;
using Cleanuparr.Api.Features.Notifications.Descriptors;
using Cleanuparr.Api.Json;
using Cleanuparr.Api.Tests.TestHelpers;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Domain.Exceptions;
using Cleanuparr.Infrastructure.Features.Notifications;
using Cleanuparr.Infrastructure.Features.Notifications.Apprise;
using Cleanuparr.Infrastructure.Features.Notifications.Models;
using Cleanuparr.Persistence;
using Cleanuparr.Persistence.Models.Configuration.Notification;
using Cleanuparr.Shared.Helpers;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Shouldly;
using Xunit;

namespace Cleanuparr.Api.Tests.Features.Notifications;

public class NotificationProvidersControllerTests : IDisposable
{
    private readonly DataContext _dataContext;
    private readonly NotificationProvidersController _controller;
    private readonly JsonSerializerOptions _jsonOptions;
    private readonly INotificationProviderFactory _providerFactory;
    private readonly INotificationProvider _provider = Substitute.For<INotificationProvider>();
    private readonly IAppriseCliDetector _appriseCliDetector;

    public NotificationProvidersControllerTests()
    {
        _dataContext = ConfigControllerTestDataFactory.CreateDataContext();

        _jsonOptions = new JsonSerializerOptions();
        CleanuparrJsonConfiguration.ConfigureApiInbound(_jsonOptions);

        INotificationConfigurationService configurationService =
            Substitute.For<INotificationConfigurationService>();

        _providerFactory = Substitute.For<INotificationProviderFactory>();
        _providerFactory.CreateProvider(Arg.Any<Infrastructure.Features.Notifications.Models.NotificationProviderDto>())
            .Returns(_provider);

        _appriseCliDetector = Substitute.For<IAppriseCliDetector>();

        NotificationService notificationService = new(
            Substitute.For<ILogger<NotificationService>>(),
            configurationService,
            _providerFactory,
            TimeProvider.System);

        _controller = new NotificationProvidersController(
            Substitute.For<ILogger<NotificationProvidersController>>(),
            _dataContext,
            configurationService,
            notificationService,
            _appriseCliDetector,
            TimeProvider.System,
            new NotificationProviderDescriptorRegistry(),
            _jsonOptions);

        ConfigControllerTestDataFactory.ConfigureProblemDetails(_controller);
    }

    public void Dispose()
    {
        _dataContext.Dispose();
        GC.SuppressFinalize(this);
    }

    private async Task ShouldBeStampedNow(Guid id)
    {
        NotificationConfig stored = await _dataContext.NotificationConfigs
            .AsNoTracking()
            .FirstAsync(c => c.Id == id);

        stored.UpdatedAt.ShouldBe(DateTimeOffset.UtcNow, TimeSpan.FromSeconds(5));
    }

    private JsonElement ToJson<T>(T request) where T : notnull =>
        JsonSerializer.SerializeToElement(request, _jsonOptions);

    private static NotificationProviderResponse Created(IActionResult result) =>
        result.ShouldBeOfType<CreatedAtActionResult>().Value.ShouldBeOfType<NotificationProviderResponse>();

    private static NotificationProviderResponse Updated(IActionResult result) =>
        result.ShouldBeOfType<OkObjectResult>().Value.ShouldBeOfType<NotificationProviderResponse>();

    private static ProblemDetails Problem(IActionResult result) =>
        result.ShouldBeOfType<ObjectResult>().Value.ShouldBeOfType<ProblemDetails>();

    private async Task AssertTestNotificationSentAsync()
    {
        await _provider.Received(1).SendNotificationAsync(Arg.Is<NotificationContext>(context =>
            context.EventType == NotificationEventType.Test &&
            context.Title == "Test Notification from Cleanuparr"));
    }

    #region Notifiarr

    [Fact]
    public async Task CreateNotifiarrProvider_PersistsTheDownloadStoppedEvent()
    {
        CreateNotifiarrProviderRequest request = new()
        {
            Name = "Notifiarr",
            ApiKey = "0123456789abcdef",
            ChannelId = "123456789",
            OnDownloadStopped = true,
        };

        NotificationProviderResponse provider = Created(
            await _controller.CreateProvider(NotificationProviderType.Notifiarr, ToJson(request)));

        provider.Type.ShouldBe(NotificationProviderType.Notifiarr);
        provider.Events.OnDownloadStopped.ShouldBeTrue();
    }

    [Fact]
    public async Task UpdateNotifiarrProvider_ChangesTheDownloadStoppedEvent()
    {
        Guid id = Created(await _controller.CreateProvider(NotificationProviderType.Notifiarr, ToJson(new CreateNotifiarrProviderRequest
        {
            Name = "Notifiarr",
            ApiKey = "0123456789abcdef",
            ChannelId = "123456789",
            OnDownloadStopped = false,
        }))).Id;

        NotificationProviderResponse provider = Updated(await _controller.UpdateProvider(NotificationProviderType.Notifiarr, id,
            ToJson(new UpdateNotifiarrProviderRequest
            {
                Name = "Notifiarr",
                ApiKey = "0123456789abcdef",
                ChannelId = "123456789",
                OnDownloadStopped = true,
            })));

        provider.Events.OnDownloadStopped.ShouldBeTrue();
        await ShouldBeStampedNow(provider.Id);
    }

    [Fact]
    public async Task CreateAndUpdateNotifiarrProvider_RoundTripTheSystemHealthEvents()
    {
        NotificationProviderResponse created = Created(await _controller.CreateProvider(NotificationProviderType.Notifiarr, ToJson(new CreateNotifiarrProviderRequest
        {
            Name = "Notifiarr",
            ApiKey = "0123456789abcdef",
            ChannelId = "123456789",
            OnArrUnreachable = true,
            OnDownloadClientUnreachable = true,
            OnUpdateAvailable = false,
            OnAppUpdated = false,
        })));

        created.Events.OnArrUnreachable.ShouldBeTrue();
        created.Events.OnDownloadClientUnreachable.ShouldBeTrue();
        created.Events.OnUpdateAvailable.ShouldBeFalse();
        created.Events.OnAppUpdated.ShouldBeFalse();

        NotificationProviderResponse updated = Updated(await _controller.UpdateProvider(NotificationProviderType.Notifiarr, created.Id,
            ToJson(new UpdateNotifiarrProviderRequest
            {
                Name = "Notifiarr",
                ApiKey = "0123456789abcdef",
                ChannelId = "123456789",
                OnArrUnreachable = false,
                OnDownloadClientUnreachable = false,
                OnUpdateAvailable = true,
                OnAppUpdated = true,
            })));

        updated.Events.OnArrUnreachable.ShouldBeFalse();
        updated.Events.OnDownloadClientUnreachable.ShouldBeFalse();
        updated.Events.OnUpdateAvailable.ShouldBeTrue();
        updated.Events.OnAppUpdated.ShouldBeTrue();
    }

    [Fact]
    public async Task CreateNotifiarrProvider_WithPlaceholderApiKey_ReturnsTheFieldSpecificMessage()
    {
        IActionResult result = await _controller.CreateProvider(NotificationProviderType.Notifiarr, ToJson(new CreateNotifiarrProviderRequest
        {
            Name = "Notifiarr",
            ApiKey = "••••••••",
            ChannelId = "123456789",
        }));

        Problem(result).Detail.ShouldBe("API key cannot be a placeholder value");
    }

    [Fact]
    public async Task UpdateNotifiarrProvider_WithPlaceholderApiKey_PreservesTheExistingKey()
    {
        Guid id = Created(await _controller.CreateProvider(NotificationProviderType.Notifiarr, ToJson(new CreateNotifiarrProviderRequest
        {
            Name = "Notifiarr",
            ApiKey = "0123456789abcdef",
            ChannelId = "123456789",
        }))).Id;

        await _controller.UpdateProvider(NotificationProviderType.Notifiarr, id, ToJson(new UpdateNotifiarrProviderRequest
        {
            Name = "Notifiarr",
            ApiKey = "••••••••",
            ChannelId = "987654321",
        }));

        NotifiarrConfig stored = (await _dataContext.NotificationConfigs
            .AsNoTracking()
            .Include(p => p.NotifiarrConfiguration)
            .FirstAsync(p => p.Id == id)).NotifiarrConfiguration!;

        stored.ApiKey.ShouldBe("0123456789abcdef");
        stored.ChannelId.ShouldBe("987654321");
    }

    [Fact]
    public async Task TestNotifiarrProvider_WithPlaceholderApiKeyAndNoProviderId_ReturnsTheFieldSpecificMessage()
    {
        IActionResult result = await _controller.TestProvider(NotificationProviderType.Notifiarr, ToJson(new TestNotifiarrProviderRequest
        {
            ApiKey = "••••••••",
            ChannelId = "123456789",
        }));

        Problem(result).Detail.ShouldBe("API key cannot be a placeholder value");
    }

    [Fact]
    public async Task TestNotifiarrProvider_WithRealValues_SendsSuccessfully()
    {
        IActionResult result = await _controller.TestProvider(NotificationProviderType.Notifiarr, ToJson(new TestNotifiarrProviderRequest
        {
            ApiKey = "0123456789abcdef",
            ChannelId = "123456789",
        }));

        result.ShouldBeOfType<OkObjectResult>();
        await AssertTestNotificationSentAsync();
    }

    [Fact]
    public async Task CreateNotifiarrProvider_PersistsIncludeImagesFalse()
    {
        NotificationProviderResponse provider = Created(await _controller.CreateProvider(NotificationProviderType.Notifiarr, ToJson(new CreateNotifiarrProviderRequest
        {
            Name = "Notifiarr",
            ApiKey = "0123456789abcdef",
            ChannelId = "123456789",
            IncludeImages = false,
        })));

        provider.IncludeImages.ShouldBeFalse();
        (await _dataContext.NotificationConfigs.SingleAsync(c => c.Id == provider.Id)).IncludeImages.ShouldBeFalse();
    }

    [Fact]
    public async Task CreateNotifiarrProvider_WithoutIncludeImages_DefaultsToTrue()
    {
        NotificationProviderResponse provider = Created(await _controller.CreateProvider(NotificationProviderType.Notifiarr, ToJson(new CreateNotifiarrProviderRequest
        {
            Name = "Notifiarr",
            ApiKey = "0123456789abcdef",
            ChannelId = "123456789",
        })));

        provider.IncludeImages.ShouldBeTrue();
        (await _dataContext.NotificationConfigs.SingleAsync(c => c.Id == provider.Id)).IncludeImages.ShouldBeTrue();
    }

    [Fact]
    public async Task UpdateNotifiarrProvider_FlipsIncludeImages()
    {
        Guid id = Created(await _controller.CreateProvider(NotificationProviderType.Notifiarr, ToJson(new CreateNotifiarrProviderRequest
        {
            Name = "Notifiarr",
            ApiKey = "0123456789abcdef",
            ChannelId = "123456789",
        }))).Id;

        NotificationProviderResponse provider = Updated(await _controller.UpdateProvider(NotificationProviderType.Notifiarr, id,
            ToJson(new UpdateNotifiarrProviderRequest
            {
                Name = "Notifiarr",
                ApiKey = "0123456789abcdef",
                ChannelId = "123456789",
                IncludeImages = false,
            })));

        provider.IncludeImages.ShouldBeFalse();
        (await _dataContext.NotificationConfigs.SingleAsync(c => c.Id == id)).IncludeImages.ShouldBeFalse();
    }

    [Fact]
    public async Task TestNotifiarrProvider_PassesIncludeImagesToTheProviderDto()
    {
        NotificationProviderDto? captured = null;
        _providerFactory.CreateProvider(Arg.Do<NotificationProviderDto>(dto => captured = dto))
            .Returns(Substitute.For<INotificationProvider>());

        IActionResult result = await _controller.TestProvider(NotificationProviderType.Notifiarr, ToJson(new TestNotifiarrProviderRequest
        {
            ApiKey = "0123456789abcdef",
            ChannelId = "123456789",
            IncludeImages = false,
        }));

        result.ShouldBeOfType<OkObjectResult>();
        captured.ShouldNotBeNull();
        captured.IncludeImages.ShouldBeFalse();
    }

    [Fact]
    public async Task TestNotifiarrProvider_WithPlaceholderApiKeyAndProviderId_UsesTheStoredKey()
    {
        Guid id = Created(await _controller.CreateProvider(NotificationProviderType.Notifiarr, ToJson(new CreateNotifiarrProviderRequest
        {
            Name = "Notifiarr",
            ApiKey = "0123456789abcdef",
            ChannelId = "123456789",
        }))).Id;

        IActionResult result = await _controller.TestProvider(NotificationProviderType.Notifiarr, ToJson(new TestNotifiarrProviderRequest
        {
            ApiKey = "••••••••",
            ChannelId = "123456789",
            ProviderId = id,
        }));

        result.ShouldBeOfType<OkObjectResult>();
    }

    #endregion

    #region Apprise

    [Fact]
    public async Task CreateAppriseProvider_PersistsTheDownloadStoppedEvent()
    {
        CreateAppriseProviderRequest request = new()
        {
            Name = "Apprise",
            Mode = AppriseMode.Api,
            Url = "https://apprise.example.com",
            Key = "config-key",
            OnDownloadStopped = true,
        };

        NotificationProviderResponse provider = Created(
            await _controller.CreateProvider(NotificationProviderType.Apprise, ToJson(request)));

        provider.Type.ShouldBe(NotificationProviderType.Apprise);
        provider.Events.OnDownloadStopped.ShouldBeTrue();
    }

    [Fact]
    public async Task UpdateAppriseProvider_ChangesTheDownloadStoppedEvent()
    {
        Guid id = Created(await _controller.CreateProvider(NotificationProviderType.Apprise, ToJson(new CreateAppriseProviderRequest
        {
            Name = "Apprise",
            Mode = AppriseMode.Api,
            Url = "https://apprise.example.com",
            Key = "config-key",
            OnDownloadStopped = false,
        }))).Id;

        NotificationProviderResponse provider = Updated(await _controller.UpdateProvider(NotificationProviderType.Apprise, id,
            ToJson(new UpdateAppriseProviderRequest
            {
                Name = "Apprise",
                Mode = AppriseMode.Api,
                Url = "https://apprise.example.com",
                Key = "config-key",
                OnDownloadStopped = true,
            })));

        provider.Events.OnDownloadStopped.ShouldBeTrue();
        await ShouldBeStampedNow(provider.Id);
    }

    [Fact]
    public async Task CreateAppriseProvider_WithPlaceholderKey_ReturnsTheFieldSpecificMessage()
    {
        IActionResult result = await _controller.CreateProvider(NotificationProviderType.Apprise, ToJson(new CreateAppriseProviderRequest
        {
            Name = "Apprise",
            Mode = AppriseMode.Api,
            Url = "https://apprise.example.com",
            Key = "••••••••",
        }));

        Problem(result).Detail.ShouldBe("Key cannot be a placeholder value");
    }

    [Fact]
    public async Task TestAppriseProvider_WithPlaceholderKeyAndNoProviderId_ReturnsTheGenericMessage()
    {
        IActionResult result = await _controller.TestProvider(NotificationProviderType.Apprise, ToJson(new TestAppriseProviderRequest
        {
            Mode = AppriseMode.Api,
            Url = "https://apprise.example.com",
            Key = "••••••••",
        }));

        Problem(result).Detail.ShouldBe("Sensitive fields cannot be placeholder values");
    }

    [Fact]
    public async Task UpdateAppriseProvider_WithPlaceholderKey_PreservesTheExistingKeyButUpdatesServiceUrls()
    {
        Guid id = Created(await _controller.CreateProvider(NotificationProviderType.Apprise, ToJson(new CreateAppriseProviderRequest
        {
            Name = "Apprise",
            Mode = AppriseMode.Api,
            Url = "https://apprise.example.com",
            Key = "config-key",
        }))).Id;

        await _controller.UpdateProvider(NotificationProviderType.Apprise, id, ToJson(new UpdateAppriseProviderRequest
        {
            Name = "Apprise",
            Mode = AppriseMode.Api,
            Url = "https://apprise.example.com/new",
            Key = "••••••••",
        }));

        AppriseConfig stored = (await _dataContext.NotificationConfigs
            .AsNoTracking()
            .Include(p => p.AppriseConfiguration)
            .FirstAsync(p => p.Id == id)).AppriseConfiguration!;

        stored.Key.ShouldBe("config-key");
        stored.Url.ShouldBe("https://apprise.example.com/new");
    }

    [Fact]
    public async Task UpdateAppriseProvider_WithPlaceholderServiceUrls_PreservesTheExistingServiceUrls()
    {
        Guid id = Created(await _controller.CreateProvider(NotificationProviderType.Apprise, ToJson(new CreateAppriseProviderRequest
        {
            Name = "Apprise",
            Mode = AppriseMode.Api,
            Url = "https://apprise.example.com",
            Key = "config-key",
            ServiceUrls = "discord://webhook_id/webhook_token",
        }))).Id;

        await _controller.UpdateProvider(NotificationProviderType.Apprise, id, ToJson(new UpdateAppriseProviderRequest
        {
            Name = "Apprise",
            Mode = AppriseMode.Api,
            Url = "https://apprise.example.com",
            Key = "new-config-key",
            ServiceUrls = "••••••••",
        }));

        AppriseConfig stored = (await _dataContext.NotificationConfigs
            .AsNoTracking()
            .Include(p => p.AppriseConfiguration)
            .FirstAsync(p => p.Id == id)).AppriseConfiguration!;

        stored.Key.ShouldBe("new-config-key");
        stored.ServiceUrls.ShouldBe("discord://webhook_id/webhook_token");
    }

    [Theory]
    [InlineData("discord://a/1\ndiscord://b/2\nslack://c/3", "")]
    [InlineData("discord://b/2\nslack://c/3", "")]
    [InlineData("discord://a/1\nslack://c/3\n", "gotify://new/4")]
    [InlineData("slack://c/3\ndiscord://a/1", "")]
    public async Task UpdateAppriseProvider_WithSomeMaskedServiceUrls_SavesTheEditedList(string kept, string added)
    {
        Guid id = await CreateAppriseCli();

        await _controller.UpdateProvider(NotificationProviderType.Apprise, id, ToJson(new UpdateAppriseProviderRequest
        {
            Name = "Apprise",
            Mode = AppriseMode.Cli,
            ServiceUrls = SensitiveDataHelper.MaskAppriseUrls(kept) + added,
        }));

        (await StoredServiceUrls(id)).ShouldBe(kept + added);
    }

    [Fact]
    public async Task UpdateAppriseProvider_WithMasksFromBeforeAnotherEdit_KeepsTheSameUrls()
    {
        Guid id = await CreateAppriseCli("discord://a/1\ndiscord://b/2\ndiscord://c/3");
        string[] shownInTheOlderTab = SensitiveDataHelper.MaskAppriseUrls("discord://a/1\ndiscord://b/2\ndiscord://c/3")!.Split('\n');
        await UpdateServiceUrls(id, $"{shownInTheOlderTab[1]}\n{shownInTheOlderTab[2]}");

        await UpdateServiceUrls(id, shownInTheOlderTab[1]);

        (await StoredServiceUrls(id)).ShouldBe("discord://b/2");
    }

    [Fact]
    public async Task UpdateAppriseProvider_WithMaskOfAUrlRemovedMeanwhile_ThrowsWithoutSaving()
    {
        Guid id = await CreateAppriseCli("discord://a/1\ndiscord://b/2");
        string shownInTheOlderTab = SensitiveDataHelper.MaskAppriseUrls("discord://a/1")!;
        await UpdateServiceUrls(id, "discord://b/2");

        await Should.ThrowAsync<CustomValidationException>(() => UpdateServiceUrls(id, shownInTheOlderTab));

        (await StoredServiceUrls(id)).ShouldBe("discord://b/2");
    }

    [Theory]
    [InlineData("discord://••••••••#1")]
    [InlineData("discord://••••••••")]
    [InlineData("discord://••••••••#")]
    [InlineData("discord://id/••••••••")]
    [InlineData("discord://kept/1\ndiscord://••••••••#00000000")]
    public async Task UpdateAppriseProvider_WithUnknownMaskedServiceUrl_ThrowsWithoutSaving(string requested)
    {
        Guid id = await CreateAppriseCli();

        CustomValidationException exception = await Should.ThrowAsync<CustomValidationException>(() =>
            _controller.UpdateProvider(NotificationProviderType.Apprise, id, ToJson(new UpdateAppriseProviderRequest
            {
                Name = "Apprise",
                Mode = AppriseMode.Cli,
                ServiceUrls = requested,
            })));

        exception.Message.ShouldBe("A hidden service URL does not match the saved list. Reload the page and try again.");
        (await StoredServiceUrls(id)).ShouldBe("discord://a/1\ndiscord://b/2\nslack://c/3");
    }

    [Fact]
    public async Task TestAppriseProvider_WithSomeMaskedServiceUrls_SendsToTheEditedList()
    {
        Guid id = await CreateAppriseCli();

        NotificationProviderDto? captured = null;
        _providerFactory.CreateProvider(Arg.Do<NotificationProviderDto>(dto => captured = dto)).Returns(_provider);

        await _controller.TestProvider(NotificationProviderType.Apprise, ToJson(new TestAppriseProviderRequest
        {
            Mode = AppriseMode.Cli,
            ServiceUrls = $"{SensitiveDataHelper.MaskAppriseUrls("discord://b/2")}\ngotify://new/4",
            ProviderId = id,
        }));

        captured.ShouldNotBeNull().Configuration.ShouldBeOfType<AppriseConfig>().ServiceUrls.ShouldBe("discord://b/2\ngotify://new/4");
    }

    private Task UpdateServiceUrls(Guid id, string serviceUrls) =>
        _controller.UpdateProvider(NotificationProviderType.Apprise, id, ToJson(new UpdateAppriseProviderRequest
        {
            Name = "Apprise",
            Mode = AppriseMode.Cli,
            ServiceUrls = serviceUrls,
        }));

    private async Task<Guid> CreateAppriseCli(string serviceUrls = "discord://a/1\ndiscord://b/2\nslack://c/3") =>
        Created(await _controller.CreateProvider(NotificationProviderType.Apprise, ToJson(new CreateAppriseProviderRequest
        {
            Name = "Apprise",
            Mode = AppriseMode.Cli,
            ServiceUrls = serviceUrls,
        }))).Id;

    private async Task<string?> StoredServiceUrls(Guid id) =>
        (await _dataContext.NotificationConfigs
            .AsNoTracking()
            .Include(p => p.AppriseConfiguration)
            .FirstAsync(p => p.Id == id)).AppriseConfiguration!.ServiceUrls;

    [Fact]
    public async Task TestAppriseProvider_WithRealValues_SendsSuccessfully()
    {
        IActionResult result = await _controller.TestProvider(NotificationProviderType.Apprise, ToJson(new TestAppriseProviderRequest
        {
            Mode = AppriseMode.Api,
            Url = "https://apprise.example.com",
            Key = "config-key",
        }));

        result.ShouldBeOfType<OkObjectResult>();
        await AssertTestNotificationSentAsync();
    }

    [Fact]
    public async Task TestAppriseProvider_WithPlaceholderFieldsAndProviderId_UsesTheStoredValues()
    {
        Guid id = Created(await _controller.CreateProvider(NotificationProviderType.Apprise, ToJson(new CreateAppriseProviderRequest
        {
            Name = "Apprise",
            Mode = AppriseMode.Api,
            Url = "https://apprise.example.com",
            Key = "config-key",
            ServiceUrls = "discord://webhook_id/webhook_token",
        }))).Id;

        IActionResult result = await _controller.TestProvider(NotificationProviderType.Apprise, ToJson(new TestAppriseProviderRequest
        {
            Mode = AppriseMode.Api,
            Url = "https://apprise.example.com",
            Key = "••••••••",
            ServiceUrls = "••••••••",
            ProviderId = id,
        }));

        result.ShouldBeOfType<OkObjectResult>();
    }

    [Fact]
    public async Task UpdateAppriseProvider_WithPlaceholderUrlPasswordSameAddress_KeepsStoredPassword()
    {
        const string storedUrl = "http://user:p%40ss%3Aword@apprise.example.com:8000/old";
        Guid id = Created(await _controller.CreateProvider(NotificationProviderType.Apprise, ToJson(new CreateAppriseProviderRequest
        {
            Name = "Apprise",
            Mode = AppriseMode.Api,
            Url = storedUrl,
            Key = "config-key",
        }))).Id;

        await _controller.UpdateProvider(NotificationProviderType.Apprise, id, ToJson(new UpdateAppriseProviderRequest
        {
            Name = "Apprise",
            Mode = AppriseMode.Api,
            Url = "http://user:••••••••@apprise.example.com:8000/new",
            Key = "••••••••",
        }));

        AppriseConfig stored = (await _dataContext.NotificationConfigs
            .AsNoTracking()
            .Include(p => p.AppriseConfiguration)
            .FirstAsync(p => p.Id == id)).AppriseConfiguration!;
        stored.Url.ShouldBe("http://user:p%40ss%3Aword@apprise.example.com:8000/new");
    }

    [Fact]
    public async Task TestAppriseProvider_WithPlaceholderUrlPasswordSameAddress_UsesStoredPassword()
    {
        const string storedUrl = "http://user:p%40ss%3Aword@apprise.example.com:8000/old";
        Guid id = Created(await _controller.CreateProvider(NotificationProviderType.Apprise, ToJson(new CreateAppriseProviderRequest
        {
            Name = "Apprise",
            Mode = AppriseMode.Api,
            Url = storedUrl,
            Key = "config-key",
        }))).Id;

        IActionResult result = await _controller.TestProvider(NotificationProviderType.Apprise, ToJson(new TestAppriseProviderRequest
        {
            Mode = AppriseMode.Api,
            Url = "http://user:••••••••@apprise.example.com:8000/new",
            Key = "••••••••",
            ProviderId = id,
        }));

        result.ShouldBeOfType<OkObjectResult>();
        _providerFactory.Received().CreateProvider(Arg.Is<NotificationProviderDto>(dto =>
            ((AppriseConfig)dto.Configuration).Url == "http://user:p%40ss%3Aword@apprise.example.com:8000/new" &&
            ((AppriseConfig)dto.Configuration).Key == "config-key"));
    }

    [Theory]
    [InlineData("http://user:••••••••@other.example.com:8000/new")]
    [InlineData("https://user:••••••••@apprise.example.com:8000/new")]
    [InlineData("http://user:••••••••@apprise.example.com:9000/new")]
    [InlineData("http://other:••••••••@apprise.example.com:8000/new")]
    public async Task UpdateAppriseProvider_PlaceholderUrlPasswordWithChangedAddressOrUser_ThrowsWithoutSaving(string changedUrl)
    {
        const string storedUrl = "http://user:p%40ss%3Aword@apprise.example.com:8000/old";
        Guid id = Created(await _controller.CreateProvider(NotificationProviderType.Apprise, ToJson(new CreateAppriseProviderRequest
        {
            Name = "Apprise",
            Mode = AppriseMode.Api,
            Url = storedUrl,
            Key = "config-key",
        }))).Id;

        CustomValidationException exception = await Should.ThrowAsync<CustomValidationException>(() =>
            _controller.UpdateProvider(NotificationProviderType.Apprise, id, ToJson(new UpdateAppriseProviderRequest
            {
                Name = "Apprise",
                Mode = AppriseMode.Api,
                Url = changedUrl,
                Key = "config-key",
            })));

        exception.Message.ShouldBe("Enter the password again, because the server address changed");
        AppriseConfig stored = (await _dataContext.NotificationConfigs
            .AsNoTracking()
            .Include(p => p.AppriseConfiguration)
            .FirstAsync(p => p.Id == id)).AppriseConfiguration!;
        stored.Url.ShouldBe(storedUrl);
    }

    [Theory]
    [InlineData("http://user:••••••••@other.example.com:8000/new")]
    [InlineData("https://user:••••••••@apprise.example.com:8000/new")]
    [InlineData("http://user:••••••••@apprise.example.com:9000/new")]
    [InlineData("http://other:••••••••@apprise.example.com:8000/new")]
    public async Task TestAppriseProvider_PlaceholderUrlPasswordWithChangedAddressOrUser_ReturnsBadRequestWithoutSending(string changedUrl)
    {
        const string storedUrl = "http://user:p%40ss%3Aword@apprise.example.com:8000/old";
        Guid id = Created(await _controller.CreateProvider(NotificationProviderType.Apprise, ToJson(new CreateAppriseProviderRequest
        {
            Name = "Apprise",
            Mode = AppriseMode.Api,
            Url = storedUrl,
            Key = "config-key",
        }))).Id;

        IActionResult result = await _controller.TestProvider(NotificationProviderType.Apprise, ToJson(new TestAppriseProviderRequest
        {
            Mode = AppriseMode.Api,
            Url = changedUrl,
            Key = "config-key",
            ProviderId = id,
        }));

        Problem(result).Detail.ShouldBe("Enter the password again, because the server address changed");
        _providerFactory.DidNotReceive().CreateProvider(Arg.Any<NotificationProviderDto>());
    }

    [Fact]
    public async Task CreateAppriseProvider_WithPlaceholderUrl_ReturnsTheFieldSpecificMessage()
    {
        IActionResult result = await _controller.CreateProvider(NotificationProviderType.Apprise, ToJson(new CreateAppriseProviderRequest
        {
            Name = "Apprise",
            Mode = AppriseMode.Api,
            Url = "http://user:••••••••@apprise.example.com",
            Key = "config-key",
        }));

        Problem(result).Detail.ShouldBe("URL cannot be a placeholder value");
    }

    [Fact]
    public async Task UpdateAppriseProvider_WithNewUrlPasswordForAnotherAddress_StoresNewPassword()
    {
        Guid id = Created(await _controller.CreateProvider(NotificationProviderType.Apprise, ToJson(new CreateAppriseProviderRequest
        {
            Name = "Apprise",
            Mode = AppriseMode.Api,
            Url = "http://user:old-secret@old.example.com:8000",
            Key = "config-key",
        }))).Id;

        await _controller.UpdateProvider(NotificationProviderType.Apprise, id, ToJson(new UpdateAppriseProviderRequest
        {
            Name = "Apprise",
            Mode = AppriseMode.Api,
            Url = "http://user:new%40sec:ret@new.example.com:9000/base",
            Key = "new-config-key",
        }));

        AppriseConfig stored = (await _dataContext.NotificationConfigs
            .AsNoTracking()
            .Include(p => p.AppriseConfiguration)
            .FirstAsync(p => p.Id == id)).AppriseConfiguration!;
        stored.Url.ShouldBe("http://user:new%40sec:ret@new.example.com:9000/base");
    }

    [Fact]
    public async Task UpdateAppriseProvider_InCliMode_WithPlaceholderUrlPasswordForChangedHost_ThrowsWithoutSaving()
    {
        const string storedUrl = "http://user:p%40ss%3Aword@apprise.example.com:8000/old";
        Guid id = Created(await _controller.CreateProvider(NotificationProviderType.Apprise, ToJson(new CreateAppriseProviderRequest
        {
            Name = "Apprise",
            Mode = AppriseMode.Api,
            Url = storedUrl,
            Key = "config-key",
        }))).Id;

        CustomValidationException exception = await Should.ThrowAsync<CustomValidationException>(() =>
            _controller.UpdateProvider(NotificationProviderType.Apprise, id, ToJson(new UpdateAppriseProviderRequest
            {
                Name = "Apprise",
                Mode = AppriseMode.Cli,
                Url = "http://user:••••••••@other.example.com:8000/new",
                Key = "config-key",
                ServiceUrls = "discord://webhook_id/webhook_token",
            })));

        exception.Message.ShouldBe("Enter the password again, because the server address changed");
        AppriseConfig stored = (await _dataContext.NotificationConfigs
            .AsNoTracking()
            .Include(p => p.AppriseConfiguration)
            .FirstAsync(p => p.Id == id)).AppriseConfiguration!;
        stored.Url.ShouldBe(storedUrl);
        stored.Mode.ShouldBe(AppriseMode.Api);
    }

    [Fact]
    public async Task TestAppriseProvider_InCliMode_WithPlaceholderUrlPasswordForChangedHost_ReturnsBadRequestWithoutSending()
    {
        const string storedUrl = "http://user:p%40ss%3Aword@apprise.example.com:8000/old";
        Guid id = Created(await _controller.CreateProvider(NotificationProviderType.Apprise, ToJson(new CreateAppriseProviderRequest
        {
            Name = "Apprise",
            Mode = AppriseMode.Api,
            Url = storedUrl,
            Key = "config-key",
        }))).Id;

        IActionResult result = await _controller.TestProvider(NotificationProviderType.Apprise, ToJson(new TestAppriseProviderRequest
        {
            Mode = AppriseMode.Cli,
            Url = "http://user:••••••••@other.example.com:8000/new",
            Key = "config-key",
            ServiceUrls = "discord://webhook_id/webhook_token",
            ProviderId = id,
        }));

        Problem(result).Detail.ShouldBe("Enter the password again, because the server address changed");
        _providerFactory.DidNotReceive().CreateProvider(Arg.Any<NotificationProviderDto>());
    }

    [Fact]
    public async Task UpdateAppriseProvider_InCliMode_WithPlaceholderUrlPasswordForSameHost_KeepsStoredPassword()
    {
        const string storedUrl = "http://user:p%40ss%3Aword@apprise.example.com:8000/old";
        Guid id = Created(await _controller.CreateProvider(NotificationProviderType.Apprise, ToJson(new CreateAppriseProviderRequest
        {
            Name = "Apprise",
            Mode = AppriseMode.Api,
            Url = storedUrl,
            Key = "config-key",
        }))).Id;

        await _controller.UpdateProvider(NotificationProviderType.Apprise, id, ToJson(new UpdateAppriseProviderRequest
        {
            Name = "Apprise",
            Mode = AppriseMode.Cli,
            Url = "http://user:••••••••@apprise.example.com:8000/new",
            Key = "config-key",
            ServiceUrls = "discord://webhook_id/webhook_token",
        }));

        AppriseConfig stored = (await _dataContext.NotificationConfigs
            .AsNoTracking()
            .Include(p => p.AppriseConfiguration)
            .FirstAsync(p => p.Id == id)).AppriseConfiguration!;
        stored.Url.ShouldBe("http://user:p%40ss%3Aword@apprise.example.com:8000/new");
        stored.Mode.ShouldBe(AppriseMode.Cli);
    }

    [Fact]
    public async Task TestAppriseProvider_InCliMode_WithPlaceholderUrlPasswordForSameHost_UsesStoredPassword()
    {
        const string storedUrl = "http://user:p%40ss%3Aword@apprise.example.com:8000/old";
        Guid id = Created(await _controller.CreateProvider(NotificationProviderType.Apprise, ToJson(new CreateAppriseProviderRequest
        {
            Name = "Apprise",
            Mode = AppriseMode.Api,
            Url = storedUrl,
            Key = "config-key",
        }))).Id;

        IActionResult result = await _controller.TestProvider(NotificationProviderType.Apprise, ToJson(new TestAppriseProviderRequest
        {
            Mode = AppriseMode.Cli,
            Url = "http://user:••••••••@apprise.example.com:8000/new",
            Key = "••••••••",
            ServiceUrls = "discord://webhook_id/webhook_token",
            ProviderId = id,
        }));

        result.ShouldBeOfType<OkObjectResult>();
        _providerFactory.Received().CreateProvider(Arg.Is<NotificationProviderDto>(dto =>
            ((AppriseConfig)dto.Configuration).Url == "http://user:p%40ss%3Aword@apprise.example.com:8000/new" &&
            ((AppriseConfig)dto.Configuration).Key == "config-key"));
    }

    [Fact]
    public async Task UpdateAppriseProvider_InCliMode_WithNewUrlWithoutUserInfo_AndNewKey_SavesBoth()
    {
        const string storedUrl = "http://user:p%40ss%3Aword@apprise.example.com:8000/old";
        Guid id = Created(await _controller.CreateProvider(NotificationProviderType.Apprise, ToJson(new CreateAppriseProviderRequest
        {
            Name = "Apprise",
            Mode = AppriseMode.Api,
            Url = storedUrl,
            Key = "config-key",
        }))).Id;

        await _controller.UpdateProvider(NotificationProviderType.Apprise, id, ToJson(new UpdateAppriseProviderRequest
        {
            Name = "Apprise",
            Mode = AppriseMode.Cli,
            Url = "http://other.example.com:8000/new",
            Key = "new-key",
            ServiceUrls = "discord://webhook_id/webhook_token",
        }));

        AppriseConfig stored = (await _dataContext.NotificationConfigs
            .AsNoTracking()
            .Include(p => p.AppriseConfiguration)
            .FirstAsync(p => p.Id == id)).AppriseConfiguration!;
        stored.Url.ShouldBe("http://other.example.com:8000/new");
        stored.Key.ShouldBe("new-key");
    }

    [Fact]
    public async Task UpdateAppriseProvider_InCliMode_WithPlaceholderKeyForChangedHost_ThrowsWithoutSaving()
    {
        const string storedUrl = "http://apprise.example.com:8000/old";
        Guid id = Created(await _controller.CreateProvider(NotificationProviderType.Apprise, ToJson(new CreateAppriseProviderRequest
        {
            Name = "Apprise",
            Mode = AppriseMode.Api,
            Url = storedUrl,
            Key = "config-key",
        }))).Id;

        CustomValidationException exception = await Should.ThrowAsync<CustomValidationException>(() =>
            _controller.UpdateProvider(NotificationProviderType.Apprise, id, ToJson(new UpdateAppriseProviderRequest
            {
                Name = "Apprise",
                Mode = AppriseMode.Cli,
                Url = "http://other.example.com:8000/new",
                Key = "••••••••",
                ServiceUrls = "discord://webhook_id/webhook_token",
            })));

        exception.Message.ShouldBe("Enter the key again, because the server address changed");
        AppriseConfig stored = (await _dataContext.NotificationConfigs
            .AsNoTracking()
            .Include(p => p.AppriseConfiguration)
            .FirstAsync(p => p.Id == id)).AppriseConfiguration!;
        stored.Url.ShouldBe(storedUrl);
        stored.Mode.ShouldBe(AppriseMode.Api);
    }

    [Fact]
    public async Task UpdateAppriseProvider_WithoutUrlAndKey_InCliMode_Saves()
    {
        Guid id = Created(await _controller.CreateProvider(NotificationProviderType.Apprise, ToJson(new CreateAppriseProviderRequest
        {
            Name = "Apprise",
            Mode = AppriseMode.Cli,
            ServiceUrls = "discord://webhook_id/webhook_token",
        }))).Id;

        await _controller.UpdateProvider(NotificationProviderType.Apprise, id, ToJson(new UpdateAppriseProviderRequest
        {
            Name = "Apprise renamed",
            Mode = AppriseMode.Cli,
            ServiceUrls = "discord://webhook_id/webhook_token",
        }));

        (await _dataContext.NotificationConfigs.AsNoTracking().FirstAsync(p => p.Id == id)).Name.ShouldBe("Apprise renamed");
    }

    #endregion

    #region Ntfy

    [Fact]
    public async Task CreateNtfyProvider_PersistsTheDownloadStoppedEvent()
    {
        CreateNtfyProviderRequest request = new()
        {
            Name = "Ntfy",
            ServerUrl = "https://ntfy.sh",
            Topics = ["cleanuparr"],
            OnDownloadStopped = true,
        };

        NotificationProviderResponse provider = Created(
            await _controller.CreateProvider(NotificationProviderType.Ntfy, ToJson(request)));

        provider.Type.ShouldBe(NotificationProviderType.Ntfy);
        provider.Events.OnDownloadStopped.ShouldBeTrue();
    }

    [Fact]
    public async Task UpdateNtfyProvider_ChangesTheDownloadStoppedEvent()
    {
        Guid id = Created(await _controller.CreateProvider(NotificationProviderType.Ntfy, ToJson(new CreateNtfyProviderRequest
        {
            Name = "Ntfy",
            ServerUrl = "https://ntfy.sh",
            Topics = ["cleanuparr"],
            OnDownloadStopped = false,
        }))).Id;

        NotificationProviderResponse provider = Updated(await _controller.UpdateProvider(NotificationProviderType.Ntfy, id,
            ToJson(new UpdateNtfyProviderRequest
            {
                Name = "Ntfy",
                ServerUrl = "https://ntfy.sh",
                Topics = ["cleanuparr"],
                OnDownloadStopped = true,
            })));

        provider.Events.OnDownloadStopped.ShouldBeTrue();
        await ShouldBeStampedNow(provider.Id);
    }

    [Fact]
    public async Task CreateNtfyProvider_WithPlaceholderPassword_ReturnsTheFieldSpecificMessage()
    {
        IActionResult result = await _controller.CreateProvider(NotificationProviderType.Ntfy, ToJson(new CreateNtfyProviderRequest
        {
            Name = "Ntfy",
            ServerUrl = "https://ntfy.sh",
            Topics = ["cleanuparr"],
            Password = "••••••••",
        }));

        Problem(result).Detail.ShouldBe("Password cannot be a placeholder value");
    }

    [Fact]
    public async Task UpdateNtfyProvider_WithPlaceholderFields_PreservesTheExistingValuesButUpdatesServerUrl()
    {
        Guid id = Created(await _controller.CreateProvider(NotificationProviderType.Ntfy, ToJson(new CreateNtfyProviderRequest
        {
            Name = "Ntfy",
            ServerUrl = "https://ntfy.sh",
            Topics = ["cleanuparr"],
            Password = "password",
            AccessToken = "access-token",
        }))).Id;

        await _controller.UpdateProvider(NotificationProviderType.Ntfy, id, ToJson(new UpdateNtfyProviderRequest
        {
            Name = "Ntfy",
            ServerUrl = "https://ntfy.sh/new",
            Topics = ["cleanuparr"],
            Password = "••••••••",
            AccessToken = "••••••••",
        }));

        NtfyConfig stored = (await _dataContext.NotificationConfigs
            .AsNoTracking()
            .Include(p => p.NtfyConfiguration)
            .FirstAsync(p => p.Id == id)).NtfyConfiguration!;

        stored.Password.ShouldBe("password");
        stored.AccessToken.ShouldBe("access-token");
        stored.ServerUrl.ShouldBe("https://ntfy.sh/new");
    }

    [Fact]
    public async Task TestNtfyProvider_WithPlaceholderPasswordAndNoProviderId_ReturnsTheGenericMessage()
    {
        IActionResult result = await _controller.TestProvider(NotificationProviderType.Ntfy, ToJson(new TestNtfyProviderRequest
        {
            ServerUrl = "https://ntfy.sh",
            Topics = ["cleanuparr"],
            Password = "••••••••",
            AccessToken = "access-token",
        }));

        Problem(result).Detail.ShouldBe("Sensitive fields cannot be placeholder values");
    }

    [Fact]
    public async Task TestNtfyProvider_WithPlaceholderAccessTokenAndNoProviderId_ReturnsTheGenericMessage()
    {
        IActionResult result = await _controller.TestProvider(NotificationProviderType.Ntfy, ToJson(new TestNtfyProviderRequest
        {
            ServerUrl = "https://ntfy.sh",
            Topics = ["cleanuparr"],
            Password = "password",
            AccessToken = "••••••••",
        }));

        Problem(result).Detail.ShouldBe("Sensitive fields cannot be placeholder values");
    }

    [Fact]
    public async Task TestNtfyProvider_WithRealValues_SendsSuccessfully()
    {
        IActionResult result = await _controller.TestProvider(NotificationProviderType.Ntfy, ToJson(new TestNtfyProviderRequest
        {
            ServerUrl = "https://ntfy.sh",
            Topics = ["cleanuparr"],
            Password = "password",
            AccessToken = "access-token",
        }));

        result.ShouldBeOfType<OkObjectResult>();
        await AssertTestNotificationSentAsync();
    }

    [Fact]
    public async Task TestNtfyProvider_WithPlaceholderFieldsAndProviderId_UsesTheStoredValues()
    {
        Guid id = Created(await _controller.CreateProvider(NotificationProviderType.Ntfy, ToJson(new CreateNtfyProviderRequest
        {
            Name = "Ntfy",
            ServerUrl = "https://ntfy.sh",
            Topics = ["cleanuparr"],
            Password = "password",
            AccessToken = "access-token",
        }))).Id;

        IActionResult result = await _controller.TestProvider(NotificationProviderType.Ntfy, ToJson(new TestNtfyProviderRequest
        {
            ServerUrl = "https://ntfy.sh",
            Topics = ["cleanuparr"],
            Password = "••••••••",
            AccessToken = "••••••••",
            ProviderId = id,
        }));

        result.ShouldBeOfType<OkObjectResult>();
    }

    #endregion

    #region Telegram

    [Fact]
    public async Task CreateTelegramProvider_PersistsTheDownloadStoppedEvent()
    {
        CreateTelegramProviderRequest request = new()
        {
            Name = "Telegram",
            BotToken = "0123456789:token",
            ChatId = "-1001234567890",
            OnDownloadStopped = true,
        };

        NotificationProviderResponse provider = Created(
            await _controller.CreateProvider(NotificationProviderType.Telegram, ToJson(request)));

        provider.Type.ShouldBe(NotificationProviderType.Telegram);
        provider.Events.OnDownloadStopped.ShouldBeTrue();
    }

    [Fact]
    public async Task UpdateTelegramProvider_ChangesTheDownloadStoppedEvent()
    {
        Guid id = Created(await _controller.CreateProvider(NotificationProviderType.Telegram, ToJson(new CreateTelegramProviderRequest
        {
            Name = "Telegram",
            BotToken = "0123456789:token",
            ChatId = "-1001234567890",
            OnDownloadStopped = false,
        }))).Id;

        NotificationProviderResponse provider = Updated(await _controller.UpdateProvider(NotificationProviderType.Telegram, id,
            ToJson(new UpdateTelegramProviderRequest
            {
                Name = "Telegram",
                BotToken = "0123456789:token",
                ChatId = "-1001234567890",
                OnDownloadStopped = true,
            })));

        provider.Events.OnDownloadStopped.ShouldBeTrue();
        await ShouldBeStampedNow(provider.Id);
    }

    [Fact]
    public async Task TestTelegramProvider_WithPlaceholderBotTokenAndNoProviderId_ReturnsTheFieldSpecificMessage()
    {
        IActionResult result = await _controller.TestProvider(NotificationProviderType.Telegram, ToJson(new TestTelegramProviderRequest
        {
            BotToken = "••••••••",
            ChatId = "-1001234567890",
        }));

        Problem(result).Detail.ShouldBe("Bot token cannot be a placeholder value");
    }

    [Fact]
    public async Task CreateTelegramProvider_WithPlaceholderBotToken_ReturnsTheFieldSpecificMessage()
    {
        IActionResult result = await _controller.CreateProvider(NotificationProviderType.Telegram, ToJson(new CreateTelegramProviderRequest
        {
            Name = "Telegram",
            BotToken = "••••••••",
            ChatId = "-1001234567890",
        }));

        Problem(result).Detail.ShouldBe("Bot token cannot be a placeholder value");
    }

    [Fact]
    public async Task UpdateTelegramProvider_WithPlaceholderBotToken_PreservesTheExistingBotTokenButUpdatesChatId()
    {
        Guid id = Created(await _controller.CreateProvider(NotificationProviderType.Telegram, ToJson(new CreateTelegramProviderRequest
        {
            Name = "Telegram",
            BotToken = "0123456789:token",
            ChatId = "-1001234567890",
        }))).Id;

        await _controller.UpdateProvider(NotificationProviderType.Telegram, id, ToJson(new UpdateTelegramProviderRequest
        {
            Name = "Telegram",
            BotToken = "••••••••",
            ChatId = "-1009876543210",
        }));

        TelegramConfig stored = (await _dataContext.NotificationConfigs
            .AsNoTracking()
            .Include(p => p.TelegramConfiguration)
            .FirstAsync(p => p.Id == id)).TelegramConfiguration!;

        stored.BotToken.ShouldBe("0123456789:token");
        stored.ChatId.ShouldBe("-1009876543210");
    }

    [Fact]
    public async Task TestTelegramProvider_WithRealValues_SendsSuccessfully()
    {
        IActionResult result = await _controller.TestProvider(NotificationProviderType.Telegram, ToJson(new TestTelegramProviderRequest
        {
            BotToken = "0123456789:token",
            ChatId = "-1001234567890",
        }));

        result.ShouldBeOfType<OkObjectResult>();
        await AssertTestNotificationSentAsync();
    }

    [Fact]
    public async Task TestTelegramProvider_WithPlaceholderBotTokenAndProviderId_UsesTheStoredBotToken()
    {
        Guid id = Created(await _controller.CreateProvider(NotificationProviderType.Telegram, ToJson(new CreateTelegramProviderRequest
        {
            Name = "Telegram",
            BotToken = "0123456789:token",
            ChatId = "-1001234567890",
        }))).Id;

        IActionResult result = await _controller.TestProvider(NotificationProviderType.Telegram, ToJson(new TestTelegramProviderRequest
        {
            BotToken = "••••••••",
            ChatId = "-1001234567890",
            ProviderId = id,
        }));

        result.ShouldBeOfType<OkObjectResult>();
    }

    #endregion

    #region Discord

    [Fact]
    public async Task CreateDiscordProvider_PersistsTheDownloadStoppedEvent()
    {
        CreateDiscordProviderRequest request = new()
        {
            Name = "Discord",
            WebhookUrl = "https://discord.com/api/webhooks/1/token",
            OnDownloadStopped = true,
        };

        NotificationProviderResponse provider = Created(
            await _controller.CreateProvider(NotificationProviderType.Discord, ToJson(request)));

        provider.Type.ShouldBe(NotificationProviderType.Discord);
        provider.Events.OnDownloadStopped.ShouldBeTrue();
    }

    [Fact]
    public async Task UpdateDiscordProvider_ChangesTheDownloadStoppedEvent()
    {
        Guid id = Created(await _controller.CreateProvider(NotificationProviderType.Discord, ToJson(new CreateDiscordProviderRequest
        {
            Name = "Discord",
            WebhookUrl = "https://discord.com/api/webhooks/1/token",
            OnDownloadStopped = false,
        }))).Id;

        NotificationProviderResponse provider = Updated(await _controller.UpdateProvider(NotificationProviderType.Discord, id,
            ToJson(new UpdateDiscordProviderRequest
            {
                Name = "Discord",
                WebhookUrl = "https://discord.com/api/webhooks/1/token",
                OnDownloadStopped = true,
            })));

        provider.Events.OnDownloadStopped.ShouldBeTrue();
        await ShouldBeStampedNow(provider.Id);
    }

    [Fact]
    public async Task CreateDiscordProvider_WithPlaceholderWebhookUrl_ReturnsTheFieldSpecificMessage()
    {
        IActionResult result = await _controller.CreateProvider(NotificationProviderType.Discord, ToJson(new CreateDiscordProviderRequest
        {
            Name = "Discord",
            WebhookUrl = "••••••••",
        }));

        Problem(result).Detail.ShouldBe("Webhook URL cannot be a placeholder value");
    }

    [Fact]
    public async Task UpdateDiscordProvider_WithPlaceholderWebhookUrl_PreservesTheExistingWebhookUrl()
    {
        Guid id = Created(await _controller.CreateProvider(NotificationProviderType.Discord, ToJson(new CreateDiscordProviderRequest
        {
            Name = "Discord",
            WebhookUrl = "https://discord.com/api/webhooks/1/token",
        }))).Id;

        await _controller.UpdateProvider(NotificationProviderType.Discord, id, ToJson(new UpdateDiscordProviderRequest
        {
            Name = "Discord",
            WebhookUrl = "••••••••",
        }));

        DiscordConfig stored = (await _dataContext.NotificationConfigs
            .AsNoTracking()
            .Include(p => p.DiscordConfiguration)
            .FirstAsync(p => p.Id == id)).DiscordConfiguration!;

        stored.WebhookUrl.ShouldBe("https://discord.com/api/webhooks/1/token");
    }

    [Fact]
    public async Task TestDiscordProvider_WithPlaceholderWebhookUrlAndNoProviderId_ReturnsTheFieldSpecificMessage()
    {
        IActionResult result = await _controller.TestProvider(NotificationProviderType.Discord, ToJson(new TestDiscordProviderRequest
        {
            WebhookUrl = "••••••••",
        }));

        Problem(result).Detail.ShouldBe("Webhook URL cannot be a placeholder value");
    }

    [Fact]
    public async Task TestDiscordProvider_WithRealValues_SendsSuccessfully()
    {
        IActionResult result = await _controller.TestProvider(NotificationProviderType.Discord, ToJson(new TestDiscordProviderRequest
        {
            WebhookUrl = "https://discord.com/api/webhooks/1/token",
        }));

        result.ShouldBeOfType<OkObjectResult>();
        await AssertTestNotificationSentAsync();
    }

    [Fact]
    public async Task TestDiscordProvider_WithPlaceholderWebhookUrlAndProviderId_UsesTheStoredWebhookUrl()
    {
        Guid id = Created(await _controller.CreateProvider(NotificationProviderType.Discord, ToJson(new CreateDiscordProviderRequest
        {
            Name = "Discord",
            WebhookUrl = "https://discord.com/api/webhooks/1/token",
        }))).Id;

        IActionResult result = await _controller.TestProvider(NotificationProviderType.Discord, ToJson(new TestDiscordProviderRequest
        {
            WebhookUrl = "••••••••",
            ProviderId = id,
        }));

        result.ShouldBeOfType<OkObjectResult>();
    }

    #endregion

    #region Pushover

    [Fact]
    public async Task CreatePushoverProvider_PersistsTheDownloadStoppedEvent()
    {
        CreatePushoverProviderRequest request = new()
        {
            Name = "Pushover",
            ApiToken = "api-token",
            UserKey = "user-key",
            OnDownloadStopped = true,
        };

        NotificationProviderResponse provider = Created(
            await _controller.CreateProvider(NotificationProviderType.Pushover, ToJson(request)));

        provider.Type.ShouldBe(NotificationProviderType.Pushover);
        provider.Events.OnDownloadStopped.ShouldBeTrue();
    }

    [Fact]
    public async Task UpdatePushoverProvider_ChangesTheDownloadStoppedEvent()
    {
        Guid id = Created(await _controller.CreateProvider(NotificationProviderType.Pushover, ToJson(new CreatePushoverProviderRequest
        {
            Name = "Pushover",
            ApiToken = "api-token",
            UserKey = "user-key",
            OnDownloadStopped = false,
        }))).Id;

        NotificationProviderResponse provider = Updated(await _controller.UpdateProvider(NotificationProviderType.Pushover, id,
            ToJson(new UpdatePushoverProviderRequest
            {
                Name = "Pushover",
                ApiToken = "api-token",
                UserKey = "user-key",
                OnDownloadStopped = true,
            })));

        provider.Events.OnDownloadStopped.ShouldBeTrue();
        await ShouldBeStampedNow(provider.Id);
    }

    [Fact]
    public async Task CreatePushoverProvider_WithPlaceholderApiToken_ReturnsTheFieldSpecificMessage()
    {
        IActionResult result = await _controller.CreateProvider(NotificationProviderType.Pushover, ToJson(new CreatePushoverProviderRequest
        {
            Name = "Pushover",
            ApiToken = "••••••••",
            UserKey = "user-key",
        }));

        Problem(result).Detail.ShouldBe("API token cannot be a placeholder value");
    }

    [Fact]
    public async Task UpdatePushoverProvider_WithPlaceholderFields_PreservesTheExistingValues()
    {
        Guid id = Created(await _controller.CreateProvider(NotificationProviderType.Pushover, ToJson(new CreatePushoverProviderRequest
        {
            Name = "Pushover",
            ApiToken = "api-token",
            UserKey = "user-key",
        }))).Id;

        await _controller.UpdateProvider(NotificationProviderType.Pushover, id, ToJson(new UpdatePushoverProviderRequest
        {
            Name = "Pushover",
            ApiToken = "••••••••",
            UserKey = "••••••••",
        }));

        PushoverConfig stored = (await _dataContext.NotificationConfigs
            .AsNoTracking()
            .Include(p => p.PushoverConfiguration)
            .FirstAsync(p => p.Id == id)).PushoverConfiguration!;

        stored.ApiToken.ShouldBe("api-token");
        stored.UserKey.ShouldBe("user-key");
    }

    [Fact]
    public async Task TestPushoverProvider_WithPlaceholderFieldsAndNoProviderId_ReturnsTheGenericMessage()
    {
        IActionResult result = await _controller.TestProvider(NotificationProviderType.Pushover, ToJson(new TestPushoverProviderRequest
        {
            ApiToken = "••••••••",
            UserKey = "user-key",
        }));

        Problem(result).Detail.ShouldBe("Sensitive fields cannot be placeholder values");
    }

    [Fact]
    public async Task TestPushoverProvider_WithRealValues_SendsSuccessfully()
    {
        IActionResult result = await _controller.TestProvider(NotificationProviderType.Pushover, ToJson(new TestPushoverProviderRequest
        {
            ApiToken = "api-token",
            UserKey = "user-key",
        }));

        result.ShouldBeOfType<OkObjectResult>();
        await AssertTestNotificationSentAsync();
    }

    [Fact]
    public async Task TestPushoverProvider_WithPlaceholderFieldsAndProviderId_UsesTheStoredValues()
    {
        Guid id = Created(await _controller.CreateProvider(NotificationProviderType.Pushover, ToJson(new CreatePushoverProviderRequest
        {
            Name = "Pushover",
            ApiToken = "api-token",
            UserKey = "user-key",
        }))).Id;

        IActionResult result = await _controller.TestProvider(NotificationProviderType.Pushover, ToJson(new TestPushoverProviderRequest
        {
            ApiToken = "••••••••",
            UserKey = "••••••••",
            ProviderId = id,
        }));

        result.ShouldBeOfType<OkObjectResult>();
    }

    #endregion

    #region Gotify

    [Fact]
    public async Task CreateGotifyProvider_PersistsTheDownloadStoppedEvent()
    {
        CreateGotifyProviderRequest request = new()
        {
            Name = "Gotify",
            ServerUrl = "https://gotify.example.com",
            ApplicationToken = "app-token",
            OnDownloadStopped = true,
        };

        NotificationProviderResponse provider = Created(
            await _controller.CreateProvider(NotificationProviderType.Gotify, ToJson(request)));

        provider.Type.ShouldBe(NotificationProviderType.Gotify);
        provider.Events.OnDownloadStopped.ShouldBeTrue();
    }

    [Fact]
    public async Task UpdateGotifyProvider_ChangesTheDownloadStoppedEvent()
    {
        Guid id = Created(await _controller.CreateProvider(NotificationProviderType.Gotify, ToJson(new CreateGotifyProviderRequest
        {
            Name = "Gotify",
            ServerUrl = "https://gotify.example.com",
            ApplicationToken = "app-token",
            OnDownloadStopped = false,
        }))).Id;

        NotificationProviderResponse provider = Updated(await _controller.UpdateProvider(NotificationProviderType.Gotify, id,
            ToJson(new UpdateGotifyProviderRequest
            {
                Name = "Gotify",
                ServerUrl = "https://gotify.example.com",
                ApplicationToken = "app-token",
                OnDownloadStopped = true,
            })));

        provider.Events.OnDownloadStopped.ShouldBeTrue();
        await ShouldBeStampedNow(provider.Id);
    }

    [Fact]
    public async Task CreateGotifyProvider_WithPlaceholderApplicationToken_ReturnsTheFieldSpecificMessage()
    {
        IActionResult result = await _controller.CreateProvider(NotificationProviderType.Gotify, ToJson(new CreateGotifyProviderRequest
        {
            Name = "Gotify",
            ServerUrl = "https://gotify.example.com",
            ApplicationToken = "••••••••",
        }));

        Problem(result).Detail.ShouldBe("Application token cannot be a placeholder value");
    }

    [Fact]
    public async Task UpdateGotifyProvider_WithPlaceholderApplicationToken_PreservesTheExistingTokenButUpdatesServerUrl()
    {
        Guid id = Created(await _controller.CreateProvider(NotificationProviderType.Gotify, ToJson(new CreateGotifyProviderRequest
        {
            Name = "Gotify",
            ServerUrl = "https://gotify.example.com",
            ApplicationToken = "app-token",
        }))).Id;

        await _controller.UpdateProvider(NotificationProviderType.Gotify, id, ToJson(new UpdateGotifyProviderRequest
        {
            Name = "Gotify",
            ServerUrl = "https://gotify.example.com/new",
            ApplicationToken = "••••••••",
        }));

        GotifyConfig stored = (await _dataContext.NotificationConfigs
            .AsNoTracking()
            .Include(p => p.GotifyConfiguration)
            .FirstAsync(p => p.Id == id)).GotifyConfiguration!;

        stored.ApplicationToken.ShouldBe("app-token");
        stored.ServerUrl.ShouldBe("https://gotify.example.com/new");
    }

    [Fact]
    public async Task TestGotifyProvider_WithPlaceholderApplicationTokenAndNoProviderId_ReturnsTheFieldSpecificMessage()
    {
        IActionResult result = await _controller.TestProvider(NotificationProviderType.Gotify, ToJson(new TestGotifyProviderRequest
        {
            ServerUrl = "https://gotify.example.com",
            ApplicationToken = "••••••••",
        }));

        Problem(result).Detail.ShouldBe("Application token cannot be a placeholder value");
    }

    [Fact]
    public async Task TestGotifyProvider_WithRealValues_SendsSuccessfully()
    {
        IActionResult result = await _controller.TestProvider(NotificationProviderType.Gotify, ToJson(new TestGotifyProviderRequest
        {
            ServerUrl = "https://gotify.example.com",
            ApplicationToken = "app-token",
        }));

        result.ShouldBeOfType<OkObjectResult>();
        await AssertTestNotificationSentAsync();
    }

    [Fact]
    public async Task TestGotifyProvider_WithPlaceholderApplicationTokenAndProviderId_UsesTheStoredToken()
    {
        Guid id = Created(await _controller.CreateProvider(NotificationProviderType.Gotify, ToJson(new CreateGotifyProviderRequest
        {
            Name = "Gotify",
            ServerUrl = "https://gotify.example.com",
            ApplicationToken = "app-token",
        }))).Id;

        IActionResult result = await _controller.TestProvider(NotificationProviderType.Gotify, ToJson(new TestGotifyProviderRequest
        {
            ServerUrl = "https://gotify.example.com",
            ApplicationToken = "••••••••",
            ProviderId = id,
        }));

        result.ShouldBeOfType<OkObjectResult>();
    }

    #endregion

    #region Webhook

    private async Task<Guid> CreateWebhook(string url = "http://homeassistant.local:8123/api/webhook/abc", List<string>? headers = null)
    {
        return Created(await _controller.CreateProvider(NotificationProviderType.Webhook, ToJson(new CreateWebhookProviderRequest
        {
            Name = "Webhook",
            Url = url,
            Method = WebhookMethod.Put,
            Headers = headers ?? ["X-Api-Key: secret", "Authorization: Bearer token"],
        }))).Id;
    }

    private async Task<WebhookConfig> StoredWebhook(Guid id)
    {
        return (await _dataContext.NotificationConfigs
            .AsNoTracking()
            .Include(p => p.WebhookConfiguration)
            .FirstAsync(p => p.Id == id)).WebhookConfiguration!;
    }

    [Fact]
    public async Task CreateWebhookProvider_PersistsUrlMethodAndHeaders()
    {
        Guid id = await CreateWebhook();

        WebhookConfig stored = await StoredWebhook(id);

        stored.Url.ShouldBe("http://homeassistant.local:8123/api/webhook/abc");
        stored.Method.ShouldBe(WebhookMethod.Put);
        stored.Headers.ShouldBe(["X-Api-Key: secret", "Authorization: Bearer token"]);
    }

    [Fact]
    public async Task CreateWebhookProvider_WithPlaceholderUrl_ReturnsTheFieldSpecificMessage()
    {
        IActionResult result = await _controller.CreateProvider(NotificationProviderType.Webhook, ToJson(new CreateWebhookProviderRequest
        {
            Name = "Webhook",
            Url = "••••••••",
        }));

        Problem(result).Detail.ShouldBe("Webhook URL cannot be a placeholder value");
    }

    [Fact]
    public async Task CreateWebhookProvider_WithPlaceholderHeaderValue_ReturnsBadRequest()
    {
        IActionResult result = await _controller.CreateProvider(NotificationProviderType.Webhook, ToJson(new CreateWebhookProviderRequest
        {
            Name = "Webhook",
            Url = "http://homeassistant.local:8123/api/webhook/abc",
            Headers = ["X-Api-Key: ••••••••"],
        }));

        Problem(result).Status.ShouldBe(400);
        Problem(result).Detail.ShouldBe("Webhook header values cannot be placeholder values");
    }

    [Fact]
    public async Task UpdateWebhookProvider_WithMaskedUrl_KeepsTheStoredUrl()
    {
        Guid id = await CreateWebhook();

        await _controller.UpdateProvider(NotificationProviderType.Webhook, id, ToJson(new UpdateWebhookProviderRequest
        {
            Name = "Webhook",
            Url = "••••••••",
            Method = WebhookMethod.Post,
            Headers = ["X-Api-Key: ••••••••", "Authorization: ••••••••"],
        }));

        WebhookConfig stored = await StoredWebhook(id);

        stored.Url.ShouldBe("http://homeassistant.local:8123/api/webhook/abc");
        stored.Method.ShouldBe(WebhookMethod.Post);
    }

    [Fact]
    public async Task UpdateWebhookProvider_WithMaskedHeaders_MergesStoredValuesByName()
    {
        Guid id = await CreateWebhook();

        await _controller.UpdateProvider(NotificationProviderType.Webhook, id, ToJson(new UpdateWebhookProviderRequest
        {
            Name = "Webhook",
            Url = "••••••••",
            Headers = ["authorization: ••••••••", "X-New: fresh", "X-Api-Key: ••••••••"],
        }));

        WebhookConfig stored = await StoredWebhook(id);

        stored.Headers.ShouldBe(["Authorization: Bearer token", "X-New: fresh", "X-Api-Key: secret"]);
    }

    [Fact]
    public async Task UpdateWebhookProvider_WithMaskedHeaderOfUnknownName_ThrowsValidationError()
    {
        Guid id = await CreateWebhook();

        CustomValidationException exception = await Should.ThrowAsync<CustomValidationException>(() =>
            _controller.UpdateProvider(NotificationProviderType.Webhook, id, ToJson(new UpdateWebhookProviderRequest
            {
                Name = "Webhook",
                Url = "••••••••",
                Headers = ["X-Missing: ••••••••"],
            })));

        exception.Message.ShouldContain("X-Missing");
    }

    [Fact]
    public async Task TestWebhookProvider_WithMaskedHeaderAndNoProviderId_ReturnsBadRequest()
    {
        IActionResult result = await _controller.TestProvider(NotificationProviderType.Webhook, ToJson(new TestWebhookProviderRequest
        {
            Url = "http://homeassistant.local:8123/api/webhook/abc",
            Headers = ["X-Api-Key: ••••••••"],
        }));

        Problem(result).Status.ShouldBe(400);
    }

    [Fact]
    public async Task TestWebhookProvider_WithMaskedValuesAndProviderId_UsesTheStoredValues()
    {
        Guid id = await CreateWebhook();

        IActionResult result = await _controller.TestProvider(NotificationProviderType.Webhook, ToJson(new TestWebhookProviderRequest
        {
            Url = "••••••••",
            Headers = ["X-Api-Key: ••••••••"],
            ProviderId = id,
        }));

        result.ShouldBeOfType<OkObjectResult>();
        _providerFactory.Received().CreateProvider(Arg.Is<NotificationProviderDto>(dto =>
            ((WebhookConfig)dto.Configuration).Url == "http://homeassistant.local:8123/api/webhook/abc" &&
            ((WebhookConfig)dto.Configuration).Headers.SequenceEqual(new[] { "X-Api-Key: secret" })));
    }

    [Fact]
    public async Task TestWebhookProvider_WithRealValues_SendsSuccessfully()
    {
        IActionResult result = await _controller.TestProvider(NotificationProviderType.Webhook, ToJson(new TestWebhookProviderRequest
        {
            Url = "http://homeassistant.local:8123/api/webhook/abc",
            Headers = ["X-Api-Key: secret"],
        }));

        result.ShouldBeOfType<OkObjectResult>();
        await AssertTestNotificationSentAsync();
    }

    [Fact]
    public async Task DeleteWebhookProvider_RemovesTheConfigRow()
    {
        Guid id = await CreateWebhook();

        await _controller.DeleteNotificationProvider(id);

        (await _dataContext.WebhookConfigs.CountAsync()).ShouldBe(0);
    }

    #endregion

    #region Email

    private async Task<Guid> CreateEmail(string? password = "smtp-secret")
    {
        return Created(await _controller.CreateProvider(NotificationProviderType.Email, ToJson(new CreateEmailProviderRequest
        {
            Name = "Email",
            Host = "smtp.example.com",
            Port = 465,
            Encryption = EmailEncryption.Always,
            Username = "user",
            Password = password,
            From = "Cleanuparr <cleanuparr@example.com>",
            To = ["admin@example.com", "ops@example.com"],
        }))).Id;
    }

    private async Task<EmailConfig> StoredEmail(Guid id)
    {
        return (await _dataContext.NotificationConfigs
            .AsNoTracking()
            .Include(p => p.EmailConfiguration)
            .FirstAsync(p => p.Id == id)).EmailConfiguration!;
    }

    [Fact]
    public async Task CreateEmailProvider_PersistsAllFields()
    {
        Guid id = await CreateEmail();

        EmailConfig stored = await StoredEmail(id);

        stored.Host.ShouldBe("smtp.example.com");
        stored.Port.ShouldBe(465);
        stored.Encryption.ShouldBe(EmailEncryption.Always);
        stored.Username.ShouldBe("user");
        stored.Password.ShouldBe("smtp-secret");
        stored.From.ShouldBe("Cleanuparr <cleanuparr@example.com>");
        stored.To.ShouldBe(["admin@example.com", "ops@example.com"]);
    }

    [Fact]
    public async Task CreateEmailProvider_WithPlaceholderPassword_ReturnsTheFieldSpecificMessage()
    {
        IActionResult result = await _controller.CreateProvider(NotificationProviderType.Email, ToJson(new CreateEmailProviderRequest
        {
            Name = "Email",
            Host = "smtp.example.com",
            Username = "user",
            Password = "••••••••",
            From = "cleanuparr@example.com",
            To = ["admin@example.com"],
        }));

        Problem(result).Detail.ShouldBe("Email password cannot be a placeholder value");
    }

    [Fact]
    public async Task CreateEmailProvider_WithBadRecipient_ThrowsValidationError()
    {
        CustomValidationException exception = await Should.ThrowAsync<CustomValidationException>(() =>
            _controller.CreateProvider(NotificationProviderType.Email, ToJson(new CreateEmailProviderRequest
            {
                Name = "Email",
                Host = "smtp.example.com",
                From = "cleanuparr@example.com",
                To = ["not an address"],
            })));

        exception.Message.ShouldContain("not an address");
    }

    [Fact]
    public async Task UpdateEmailProvider_WithMaskedPassword_KeepsTheStoredPassword()
    {
        Guid id = await CreateEmail();

        await _controller.UpdateProvider(NotificationProviderType.Email, id, ToJson(new UpdateEmailProviderRequest
        {
            Name = "Email",
            Host = "smtp.example.com",
            Port = 465,
            Encryption = EmailEncryption.Preferred,
            Username = "user",
            Password = "••••••••",
            From = "cleanuparr@example.com",
            To = ["admin@example.com"],
        }));

        EmailConfig stored = await StoredEmail(id);

        stored.Password.ShouldBe("smtp-secret");
        stored.Host.ShouldBe("smtp.example.com");
        stored.To.ShouldBe(["admin@example.com"]);
    }

    [Fact]
    public async Task UpdateEmailProvider_WithNewPassword_ReplacesTheStoredPassword()
    {
        Guid id = await CreateEmail();

        await _controller.UpdateProvider(NotificationProviderType.Email, id, ToJson(new UpdateEmailProviderRequest
        {
            Name = "Email",
            Host = "smtp.example.com",
            Username = "user",
            Password = "fresh",
            From = "cleanuparr@example.com",
            To = ["admin@example.com"],
        }));

        (await StoredEmail(id)).Password.ShouldBe("fresh");
    }

    [Fact]
    public async Task TestEmailProvider_WithMaskedPasswordAndNoProviderId_ReturnsBadRequest()
    {
        IActionResult result = await _controller.TestProvider(NotificationProviderType.Email, ToJson(new TestEmailProviderRequest
        {
            Host = "smtp.example.com",
            Username = "user",
            Password = "••••••••",
            From = "cleanuparr@example.com",
            To = ["admin@example.com"],
        }));

        Problem(result).Status.ShouldBe(400);
    }

    [Fact]
    public async Task TestEmailProvider_WithMaskedPasswordAndProviderId_UsesTheStoredPassword()
    {
        Guid id = await CreateEmail();

        IActionResult result = await _controller.TestProvider(NotificationProviderType.Email, ToJson(new TestEmailProviderRequest
        {
            Host = "smtp.example.com",
            Port = 465,
            Username = "user",
            Password = "••••••••",
            From = "cleanuparr@example.com",
            To = ["admin@example.com"],
            ProviderId = id,
        }));

        result.ShouldBeOfType<OkObjectResult>();
        _providerFactory.Received().CreateProvider(Arg.Is<NotificationProviderDto>(dto =>
            ((EmailConfig)dto.Configuration).Password == "smtp-secret"));
        await AssertTestNotificationSentAsync();
    }

    [Fact]
    public async Task DeleteEmailProvider_RemovesTheConfigRow()
    {
        Guid id = await CreateEmail();

        await _controller.DeleteNotificationProvider(id);

        (await _dataContext.EmailConfigs.CountAsync()).ShouldBe(0);
    }

    #endregion

    [Fact]
    public async Task GetNotificationProviders_LeavesOutUnknownProviderTypes()
    {
        await _controller.CreateProvider(NotificationProviderType.Gotify, ToJson(new CreateGotifyProviderRequest
        {
            Name = "Gotify",
            ServerUrl = "https://gotify.example.com",
            ApplicationToken = "app-token",
        }));
        _dataContext.NotificationConfigs.Add(new NotificationConfig
        {
            Name = "Future provider",
            Type = NotificationProviderType.Gotify,
        });
        await _dataContext.SaveChangesAsync();
        // A newer version can write a type this build only knows as the sentinel.
        await _dataContext.Database.ExecuteSqlRawAsync(
            "UPDATE notification_configs SET type = 'fromthefuture' WHERE name = 'Future provider'");

        NotificationProvidersResponse response = (await _controller.GetNotificationProviders())
            .ShouldBeOfType<OkObjectResult>().Value.ShouldBeOfType<NotificationProvidersResponse>();

        NotificationProviderResponse provider = response.Providers.ShouldHaveSingleItem();
        provider.Name.ShouldBe("Gotify");
        provider.Type.ShouldBe(NotificationProviderType.Gotify);
    }

    [Fact]
    public async Task GetNotificationProviders_ReturnsTheDownloadStoppedEvent()
    {
        await _controller.CreateProvider(NotificationProviderType.Gotify, ToJson(new CreateGotifyProviderRequest
        {
            Name = "Gotify",
            ServerUrl = "https://gotify.example.com",
            ApplicationToken = "app-token",
            OnDownloadStopped = true,
        }));

        NotificationProvidersResponse response = (await _controller.GetNotificationProviders())
            .ShouldBeOfType<OkObjectResult>().Value.ShouldBeOfType<NotificationProvidersResponse>();

        response.Providers.ShouldHaveSingleItem().Events.OnDownloadStopped.ShouldBeTrue();
    }

    [Fact]
    public async Task CreateGotifyProvider_WithoutEvents_LeavesDownloadStoppedDisabled()
    {
        NotificationProviderResponse provider = Created(await _controller.CreateProvider(NotificationProviderType.Gotify,
            ToJson(new CreateGotifyProviderRequest
            {
                Name = "Gotify",
                ServerUrl = "https://gotify.example.com",
                ApplicationToken = "app-token",
            })));

        provider.Events.OnDownloadStopped.ShouldBeFalse();
    }

    [Fact]
    public async Task CreateProvider_DuplicateName_ReturnsBadRequest()
    {
        await _controller.CreateProvider(NotificationProviderType.Gotify, ToJson(new CreateGotifyProviderRequest
        {
            Name = "Gotify",
            ServerUrl = "https://gotify.example.com",
            ApplicationToken = "app-token",
        }));

        IActionResult result = await _controller.CreateProvider(NotificationProviderType.Gotify, ToJson(new CreateGotifyProviderRequest
        {
            Name = "Gotify",
            ServerUrl = "https://gotify.example.com",
            ApplicationToken = "app-token-2",
        }));

        Problem(result).Detail.ShouldBe("A provider with this name already exists");
    }

    [Fact]
    public async Task CreateProvider_MissingName_ReturnsBadRequest()
    {
        IActionResult result = await _controller.CreateProvider(NotificationProviderType.Gotify, ToJson(new CreateGotifyProviderRequest
        {
            Name = "",
            ServerUrl = "https://gotify.example.com",
            ApplicationToken = "app-token",
        }));

        Problem(result).Detail.ShouldBe("Provider name is required");
    }

    [Fact]
    public async Task CreateProvider_UnsupportedType_ReturnsNotFound()
    {
        IActionResult result = await _controller.CreateProvider((NotificationProviderType)999, ToJson(new CreateGotifyProviderRequest
        {
            Name = "Gotify",
            ServerUrl = "https://gotify.example.com",
            ApplicationToken = "app-token",
        }));

        result.ShouldBeOfType<ObjectResult>().StatusCode.ShouldBe(404);
    }

    #region UpdateProvider

    [Fact]
    public async Task UpdateProvider_UnsupportedType_ReturnsNotFound()
    {
        IActionResult result = await _controller.UpdateProvider((NotificationProviderType)999, Guid.NewGuid(), ToJson(new UpdateGotifyProviderRequest
        {
            Name = "Gotify",
            ServerUrl = "https://gotify.example.com",
            ApplicationToken = "app-token",
        }));

        result.ShouldBeOfType<ObjectResult>().StatusCode.ShouldBe(404);
    }

    [Fact]
    public async Task UpdateProvider_UnknownId_ReturnsNotFound()
    {
        IActionResult result = await _controller.UpdateProvider(NotificationProviderType.Gotify, Guid.NewGuid(), ToJson(new UpdateGotifyProviderRequest
        {
            Name = "Gotify",
            ServerUrl = "https://gotify.example.com",
            ApplicationToken = "app-token",
        }));

        result.ShouldBeOfType<ObjectResult>().StatusCode.ShouldBe(404);
    }

    [Fact]
    public async Task UpdateProvider_MissingName_ReturnsBadRequest()
    {
        Guid id = Created(await _controller.CreateProvider(NotificationProviderType.Gotify, ToJson(new CreateGotifyProviderRequest
        {
            Name = "Gotify",
            ServerUrl = "https://gotify.example.com",
            ApplicationToken = "app-token",
        }))).Id;

        IActionResult result = await _controller.UpdateProvider(NotificationProviderType.Gotify, id, ToJson(new UpdateGotifyProviderRequest
        {
            Name = "",
            ServerUrl = "https://gotify.example.com",
            ApplicationToken = "app-token",
        }));

        Problem(result).Detail.ShouldBe("Provider name is required");
    }

    [Fact]
    public async Task UpdateProvider_DuplicateName_ReturnsBadRequest()
    {
        await _controller.CreateProvider(NotificationProviderType.Gotify, ToJson(new CreateGotifyProviderRequest
        {
            Name = "Gotify",
            ServerUrl = "https://gotify.example.com",
            ApplicationToken = "app-token",
        }));

        Guid id = Created(await _controller.CreateProvider(NotificationProviderType.Gotify, ToJson(new CreateGotifyProviderRequest
        {
            Name = "Gotify-2",
            ServerUrl = "https://gotify.example.com",
            ApplicationToken = "app-token-2",
        }))).Id;

        IActionResult result = await _controller.UpdateProvider(NotificationProviderType.Gotify, id, ToJson(new UpdateGotifyProviderRequest
        {
            Name = "Gotify",
            ServerUrl = "https://gotify.example.com",
            ApplicationToken = "app-token-2",
        }));

        Problem(result).Detail.ShouldBe("A provider with this name already exists");
    }

    #endregion

    #region DeleteNotificationProvider

    [Fact]
    public async Task DeleteNotificationProvider_RemovesProvider()
    {
        Guid id = Created(await _controller.CreateProvider(NotificationProviderType.Gotify, ToJson(new CreateGotifyProviderRequest
        {
            Name = "Gotify",
            ServerUrl = "https://gotify.example.com",
            ApplicationToken = "app-token",
        }))).Id;

        IActionResult result = await _controller.DeleteNotificationProvider(id);

        result.ShouldBeOfType<NoContentResult>();
        (await _dataContext.NotificationConfigs.CountAsync()).ShouldBe(0);
    }

    [Fact]
    public async Task DeleteNotificationProvider_UnknownId_ReturnsNotFound()
    {
        IActionResult result = await _controller.DeleteNotificationProvider(Guid.NewGuid());

        result.ShouldBeOfType<ObjectResult>().StatusCode.ShouldBe(404);
    }

    #endregion

    #region TestProvider

    [Fact]
    public async Task TestProvider_UnsupportedType_ReturnsNotFound()
    {
        IActionResult result = await _controller.TestProvider((NotificationProviderType)999, ToJson(new TestGotifyProviderRequest
        {
            ServerUrl = "https://gotify.example.com",
            ApplicationToken = "app-token",
        }));

        result.ShouldBeOfType<ObjectResult>().StatusCode.ShouldBe(404);
    }

    [Fact]
    public async Task TestProvider_SendFailure_ThrowsTheTranslatedException()
    {
        INotificationProvider failingProvider = Substitute.For<INotificationProvider>();
        failingProvider.SendNotificationAsync(Arg.Any<NotificationContext>())
            .ThrowsAsync(new InvalidOperationException("connection refused"));
        _providerFactory.CreateProvider(Arg.Any<NotificationProviderDto>()).Returns(failingProvider);

        NotificationTestException exception = await Should.ThrowAsync<NotificationTestException>(
            () => _controller.TestProvider(NotificationProviderType.Gotify, ToJson(new TestGotifyProviderRequest
            {
                ServerUrl = "https://gotify.example.com",
                ApplicationToken = "app-token",
            })));

        exception.Message.ShouldBe("Test failed: connection refused");
    }

    [Fact]
    public async Task TestProvider_WithPlaceholderFieldAndUnknownProviderId_ReturnsTheFieldSpecificMessage()
    {
        IActionResult result = await _controller.TestProvider(NotificationProviderType.Gotify, ToJson(new TestGotifyProviderRequest
        {
            ServerUrl = "https://gotify.example.com",
            ApplicationToken = "••••••••",
            ProviderId = Guid.NewGuid(),
        }));

        Problem(result).Detail.ShouldBe("Application token cannot be a placeholder value");
    }

    #endregion

    #region GetAppriseCliStatus

    [Fact]
    public async Task GetAppriseCliStatus_WhenDetectorReturnsVersion_ReturnsAvailableAndVersion()
    {
        _appriseCliDetector.GetAppriseVersionAsync().Returns("1.2.3");

        object value = (await _controller.GetAppriseCliStatus()).ShouldBeOfType<OkObjectResult>().Value!;

        value.GetType().GetProperty("Available")!.GetValue(value).ShouldBe(true);
        value.GetType().GetProperty("Version")!.GetValue(value).ShouldBe("1.2.3");
    }

    [Fact]
    public async Task GetAppriseCliStatus_WhenDetectorReturnsNull_ReturnsNotAvailable()
    {
        _appriseCliDetector.GetAppriseVersionAsync().Returns((string?)null);

        object value = (await _controller.GetAppriseCliStatus()).ShouldBeOfType<OkObjectResult>().Value!;

        value.GetType().GetProperty("Available")!.GetValue(value).ShouldBe(false);
        value.GetType().GetProperty("Version")!.GetValue(value).ShouldBeNull();
    }

    #endregion

    #region Server address changes

    [Fact]
    public async Task UpdateGotifyProvider_PlaceholderTokenWithChangedHost_ThrowsWithoutSaving()
    {
        Guid id = Created(await _controller.CreateProvider(NotificationProviderType.Gotify, ToJson(new CreateGotifyProviderRequest
        {
            Name = "Gotify",
            ServerUrl = "https://gotify.example.com",
            ApplicationToken = "app-token",
        }))).Id;

        CustomValidationException exception = await Should.ThrowAsync<CustomValidationException>(() =>
            _controller.UpdateProvider(NotificationProviderType.Gotify, id, ToJson(new UpdateGotifyProviderRequest
            {
                Name = "Gotify",
                ServerUrl = "https://other.example.com",
                ApplicationToken = "••••••••",
            })));

        exception.Message.ShouldBe("Enter the application token again, because the server address changed");
        GotifyConfig stored = (await _dataContext.NotificationConfigs
            .AsNoTracking()
            .Include(p => p.GotifyConfiguration)
            .FirstAsync(p => p.Id == id)).GotifyConfiguration!;
        stored.ServerUrl.ShouldBe("https://gotify.example.com");
        stored.ApplicationToken.ShouldBe("app-token");
    }

    [Fact]
    public async Task UpdateGotifyProvider_PlaceholderTokenWithChangedPath_KeepsStoredToken()
    {
        Guid id = Created(await _controller.CreateProvider(NotificationProviderType.Gotify, ToJson(new CreateGotifyProviderRequest
        {
            Name = "Gotify",
            ServerUrl = "https://gotify.example.com",
            ApplicationToken = "app-token",
        }))).Id;

        IActionResult result = await _controller.UpdateProvider(NotificationProviderType.Gotify, id, ToJson(new UpdateGotifyProviderRequest
        {
            Name = "Gotify",
            ServerUrl = "https://gotify.example.com/new",
            ApplicationToken = "••••••••",
        }));

        result.ShouldBeOfType<OkObjectResult>();
        GotifyConfig stored = (await _dataContext.NotificationConfigs
            .AsNoTracking()
            .Include(p => p.GotifyConfiguration)
            .FirstAsync(p => p.Id == id)).GotifyConfiguration!;
        stored.ServerUrl.ShouldBe("https://gotify.example.com/new");
        stored.ApplicationToken.ShouldBe("app-token");
    }

    [Fact]
    public async Task TestGotifyProvider_PlaceholderTokenWithChangedHost_ReturnsBadRequestWithoutSending()
    {
        Guid id = Created(await _controller.CreateProvider(NotificationProviderType.Gotify, ToJson(new CreateGotifyProviderRequest
        {
            Name = "Gotify",
            ServerUrl = "https://gotify.example.com",
            ApplicationToken = "app-token",
        }))).Id;

        IActionResult result = await _controller.TestProvider(NotificationProviderType.Gotify, ToJson(new TestGotifyProviderRequest
        {
            ServerUrl = "https://other.example.com",
            ApplicationToken = "••••••••",
            ProviderId = id,
        }));

        Problem(result).Detail.ShouldBe("Enter the application token again, because the server address changed");
        _providerFactory.DidNotReceive().CreateProvider(Arg.Any<NotificationProviderDto>());
    }

    [Fact]
    public async Task TestGotifyProvider_PlaceholderTokenWithChangedPath_UsesStoredToken()
    {
        Guid id = Created(await _controller.CreateProvider(NotificationProviderType.Gotify, ToJson(new CreateGotifyProviderRequest
        {
            Name = "Gotify",
            ServerUrl = "https://gotify.example.com",
            ApplicationToken = "app-token",
        }))).Id;

        IActionResult result = await _controller.TestProvider(NotificationProviderType.Gotify, ToJson(new TestGotifyProviderRequest
        {
            ServerUrl = "https://gotify.example.com/new",
            ApplicationToken = "••••••••",
            ProviderId = id,
        }));

        result.ShouldBeOfType<OkObjectResult>();
        _providerFactory.Received().CreateProvider(Arg.Is<NotificationProviderDto>(dto =>
            ((GotifyConfig)dto.Configuration).ApplicationToken == "app-token" &&
            ((GotifyConfig)dto.Configuration).ServerUrl == "https://gotify.example.com/new"));
    }

    [Fact]
    public async Task UpdateNtfyProvider_PlaceholderPasswordWithChangedHost_ThrowsWithoutSaving()
    {
        Guid id = Created(await _controller.CreateProvider(NotificationProviderType.Ntfy, ToJson(new CreateNtfyProviderRequest
        {
            Name = "Ntfy",
            ServerUrl = "https://ntfy.sh",
            Topics = ["cleanuparr"],
            Password = "password",
        }))).Id;

        CustomValidationException exception = await Should.ThrowAsync<CustomValidationException>(() =>
            _controller.UpdateProvider(NotificationProviderType.Ntfy, id, ToJson(new UpdateNtfyProviderRequest
            {
                Name = "Ntfy",
                ServerUrl = "https://ntfy.example.com",
                Topics = ["cleanuparr"],
                Password = "••••••••",
            })));

        exception.Message.ShouldBe("Enter the password again, because the server address changed");
        NtfyConfig stored = (await _dataContext.NotificationConfigs
            .AsNoTracking()
            .Include(p => p.NtfyConfiguration)
            .FirstAsync(p => p.Id == id)).NtfyConfiguration!;
        stored.ServerUrl.ShouldBe("https://ntfy.sh");
        stored.Password.ShouldBe("password");
    }

    [Fact]
    public async Task UpdateNtfyProvider_PlaceholderAccessTokenWithChangedHost_ThrowsWithoutSaving()
    {
        Guid id = Created(await _controller.CreateProvider(NotificationProviderType.Ntfy, ToJson(new CreateNtfyProviderRequest
        {
            Name = "Ntfy",
            ServerUrl = "https://ntfy.sh",
            Topics = ["cleanuparr"],
            AuthenticationType = NtfyAuthenticationType.AccessToken,
            AccessToken = "access-token",
        }))).Id;

        CustomValidationException exception = await Should.ThrowAsync<CustomValidationException>(() =>
            _controller.UpdateProvider(NotificationProviderType.Ntfy, id, ToJson(new UpdateNtfyProviderRequest
            {
                Name = "Ntfy",
                ServerUrl = "https://ntfy.example.com",
                Topics = ["cleanuparr"],
                AuthenticationType = NtfyAuthenticationType.AccessToken,
                AccessToken = "••••••••",
            })));

        exception.Message.ShouldBe("Enter the access token again, because the server address changed");
        NtfyConfig stored = (await _dataContext.NotificationConfigs
            .AsNoTracking()
            .Include(p => p.NtfyConfiguration)
            .FirstAsync(p => p.Id == id)).NtfyConfiguration!;
        stored.ServerUrl.ShouldBe("https://ntfy.sh");
        stored.AccessToken.ShouldBe("access-token");
    }

    [Fact]
    public async Task UpdateNtfyProvider_PlaceholderSecretsWithChangedPath_KeepsStoredSecrets()
    {
        Guid id = Created(await _controller.CreateProvider(NotificationProviderType.Ntfy, ToJson(new CreateNtfyProviderRequest
        {
            Name = "Ntfy",
            ServerUrl = "https://ntfy.sh",
            Topics = ["cleanuparr"],
            Password = "password",
            AccessToken = "access-token",
        }))).Id;

        IActionResult result = await _controller.UpdateProvider(NotificationProviderType.Ntfy, id, ToJson(new UpdateNtfyProviderRequest
        {
            Name = "Ntfy",
            ServerUrl = "https://ntfy.sh/new",
            Topics = ["cleanuparr"],
            Password = "••••••••",
            AccessToken = "••••••••",
        }));

        result.ShouldBeOfType<OkObjectResult>();
        NtfyConfig stored = (await _dataContext.NotificationConfigs
            .AsNoTracking()
            .Include(p => p.NtfyConfiguration)
            .FirstAsync(p => p.Id == id)).NtfyConfiguration!;
        stored.ServerUrl.ShouldBe("https://ntfy.sh/new");
        stored.Password.ShouldBe("password");
        stored.AccessToken.ShouldBe("access-token");
    }

    [Fact]
    public async Task TestNtfyProvider_PlaceholderSecretsWithChangedHost_ReturnsBadRequestWithoutSending()
    {
        Guid id = Created(await _controller.CreateProvider(NotificationProviderType.Ntfy, ToJson(new CreateNtfyProviderRequest
        {
            Name = "Ntfy",
            ServerUrl = "https://ntfy.sh",
            Topics = ["cleanuparr"],
            Password = "password",
            AccessToken = "access-token",
        }))).Id;

        IActionResult result = await _controller.TestProvider(NotificationProviderType.Ntfy, ToJson(new TestNtfyProviderRequest
        {
            ServerUrl = "https://ntfy.example.com",
            Topics = ["cleanuparr"],
            Password = "••••••••",
            AccessToken = "••••••••",
            ProviderId = id,
        }));

        Problem(result).Detail.ShouldBe("Enter the password again, because the server address changed");
        _providerFactory.DidNotReceive().CreateProvider(Arg.Any<NotificationProviderDto>());
    }

    [Fact]
    public async Task TestNtfyProvider_PlaceholderSecretsWithChangedPath_UsesStoredSecrets()
    {
        Guid id = Created(await _controller.CreateProvider(NotificationProviderType.Ntfy, ToJson(new CreateNtfyProviderRequest
        {
            Name = "Ntfy",
            ServerUrl = "https://ntfy.sh",
            Topics = ["cleanuparr"],
            Password = "password",
            AccessToken = "access-token",
        }))).Id;

        IActionResult result = await _controller.TestProvider(NotificationProviderType.Ntfy, ToJson(new TestNtfyProviderRequest
        {
            ServerUrl = "https://ntfy.sh/new",
            Topics = ["cleanuparr"],
            Password = "••••••••",
            AccessToken = "••••••••",
            ProviderId = id,
        }));

        result.ShouldBeOfType<OkObjectResult>();
        _providerFactory.Received().CreateProvider(Arg.Is<NotificationProviderDto>(dto =>
            ((NtfyConfig)dto.Configuration).Password == "password" &&
            ((NtfyConfig)dto.Configuration).AccessToken == "access-token" &&
            ((NtfyConfig)dto.Configuration).ServerUrl == "https://ntfy.sh/new"));
    }

    [Fact]
    public async Task UpdateAppriseProvider_PlaceholderKeyWithChangedHost_ThrowsWithoutSaving()
    {
        Guid id = Created(await _controller.CreateProvider(NotificationProviderType.Apprise, ToJson(new CreateAppriseProviderRequest
        {
            Name = "Apprise",
            Mode = AppriseMode.Api,
            Url = "https://apprise.example.com",
            Key = "config-key",
        }))).Id;

        CustomValidationException exception = await Should.ThrowAsync<CustomValidationException>(() =>
            _controller.UpdateProvider(NotificationProviderType.Apprise, id, ToJson(new UpdateAppriseProviderRequest
            {
                Name = "Apprise",
                Mode = AppriseMode.Api,
                Url = "https://other.example.com",
                Key = "••••••••",
            })));

        exception.Message.ShouldBe("Enter the key again, because the server address changed");
        AppriseConfig stored = (await _dataContext.NotificationConfigs
            .AsNoTracking()
            .Include(p => p.AppriseConfiguration)
            .FirstAsync(p => p.Id == id)).AppriseConfiguration!;
        stored.Url.ShouldBe("https://apprise.example.com");
        stored.Key.ShouldBe("config-key");
    }

    [Fact]
    public async Task UpdateAppriseProvider_PlaceholderKeyWithChangedPath_KeepsStoredKey()
    {
        Guid id = Created(await _controller.CreateProvider(NotificationProviderType.Apprise, ToJson(new CreateAppriseProviderRequest
        {
            Name = "Apprise",
            Mode = AppriseMode.Api,
            Url = "https://apprise.example.com",
            Key = "config-key",
        }))).Id;

        IActionResult result = await _controller.UpdateProvider(NotificationProviderType.Apprise, id, ToJson(new UpdateAppriseProviderRequest
        {
            Name = "Apprise",
            Mode = AppriseMode.Api,
            Url = "https://apprise.example.com/new",
            Key = "••••••••",
        }));

        result.ShouldBeOfType<OkObjectResult>();
        AppriseConfig stored = (await _dataContext.NotificationConfigs
            .AsNoTracking()
            .Include(p => p.AppriseConfiguration)
            .FirstAsync(p => p.Id == id)).AppriseConfiguration!;
        stored.Url.ShouldBe("https://apprise.example.com/new");
        stored.Key.ShouldBe("config-key");
    }

    [Fact]
    public async Task TestAppriseProvider_PlaceholderKeyWithChangedHost_ReturnsBadRequestWithoutSending()
    {
        Guid id = Created(await _controller.CreateProvider(NotificationProviderType.Apprise, ToJson(new CreateAppriseProviderRequest
        {
            Name = "Apprise",
            Mode = AppriseMode.Api,
            Url = "https://apprise.example.com",
            Key = "config-key",
        }))).Id;

        IActionResult result = await _controller.TestProvider(NotificationProviderType.Apprise, ToJson(new TestAppriseProviderRequest
        {
            Mode = AppriseMode.Api,
            Url = "https://other.example.com",
            Key = "••••••••",
            ProviderId = id,
        }));

        Problem(result).Detail.ShouldBe("Enter the key again, because the server address changed");
        _providerFactory.DidNotReceive().CreateProvider(Arg.Any<NotificationProviderDto>());
    }

    [Fact]
    public async Task TestAppriseProvider_PlaceholderKeyWithChangedPath_UsesStoredKey()
    {
        Guid id = Created(await _controller.CreateProvider(NotificationProviderType.Apprise, ToJson(new CreateAppriseProviderRequest
        {
            Name = "Apprise",
            Mode = AppriseMode.Api,
            Url = "https://apprise.example.com",
            Key = "config-key",
        }))).Id;

        IActionResult result = await _controller.TestProvider(NotificationProviderType.Apprise, ToJson(new TestAppriseProviderRequest
        {
            Mode = AppriseMode.Api,
            Url = "https://apprise.example.com/new",
            Key = "••••••••",
            ProviderId = id,
        }));

        result.ShouldBeOfType<OkObjectResult>();
        _providerFactory.Received().CreateProvider(Arg.Is<NotificationProviderDto>(dto =>
            ((AppriseConfig)dto.Configuration).Key == "config-key" &&
            ((AppriseConfig)dto.Configuration).Url == "https://apprise.example.com/new"));
    }

    [Fact]
    public async Task UpdateEmailProvider_PlaceholderPasswordWithChangedHost_ThrowsWithoutSaving()
    {
        Guid id = await CreateEmail("smtp-secret");

        CustomValidationException exception = await Should.ThrowAsync<CustomValidationException>(() =>
            _controller.UpdateProvider(NotificationProviderType.Email, id, ToJson(new UpdateEmailProviderRequest
            {
                Name = "Email",
                Host = "smtp.other.com",
                Port = 465,
                Encryption = EmailEncryption.Always,
                Username = "user",
                Password = "••••••••",
                From = "Cleanuparr <cleanuparr@example.com>",
                To = ["admin@example.com", "ops@example.com"],
            })));

        exception.Message.ShouldBe("Enter the email password again, because the server address changed");
        EmailConfig stored = await StoredEmail(id);
        stored.Host.ShouldBe("smtp.example.com");
        stored.Password.ShouldBe("smtp-secret");
        stored.To.ShouldBe(["admin@example.com", "ops@example.com"]);
    }

    [Fact]
    public async Task UpdateEmailProvider_PlaceholderPasswordWithChangedPort_ThrowsWithoutSaving()
    {
        Guid id = await CreateEmail("smtp-secret");

        CustomValidationException exception = await Should.ThrowAsync<CustomValidationException>(() =>
            _controller.UpdateProvider(NotificationProviderType.Email, id, ToJson(new UpdateEmailProviderRequest
            {
                Name = "Email",
                Host = "smtp.example.com",
                Port = 587,
                Encryption = EmailEncryption.Always,
                Username = "user",
                Password = "••••••••",
                From = "Cleanuparr <cleanuparr@example.com>",
                To = ["admin@example.com", "ops@example.com"],
            })));

        exception.Message.ShouldBe("Enter the email password again, because the server address changed");
        EmailConfig stored = await StoredEmail(id);
        stored.Port.ShouldBe(465);
        stored.Password.ShouldBe("smtp-secret");
    }

    [Fact]
    public async Task UpdateEmailProvider_PlaceholderPasswordWithSameHostAndPort_KeepsStoredPassword()
    {
        Guid id = await CreateEmail("smtp-secret");

        IActionResult result = await _controller.UpdateProvider(NotificationProviderType.Email, id, ToJson(new UpdateEmailProviderRequest
        {
            Name = "Email",
            Host = "SMTP.EXAMPLE.COM",
            Port = 465,
            Encryption = EmailEncryption.Always,
            Username = "user",
            Password = "••••••••",
            From = "cleanuparr@example.com",
            To = ["admin@example.com"],
        }));

        result.ShouldBeOfType<OkObjectResult>();
        EmailConfig stored = await StoredEmail(id);
        stored.Host.ShouldBe("SMTP.EXAMPLE.COM");
        stored.Password.ShouldBe("smtp-secret");
        stored.To.ShouldBe(["admin@example.com"]);
    }

    [Fact]
    public async Task TestEmailProvider_PlaceholderPasswordWithChangedHost_ReturnsBadRequestWithoutSending()
    {
        Guid id = await CreateEmail("smtp-secret");

        IActionResult result = await _controller.TestProvider(NotificationProviderType.Email, ToJson(new TestEmailProviderRequest
        {
            Host = "smtp.other.com",
            Port = 465,
            Encryption = EmailEncryption.Always,
            Username = "user",
            Password = "••••••••",
            From = "Cleanuparr <cleanuparr@example.com>",
            To = ["admin@example.com", "ops@example.com"],
            ProviderId = id,
        }));

        Problem(result).Detail.ShouldBe("Enter the email password again, because the server address changed");
        _providerFactory.DidNotReceive().CreateProvider(Arg.Any<NotificationProviderDto>());
    }

    [Fact]
    public async Task TestEmailProvider_PlaceholderPasswordWithSameHostAndPort_UsesStoredPassword()
    {
        Guid id = await CreateEmail("smtp-secret");

        IActionResult result = await _controller.TestProvider(NotificationProviderType.Email, ToJson(new TestEmailProviderRequest
        {
            Host = "smtp.example.com",
            Port = 465,
            Encryption = EmailEncryption.Always,
            Username = "user",
            Password = "••••••••",
            From = "Cleanuparr <cleanuparr@example.com>",
            To = ["admin@example.com", "ops@example.com"],
            ProviderId = id,
        }));

        result.ShouldBeOfType<OkObjectResult>();
        _providerFactory.Received().CreateProvider(Arg.Is<NotificationProviderDto>(dto =>
            ((EmailConfig)dto.Configuration).Password == "smtp-secret"));
        await AssertTestNotificationSentAsync();
    }

    [Fact]
    public async Task UpdateWebhookProvider_MaskedHeadersWithChangedHost_ThrowsWithoutSaving()
    {
        Guid id = await CreateWebhook();

        CustomValidationException exception = await Should.ThrowAsync<CustomValidationException>(() =>
            _controller.UpdateProvider(NotificationProviderType.Webhook, id, ToJson(new UpdateWebhookProviderRequest
            {
                Name = "Webhook",
                Url = "http://other.local:8123/api/webhook/abc",
                Method = WebhookMethod.Post,
                Headers = ["X-Api-Key: ••••••••"],
            })));

        exception.Message.ShouldBe("Enter the webhook header values again, because the server address changed");
        WebhookConfig stored = await StoredWebhook(id);
        stored.Url.ShouldBe("http://homeassistant.local:8123/api/webhook/abc");
        stored.Method.ShouldBe(WebhookMethod.Put);
        stored.Headers.ShouldBe(["X-Api-Key: secret", "Authorization: Bearer token"]);
    }

    [Fact]
    public async Task UpdateWebhookProvider_MaskedHeadersWithChangedPath_KeepsStoredHeaders()
    {
        Guid id = await CreateWebhook();

        IActionResult result = await _controller.UpdateProvider(NotificationProviderType.Webhook, id, ToJson(new UpdateWebhookProviderRequest
        {
            Name = "Webhook",
            Url = "http://homeassistant.local:8123/api/webhook/new",
            Method = WebhookMethod.Put,
            Headers = ["X-Api-Key: ••••••••", "Authorization: ••••••••"],
        }));

        result.ShouldBeOfType<OkObjectResult>();
        WebhookConfig stored = await StoredWebhook(id);
        stored.Url.ShouldBe("http://homeassistant.local:8123/api/webhook/new");
        stored.Headers.ShouldBe(["X-Api-Key: secret", "Authorization: Bearer token"]);
    }

    [Fact]
    public async Task TestWebhookProvider_MaskedHeadersWithChangedHost_ReturnsBadRequestWithoutSending()
    {
        Guid id = await CreateWebhook();

        IActionResult result = await _controller.TestProvider(NotificationProviderType.Webhook, ToJson(new TestWebhookProviderRequest
        {
            Url = "http://other.local:8123/api/webhook/abc",
            Headers = ["X-Api-Key: ••••••••"],
            ProviderId = id,
        }));

        Problem(result).Detail.ShouldBe("Enter the webhook header values again, because the server address changed");
        _providerFactory.DidNotReceive().CreateProvider(Arg.Any<NotificationProviderDto>());
    }

    [Fact]
    public async Task TestWebhookProvider_MaskedHeadersWithChangedPath_UsesStoredHeaders()
    {
        Guid id = await CreateWebhook();

        IActionResult result = await _controller.TestProvider(NotificationProviderType.Webhook, ToJson(new TestWebhookProviderRequest
        {
            Url = "http://homeassistant.local:8123/api/webhook/new",
            Headers = ["X-Api-Key: ••••••••"],
            ProviderId = id,
        }));

        result.ShouldBeOfType<OkObjectResult>();
        _providerFactory.Received().CreateProvider(Arg.Is<NotificationProviderDto>(dto =>
            ((WebhookConfig)dto.Configuration).Url == "http://homeassistant.local:8123/api/webhook/new" &&
            ((WebhookConfig)dto.Configuration).Headers.SequenceEqual(new[] { "X-Api-Key: secret" })));
    }

    #endregion

    #region Invalid request bodies

    private static JsonElement NullBody() =>
        JsonSerializer.Deserialize<JsonElement>("null");

    private static JsonElement WrongTypedFieldBody() =>
        JsonSerializer.Deserialize<JsonElement>("""{"Name": 123}""");

    private static JsonElement WrongTypedProviderIdBody() =>
        JsonSerializer.Deserialize<JsonElement>("""{"ProviderId": 123}""");

    [Fact]
    public async Task CreateProvider_NullBody_ReturnsBadRequestWithoutTouchingTheDatabase()
    {
        IActionResult result = await _controller.CreateProvider(NotificationProviderType.Gotify, NullBody());

        Problem(result).Detail.ShouldBe("Invalid request body");
        (await _dataContext.NotificationConfigs.CountAsync()).ShouldBe(0);
    }

    [Fact]
    public async Task CreateProvider_WrongTypedField_ReturnsBadRequestWithoutTouchingTheDatabase()
    {
        IActionResult result = await _controller.CreateProvider(NotificationProviderType.Gotify, WrongTypedFieldBody());

        Problem(result).Detail.ShouldBe("Invalid request body");
        (await _dataContext.NotificationConfigs.CountAsync()).ShouldBe(0);
    }

    [Fact]
    public async Task UpdateProvider_NullBody_ReturnsBadRequestWithoutTouchingTheDatabase()
    {
        Guid id = Created(await _controller.CreateProvider(NotificationProviderType.Gotify, ToJson(new CreateGotifyProviderRequest
        {
            Name = "Gotify",
            ServerUrl = "https://gotify.example.com",
            ApplicationToken = "app-token",
        }))).Id;

        IActionResult result = await _controller.UpdateProvider(NotificationProviderType.Gotify, id, NullBody());

        Problem(result).Detail.ShouldBe("Invalid request body");
        (await _dataContext.NotificationConfigs.AsNoTracking().FirstAsync(p => p.Id == id)).Name.ShouldBe("Gotify");
    }

    [Fact]
    public async Task UpdateProvider_WrongTypedField_ReturnsBadRequestWithoutTouchingTheDatabase()
    {
        Guid id = Created(await _controller.CreateProvider(NotificationProviderType.Gotify, ToJson(new CreateGotifyProviderRequest
        {
            Name = "Gotify",
            ServerUrl = "https://gotify.example.com",
            ApplicationToken = "app-token",
        }))).Id;

        IActionResult result = await _controller.UpdateProvider(NotificationProviderType.Gotify, id, WrongTypedFieldBody());

        Problem(result).Detail.ShouldBe("Invalid request body");
        (await _dataContext.NotificationConfigs.AsNoTracking().FirstAsync(p => p.Id == id)).Name.ShouldBe("Gotify");
    }

    [Fact]
    public async Task TestProvider_NullBody_ReturnsBadRequest()
    {
        IActionResult result = await _controller.TestProvider(NotificationProviderType.Gotify, NullBody());

        Problem(result).Detail.ShouldBe("Invalid request body");
    }

    [Fact]
    public async Task TestProvider_WrongTypedField_ReturnsBadRequest()
    {
        IActionResult result = await _controller.TestProvider(NotificationProviderType.Gotify, WrongTypedProviderIdBody());

        Problem(result).Detail.ShouldBe("Invalid request body");
    }

    #endregion
}

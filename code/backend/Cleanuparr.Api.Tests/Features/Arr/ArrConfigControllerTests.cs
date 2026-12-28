using Cleanuparr.Infrastructure.Health;
using Cleanuparr.Api.Features.Arr.Contracts.Requests;
using Cleanuparr.Api.Features.Arr.Controllers;
using Cleanuparr.Api.Tests.TestHelpers;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Domain.Exceptions;
using Cleanuparr.Infrastructure.Events.Interfaces;
using Cleanuparr.Api.Features.Arr.Contracts.Responses;
using Cleanuparr.Infrastructure.Features.Arr.Interfaces;
using Cleanuparr.Persistence;
using Cleanuparr.Persistence.Models.Configuration.Arr;
using Cleanuparr.Persistence.Models.State;
using Cleanuparr.Shared.Helpers;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Cleanuparr.Api.Tests.Features.Arr;

public class ArrConfigControllerTests : IDisposable
{
    private readonly DataContext _dataContext;
    private readonly EventsContext _eventsContext;
    private readonly IInstanceHealthChecker _healthChecker;
    private readonly IEventPublisher _eventPublisher;
    private readonly ArrConfigController _controller;

    public ArrConfigControllerTests()
    {
        _dataContext = ConfigControllerTestDataFactory.CreateDataContext();
        _eventsContext = ConfigControllerTestDataFactory.CreateEventsContext();
        var logger = Substitute.For<ILogger<ArrConfigController>>();
        _healthChecker = Substitute.For<IInstanceHealthChecker>();
        _eventPublisher = Substitute.For<IEventPublisher>();
        _controller = new ArrConfigController(logger, _dataContext, _eventsContext, _healthChecker, _eventPublisher);
        ConfigControllerTestDataFactory.ConfigureProblemDetails(_controller);
    }

    public void Dispose()
    {
        _dataContext.Dispose();
        _eventsContext.Dispose();
        GC.SuppressFinalize(this);
    }

    #region GET configs

    [Theory]
    [InlineData(InstanceType.Sonarr)]
    [InlineData(InstanceType.Radarr)]
    [InlineData(InstanceType.Lidarr)]
    [InlineData(InstanceType.Readarr)]
    [InlineData(InstanceType.Whisparr)]
    [InlineData(InstanceType.Sportarr)]
    [InlineData(InstanceType.LazyLibrarian)]
    [InlineData(InstanceType.Chaptarr)]
    public async Task GetArrConfig_AllTypes_ReturnOk(InstanceType type)
    {
        // Act
        var result = await DispatchGet(type);

        // Assert
        var ok = result.ShouldBeOfType<OkObjectResult>();
        var dto = ok.Value.ShouldBeOfType<ArrConfigResponse>();
        dto.Type.ShouldBe(type);
    }

    [Fact]
    public async Task GetSonarrConfig_OrdersInstancesByName()
    {
        // Arrange
        var config = await _dataContext.ArrConfigs.FirstAsync(c => c.Type == InstanceType.Sonarr);
        _dataContext.ArrInstances.AddRange(
            new ArrInstance { Name = "z", Url = new Uri("http://z"), ApiKey = "k", ArrConfigId = config.Id, Enabled = true },
            new ArrInstance { Name = "a", Url = new Uri("http://a"), ApiKey = "k", ArrConfigId = config.Id, Enabled = true });
        await _dataContext.SaveChangesAsync();

        // Act
        var result = await _controller.GetSonarrConfig();

        // Assert
        var ok = result.ShouldBeOfType<OkObjectResult>();
        var dto = ok.Value.ShouldBeOfType<ArrConfigResponse>();
        dto.Instances[0].Name.ShouldBe("a");
        dto.Instances[1].Name.ShouldBe("z");
    }

    #endregion

    #region PUT configs

    [Fact]
    public async Task UpdateSonarrConfig_PersistsFailedImportMaxStrikes()
    {
        // Arrange
        var request = new UpdateArrConfigRequest { FailedImportMaxStrikes = 7 };

        // Act
        var result = await _controller.UpdateSonarrConfig(request);

        // Assert
        result.ShouldBeOfType<OkObjectResult>();
        var saved = await _dataContext.ArrConfigs.AsNoTracking().FirstAsync(c => c.Type == InstanceType.Sonarr);
        saved.FailedImportMaxStrikes.ShouldBe((short)7);
    }

    [Theory]
    [InlineData(InstanceType.Sonarr)]
    [InlineData(InstanceType.Radarr)]
    [InlineData(InstanceType.Lidarr)]
    [InlineData(InstanceType.Readarr)]
    [InlineData(InstanceType.Whisparr)]
    [InlineData(InstanceType.Sportarr)]
    [InlineData(InstanceType.LazyLibrarian)]
    [InlineData(InstanceType.Chaptarr)]
    public async Task UpdateConfig_AllTypes_PersistsFailedImportMaxStrikes(InstanceType type)
    {
        // Arrange
        UpdateArrConfigRequest request = new() { FailedImportMaxStrikes = 7 };

        // Act
        IActionResult result = await DispatchUpdateConfig(type, request);

        // Assert
        result.ShouldBeOfType<OkObjectResult>();
        ArrConfig saved = await _dataContext.ArrConfigs.AsNoTracking().FirstAsync(c => c.Type == type);
        saved.FailedImportMaxStrikes.ShouldBe((short)7);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(3)]
    public async Task UpdateSonarrConfig_ValidStrikes_PersistsValue(short strikes)
    {
        // Arrange
        var request = new UpdateArrConfigRequest { FailedImportMaxStrikes = strikes };

        // Act
        var result = await _controller.UpdateSonarrConfig(request);

        // Assert
        result.ShouldBeOfType<OkObjectResult>();
        var saved = await _dataContext.ArrConfigs.AsNoTracking().FirstAsync(c => c.Type == InstanceType.Sonarr);
        saved.FailedImportMaxStrikes.ShouldBe(strikes);
    }

    [Theory]
    [InlineData(-2)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task UpdateSonarrConfig_InvalidStrikes_ThrowsValidationException(short strikes)
    {
        // Arrange
        var request = new UpdateArrConfigRequest { FailedImportMaxStrikes = strikes };

        // Act & Assert
        await Should.ThrowAsync<CustomValidationException>(() => _controller.UpdateSonarrConfig(request));
    }

    #endregion

    #region Create instance

    [Fact]
    public async Task CreateSonarrInstance_PersistsInstanceUnderSonarrConfig()
    {
        // Arrange
        var request = new ArrInstanceRequest
        {
            Name = "test",
            Url = "http://sonarr.test:8989",
            ApiKey = "abc",
            Version = 4f,
        };

        // Act
        var result = await _controller.CreateSonarrInstance(request);

        // Assert
        var created = result.ShouldBeOfType<CreatedAtActionResult>();
        var dto = created.Value.ShouldBeOfType<ArrInstanceResponse>();
        dto.Name.ShouldBe("test");
        var sonarrConfig = await _dataContext.ArrConfigs
            .Include(c => c.Instances)
            .FirstAsync(c => c.Type == InstanceType.Sonarr);
        sonarrConfig.Instances.ShouldContain(i => i.Name == "test");
    }

    [Fact]
    public async Task CreateSonarrInstance_PlaceholderApiKey_ThrowsValidationException()
    {
        // Arrange — placeholder ApiKey is rejected by ArrInstanceRequest.ToEntity
        var request = new ArrInstanceRequest
        {
            Name = "test",
            Url = "http://sonarr.test:8989",
            ApiKey = "••••••••",
            Version = 4f,
        };

        // Act / Assert
        await Should.ThrowAsync<Cleanuparr.Domain.Exceptions.CustomValidationException>(
            () => _controller.CreateSonarrInstance(request));
    }

    [Theory]
    [InlineData("not a url", null, "URL is not a valid URL")]
    [InlineData("http://sonarr.test:8989", "not a url", "External URL is not a valid URL")]
    public async Task CreateSonarrInstance_MalformedUrl_ThrowsValidationException(string url, string? externalUrl, string message)
    {
        // Arrange
        ArrInstanceRequest request = new()
        {
            Name = "test",
            Url = url,
            ExternalUrl = externalUrl,
            ApiKey = "k",
            Version = 4f,
        };

        // Act
        Cleanuparr.Domain.Exceptions.CustomValidationException exception =
            await Should.ThrowAsync<Cleanuparr.Domain.Exceptions.CustomValidationException>(
                () => _controller.CreateSonarrInstance(request));

        // Assert
        exception.Message.ShouldBe(message);
        (await _dataContext.ArrInstances.CountAsync()).ShouldBe(0);
    }

    [Theory]
    [InlineData("http://user:secret@sonarr.test:8989", null, "Credentials in the URL are not supported. Use the API key field instead.")]
    [InlineData("http://sonarr.test:8989", "https://user:secret@sonarr.example.com", "Credentials in the External URL are not supported. Use the API key field instead.")]
    [InlineData("http://user:secret@sonarr.test:8989", "https://user:secret@sonarr.example.com", "Credentials in the URL are not supported. Use the API key field instead.")]
    public async Task CreateSonarrInstance_UrlWithCredentials_ThrowsValidationException(string url, string? externalUrl, string message)
    {
        ArrInstanceRequest request = new()
        {
            Name = "test",
            Url = url,
            ExternalUrl = externalUrl,
            ApiKey = "k",
            Version = 4f,
        };

        Cleanuparr.Domain.Exceptions.CustomValidationException exception =
            await Should.ThrowAsync<Cleanuparr.Domain.Exceptions.CustomValidationException>(
                () => _controller.CreateSonarrInstance(request));

        exception.Message.ShouldBe(message);
        (await _dataContext.ArrInstances.CountAsync()).ShouldBe(0);
    }

    #endregion

    #region Update instance

    [Fact]
    public async Task UpdateSonarrInstance_UnknownId_ReturnsNotFound()
    {
        // Arrange
        var request = new ArrInstanceRequest
        {
            Name = "x",
            Url = "http://x",
            ApiKey = "k",
            Version = 4f,
        };

        // Act
        var result = await _controller.UpdateSonarrInstance(Guid.NewGuid(), request);

        // Assert
        result.ShouldBeOfType<ObjectResult>().StatusCode.ShouldBe(404);
    }

    [Fact]
    public async Task UpdateSonarrInstance_Existing_PersistsChanges()
    {
        // Arrange
        var sonarr = await _dataContext.ArrConfigs.FirstAsync(c => c.Type == InstanceType.Sonarr);
        var instance = new ArrInstance
        {
            Name = "orig",
            Url = new Uri("http://orig:8989"),
            ApiKey = "k",
            ArrConfigId = sonarr.Id,
            Enabled = true,
        };
        _dataContext.ArrInstances.Add(instance);
        await _dataContext.SaveChangesAsync();

        var request = new ArrInstanceRequest
        {
            Name = "renamed",
            Url = "http://renamed:8989",
            ApiKey = "newkey",
            Version = 4f,
            Enabled = false,
        };

        // Act
        var result = await _controller.UpdateSonarrInstance(instance.Id, request);

        // Assert
        result.ShouldBeOfType<OkObjectResult>();
        var saved = await _dataContext.ArrInstances.AsNoTracking().FirstAsync(i => i.Id == instance.Id);
        saved.Name.ShouldBe("renamed");
        saved.Enabled.ShouldBeFalse();
        saved.ApiKey.ShouldBe("newkey");
    }

    [Fact]
    public async Task UpdateSonarrInstance_PlaceholderApiKeyWithChangedHost_ThrowsWithoutSaving()
    {
        ArrConfig sonarr = await _dataContext.ArrConfigs.FirstAsync(c => c.Type == InstanceType.Sonarr);
        ArrInstance instance = new()
        {
            Name = "orig",
            Url = new Uri("http://orig:8989"),
            ApiKey = "stored-key",
            ArrConfigId = sonarr.Id,
            Enabled = true,
        };
        _dataContext.ArrInstances.Add(instance);
        await _dataContext.SaveChangesAsync();

        ArrInstanceRequest request = new()
        {
            Name = "renamed",
            Url = "http://other:8989",
            ApiKey = SensitiveDataHelper.Placeholder,
            Version = 4f,
        };

        CustomValidationException exception = await Should.ThrowAsync<CustomValidationException>(
            () => _controller.UpdateSonarrInstance(instance.Id, request));

        exception.Message.ShouldBe("Enter the API key again, because the server address changed");
        ArrInstance saved = await _dataContext.ArrInstances.AsNoTracking().FirstAsync(i => i.Id == instance.Id);
        saved.Name.ShouldBe("orig");
        saved.Url.ShouldBe(new Uri("http://orig:8989"));
        saved.ApiKey.ShouldBe("stored-key");
    }

    [Fact]
    public async Task UpdateSonarrInstance_PlaceholderApiKeyWithChangedPath_KeepsStoredApiKey()
    {
        ArrConfig sonarr = await _dataContext.ArrConfigs.FirstAsync(c => c.Type == InstanceType.Sonarr);
        ArrInstance instance = new()
        {
            Name = "orig",
            Url = new Uri("http://orig:8989"),
            ApiKey = "stored-key",
            ArrConfigId = sonarr.Id,
            Enabled = true,
        };
        _dataContext.ArrInstances.Add(instance);
        await _dataContext.SaveChangesAsync();

        ArrInstanceRequest request = new()
        {
            Name = "renamed",
            Url = "http://orig:8989/new",
            ApiKey = SensitiveDataHelper.Placeholder,
            Version = 4f,
        };

        IActionResult result = await _controller.UpdateSonarrInstance(instance.Id, request);

        result.ShouldBeOfType<OkObjectResult>();
        ArrInstance saved = await _dataContext.ArrInstances.AsNoTracking().FirstAsync(i => i.Id == instance.Id);
        saved.Url.ShouldBe(new Uri("http://orig:8989/new"));
        saved.ApiKey.ShouldBe("stored-key");
    }

    [Theory]
    [InlineData("http://user:secret@sonarr.test:8989", null, "Credentials in the URL are not supported. Use the API key field instead.")]
    [InlineData("http://sonarr.test:8989", "https://user:secret@sonarr.example.com", "Credentials in the External URL are not supported. Use the API key field instead.")]
    public async Task UpdateSonarrInstance_UrlWithCredentials_ThrowsValidationExceptionWithoutSaving(string url, string? externalUrl, string message)
    {
        ArrConfig sonarr = await _dataContext.ArrConfigs.FirstAsync(c => c.Type == InstanceType.Sonarr);
        ArrInstance instance = new()
        {
            Name = "orig",
            Url = new Uri("http://orig:8989"),
            ApiKey = "stored-key",
            ArrConfigId = sonarr.Id,
            Enabled = true,
        };
        _dataContext.ArrInstances.Add(instance);
        await _dataContext.SaveChangesAsync();

        ArrInstanceRequest request = new()
        {
            Name = "renamed",
            Url = url,
            ExternalUrl = externalUrl,
            ApiKey = "stored-key",
            Version = 4f,
        };

        Cleanuparr.Domain.Exceptions.CustomValidationException exception =
            await Should.ThrowAsync<Cleanuparr.Domain.Exceptions.CustomValidationException>(
                () => _controller.UpdateSonarrInstance(instance.Id, request));

        exception.Message.ShouldBe(message);
        ArrInstance saved = await _dataContext.ArrInstances.AsNoTracking().FirstAsync(i => i.Id == instance.Id);
        saved.Name.ShouldBe("orig");
        saved.Url.ShouldBe(new Uri("http://orig:8989"));
    }

    [Fact]
    public async Task UpdateSonarrInstance_SavedInstanceWithCredentialsInUrl_CanBeReadButEditIsRefused()
    {
        ArrConfig sonarr = await _dataContext.ArrConfigs.FirstAsync(c => c.Type == InstanceType.Sonarr);
        ArrInstance legacy = new()
        {
            Name = "legacy",
            Url = new Uri("http://user:secret@orig:8989"),
            ApiKey = "stored-key",
            ArrConfigId = sonarr.Id,
            Enabled = true,
        };
        _dataContext.ArrInstances.Add(legacy);
        await _dataContext.SaveChangesAsync();

        IActionResult read = await _controller.GetSonarrConfig();
        read.ShouldBeOfType<OkObjectResult>();

        ArrInstanceRequest edit = new()
        {
            Name = "legacy-renamed",
            Url = legacy.Url.ToString(),
            ApiKey = "stored-key",
            Version = 4f,
        };

        await Should.ThrowAsync<Cleanuparr.Domain.Exceptions.CustomValidationException>(
            () => _controller.UpdateSonarrInstance(legacy.Id, edit));
    }

    [Fact]
    public async Task TestSonarrInstance_UrlWithCredentials_ReturnsBadRequestWithoutCheck()
    {
        TestArrInstanceRequest request = new()
        {
            Url = "http://user:secret@sonarr.test:8989",
            ApiKey = "k",
            Version = 4f,
        };

        IActionResult result = await _controller.TestSonarrInstance(request);

        ObjectResult problem = result.ShouldBeOfType<ObjectResult>();
        problem.StatusCode.ShouldBe(400);
        problem.Value.ShouldBeOfType<ProblemDetails>().Detail
            .ShouldBe("Credentials in the URL are not supported. Use the API key field instead.");
        await _healthChecker.DidNotReceive().CheckAsync(Arg.Any<InstanceType>(), Arg.Any<ArrInstance>());
    }

    [Theory]
    [InlineData("not a url", null, "URL is not a valid URL")]
    [InlineData("http://renamed:8989", "not a url", "External URL is not a valid URL")]
    public async Task UpdateSonarrInstance_MalformedUrl_ThrowsValidationException(string url, string? externalUrl, string message)
    {
        // Arrange
        ArrConfig sonarr = await _dataContext.ArrConfigs.FirstAsync(c => c.Type == InstanceType.Sonarr);
        ArrInstance instance = new()
        {
            Name = "orig",
            Url = new Uri("http://orig:8989"),
            ApiKey = "k",
            ArrConfigId = sonarr.Id,
            Enabled = true,
        };
        _dataContext.ArrInstances.Add(instance);
        await _dataContext.SaveChangesAsync();

        ArrInstanceRequest request = new()
        {
            Name = "renamed",
            Url = url,
            ExternalUrl = externalUrl,
            ApiKey = "k",
            Version = 4f,
        };

        // Act
        Cleanuparr.Domain.Exceptions.CustomValidationException exception =
            await Should.ThrowAsync<Cleanuparr.Domain.Exceptions.CustomValidationException>(
                () => _controller.UpdateSonarrInstance(instance.Id, request));

        // Assert
        exception.Message.ShouldBe(message);
        ArrInstance saved = await _dataContext.ArrInstances.AsNoTracking().FirstAsync(i => i.Id == instance.Id);
        saved.Name.ShouldBe("orig");
        saved.Url.ShouldBe(new Uri("http://orig:8989"));
    }

    #endregion

    #region Delete instance

    [Fact]
    public async Task DeleteSonarrInstance_UnknownId_ReturnsNotFound()
    {
        // Act
        var result = await _controller.DeleteSonarrInstance(Guid.NewGuid());

        // Assert
        result.ShouldBeOfType<ObjectResult>().StatusCode.ShouldBe(404);
    }

    [Fact]
    public async Task DeleteSonarrInstance_Existing_ReturnsNoContent()
    {
        // Arrange
        var sonarr = await _dataContext.ArrConfigs.FirstAsync(c => c.Type == InstanceType.Sonarr);
        var instance = new ArrInstance
        {
            Name = "doomed",
            Url = new Uri("http://doomed:8989"),
            ApiKey = "k",
            ArrConfigId = sonarr.Id,
            Enabled = true,
        };
        _dataContext.ArrInstances.Add(instance);
        await _dataContext.SaveChangesAsync();

        // Act
        var result = await _controller.DeleteSonarrInstance(instance.Id);

        // Assert
        result.ShouldBeOfType<NoContentResult>();
        (await _dataContext.ArrInstances.CountAsync(i => i.Id == instance.Id)).ShouldBe(0);
    }

    [Fact]
    public async Task DeleteSonarrInstance_Existing_RemovesSeekerCycles()
    {
        // Arrange
        var sonarr = await _dataContext.ArrConfigs.FirstAsync(c => c.Type == InstanceType.Sonarr);
        var instance = new ArrInstance
        {
            Name = "doomed",
            Url = new Uri("http://doomed:8989"),
            ApiKey = "k",
            ArrConfigId = sonarr.Id,
            Enabled = true,
        };
        _dataContext.ArrInstances.Add(instance);
        await _dataContext.SaveChangesAsync();

        _eventsContext.SeekerCycles.AddRange(
            new SeekerCycle { ArrInstanceId = instance.Id },
            new SeekerCycle { ArrInstanceId = Guid.NewGuid() });
        await _eventsContext.SaveChangesAsync();

        // Act
        var result = await _controller.DeleteSonarrInstance(instance.Id);

        // Assert
        result.ShouldBeOfType<NoContentResult>();
        (await _eventsContext.SeekerCycles.CountAsync(c => c.ArrInstanceId == instance.Id)).ShouldBe(0);
        (await _eventsContext.SeekerCycles.CountAsync()).ShouldBe(1);
    }

    [Fact]
    public async Task DeleteSonarrInstance_FailsSearchEventsThatAreStillInFlight()
    {
        // Arrange
        var sonarr = await _dataContext.ArrConfigs.FirstAsync(c => c.Type == InstanceType.Sonarr);
        var instance = new ArrInstance
        {
            Name = "doomed",
            Url = new Uri("http://doomed:8989"),
            ApiKey = "k",
            ArrConfigId = sonarr.Id,
            Enabled = true,
        };
        _dataContext.ArrInstances.Add(instance);
        await _dataContext.SaveChangesAsync();

        // Act
        await _controller.DeleteSonarrInstance(instance.Id);

        // Assert
        await _eventPublisher.Received(1).FailStrandedSearchEvents(instance.Id);
    }

    [Fact]
    public async Task DeleteSonarrInstance_WhenStateCleanupFails_KeepsInstance()
    {
        // Arrange
        var sonarr = await _dataContext.ArrConfigs.FirstAsync(c => c.Type == InstanceType.Sonarr);
        var instance = new ArrInstance
        {
            Name = "doomed",
            Url = new Uri("http://doomed:8989"),
            ApiKey = "k",
            ArrConfigId = sonarr.Id,
            Enabled = true,
        };
        _dataContext.ArrInstances.Add(instance);
        await _dataContext.SaveChangesAsync();

        // Force the events cleanup to fail so the instance delete must roll back
        await _eventsContext.DisposeAsync();

        // Act
        await Should.ThrowAsync<Exception>(() => _controller.DeleteSonarrInstance(instance.Id));

        // Assert — instance is preserved (never deleted without its events state being removed)
        (await _dataContext.ArrInstances.AsNoTracking().CountAsync(i => i.Id == instance.Id)).ShouldBe(1);
    }

    #endregion

    #region Test instance

    [Fact]
    public async Task TestSonarrInstance_HealthCheckSucceeds_ReturnsOk()
    {
        // Arrange — IArrClient.HealthCheckAsync returns Task.CompletedTask by default
        var request = new TestArrInstanceRequest
        {
            Url = "http://sonarr.test:8989",
            ApiKey = "k",
            Version = 4f,
        };

        // Act
        var result = await _controller.TestSonarrInstance(request);

        // Assert
        result.ShouldBeOfType<OkObjectResult>();
        await _healthChecker.Received(1).CheckAsync(InstanceType.Sonarr, Arg.Any<ArrInstance>());
    }

    [Fact]
    public async Task TestSonarrInstance_HealthCheckThrows_ReturnsBadRequest()
    {
        // Arrange
        _healthChecker.CheckAsync(Arg.Any<InstanceType>(), Arg.Any<ArrInstance>())
            .Returns(Task.FromException(new HttpRequestException("unreachable")));

        var request = new TestArrInstanceRequest
        {
            Url = "http://sonarr.test:8989",
            ApiKey = "k",
            Version = 4f,
        };

        // Act
        var result = await _controller.TestSonarrInstance(request);

        // Assert
        result.ShouldBeOfType<ObjectResult>().StatusCode.ShouldBe(400);
    }

    [Fact]
    public async Task TestSonarrInstance_PlaceholderApiKeyNoInstanceId_ReturnsBadRequest()
    {
        // Arrange — placeholder API key with no InstanceId means we can't resolve it; ToTestInstance throws
        var request = new TestArrInstanceRequest
        {
            Url = "http://sonarr.test:8989",
            ApiKey = "••••••••",
            Version = 4f,
        };

        // Act
        var result = await _controller.TestSonarrInstance(request);

        // Assert
        result.ShouldBeOfType<ObjectResult>().StatusCode.ShouldBe(400);
    }

    [Fact]
    public async Task TestSonarrInstance_PlaceholderApiKeyResolvesFromInstanceId_RunsCheck()
    {
        // Arrange
        var sonarr = await _dataContext.ArrConfigs.FirstAsync(c => c.Type == InstanceType.Sonarr);
        var stored = new ArrInstance
        {
            Name = "stored",
            Url = new Uri("http://stored:8989"),
            ApiKey = "stored-key",
            ArrConfigId = sonarr.Id,
            Enabled = true,
        };
        _dataContext.ArrInstances.Add(stored);
        await _dataContext.SaveChangesAsync();

        var request = new TestArrInstanceRequest
        {
            Url = "http://stored:8989",
            ApiKey = "••••••••",
            Version = 4f,
            InstanceId = stored.Id,
        };

        // Act
        var result = await _controller.TestSonarrInstance(request);

        // Assert
        result.ShouldBeOfType<OkObjectResult>();
        await _healthChecker.Received(1).CheckAsync(InstanceType.Sonarr, Arg.Is<ArrInstance>(i => i.ApiKey == "stored-key"));
    }

    [Fact]
    public async Task TestSonarrInstance_PlaceholderApiKeyWithChangedHost_ReturnsBadRequestWithoutCheck()
    {
        ArrConfig sonarr = await _dataContext.ArrConfigs.FirstAsync(c => c.Type == InstanceType.Sonarr);
        ArrInstance stored = new()
        {
            Name = "stored",
            Url = new Uri("http://stored:8989"),
            ApiKey = "stored-key",
            ArrConfigId = sonarr.Id,
            Enabled = true,
        };
        _dataContext.ArrInstances.Add(stored);
        await _dataContext.SaveChangesAsync();

        TestArrInstanceRequest request = new()
        {
            Url = "http://other:8989",
            ApiKey = SensitiveDataHelper.Placeholder,
            Version = 4f,
            InstanceId = stored.Id,
        };

        IActionResult result = await _controller.TestSonarrInstance(request);

        ObjectResult problem = result.ShouldBeOfType<ObjectResult>();
        problem.StatusCode.ShouldBe(400);
        problem.Value.ShouldBeOfType<ProblemDetails>().Detail
            .ShouldBe("Enter the API key again, because the server address changed");
        await _healthChecker.DidNotReceive().CheckAsync(Arg.Any<InstanceType>(), Arg.Any<ArrInstance>());
    }

    [Fact]
    public async Task TestSonarrInstance_PlaceholderApiKeyWithChangedPath_UsesStoredApiKey()
    {
        ArrConfig sonarr = await _dataContext.ArrConfigs.FirstAsync(c => c.Type == InstanceType.Sonarr);
        ArrInstance stored = new()
        {
            Name = "stored",
            Url = new Uri("http://stored:8989"),
            ApiKey = "stored-key",
            ArrConfigId = sonarr.Id,
            Enabled = true,
        };
        _dataContext.ArrInstances.Add(stored);
        await _dataContext.SaveChangesAsync();

        TestArrInstanceRequest request = new()
        {
            Url = "http://stored:8989/new",
            ApiKey = SensitiveDataHelper.Placeholder,
            Version = 4f,
            InstanceId = stored.Id,
        };

        IActionResult result = await _controller.TestSonarrInstance(request);

        result.ShouldBeOfType<OkObjectResult>();
        await _healthChecker.Received(1).CheckAsync(InstanceType.Sonarr, Arg.Is<ArrInstance>(i =>
            i.ApiKey == "stored-key" && i.Url.ToString() == "http://stored:8989/new"));
    }

    [Fact]
    public async Task TestSonarrInstance_PlaceholderApiKeyForAnotherTypeInstance_ReturnsNotFound()
    {
        ArrConfig radarr = await _dataContext.ArrConfigs.FirstAsync(c => c.Type == InstanceType.Radarr);
        ArrInstance stored = new()
        {
            Name = "radarr-instance",
            Url = new Uri("http://stored:8989"),
            ApiKey = "stored-key",
            ArrConfigId = radarr.Id,
            Enabled = true,
        };
        _dataContext.ArrInstances.Add(stored);
        await _dataContext.SaveChangesAsync();

        TestArrInstanceRequest request = new()
        {
            Url = "http://stored:8989",
            ApiKey = SensitiveDataHelper.Placeholder,
            Version = 4f,
            InstanceId = stored.Id,
        };

        IActionResult result = await _controller.TestSonarrInstance(request);

        result.ShouldBeOfType<ObjectResult>().StatusCode.ShouldBe(404);
        await _healthChecker.DidNotReceive().CheckAsync(Arg.Any<InstanceType>(), Arg.Any<ArrInstance>());
    }

    #endregion

    #region Route wiring

    [Theory]
    [InlineData(InstanceType.Sonarr)]
    [InlineData(InstanceType.Radarr)]
    [InlineData(InstanceType.Lidarr)]
    [InlineData(InstanceType.Readarr)]
    [InlineData(InstanceType.Whisparr)]
    [InlineData(InstanceType.Sportarr)]
    [InlineData(InstanceType.LazyLibrarian)]
    [InlineData(InstanceType.Chaptarr)]
    public async Task InstanceRoutes_AllTypes_CreateUpdateDeleteAndTest(InstanceType type)
    {
        // Arrange: every route delegates to the same helper, so this covers the wiring per type.
        ArrInstanceRequest request = new()
        {
            Name = "wired",
            Url = "http://instance.test:1234",
            ApiKey = "abc",
            Version = 1f,
        };

        // Act + Assert: create
        IActionResult created = await DispatchCreate(type, request);
        ArrInstanceResponse dto = created.ShouldBeOfType<CreatedAtActionResult>().Value.ShouldBeOfType<ArrInstanceResponse>();

        // Act + Assert: update
        Guid id = dto.Id.ShouldNotBeNull();
        IActionResult updated = await DispatchUpdate(type, id, request with { Name = "rewired" });
        updated.ShouldBeOfType<OkObjectResult>().Value.ShouldBeOfType<ArrInstanceResponse>().Name.ShouldBe("rewired");

        // Act + Assert: connection test
        IActionResult tested = await DispatchTest(type, new TestArrInstanceRequest
        {
            Url = request.Url,
            ApiKey = request.ApiKey,
            Version = request.Version,
        });
        tested.ShouldBeOfType<OkObjectResult>();
        await _healthChecker.Received(1).CheckAsync(type, Arg.Any<ArrInstance>());

        // Act + Assert: delete
        IActionResult deleted = await DispatchDelete(type, id);
        deleted.ShouldBeOfType<NoContentResult>();

        ArrConfig config = await _dataContext.ArrConfigs
            .Include(c => c.Instances)
            .FirstAsync(c => c.Type == type);
        config.Instances.ShouldBeEmpty();
    }

    #endregion

    private Task<IActionResult> DispatchUpdateConfig(InstanceType type, UpdateArrConfigRequest request) => type switch
    {
        InstanceType.Sonarr => _controller.UpdateSonarrConfig(request),
        InstanceType.Radarr => _controller.UpdateRadarrConfig(request),
        InstanceType.Lidarr => _controller.UpdateLidarrConfig(request),
        InstanceType.Readarr => _controller.UpdateReadarrConfig(request),
        InstanceType.Whisparr => _controller.UpdateWhisparrConfig(request),
        InstanceType.Sportarr => _controller.UpdateSportarrConfig(request),
        InstanceType.LazyLibrarian => _controller.UpdateLazyLibrarianConfig(request),
        InstanceType.Chaptarr => _controller.UpdateChaptarrConfig(request),
        _ => throw new ArgumentOutOfRangeException(nameof(type)),
    };

    private Task<IActionResult> DispatchCreate(InstanceType type, ArrInstanceRequest request) => type switch
    {
        InstanceType.Sonarr => _controller.CreateSonarrInstance(request),
        InstanceType.Radarr => _controller.CreateRadarrInstance(request),
        InstanceType.Lidarr => _controller.CreateLidarrInstance(request),
        InstanceType.Readarr => _controller.CreateReadarrInstance(request),
        InstanceType.Whisparr => _controller.CreateWhisparrInstance(request),
        InstanceType.Sportarr => _controller.CreateSportarrInstance(request),
        InstanceType.LazyLibrarian => _controller.CreateLazyLibrarianInstance(request),
        InstanceType.Chaptarr => _controller.CreateChaptarrInstance(request),
        _ => throw new ArgumentOutOfRangeException(nameof(type)),
    };

    private Task<IActionResult> DispatchUpdate(InstanceType type, Guid id, ArrInstanceRequest request) => type switch
    {
        InstanceType.Sonarr => _controller.UpdateSonarrInstance(id, request),
        InstanceType.Radarr => _controller.UpdateRadarrInstance(id, request),
        InstanceType.Lidarr => _controller.UpdateLidarrInstance(id, request),
        InstanceType.Readarr => _controller.UpdateReadarrInstance(id, request),
        InstanceType.Whisparr => _controller.UpdateWhisparrInstance(id, request),
        InstanceType.Sportarr => _controller.UpdateSportarrInstance(id, request),
        InstanceType.LazyLibrarian => _controller.UpdateLazyLibrarianInstance(id, request),
        InstanceType.Chaptarr => _controller.UpdateChaptarrInstance(id, request),
        _ => throw new ArgumentOutOfRangeException(nameof(type)),
    };

    private Task<IActionResult> DispatchDelete(InstanceType type, Guid id) => type switch
    {
        InstanceType.Sonarr => _controller.DeleteSonarrInstance(id),
        InstanceType.Radarr => _controller.DeleteRadarrInstance(id),
        InstanceType.Lidarr => _controller.DeleteLidarrInstance(id),
        InstanceType.Readarr => _controller.DeleteReadarrInstance(id),
        InstanceType.Whisparr => _controller.DeleteWhisparrInstance(id),
        InstanceType.Sportarr => _controller.DeleteSportarrInstance(id),
        InstanceType.LazyLibrarian => _controller.DeleteLazyLibrarianInstance(id),
        InstanceType.Chaptarr => _controller.DeleteChaptarrInstance(id),
        _ => throw new ArgumentOutOfRangeException(nameof(type)),
    };

    private Task<IActionResult> DispatchTest(InstanceType type, TestArrInstanceRequest request) => type switch
    {
        InstanceType.Sonarr => _controller.TestSonarrInstance(request),
        InstanceType.Radarr => _controller.TestRadarrInstance(request),
        InstanceType.Lidarr => _controller.TestLidarrInstance(request),
        InstanceType.Readarr => _controller.TestReadarrInstance(request),
        InstanceType.Whisparr => _controller.TestWhisparrInstance(request),
        InstanceType.Sportarr => _controller.TestSportarrInstance(request),
        InstanceType.LazyLibrarian => _controller.TestLazyLibrarianInstance(request),
        InstanceType.Chaptarr => _controller.TestChaptarrInstance(request),
        _ => throw new ArgumentOutOfRangeException(nameof(type)),
    };

    private Task<IActionResult> DispatchGet(InstanceType type) => type switch
    {
        InstanceType.Sonarr => _controller.GetSonarrConfig(),
        InstanceType.Radarr => _controller.GetRadarrConfig(),
        InstanceType.Lidarr => _controller.GetLidarrConfig(),
        InstanceType.Readarr => _controller.GetReadarrConfig(),
        InstanceType.Whisparr => _controller.GetWhisparrConfig(),
        InstanceType.Sportarr => _controller.GetSportarrConfig(),
        InstanceType.LazyLibrarian => _controller.GetLazyLibrarianConfig(),
        InstanceType.Chaptarr => _controller.GetChaptarrConfig(),
        _ => throw new ArgumentOutOfRangeException(nameof(type)),
    };
}

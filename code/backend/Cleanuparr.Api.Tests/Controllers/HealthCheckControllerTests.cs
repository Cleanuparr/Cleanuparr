using Cleanuparr.Api.Contracts.Responses;
using Cleanuparr.Api.Controllers;
using Cleanuparr.Api.Tests.TestHelpers;
using Cleanuparr.Infrastructure.Health;
using Microsoft.AspNetCore.Mvc;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Cleanuparr.Api.Tests.Controllers;

public sealed class HealthCheckControllerTests
{
    private readonly IHealthCheckService _healthCheckService = Substitute.For<IHealthCheckService>();

    [Fact]
    public void GetAllHealth_ReturnsEveryClientStatus()
    {
        Guid clientId = Guid.NewGuid();
        HealthStatus status = new() { ClientId = clientId, ClientName = "qbit", IsHealthy = true };
        _healthCheckService.GetAllClientHealth().Returns(new Dictionary<Guid, HealthStatus> { [clientId] = status });

        IActionResult result = new HealthCheckController(_healthCheckService).GetAllHealth();

        IDictionary<Guid, HealthStatus> body = result.ShouldBeOfType<OkObjectResult>().Value
            .ShouldBeAssignableTo<IDictionary<Guid, HealthStatus>>()!;
        body.Count.ShouldBe(1);
        body[clientId].ClientName.ShouldBe("qbit");
        body[clientId].IsHealthy.ShouldBeTrue();
    }

    [Fact]
    public void GetClientHealth_ReturnsTheClientStatus()
    {
        Guid clientId = Guid.NewGuid();
        HealthStatus status = new() { ClientId = clientId, ClientName = "qbit", IsHealthy = false, ErrorMessage = "down" };
        _healthCheckService.GetClientHealth(clientId).Returns(status);

        IActionResult result = new HealthCheckController(_healthCheckService).GetClientHealth(clientId);

        result.ShouldBeOfType<OkObjectResult>().Value.ShouldBe(status);
    }

    [Fact]
    public void GetClientHealth_UnknownId_ReturnsNotFound()
    {
        Guid clientId = Guid.NewGuid();
        HealthCheckController controller = new(_healthCheckService);
        ControllerTestContext.Attach(controller);

        IActionResult result = controller.GetClientHealth(clientId);

        ObjectResult problem = result.ShouldBeOfType<ObjectResult>();
        problem.StatusCode.ShouldBe(404);
        problem.Value.ShouldBeOfType<ProblemDetails>().Detail!.ShouldContain(clientId.ToString());
    }

    [Fact]
    public async Task CheckAllHealth_ReturnsEveryRefreshedStatus()
    {
        Guid clientId = Guid.NewGuid();
        HealthStatus status = new() { ClientId = clientId, ClientName = "qbit", IsHealthy = true };
        _healthCheckService.CheckAllClientsHealthAsync().Returns(new Dictionary<Guid, HealthStatus> { [clientId] = status });

        IActionResult result = await new HealthCheckController(_healthCheckService).CheckAllHealth();

        IDictionary<Guid, HealthStatus> body = result.ShouldBeOfType<OkObjectResult>().Value
            .ShouldBeAssignableTo<IDictionary<Guid, HealthStatus>>()!;
        body.Count.ShouldBe(1);
        body[clientId].IsHealthy.ShouldBeTrue();
    }

    [Fact]
    public async Task CheckClientHealth_ReturnsTheRefreshedStatus()
    {
        Guid clientId = Guid.NewGuid();
        HealthStatus status = new() { ClientId = clientId, ClientName = "qbit", IsHealthy = false, ErrorMessage = "down" };
        _healthCheckService.CheckClientHealthAsync(clientId, Arg.Any<CancellationToken>()).Returns(status);

        IActionResult result = await new HealthCheckController(_healthCheckService).CheckClientHealth(clientId);

        result.ShouldBeOfType<OkObjectResult>().Value.ShouldBe(status);
    }

    [Fact]
    public async Task CheckEverything_RunsBothSweepsAndReturnsBothMaps()
    {
        Guid clientId = Guid.NewGuid();
        Guid instanceId = Guid.NewGuid();
        HealthStatus clientStatus = new() { ClientId = clientId, IsHealthy = true };
        ArrHealthStatus arrStatus = new() { InstanceId = instanceId, IsHealthy = false };
        _healthCheckService.CheckAllClientsHealthAsync()
            .Returns(new Dictionary<Guid, HealthStatus> { [clientId] = clientStatus });
        _healthCheckService.CheckAllArrInstancesHealthAsync()
            .Returns(new Dictionary<Guid, ArrHealthStatus> { [instanceId] = arrStatus });

        IActionResult result = await new HealthCheckController(_healthCheckService).CheckEverything();

        HealthSnapshotResponse body = result.ShouldBeOfType<OkObjectResult>().Value.ShouldBeOfType<HealthSnapshotResponse>();
        body.Clients[clientId].ShouldBe(clientStatus);
        body.Arrs[instanceId].ShouldBe(arrStatus);
    }
}

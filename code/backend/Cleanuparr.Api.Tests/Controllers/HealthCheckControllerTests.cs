using Cleanuparr.Api.Contracts.Responses;
using Cleanuparr.Api.Controllers;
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

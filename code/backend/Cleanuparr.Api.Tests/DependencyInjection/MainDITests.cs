using Cleanuparr.Api.DependencyInjection;
using Cleanuparr.Infrastructure.Features.DownloadRemover.Models;
using Cleanuparr.Infrastructure.Features.Jobs;
using Cleanuparr.Infrastructure.Features.Messaging;
using Cleanuparr.Infrastructure.Features.Notifications.Models;
using Cleanuparr.Infrastructure.Health;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Cleanuparr.Shared.Helpers;
using Microsoft.Extensions.Options;
using Shouldly;
using Xunit;

namespace Cleanuparr.Api.Tests.DependencyInjection;

public sealed class MainDITests
{
    [Fact]
    public void AddInfrastructure_RegistersTheHealthDispatcherBeforeTheHealthSweep()
    {
        ServiceCollection services = new();

        services.AddInfrastructure(new ConfigurationBuilder().Build());

        List<Type?> hostedServices = services
            .Where(descriptor => descriptor.ServiceType == typeof(IHostedService))
            .Select(descriptor => descriptor.ImplementationType)
            .ToList();
        int dispatcher = hostedServices.IndexOf(typeof(HealthNotificationDispatcher));
        int sweep = hostedServices.IndexOf(typeof(HealthCheckBackgroundService));

        dispatcher.ShouldBeGreaterThanOrEqualTo(0);
        sweep.ShouldBeGreaterThan(dispatcher);
    }

    [Fact]
    public void AddInfrastructure_RegistersWorkersToStopAfterEveryWorkProducer()
    {
        ServiceCollection services = new();

        services.AddInfrastructure(new ConfigurationBuilder().Build());

        List<Type?> hostedServices = services
            .Where(descriptor => descriptor.ServiceType == typeof(IHostedService))
            .Select(descriptor => descriptor.ImplementationType)
            .ToList();
        int notification = hostedServices.IndexOf(typeof(QueueWorker<NotificationMessage>));
        int removal = hostedServices.IndexOf(typeof(QueueWorker<QueueItemRemoveRequest>));
        int healthSweep = hostedServices.IndexOf(typeof(HealthCheckBackgroundService));
        int seekerMonitor = hostedServices.IndexOf(typeof(SeekerCommandMonitor));

        hostedServices[0].ShouldBe(typeof(QueueWorker<NotificationMessage>));
        hostedServices[1].ShouldBe(typeof(QueueWorker<QueueItemRemoveRequest>));
        notification.ShouldBeLessThan(removal);
        removal.ShouldBeLessThan(healthSweep);
        removal.ShouldBeLessThan(seekerMonitor);
    }

    [Fact]
    public void AddInfrastructure_SetsTheShutdownTimeout()
    {
        ServiceCollection services = new();

        services.AddInfrastructure(new ConfigurationBuilder().Build());

        using ServiceProvider provider = services.BuildServiceProvider();
        provider.GetRequiredService<IOptions<HostOptions>>().Value.ShutdownTimeout
            .ShouldBe(TimeSpan.FromSeconds(8));
    }
}

using System.Threading.Channels;
using Cleanuparr.Api.DependencyInjection;
using Cleanuparr.Domain.Entities.Arr;
using Cleanuparr.Domain.Entities.Arr.Queue;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Infrastructure.Features.DownloadRemover.Models;
using Cleanuparr.Infrastructure.Features.Jobs;
using Cleanuparr.Infrastructure.Features.Messaging;
using Cleanuparr.Infrastructure.Features.Notifications.Models;
using Cleanuparr.Persistence.Models.Configuration.Arr;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Shouldly;
using Xunit;

namespace Cleanuparr.Api.Tests.Integration;

public sealed class QueueDrainOrderIntegrationTests
{
    [Fact]
    public async Task StopAsync_HandlesRemovalQueuedWhileAJobEndsItsRun_AndItsNotification()
    {
        RemovalRecorder recorder = new();

        using IHost host = new HostBuilder()
            .ConfigureServices((_, services) =>
            {
                services.AddInfrastructure(new ConfigurationBuilder().Build());

                List<ServiceDescriptor> hosted = services
                    .Where(descriptor => descriptor.ServiceType == typeof(IHostedService))
                    .ToList();
                services.RemoveAll<IHostedService>();
                foreach (ServiceDescriptor descriptor in hosted)
                {
                    bool keep = descriptor.ImplementationType == typeof(QueueWorker<NotificationMessage>)
                        || descriptor.ImplementationType == typeof(QueueWorker<QueueItemRemoveRequest>);
                    if (keep)
                    {
                        services.Add(descriptor);
                    }
                    else if (descriptor.ImplementationType == typeof(SeekerCommandMonitor))
                    {
                        services.AddHostedService<QueuingJobHostedService>();
                    }
                }

                services.RemoveAll<IMessageHandler<QueueItemRemoveRequest>>();
                services.RemoveAll<IMessageHandler<NotificationMessage>>();
                services.AddSingleton(recorder);
                services.AddScoped<IMessageHandler<QueueItemRemoveRequest>, RemovalHandler>();
                services.AddScoped<IMessageHandler<NotificationMessage>, NotificationHandler>();
            })
            .Build();
        await host.StartAsync();
        await recorder.Started.Task.WaitAsync(TimeSpan.FromSeconds(30));

        await host.StopAsync().WaitAsync(TimeSpan.FromSeconds(30));

        recorder.Removals.ShouldBe(["queued-during-stop"]);
        recorder.Notifications.ShouldBe(["Queued during stop"]);
    }

    private sealed class RemovalRecorder
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public List<string> Removals { get; } = [];

        public List<string> Notifications { get; } = [];
    }

    private sealed class QueuingJobHostedService : BackgroundService
    {
        private readonly ChannelWriter<QueueItemRemoveRequest> _removalQueue;
        private readonly RemovalRecorder _recorder;

        public QueuingJobHostedService(ChannelWriter<QueueItemRemoveRequest> removalQueue, RemovalRecorder recorder)
        {
            _removalQueue = removalQueue;
            _recorder = recorder;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            _recorder.Started.TrySetResult();

            try
            {
                await Task.Delay(Timeout.Infinite, stoppingToken);
            }
            catch (OperationCanceledException)
            {
            }

            await _removalQueue.WriteAsync(CreateRequest());
        }

        private static QueueItemRemoveRequest CreateRequest()
        {
            QueueRecord record = new()
            {
                Id = 1,
                DownloadId = "queued-during-stop",
                Title = "Queued during stop",
                Protocol = "torrent"
            };

            return new QueueItemRemoveRequest
            {
                Instance = new ArrInstance
                {
                    Name = "Radarr",
                    Url = new Uri("http://localhost:7878"),
                    ApiKey = "key"
                },
                Target = new ArrRemovalTarget
                {
                    Record = record,
                    SearchItem = new SearchItem { Id = 1 },
                    RemoveFromClient = true
                },
                DeleteReason = DeleteReason.Stalled,
                JobRunId = Guid.NewGuid(),
                IsDryRun = false
            };
        }
    }

    private sealed class RemovalHandler : IMessageHandler<QueueItemRemoveRequest>
    {
        private readonly RemovalRecorder _recorder;
        private readonly ChannelWriter<NotificationMessage> _notifications;

        public RemovalHandler(RemovalRecorder recorder, ChannelWriter<NotificationMessage> notifications)
        {
            _recorder = recorder;
            _notifications = notifications;
        }

        public async Task HandleAsync(QueueItemRemoveRequest message)
        {
            _recorder.Removals.Add(message.Target.DownloadId);
            await _notifications.WriteAsync(new NotificationMessage(
                NotificationEventType.QueueItemDeleted,
                new NotificationContext
                {
                    Title = message.Target.Title,
                    Description = "Removed"
                }));
        }
    }

    private sealed class NotificationHandler : IMessageHandler<NotificationMessage>
    {
        private readonly RemovalRecorder _recorder;

        public NotificationHandler(RemovalRecorder recorder)
        {
            _recorder = recorder;
        }

        public Task HandleAsync(NotificationMessage message)
        {
            _recorder.Notifications.Add(message.Context.Title);
            return Task.CompletedTask;
        }
    }
}

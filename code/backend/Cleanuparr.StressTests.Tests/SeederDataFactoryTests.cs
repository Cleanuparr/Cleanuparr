using Cleanuparr.Domain.Enums;
using Cleanuparr.Persistence.Models.Events;
using Cleanuparr.Shared.Enums;
using Cleanuparr.StressTests.Common;
using Cleanuparr.StressTests.Seeder;
using Shouldly;

namespace Cleanuparr.StressTests.Tests;

public sealed class SeederDataFactoryTests
{
    [Fact]
    public void Purged_orphaned_events_have_no_destination_path()
    {
        SeederDataFactory factory = CreateFactory();
        List<AppEvent> orphaned = Enumerable.Range(0, 1000)
            .Select(index => factory.BuildAppEvent(index))
            .Where(appEvent => appEvent.EventType is EventType.OrphanedFilePurged or EventType.OrphanedFileMoved)
            .ToList();

        orphaned.ShouldContain(appEvent => appEvent.EventType == EventType.OrphanedFilePurged);
        orphaned.ShouldContain(appEvent => appEvent.EventType == EventType.OrphanedFileMoved);
        foreach (AppEvent appEvent in orphaned)
        {
            appEvent.OrphanedSourcePath.ShouldNotBeNull();
            if (appEvent.EventType == EventType.OrphanedFilePurged)
            {
                appEvent.OrphanedDestinationPath.ShouldBeNull();
            }
            else
            {
                appEvent.OrphanedDestinationPath.ShouldNotBeNull();
            }
        }
    }

    [Fact]
    public void Download_client_health_messages_use_the_client_id_slot()
    {
        SeederDataFactory factory = CreateFactory();
        List<AppEvent> events = Enumerable.Range(0, 1000)
            .Select(index => factory.BuildAppEvent(index))
            .Where(appEvent => appEvent.EventType is EventType.DownloadClientUnreachable or EventType.DownloadClientRecovered)
            .ToList();

        events.ShouldNotBeEmpty();
        foreach (AppEvent appEvent in events)
        {
            int slot = Enumerable.Range(0, 4).Single(candidate => ClientId(candidate) == appEvent.DownloadClientId);
            string name = slot switch
            {
                0 => "qBittorrent",
                1 => "Transmission",
                2 => "Deluge",
                _ => "rTorrent",
            };
            string expected = appEvent.EventType == EventType.DownloadClientUnreachable
                ? $"Download client {name} is unreachable"
                : $"Download client {name} recovered";
            appEvent.Message.ShouldBe(expected);
        }
    }

    private static SeederDataFactory CreateFactory()
    {
        SeederSizes sizes = SeederPresets.Resolve("small");
        return new SeederDataFactory(new SeederOptions(
            "/tmp/unused",
            DatabaseProvider.Sqlite,
            "small",
            42,
            new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero),
            false,
            false,
            sizes));
    }

    private static Guid ClientId(int slot)
    {
        return DeterministicRandom.Create(42, "id:download-client", slot).NextGuid();
    }
}

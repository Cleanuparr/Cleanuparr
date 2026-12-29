using Cleanuparr.Domain.Entities.Arr.Queue;
using Cleanuparr.StressTests.Common;
using Cleanuparr.StressTests.Generators;
using Shouldly;

namespace Cleanuparr.StressTests.Tests;

public sealed class InstanceDivisionTests
{
    [Theory]
    [InlineData(100, 1)]
    [InlineData(100, 2)]
    [InlineData(100, 3)]
    [InlineData(101, 4)]
    [InlineData(5, 7)]
    public void Partition_covers_every_item_once(int total, int instances)
    {
        List<int> covered = [];
        for (int index = 0; index < instances; index++)
        {
            (int offset, int count) = InstancePartition.Slice(total, instances, index);
            covered.AddRange(Enumerable.Range(offset, count));
        }

        covered.Count.ShouldBe(total);
        covered.Distinct().OrderBy(value => value).ShouldBe(Enumerable.Range(0, total).ToArray());
    }

    [Fact]
    public void Queue_partitions_keep_the_total_and_the_download_ids()
    {
        QueueDataGenerator full = new(42, 25, true, 100, 5);
        List<long> offsets = [];
        for (int index = 0; index < 3; index++)
        {
            (int offset, int count) = InstancePartition.Slice(25, 3, index);
            QueueDataGenerator part = new(42, 25, true, 100, 5, offset: offset, count: count);
            QueueListResponse page = part.GeneratePage(1, 100);
            page.TotalRecords.ShouldBe(count);
            page.Records.Count.ShouldBe(count);
            foreach (QueueRecord record in page.Records)
            {
                QueueRecord fullRecord = full.GenerateRecord(record.Id - 1);
                record.DownloadId.ShouldBe(fullRecord.DownloadId);
                offsets.Add(record.Id);
            }
        }

        offsets.Distinct().OrderBy(value => value).ShouldBe(Enumerable.Range(1, 25).Select(value => (long)value).ToArray());
    }

    [Fact]
    public void Torrent_partitions_keep_the_total_and_the_hashes()
    {
        QueueDataGenerator queue = new(42, 25, true, 100, 5);
        TorrentDataGenerator full = new(42, 25, 4, 0.25, queue);
        HashSet<string> allHashes = full.GenerateTorrents().Select(torrent => torrent.Hash).ToHashSet(StringComparer.OrdinalIgnoreCase);
        List<TorrentData> parted = [];

        for (int index = 0; index < 3; index++)
        {
            (int offset, int count) = InstancePartition.Slice(25, 3, index);
            TorrentDataGenerator part = new(42, 25, 4, 0.25, queue, offset: offset, count: count);
            List<TorrentData> torrents = part.GenerateTorrents().ToList();
            torrents.Count.ShouldBe(count);
            parted.AddRange(torrents);
        }

        parted.Count.ShouldBe(25);
        parted.Select(torrent => torrent.Hash).ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(allHashes).ShouldBeTrue();
        parted.Select(torrent => torrent.Hash).Distinct(StringComparer.OrdinalIgnoreCase).Count().ShouldBe(25);
    }

    [Fact]
    public void Partition_rejects_invalid_instance_counts_and_indices()
    {
        Should.Throw<ArgumentOutOfRangeException>(() => InstancePartition.Slice(10, 0, 0));
        Should.Throw<ArgumentOutOfRangeException>(() => InstancePartition.Slice(10, 2, 2));
        Should.Throw<ArgumentOutOfRangeException>(() => InstancePartition.Slice(-1, 2, 0));
    }
}

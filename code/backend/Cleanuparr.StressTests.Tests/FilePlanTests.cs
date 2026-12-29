using Cleanuparr.StressTests.Common;
using Cleanuparr.StressTests.Driver;
using Cleanuparr.StressTests.Files;
using Cleanuparr.StressTests.Generators;
using Mono.Unix.Native;
using Shouldly;

namespace Cleanuparr.StressTests.Tests;

[Collection("DriverOptions")]
public sealed class FilePlanTests
{
    [Fact]
    public void File_plan_splits_entries_into_orphans_and_torrent_entries()
    {
        long[] torrents = [0, 1, 2, 3];
        FilePlan plan = FilePlanBuilder.Build(42, 100, torrents, 4, 0.25);

        plan.EntryCount.ShouldBe(100);
        plan.OrphanCount.ShouldBe(5);
        plan.OrphanPaths.Count.ShouldBe(5);
        plan.OrphanPaths.ShouldAllBe(path => !path.Contains('/'));
        plan.Files.Count(file => file.IsOrphan).ShouldBe(5);
        plan.Files.Count(file => file.IsMockFile).ShouldBe(torrents.Length * 4);
        foreach (PlannedFile file in plan.Files)
        {
            if (file.IsOrphan)
            {
                file.TorrentIndex.ShouldBeNull();
            }
            else
            {
                file.TorrentIndex.ShouldNotBeNull();
            }
        }
        plan.OrphanPaths.ShouldBe(plan.OrphanPaths.Distinct().ToArray());
    }

    [Fact]
    public void File_plan_marks_a_deterministic_hardlink_share_and_reports_unlinked_torrents()
    {
        long[] torrents = Enumerable.Range(0, 30).Select(value => (long)value).ToArray();
        FilePlan first = FilePlanBuilder.Build(42, 400, torrents, 4, 0.25);
        FilePlan second = FilePlanBuilder.Build(42, 400, torrents, 4, 0.25);

        first.Files.ShouldBe(second.Files);
        IReadOnlyList<PlannedFile> mockFiles = first.Files.Where(file => file.IsMockFile).ToList();
        mockFiles.Count.ShouldBe(torrents.Length * 4);
        mockFiles.Count(file => file.HasHardLink).ShouldBeGreaterThan(0);
        mockFiles.Count(file => !file.HasHardLink).ShouldBeGreaterThan(0);

        IReadOnlyList<long> withoutLinks = first.TorrentsWithoutHardLinks();
        IReadOnlyList<long> expected = mockFiles
            .GroupBy(file => file.TorrentIndex!.Value)
            .Where(group => group.All(file => !file.HasHardLink))
            .Select(group => group.Key)
            .OrderBy(index => index)
            .ToList();
        withoutLinks.ShouldBe(expected);
        withoutLinks.Count.ShouldBeGreaterThan(0);
        withoutLinks.Count.ShouldBeLessThan(torrents.Length);
    }

    [Fact]
    public void File_plan_writes_real_files_and_hardlinks_in_a_temp_folder()
    {
        string root = Path.Combine(Path.GetTempPath(), $"cleanuparr-file-plan-{Guid.NewGuid():N}");
        string downloads = Path.Combine(root, "downloads");
        string media = Path.Combine(root, "media");
        try
        {
            long[] torrents = [0, 1, 2];
            FilePlan plan = FilePlanBuilder.Build(42, 60, torrents, 2, 0.25);
            FilePlanWriter.Write(downloads, media, plan);

            int fileCount = Directory.EnumerateFiles(downloads, "*", SearchOption.AllDirectories).Count();
            fileCount.ShouldBe(plan.EntryCount);
            foreach (PlannedFile file in plan.Files)
            {
                string path = Path.Combine(downloads, file.RelativePath);
                File.Exists(path).ShouldBeTrue(path);
                File.GetLastWriteTimeUtc(path).Year.ShouldBe(2000);
                if (file.HasHardLink)
                {
                    string mediaPath = Path.Combine(media, file.RelativePath);
                    File.Exists(mediaPath).ShouldBeTrue(mediaPath);
                    Syscall.stat(path, out Stat downloadStat).ShouldBe(0);
                    Syscall.stat(mediaPath, out Stat mediaStat).ShouldBe(0);
                    downloadStat.st_ino.ShouldBe(mediaStat.st_ino);
                    downloadStat.st_nlink.ShouldBeGreaterThanOrEqualTo(2UL);
                }
            }

            foreach (string orphanPath in plan.OrphanPaths)
            {
                File.Exists(Path.Combine(downloads, orphanPath)).ShouldBeTrue();
                Directory.EnumerateFiles(downloads, orphanPath, SearchOption.TopDirectoryOnly).Count().ShouldBe(1);
            }
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public void File_plan_rejects_an_entry_count_that_cannot_cover_the_torrent_files()
    {
        Should.Throw<ArgumentException>(() => FilePlanBuilder.Build(42, 10, [0, 1, 2], 4, 0.25));
    }

    [Theory]
    [InlineData("small", 1)]
    [InlineData("small", 3)]
    [InlineData("medium", 1)]
    [InlineData("medium", 3)]
    public void Default_entry_count_covers_the_torrent_files_of_every_client(string library, int clients)
    {
        DriverOptions options = DriverOptions.Parse(
            ["--scenario", "orphaned-files", "--output", "out", "--library", library]).ShouldNotBeNull();

        for (int index = 0; index < clients; index++)
        {
            FilesOptions files = FilesHelperRunner.BuildOptions(options, "data", FilesLayout.Orphaned, index, clients);

            FilesRunner.CreateOrphanPlan(files).OrphanCount.ShouldBeGreaterThan(0);
        }

        FilesRunner.CreateHardLinkPlan(FilesHelperRunner.BuildOptions(options, "data", FilesLayout.Hardlinks))
            .TorrentsWithoutHardLinks().ShouldNotBeEmpty();
    }


    [Theory]
    [InlineData(1, 1, 2)]
    [InlineData(3, 1, 4)]
    [InlineData(37, 8, 370)]
    public void Default_disk_entries_round_up(int torrents, int filesPerTorrent, int expected)
    {
        Dictionary<string, string?> previous = new()
        {
            ["STRESS_DISK_ENTRIES"] = Environment.GetEnvironmentVariable("STRESS_DISK_ENTRIES"),
        };
        try
        {
            Environment.SetEnvironmentVariable("STRESS_DISK_ENTRIES", null);
            DriverOptions options = DriverOptions.Parse(
            [
                "--scenario", "orphaned-files",
                "--output", "out",
                "--torrents", torrents.ToString(System.Globalization.CultureInfo.InvariantCulture),
                "--files-per-torrent", filesPerTorrent.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ]).ShouldNotBeNull();

            options.DiskEntries.ShouldBe(expected);
        }
        finally
        {
            Environment.SetEnvironmentVariable("STRESS_DISK_ENTRIES", previous["STRESS_DISK_ENTRIES"]);
        }
    }

    [Fact]
    public void One_torrent_with_one_file_builds_a_plan_with_an_orphan()
    {
        FilesOptions options = new(
            FilesLayout.Orphaned,
            Cleanuparr.Domain.Enums.DownloadClientTypeName.qBittorrent,
            "data",
            42,
            1,
            1,
            0.25,
            2,
            0,
            1,
            1000,
            1000,
            1000,
            20);

        FilePlan plan = FilesRunner.CreateOrphanPlan(options);

        plan.EntryCount.ShouldBe(2);
        plan.OrphanCount.ShouldBe(1);
        plan.Files.Count(file => !file.IsOrphan).ShouldBe(1);
    }

    [Fact]
    public void Several_clients_get_enough_entries_and_share_the_rest()
    {
        FilesRunner.AllocateClientEntries(22, 5, 4, 2).ShouldBe([13, 9]);
        FilesRunner.AllocateClientEntries(30, 5, 4, 2).ShouldBe([17, 13]);

        int total = 0;
        for (int index = 0; index < 2; index++)
        {
            FilesOptions options = new(
                FilesLayout.Orphaned,
                Cleanuparr.Domain.Enums.DownloadClientTypeName.qBittorrent,
                "data",
                42,
                5,
                4,
                0.25,
                22,
                index,
                2,
                1000,
                1000,
                1000,
                20);
            FilePlan plan = FilesRunner.CreateOrphanPlan(options);
            plan.OrphanCount.ShouldBeGreaterThan(0);
            plan.Files.Count(file => file.IsMockFile).ShouldBe(index == 0 ? 12 : 8);
            total += plan.EntryCount;
        }

        total.ShouldBe(22);
    }

    private static void TryDelete(string path)
    {
        try
        {
            Directory.Delete(path, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}

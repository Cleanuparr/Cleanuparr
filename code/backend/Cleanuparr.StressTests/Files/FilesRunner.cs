using System.Diagnostics;
using Cleanuparr.StressTests.Common;

namespace Cleanuparr.StressTests.Files;

public static class FilesRunner
{
    public static void Run(FilesOptions options, bool chown = true)
    {
        Directory.CreateDirectory(options.Root);
        if (options.Layout is FilesLayout.Orphaned)
        {
            BuildOrphanedLayout(options);
        }
        else
        {
            BuildHardLinkLayout(options);
        }

        if (chown)
        {
            ChownRecursive(options.Root, options.Puid, options.Pgid);
        }
    }

    public static string OrphanedDownloadsDirectory(FilesOptions options)
    {
        return options.ClientCount == 1
            ? Path.Combine(options.Root, "downloads")
            : Path.Combine(options.Root, $"downloads-{options.ClientIndex}");
    }

    public static string OrphanedDestinationDirectory(FilesOptions options)
    {
        return options.ClientCount == 1
            ? Path.Combine(options.Root, "orphaned")
            : Path.Combine(options.Root, $"orphaned-{options.ClientIndex}");
    }

    public static FilePlan CreateOrphanPlan(FilesOptions options)
    {
        (int _, int entryCount) = InstancePartition.Slice(options.DiskEntries, options.ClientCount, options.ClientIndex);
        if (entryCount == 0)
        {
            return new FilePlan([]);
        }

        (int torrentOffset, int torrentCount) = InstancePartition.Slice(options.TorrentCount, options.ClientCount, options.ClientIndex);
        if (torrentCount == 0)
        {
            throw new InvalidOperationException(
                $"client instance {options.ClientIndex} has disk entries but no torrents");
        }

        List<long> torrentIndices = Enumerable.Range(torrentOffset, torrentCount).Select(value => (long)value).ToList();
        return FilePlanBuilder.Build(
            options.Seed,
            entryCount,
            torrentIndices,
            options.FilesPerTorrent,
            options.BlockedFileShare);
    }

    public static FilePlan CreateHardLinkPlan(FilesOptions options)
    {
        if (options.DiskEntries == 0)
        {
            return new FilePlan([]);
        }

        List<long> torrentIndices = Enumerable.Range(0, options.TorrentCount).Select(value => (long)value).ToList();
        return FilePlanBuilder.Build(
            options.Seed,
            options.DiskEntries,
            torrentIndices,
            options.FilesPerTorrent,
            options.BlockedFileShare);
    }

    private static void BuildOrphanedLayout(FilesOptions options)
    {
        string downloadsDirectory = OrphanedDownloadsDirectory(options);
        string orphanedDirectory = OrphanedDestinationDirectory(options);
        ResetDirectory(downloadsDirectory);
        ResetDirectory(orphanedDirectory);

        FilePlan plan = FileSeedLayout.Apply(CreateOrphanPlan(options), options);
        if (plan.EntryCount > 0)
        {
            FilePlanWriter.Write(downloadsDirectory, null, plan);
        }
    }

    private static void BuildHardLinkLayout(FilesOptions options)
    {
        string downloadsDirectory = Path.Combine(options.Root, "downloads");
        string mediaDirectory = Path.Combine(options.Root, "media");
        ResetDirectory(downloadsDirectory);
        ResetDirectory(mediaDirectory);
        Directory.CreateDirectory(mediaDirectory);

        FilePlan plan = CreateHardLinkPlan(options);
        if (plan.EntryCount > 0)
        {
            FilePlanWriter.Write(downloadsDirectory, mediaDirectory, plan);
        }
    }

    private static void ResetDirectory(string path)
    {
        if (Directory.Exists(path))
        {
            Directory.Delete(path, recursive: true);
        }

        Directory.CreateDirectory(path);
    }

    private static void ChownRecursive(string root, int uid, int gid)
    {
        ProcessStartInfo startInfo = new("chown")
        {
            UseShellExecute = false,
        };
        startInfo.ArgumentList.Add("-R");
        startInfo.ArgumentList.Add($"{uid}:{gid}");
        startInfo.ArgumentList.Add(root);

        using Process process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("failed to start chown");
        process.WaitForExit();
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"chown failed with exit code {process.ExitCode}");
        }
    }
}

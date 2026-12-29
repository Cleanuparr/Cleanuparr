namespace Cleanuparr.StressTests.Common;

public sealed record FilePlan(IReadOnlyList<PlannedFile> Files)
{
    public int EntryCount => Files.Count;

    public int OrphanCount => Files.Count(file => file.IsOrphan);

    public IReadOnlyList<string> OrphanPaths => Files.Where(file => file.IsOrphan).Select(file => file.RelativePath).ToList();

    public IReadOnlyList<long> TorrentsWithoutHardLinks()
    {
        return Files
            .Where(file => file.IsMockFile && file.TorrentIndex is not null)
            .GroupBy(file => file.TorrentIndex!.Value)
            .Where(group => !group.Any(file => file.HasHardLink))
            .Select(group => group.Key)
            .OrderBy(index => index)
            .ToList();
    }
}

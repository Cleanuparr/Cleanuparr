namespace Cleanuparr.StressTests.Common;

public static class FilePlanWriter
{
    private static readonly DateTime OldWriteTimeUtc = new(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    public static void Write(string downloadsDirectory, string? mediaDirectory, FilePlan plan)
    {
        Directory.CreateDirectory(downloadsDirectory);
        HashSet<string> createdDirectories = new(StringComparer.Ordinal) { downloadsDirectory };
        foreach (PlannedFile file in plan.Files)
        {
            string path = Path.Combine(downloadsDirectory, file.RelativePath);
            EnsureDirectory(Path.GetDirectoryName(path)!, createdDirectories);
            using (File.Create(path))
            {
            }

            File.SetLastWriteTimeUtc(path, OldWriteTimeUtc);

            if (mediaDirectory is not null && file.HasHardLink)
            {
                string linkPath = Path.Combine(mediaDirectory, file.RelativePath);
                Directory.CreateDirectory(Path.GetDirectoryName(linkPath)!);
                CreateHardLink(linkPath, path);
            }
        }

        if (mediaDirectory is not null)
        {
            Directory.CreateDirectory(mediaDirectory);
        }
    }

    private static void EnsureDirectory(string directory, HashSet<string> created)
    {
        if (created.Add(directory))
        {
            Directory.CreateDirectory(directory);
        }
    }

    private static void CreateHardLink(string linkPath, string existingPath)
    {
        if (File.Exists(linkPath))
        {
            File.Delete(linkPath);
        }

        if (NativeLink.Create(existingPath, linkPath) != 0)
        {
            throw new IOException($"could not hardlink {linkPath} to {existingPath}");
        }
    }
}

namespace Cleanuparr.Infrastructure.Logging;

internal sealed class LogFileComparer : IComparer<FileInfo>
{
    public static readonly IComparer<FileInfo> Default = new LogFileComparer();

    public int Compare(FileInfo? x, FileInfo? y)
    {
        if (x == null && y == null)
        {
            return 0;
        }

        if (x == null)
        {
            return -1;
        }

        if (y == null || x.LastWriteTimeUtc > y.LastWriteTimeUtc)
        {
            return 1;
        }

        return x.LastWriteTimeUtc < y.LastWriteTimeUtc ? -1 : 0;
    }
}

using Cleanuparr.Domain.Entities.Amule.Response;

namespace Cleanuparr.Infrastructure.Tests.TestHelpers;

public static class AmuleTestData
{
    public const string Hash = "5b1b97aefe77a46998f2332e63de076e";

    public static AmuleDownload Download(
        string hash = Hash,
        string name = "Some.Show.S01E01.mkv",
        string status = "downloading",
        long speed = 0,
        int totalSources = 0,
        int unavailableSources = 0,
        int categoryIndex = 0,
        long size = 1000,
        long completed = 250,
        double percent = 25) => new()
    {
        Hash = hash,
        Name = name,
        Status = status,
        SizeBytes = size,
        CompletedBytes = completed,
        SpeedBytesPerSecond = speed,
        CategoryIndex = categoryIndex,
        Sources = new AmuleDownloadSources { Total = totalSources, Unavailable = unavailableSources },
        Progress = new AmuleDownloadProgress { Percent = percent },
    };

    public static AmuleSharedFile SharedFile(string hash = Hash, string name = "Shared.Movie.2020.mkv", bool incomplete = false) => new()
    {
        Hash = hash,
        Name = name,
        Incomplete = incomplete,
        SizeBytes = 2000,
    };

    public static AmuleSharedFileDetail SharedDetail(
        string hash = Hash,
        string name = "Shared.Movie.2020.mkv",
        string directory = "/downloads/incoming",
        long size = 2000,
        long uploadedTotal = 4000,
        long? sharedSince = 1_000,
        long? lastUpload = 2_000,
        int ecid = 69) => new()
    {
        Hash = hash,
        Name = name,
        Directory = directory,
        SizeBytes = size,
        UploadedBytesTotal = uploadedTotal,
        SharedSinceAt = sharedSince,
        LastUploadAt = lastUpload,
        Ecid = ecid,
    };

    public static AmuleCategory Category(int index, string name, string? savePath) => new()
    {
        Index = index,
        Name = name,
        SavePath = savePath,
    };
}

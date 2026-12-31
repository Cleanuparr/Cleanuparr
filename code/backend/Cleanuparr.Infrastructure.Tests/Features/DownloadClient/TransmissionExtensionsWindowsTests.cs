using Cleanuparr.Infrastructure.Extensions;
using Shouldly;
using Transmission.API.RPC.Entity;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient;

public sealed class TransmissionExtensionsWindowsTests
{
    [SkippableFact]
    [Trait("Category", "Windows")]
    public void GetNewLocationByAppend_OnWindows_UsesBackslashes()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "Windows only");
        TorrentInfo torrent = new() { DownloadDir = @"D:\downloads" };

        torrent.GetNewLocationByAppend("movies").ShouldBe(@"D:\downloads\movies");

        torrent.DownloadDir = "D:/downloads/";
        torrent.GetNewLocationByAppend("movies").ShouldBe(@"D:\downloads\movies");

        torrent.DownloadDir = @"\\server\share\downloads";
        torrent.GetNewLocationByAppend("movies").ShouldBe(@"\\server\share\downloads\movies");
    }

    [SkippableFact]
    [Trait("Category", "Windows")]
    public void GetCategory_OnWindows_ReadsTheLastFolderFromADrivePath()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "Windows only");
        TorrentInfo torrent = new() { DownloadDir = @"D:\downloads\movies\" };

        torrent.GetCategory().ShouldBe("movies");
    }
}

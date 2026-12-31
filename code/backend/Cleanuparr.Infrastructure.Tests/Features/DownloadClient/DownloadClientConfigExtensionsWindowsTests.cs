using Cleanuparr.Domain.Enums;
using Cleanuparr.Infrastructure.Extensions;
using Cleanuparr.Persistence.Models.Configuration;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient;

public sealed class DownloadClientConfigExtensionsWindowsTests
{
    [SkippableFact]
    [Trait("Category", "Windows")]
    public void RemapAndTrim_OnWindows_TrimsTheTrailingBackslash()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "Windows only");
        DownloadClientConfig config = new()
        {
            Name = "Client",
            TypeName = DownloadClientTypeName.qBittorrent,
            Type = DownloadClientType.Torrent,
            DownloadDirectorySource = @"D:\downloads",
            DownloadDirectoryTarget = @"E:\media",
        };

        config.RemapAndTrim(@"D:\downloads\").ShouldBe(@"E:\media");
        config.RemapAndTrim("D:/downloads/Show/").ShouldBe(@"E:\media\Show");
        config.RemapAndTrim(@"D:\downloads\show\file.mkv").ShouldBe(@"E:\media\show\file.mkv");
    }
}

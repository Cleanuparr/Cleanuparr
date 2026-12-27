using Cleanuparr.Domain.Entities.RTorrent.Response;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Infrastructure.Features.DownloadClient.RTorrent;
using Cleanuparr.Persistence.Models.Configuration;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient.RTorrent;

[Collection("ConfigPathState")]
public class DeleteDownload_Scenarios : RTorrentServiceTests
{
    public DeleteDownload_Scenarios(RTorrentServiceFixture fixture) : base(fixture)
    {
    }

    [Fact]
    public async Task DeleteFilesFalse_OnlyRemovesTorrent()
    {
        var sut = _fixture.CreateSut();
        RTorrentItemWrapper torrent = new(new RTorrentTorrent { Hash = "TEST-HASH", Name = "Test" }, null, TimeProvider.System, false);

        await sut.DeleteDownload(torrent, false);

        await _fixture.ClientWrapper.Received(1).DeleteTorrentAsync("TEST-HASH");
        await _fixture.ClientWrapper.DidNotReceive().StopTorrentAsync(Arg.Any<string>());
    }

    [Fact]
    public async Task DeleteFiles_PathAlreadyGone_StillRemovesTorrent()
    {
        RTorrentService sut = _fixture.CreateSut();
        string missingPath = Path.Combine(Path.GetTempPath(), $"rtorrent-missing-{Guid.NewGuid()}");
        RTorrentItemWrapper torrent = new(new RTorrentTorrent { Hash = "TEST-HASH", Name = "Test", BasePath = missingPath }, null, TimeProvider.System, false);

        await sut.DeleteDownload(torrent, true);

        await _fixture.ClientWrapper.Received(1).DeleteTorrentAsync("TEST-HASH");
    }

    [Fact]
    public async Task DeleteFiles_StopsThenDeletesFilesThenRemovesTorrent()
    {
        var sut = _fixture.CreateSut();
        string tempDir = Directory.CreateTempSubdirectory("rtorrent-delete-order-").FullName;

        try
        {
            RTorrentItemWrapper torrent = new(new RTorrentTorrent { Hash = "TEST-HASH", Name = "Test", BasePath = tempDir }, null, TimeProvider.System, false);

            await sut.DeleteDownload(torrent, true);

            Directory.Exists(tempDir).ShouldBeFalse();
            Received.InOrder(() =>
            {
                _fixture.ClientWrapper.StopTorrentAsync("TEST-HASH");
                _fixture.ClientWrapper.DeleteTorrentAsync("TEST-HASH");
            });
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, true);
            }
        }
    }

    [SkippableFact]
    public async Task DeleteFiles_WindowsPathOnLinux_StillRemovesTorrent()
    {
        Skip.If(OperatingSystem.IsWindows(), "Windows paths are rooted on Windows");
        RTorrentService sut = _fixture.CreateSut();
        RTorrentItemWrapper torrent = new(new RTorrentTorrent { Hash = "TEST-HASH", Name = "Test", BasePath = @"D:\downloads\job" }, null, TimeProvider.System, false);

        await sut.DeleteDownload(torrent, true);

        await _fixture.ClientWrapper.Received(1).DeleteTorrentAsync("TEST-HASH");
    }

    [Fact]
    public async Task RefusedPath_ThrowsAndLeavesTheTorrentRunning()
    {
        string targetRoot = Directory.CreateTempSubdirectory("rtorrent-guard-target-").FullName;
        DownloadClientConfig config = new()
        {
            Id = Guid.NewGuid(),
            Name = "Test rTorrent Client",
            TypeName = DownloadClientTypeName.rTorrent,
            Type = DownloadClientType.Torrent,
            Enabled = true,
            Host = new Uri("http://localhost/RPC2"),
            Username = "admin",
            Password = "admin",
            UrlBase = "",
            DownloadDirectoryTarget = targetRoot,
        };
        RTorrentService sut = _fixture.CreateSut(config);

        try
        {
            RTorrentItemWrapper torrent = new(new RTorrentTorrent { Hash = "TEST-HASH", Name = "Test", BasePath = targetRoot }, null, TimeProvider.System, false);

            await Should.ThrowAsync<IOException>(() => sut.DeleteDownload(torrent, true));

            Directory.Exists(targetRoot).ShouldBeTrue();
            await _fixture.ClientWrapper.DidNotReceive().StopTorrentAsync(Arg.Any<string>());
            await _fixture.ClientWrapper.DidNotReceive().DeleteTorrentAsync(Arg.Any<string>());
        }
        finally
        {
            if (Directory.Exists(targetRoot))
            {
                Directory.Delete(targetRoot, true);
            }
        }
    }

    [Fact]
    public async Task FileDeleteFails_ThrowsAndDoesNotRemoveTorrent()
    {
        var sut = _fixture.CreateSut();
        string tempDir = Directory.CreateTempSubdirectory("rtorrent-delete-fail-").FullName;
        await File.WriteAllTextAsync(Path.Combine(tempDir, "file.mkv"), "x");

        // No write permission on the folder itself blocks deleting its entries.
        File.SetUnixFileMode(tempDir, UnixFileMode.UserRead | UnixFileMode.UserExecute);

        try
        {
            RTorrentItemWrapper torrent = new(new RTorrentTorrent { Hash = "TEST-HASH", Name = "Test", BasePath = tempDir }, null, TimeProvider.System, false);

            await Should.ThrowAsync<IOException>(() => sut.DeleteDownload(torrent, true));

            await _fixture.ClientWrapper.Received(1).StopTorrentAsync("TEST-HASH");
            await _fixture.ClientWrapper.DidNotReceive().DeleteTorrentAsync(Arg.Any<string>());
        }
        finally
        {
            File.SetUnixFileMode(tempDir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            Directory.Delete(tempDir, true);
        }
    }
}

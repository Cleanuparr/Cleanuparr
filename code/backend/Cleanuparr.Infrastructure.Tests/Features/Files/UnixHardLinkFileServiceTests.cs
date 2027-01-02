using Cleanuparr.Infrastructure.Features.Files;
using Microsoft.Extensions.Logging;
using Mono.Unix.Native;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.Files;

public sealed class UnixHardLinkFileServiceTests : IDisposable
{
    private readonly string _root;
    private readonly string _ignoredDir;
    private readonly string _downloadDir;
    private readonly UnixHardLinkFileService _sut;

    public UnixHardLinkFileServiceTests()
    {
        _root = Path.Combine(Path.GetTempPath(), $"cleanuparr-hardlinks-{Guid.NewGuid():N}");
        _ignoredDir = Path.Combine(_root, "ignored");
        _downloadDir = Path.Combine(_ignoredDir, "downloads");
        Directory.CreateDirectory(_ignoredDir);
        Directory.CreateDirectory(_downloadDir);
        _sut = new UnixHardLinkFileService(Substitute.For<ILogger<UnixHardLinkFileService>>());
    }

    public void Dispose()
    {
        _sut.Dispose();
        Directory.Delete(_root, true);
    }

    [SkippableFact]
    public void GetHardLinkCount_LinkOnlyInIgnoredDir_ReturnsZero()
    {
        Skip.If(OperatingSystem.IsWindows());

        string download = CreateFile(_downloadDir, "movie.mkv");
        Syscall.link(download, Path.Combine(_ignoredDir, "cross-seed.mkv")).ShouldBe(0);
        _sut.PopulateFileCounts(_ignoredDir);

        _sut.GetHardLinkCount(download, true).ShouldBe(0);
    }

    [SkippableFact]
    public void GetHardLinkCount_LinkOutsideIgnoredDir_ReturnsOne()
    {
        Skip.If(OperatingSystem.IsWindows());

        string download = CreateFile(_downloadDir, "movie.mkv");
        Syscall.link(download, Path.Combine(_root, "library.mkv")).ShouldBe(0);
        _sut.PopulateFileCounts(_ignoredDir);

        _sut.GetHardLinkCount(download, true).ShouldBe(1);
    }

    [SkippableFact]
    [Trait("Category", "macOS")]
    public void PopulateFileCounts_SameFolderInDifferentCasing_CountsLinksOnce()
    {
        Skip.IfNot(OperatingSystem.IsMacOS(), "macOS only");
        Skip.If(!Directory.Exists(Path.Combine(_root, "IGNORED")), "requires a case insensitive file system");

        string download = CreateFile(_downloadDir, "movie.mkv");
        Syscall.link(download, Path.Combine(_root, "library.mkv")).ShouldBe(0);
        _sut.PopulateFileCounts(_ignoredDir);
        _sut.PopulateFileCounts(Path.Combine(_root, "IGNORED"));

        _sut.GetHardLinkCount(download, true).ShouldBe(1);
    }

    [SkippableFact]
    public void PopulateFileCounts_SiblingFoldersDifferingOnlyInCasing_CountsBothLinks()
    {
        Skip.IfNot(OperatingSystem.IsLinux(), "Linux only");

        string dirLower = Path.Combine(_root, "a");
        string dirUpper = Path.Combine(_root, "A");
        Directory.CreateDirectory(dirLower);
        Directory.CreateDirectory(dirUpper);
        string file = CreateFile(dirLower, "movie.mkv");
        Syscall.link(file, Path.Combine(dirUpper, "movie.mkv")).ShouldBe(0);

        _sut.PopulateFileCounts(_root);

        _sut.GetHardLinkCount(file, true).ShouldBe(0);
    }

    private static string CreateFile(string directory, string name)
    {
        string path = Path.Combine(directory, name);
        File.WriteAllText(path, name);
        return path;
    }
}

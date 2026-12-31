using Cleanuparr.Infrastructure.Features.Files;
using Cleanuparr.Infrastructure.Tests.TestHelpers;
using Microsoft.Extensions.Logging;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.Files;

public sealed class HardLinkFileServiceWindowsTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("cleanuparr-hardlink-service-").FullName;
    private readonly IUnixHardLinkFileService _unix = Substitute.For<IUnixHardLinkFileService>();
    private readonly WindowsHardLinkFileService _windows;
    private readonly HardLinkFileService _service;

    public HardLinkFileServiceWindowsTests()
    {
        _windows = new WindowsHardLinkFileService(Substitute.For<ILogger<WindowsHardLinkFileService>>());
        _service = new HardLinkFileService(
            Substitute.For<ILogger<HardLinkFileService>>(),
            _unix,
            _windows);
    }

    public void Dispose()
    {
        _windows.Dispose();

        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    [SkippableFact]
    [Trait("Category", "Windows")]
    public void PopulateFileCounts_OnWindows_UsesWindowsService()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "Windows only");
        string file = Path.Combine(_directory, "original.mkv");
        File.WriteAllText(file, "content");
        HardLinkTestHelper.CreateHardLink(Path.Combine(_directory, "copy.mkv"), file);

        _service.PopulateFileCounts(_directory);

        _unix.DidNotReceiveWithAnyArgs().PopulateFileCounts(default!);
        _service.GetHardLinkCount(file, true).ShouldBe(0);
        _unix.DidNotReceiveWithAnyArgs().GetHardLinkCount(default!, default);
    }

    [SkippableFact]
    [Trait("Category", "Windows")]
    public void GetHardLinkCount_OnWindows_UsesWindowsServiceForExistingFile()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "Windows only");
        string file = Path.Combine(_directory, "file.mkv");
        File.WriteAllText(file, "content");

        _service.GetHardLinkCount(file, false).ShouldBe(0);

        _unix.DidNotReceiveWithAnyArgs().GetHardLinkCount(default!, default);
    }
}

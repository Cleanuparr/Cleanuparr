using Cleanuparr.Shared.Helpers;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Shared;

public sealed class PathHelperWindowsTests
{
    [SkippableFact]
    [Trait("Category", "Windows")]
    public void RemapPath_OnWindows_RemapsDrivePathWithBackslashes()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "Windows only");

        PathHelper.RemapPath(@"D:\downloads\show\file.mkv", @"D:\downloads", @"E:\media")
            .ShouldBe(@"E:\media\show\file.mkv");
        PathHelper.RemapPath(@"D:\downloads", @"D:\downloads", @"E:\media")
            .ShouldBe(@"E:\media");
    }

    [SkippableFact]
    [Trait("Category", "Windows")]
    public void NormalizeAndRemap_OnWindows_NormalizesMixedSeparatorsBeforeRemapping()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "Windows only");

        PathHelper.NormalizeAndRemap(@"D:/downloads/show/file.mkv", @"D:\downloads", @"E:\media")
            .ShouldBe(@"E:\media\show\file.mkv");
        PathHelper.NormalizeAndRemap(@"D:\DOWNLOADS\Show\file.mkv", @"d:\downloads", @"E:\media")
            .ShouldBe(@"E:\media\Show\file.mkv");
    }

    [SkippableFact]
    [Trait("Category", "Windows")]
    public void NormalizeAndRemap_OnWindows_KeepsUncPrefix()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "Windows only");

        PathHelper.NormalizeAndRemap(@"\\nas\downloads\show\file.mkv", @"\\nas\downloads", @"C:\media")
            .ShouldBe(@"C:\media\show\file.mkv");
    }
}

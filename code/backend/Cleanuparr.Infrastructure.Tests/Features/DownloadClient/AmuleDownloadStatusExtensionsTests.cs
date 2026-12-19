using Cleanuparr.Domain.Enums;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient;

public sealed class AmuleDownloadStatusExtensionsTests
{
    [Theory]
    [InlineData("downloading", AmuleDownloadStatus.Downloading)]
    [InlineData("waiting", AmuleDownloadStatus.Waiting)]
    [InlineData("hashing", AmuleDownloadStatus.Hashing)]
    [InlineData("allocating", AmuleDownloadStatus.Allocating)]
    [InlineData("paused", AmuleDownloadStatus.Paused)]
    [InlineData("stopped", AmuleDownloadStatus.Stopped)]
    [InlineData("completing", AmuleDownloadStatus.Completing)]
    [InlineData("completed", AmuleDownloadStatus.Completed)]
    [InlineData("erroneous", AmuleDownloadStatus.Erroneous)]
    [InlineData("insufficient_disk", AmuleDownloadStatus.InsufficientDisk)]
    public void Parse_KnownStatus_ReturnsMember(string status, AmuleDownloadStatus expected)
    {
        AmuleDownloadStatusExtensions.Parse(status).ShouldBe(expected);
    }

    [Theory]
    [InlineData("DOWNLOADING", AmuleDownloadStatus.Downloading)]
    [InlineData(" Paused ", AmuleDownloadStatus.Paused)]
    [InlineData("Insufficient_Disk", AmuleDownloadStatus.InsufficientDisk)]
    public void Parse_DifferentCasingOrWhitespace_ReturnsMember(string status, AmuleDownloadStatus expected)
    {
        AmuleDownloadStatusExtensions.Parse(status).ShouldBe(expected);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("unknown")]
    [InlineData("from_the_future")]
    public void Parse_UnrecognisedStatus_ReturnsUnknownWithoutThrowing(string? status)
    {
        AmuleDownloadStatusExtensions.Parse(status).ShouldBe(AmuleDownloadStatus.Unknown);
    }
}

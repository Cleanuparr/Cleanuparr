using Cleanuparr.Domain.Entities.RTorrent.Response;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Infrastructure.Features.DownloadClient.RTorrent;
using Microsoft.Extensions.Time.Testing;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient;

public class RTorrentItemWrapperTests
{
    public class PropertyMapping_Tests
    {
        [Fact]
        public void MapsHash()
        {
            // Arrange
            var torrent = new RTorrentTorrent { Hash = "ABC123DEF456", Name = "Test" };

            // Act
            RTorrentItemWrapper wrapper = new(torrent, null, TimeProvider.System, false);

            // Assert
            wrapper.DownloadId.ShouldBe("ABC123DEF456");
        }

        [Fact]
        public void MapsName()
        {
            // Arrange
            var torrent = new RTorrentTorrent { Hash = "HASH1", Name = "Test Torrent Name" };

            // Act
            RTorrentItemWrapper wrapper = new(torrent, null, TimeProvider.System, false);

            // Assert
            wrapper.Name.ShouldBe("Test Torrent Name");
        }

        [Fact]
        public void MapsIsPrivate_True()
        {
            // Arrange
            var torrent = new RTorrentTorrent { Hash = "HASH1", Name = "Test", IsPrivate = 1 };

            // Act
            RTorrentItemWrapper wrapper = new(torrent, null, TimeProvider.System, false);

            // Assert
            wrapper.IsPrivate.ShouldBeTrue();
        }

        [Fact]
        public void MapsIsPrivate_False()
        {
            // Arrange
            var torrent = new RTorrentTorrent { Hash = "HASH1", Name = "Test", IsPrivate = 0 };

            // Act
            RTorrentItemWrapper wrapper = new(torrent, null, TimeProvider.System, false);

            // Assert
            wrapper.IsPrivate.ShouldBeFalse();
        }

        [Fact]
        public void MapsSize()
        {
            // Arrange
            var torrent = new RTorrentTorrent { Hash = "HASH1", Name = "Test", SizeBytes = 1024000 };

            // Act
            RTorrentItemWrapper wrapper = new(torrent, null, TimeProvider.System, false);

            // Assert
            wrapper.Size.ShouldBe(1024000);
        }

        [Fact]
        public void MapsDownloadSpeed()
        {
            // Arrange
            var torrent = new RTorrentTorrent { Hash = "HASH1", Name = "Test", DownRate = 500000 };

            // Act
            RTorrentItemWrapper wrapper = new(torrent, null, TimeProvider.System, false);

            // Assert
            wrapper.DownloadSpeed.ShouldBe(500000);
        }

        [Fact]
        public void MapsDownloadedBytes()
        {
            // Arrange
            var torrent = new RTorrentTorrent { Hash = "HASH1", Name = "Test", CompletedBytes = 750000 };

            // Act
            RTorrentItemWrapper wrapper = new(torrent, null, TimeProvider.System, false);

            // Assert
            wrapper.DownloadedBytes.ShouldBe(750000);
        }

        [Fact]
        public void MapsCategory()
        {
            // Arrange
            var torrent = new RTorrentTorrent { Hash = "HASH1", Name = "Test", Label = "movies" };

            // Act
            RTorrentItemWrapper wrapper = new(torrent, null, TimeProvider.System, false);

            // Assert
            wrapper.Category.ShouldBe("movies");
        }

        [Fact]
        public void CategoryIsSettable()
        {
            // Arrange
            var torrent = new RTorrentTorrent { Hash = "HASH1", Name = "Test", Label = "movies" };
            RTorrentItemWrapper wrapper = new(torrent, null, TimeProvider.System, false);

            // Act
            wrapper.Category = "tv";

            // Assert
            wrapper.Category.ShouldBe("tv");
        }
    }

    public class Ratio_Tests
    {
        [Fact]
        public void ConvertsRatioFromRTorrentFormat()
        {
            // rTorrent returns ratio * 1000, so 1500 = 1.5 ratio
            // Arrange
            var torrent = new RTorrentTorrent { Hash = "HASH1", Name = "Test", Ratio = 1500 };

            // Act
            RTorrentItemWrapper wrapper = new(torrent, null, TimeProvider.System, false);

            // Assert
            wrapper.Ratio.ShouldBe(1.5);
        }

        [Fact]
        public void HandlesZeroRatio()
        {
            // Arrange
            var torrent = new RTorrentTorrent { Hash = "HASH1", Name = "Test", Ratio = 0 };

            // Act
            RTorrentItemWrapper wrapper = new(torrent, null, TimeProvider.System, false);

            // Assert
            wrapper.Ratio.ShouldBe(0);
        }

        [Fact]
        public void HandlesHighRatio()
        {
            // Arrange - 10.0 ratio = 10000 in rTorrent
            var torrent = new RTorrentTorrent { Hash = "HASH1", Name = "Test", Ratio = 10000 };

            // Act
            RTorrentItemWrapper wrapper = new(torrent, null, TimeProvider.System, false);

            // Assert
            wrapper.Ratio.ShouldBe(10.0);
        }
    }

    public class CompletionPercentage_Tests
    {
        [Fact]
        public void CalculatesCorrectPercentage()
        {
            // Arrange
            var torrent = new RTorrentTorrent
            {
                Hash = "HASH1",
                Name = "Test",
                SizeBytes = 1000,
                CompletedBytes = 500
            };

            // Act
            RTorrentItemWrapper wrapper = new(torrent, null, TimeProvider.System, false);

            // Assert
            wrapper.CompletionPercentage.ShouldBe(50.0);
        }

        [Fact]
        public void ReturnsZero_WhenSizeIsZero()
        {
            // Arrange
            var torrent = new RTorrentTorrent
            {
                Hash = "HASH1",
                Name = "Test",
                SizeBytes = 0,
                CompletedBytes = 0
            };

            // Act
            RTorrentItemWrapper wrapper = new(torrent, null, TimeProvider.System, false);

            // Assert
            wrapper.CompletionPercentage.ShouldBe(0.0);
        }

        [Fact]
        public void ReturnsHundred_WhenComplete()
        {
            // Arrange
            var torrent = new RTorrentTorrent
            {
                Hash = "HASH1",
                Name = "Test",
                SizeBytes = 1000,
                CompletedBytes = 1000
            };

            // Act
            RTorrentItemWrapper wrapper = new(torrent, null, TimeProvider.System, false);

            // Assert
            wrapper.CompletionPercentage.ShouldBe(100.0);
        }
    }

    public class IsDownloading_Tests
    {
        [Fact]
        public void ReturnsTrue_WhenStateIsStartedAndNotComplete()
        {
            // Arrange
            var torrent = new RTorrentTorrent
            {
                Hash = "HASH1",
                Name = "Test",
                State = 1,  // Started
                IsActive = 1,
                Complete = 0  // Not complete
            };

            // Act
            RTorrentItemWrapper wrapper = new(torrent, null, TimeProvider.System, false);

            // Assert
            wrapper.IsDownloading().ShouldBeTrue();
        }

        [Fact]
        public void ReturnsFalse_WhenPaused()
        {
            // Arrange
            RTorrentTorrent torrent = new RTorrentTorrent
            {
                Hash = "HASH1",
                Name = "Test",
                State = 1,
                IsActive = 0,
                Complete = 0
            };

            // Act
            RTorrentItemWrapper wrapper = new RTorrentItemWrapper(torrent, null, TimeProvider.System, false);

            // Assert
            wrapper.IsDownloading().ShouldBeFalse();
        }

        [Fact]
        public void ReturnsFalse_WhenStopped()
        {
            // Arrange
            var torrent = new RTorrentTorrent
            {
                Hash = "HASH1",
                Name = "Test",
                State = 0,  // Stopped
                Complete = 0
            };

            // Act
            RTorrentItemWrapper wrapper = new(torrent, null, TimeProvider.System, false);

            // Assert
            wrapper.IsDownloading().ShouldBeFalse();
        }

        [Fact]
        public void ReturnsFalse_WhenComplete()
        {
            // Arrange
            var torrent = new RTorrentTorrent
            {
                Hash = "HASH1",
                Name = "Test",
                State = 1,  // Started
                IsActive = 1,
                Complete = 1  // Complete (seeding)
            };

            // Act
            RTorrentItemWrapper wrapper = new(torrent, null, TimeProvider.System, false);

            // Assert
            wrapper.IsDownloading().ShouldBeFalse();
        }
    }

    public class IsStalled_Tests
    {
        [Fact]
        public void ReturnsTrue_WhenDownloadingWithNoSpeed()
        {
            // Arrange
            var torrent = new RTorrentTorrent
            {
                Hash = "HASH1",
                Name = "Test",
                State = 1,
                IsActive = 1,
                Complete = 0,
                DownRate = 0,
                SizeBytes = 1000,
                CompletedBytes = 500
            };

            // Act
            RTorrentItemWrapper wrapper = new(torrent, null, TimeProvider.System, false);

            // Assert
            wrapper.IsStalled().ShouldBeTrue();
        }

        [Fact]
        public void ReturnsFalse_WhenPausedWithNoSpeed()
        {
            // Arrange
            RTorrentTorrent torrent = new RTorrentTorrent
            {
                Hash = "HASH1",
                Name = "Test",
                State = 1,
                IsActive = 0,
                Complete = 0,
                DownRate = 0,
                SizeBytes = 1000,
                CompletedBytes = 500
            };

            // Act
            RTorrentItemWrapper wrapper = new RTorrentItemWrapper(torrent, null, TimeProvider.System, false);

            // Assert
            wrapper.IsStalled().ShouldBeFalse();
        }

        [Fact]
        public void ReturnsFalse_WhenDownloadingWithSpeed()
        {
            // Arrange
            var torrent = new RTorrentTorrent
            {
                Hash = "HASH1",
                Name = "Test",
                State = 1,
                IsActive = 1,
                Complete = 0,
                DownRate = 100000,
                SizeBytes = 1000,
                CompletedBytes = 500
            };

            // Act
            RTorrentItemWrapper wrapper = new(torrent, null, TimeProvider.System, false);

            // Assert
            wrapper.IsStalled().ShouldBeFalse();
        }

        [Fact]
        public void ReturnsFalse_WhenNotDownloading()
        {
            // Arrange
            var torrent = new RTorrentTorrent
            {
                Hash = "HASH1",
                Name = "Test",
                State = 0,  // Stopped
                Complete = 0,
                DownRate = 0
            };

            // Act
            RTorrentItemWrapper wrapper = new(torrent, null, TimeProvider.System, false);

            // Assert
            wrapper.IsStalled().ShouldBeFalse();
        }
    }

    public class SeedingTime_Tests
    {
        [Fact]
        public void ReturnsZero_WhenNotComplete()
        {
            // Arrange
            var torrent = new RTorrentTorrent
            {
                Hash = "HASH1",
                Name = "Test",
                Complete = 0,
                TimestampFinished = 0
            };

            // Act
            RTorrentItemWrapper wrapper = new(torrent, null, TimeProvider.System, false);

            // Assert
            wrapper.SeedingTimeSeconds.ShouldBe(0);
        }

        [Fact]
        public void ReturnsZero_WhenNoFinishTimestamp()
        {
            // Arrange
            var torrent = new RTorrentTorrent
            {
                Hash = "HASH1",
                Name = "Test",
                Complete = 1,
                TimestampFinished = 0
            };

            // Act
            RTorrentItemWrapper wrapper = new(torrent, null, TimeProvider.System, false);

            // Assert
            wrapper.SeedingTimeSeconds.ShouldBe(0);
        }

        [Fact]
        public void CalculatesSeedingTime_WhenComplete()
        {
            // Arrange
            FakeTimeProvider timeProvider = new(new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero));
            long finishedTime = timeProvider.GetUtcNow().AddHours(-2).ToUnixTimeSeconds();
            RTorrentTorrent torrent = new()
            {
                Hash = "HASH1",
                Name = "Test",
                Complete = 1,
                TimestampFinished = finishedTime
            };

            // Act
            RTorrentItemWrapper wrapper = new(torrent, null, timeProvider, false);

            // Assert
            wrapper.SeedingTimeSeconds.ShouldBe(7200);
        }

        [Fact]
        public void CalculatesSeedingTime_WhenTheClockAdvances()
        {
            // Arrange
            FakeTimeProvider timeProvider = new(new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero));
            RTorrentTorrent torrent = new()
            {
                Hash = "HASH1",
                Name = "Test",
                Complete = 1,
                TimestampFinished = timeProvider.GetUtcNow().ToUnixTimeSeconds()
            };
            RTorrentItemWrapper wrapper = new(torrent, null, timeProvider, false);

            // Act
            timeProvider.Advance(TimeSpan.FromMinutes(30));

            // Assert
            wrapper.SeedingTimeSeconds.ShouldBe(1800);
        }
    }

    public class Eta_Tests
    {
        [Fact]
        public void ReturnsZero_WhenNoDownloadSpeed()
        {
            // Arrange
            var torrent = new RTorrentTorrent
            {
                Hash = "HASH1",
                Name = "Test",
                SizeBytes = 1000,
                CompletedBytes = 500,
                DownRate = 0
            };

            // Act
            RTorrentItemWrapper wrapper = new(torrent, null, TimeProvider.System, false);

            // Assert
            wrapper.Eta.ShouldBe(0);
        }

        [Fact]
        public void CalculatesEta_WhenDownloading()
        {
            // Arrange - 500 bytes remaining at 100 bytes/sec = 5 seconds ETA
            var torrent = new RTorrentTorrent
            {
                Hash = "HASH1",
                Name = "Test",
                SizeBytes = 1000,
                CompletedBytes = 500,
                DownRate = 100
            };

            // Act
            RTorrentItemWrapper wrapper = new(torrent, null, TimeProvider.System, false);

            // Assert
            wrapper.Eta.ShouldBe(5);
        }

        [Fact]
        public void ReturnsZero_WhenComplete()
        {
            // Arrange
            var torrent = new RTorrentTorrent
            {
                Hash = "HASH1",
                Name = "Test",
                SizeBytes = 1000,
                CompletedBytes = 1000,
                DownRate = 100
            };

            // Act
            RTorrentItemWrapper wrapper = new(torrent, null, TimeProvider.System, false);

            // Assert
            wrapper.Eta.ShouldBe(0);
        }
    }

    public class IsErrored_Tests
    {
        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        public void AlwaysReturnsFalse_SinceRTorrentReportsNoErrorState(int state)
        {
            // Arrange
            var torrent = new RTorrentTorrent { Hash = "HASH1", Name = "Test", State = state };
            RTorrentItemWrapper wrapper = new(torrent, null, TimeProvider.System, false);

            // Act
            var result = wrapper.IsErrored();

            // Assert
            result.ShouldBeFalse();
        }

        [Fact]
        public void ErrorMessage_ReturnsNull()
        {
            // Arrange
            var torrent = new RTorrentTorrent { Hash = "HASH1", Name = "Test" };
            RTorrentItemWrapper wrapper = new(torrent, null, TimeProvider.System, false);

            // Act
            var result = wrapper.ErrorMessage;

            // Assert
            result.ShouldBeNull();
        }
    }

    public class IsIgnored_Tests
    {
        [Fact]
        public void ReturnsFalse_WhenEmptyIgnoreList()
        {
            // Arrange
            var torrent = new RTorrentTorrent { Hash = "HASH1", Name = "Test", Label = "movies" };
            RTorrentItemWrapper wrapper = new(torrent, null, TimeProvider.System, false);

            // Act
            var result = wrapper.IsIgnored(new List<string>());

            // Assert
            result.ShouldBeFalse();
        }

        [Fact]
        public void ReturnsTrue_WhenHashMatches()
        {
            // Arrange
            var torrent = new RTorrentTorrent { Hash = "ABC123", Name = "Test", Label = "movies" };
            RTorrentItemWrapper wrapper = new(torrent, null, TimeProvider.System, false);

            // Act
            var result = wrapper.IsIgnored(new List<string> { "ABC123" });

            // Assert
            result.ShouldBeTrue();
        }

        [Fact]
        public void ReturnsTrue_WhenHashMatchesCaseInsensitive()
        {
            // Arrange
            var torrent = new RTorrentTorrent { Hash = "ABC123", Name = "Test", Label = "movies" };
            RTorrentItemWrapper wrapper = new(torrent, null, TimeProvider.System, false);

            // Act
            var result = wrapper.IsIgnored(new List<string> { "abc123" });

            // Assert
            result.ShouldBeTrue();
        }

        [Fact]
        public void ReturnsTrue_WhenCategoryMatches()
        {
            // Arrange
            var torrent = new RTorrentTorrent { Hash = "HASH1", Name = "Test", Label = "movies" };
            RTorrentItemWrapper wrapper = new(torrent, null, TimeProvider.System, false);

            // Act
            var result = wrapper.IsIgnored(new List<string> { "movies" });

            // Assert
            result.ShouldBeTrue();
        }

        [Fact]
        public void ReturnsTrue_WhenTrackerDomainMatches()
        {
            // Arrange
            var torrent = new RTorrentTorrent
            {
                Hash = "HASH1",
                Name = "Test",
                Label = "movies",
                Trackers = new List<string> { "https://tracker.example.com/announce" }
            };
            RTorrentItemWrapper wrapper = new(torrent, null, TimeProvider.System, false);

            // Act
            var result = wrapper.IsIgnored(new List<string> { "example.com" });

            // Assert
            result.ShouldBeTrue();
        }

        [Fact]
        public void ReturnsFalse_WhenNoMatch()
        {
            // Arrange
            var torrent = new RTorrentTorrent
            {
                Hash = "HASH1",
                Name = "Test",
                Label = "movies",
                Trackers = new List<string> { "https://tracker.example.com/announce" }
            };
            RTorrentItemWrapper wrapper = new(torrent, null, TimeProvider.System, false);

            // Act
            var result = wrapper.IsIgnored(new List<string> { "other.com", "tv", "HASH2" });

            // Assert
            result.ShouldBeFalse();
        }
    }

    [Fact]
    public void SeederCount_ReturnsNull()
    {
        // Arrange
        var torrent = new RTorrentTorrent { Hash = "HASH1", Name = "Test" };
        RTorrentItemWrapper wrapper = new(torrent, null, TimeProvider.System, false);

        // Act
        var result = wrapper.SeederCount;

        // Assert
        result.ShouldBeNull();
    }

    [Fact]
    public void TrackerHealth_ReturnsUnsupported()
    {
        // Arrange
        var torrent = new RTorrentTorrent { Hash = "HASH1", Name = "Test" };
        RTorrentItemWrapper wrapper = new(torrent, null, TimeProvider.System, false);

        // Act
        var result = wrapper.TrackerHealth;

        // Assert
        result.ShouldBe(TrackerHealth.Unsupported);
    }

    [Fact]
    public void AddedOn_ReturnsNull()
    {
        // Arrange
        var torrent = new RTorrentTorrent { Hash = "HASH1", Name = "Test" };
        RTorrentItemWrapper wrapper = new(torrent, null, TimeProvider.System, false);

        // Act
        var result = wrapper.AddedOn;

        // Assert
        result.ShouldBeNull();
    }

    public class SavePath_Tests
    {
        [Fact]
        public void ReturnsBasePath_WhenSet()
        {
            // Arrange
            RTorrentTorrent torrent = new() { Hash = "HASH1", Name = "Test", BasePath = "/downloads/Test", Directory = "/downloads", IsMultiFile = 0 };
            RTorrentItemWrapper wrapper = new(torrent, null, TimeProvider.System, false);

            // Act & Assert
            wrapper.SavePath.ShouldBe("/downloads/Test");
        }

        [Fact]
        public void ReturnsDirectory_WhenBasePathEmptyAndMultiFile()
        {
            // Arrange
            RTorrentTorrent torrent = new() { Hash = "HASH1", Name = "Test", BasePath = "", Directory = "/downloads/Test", IsMultiFile = 1 };
            RTorrentItemWrapper wrapper = new(torrent, null, TimeProvider.System, false);

            // Act & Assert
            wrapper.SavePath.ShouldBe("/downloads/Test");
        }

        [Fact]
        public void ReturnsDirectoryAndName_WhenBasePathEmptyAndSingleFile()
        {
            // Arrange
            RTorrentTorrent torrent = new() { Hash = "HASH1", Name = "Test.mkv", BasePath = "", Directory = "/downloads", IsMultiFile = 0 };
            RTorrentItemWrapper wrapper = new(torrent, null, TimeProvider.System, false);

            // Act & Assert
            wrapper.SavePath.ShouldBe(Path.Combine("/downloads", "Test.mkv"));
        }

        [Fact]
        public void ReturnsEmpty_WhenBasePathAndDirectoryEmpty()
        {
            // Arrange
            RTorrentTorrent torrent = new() { Hash = "HASH1", Name = "Test", BasePath = "", Directory = "", IsMultiFile = 0 };
            RTorrentItemWrapper wrapper = new(torrent, null, TimeProvider.System, false);

            // Act & Assert
            wrapper.SavePath.ShouldBeEmpty();
        }
    }

    public class Tags_Tests
    {
        [Fact]
        public void IsEmpty_WhenFloodTagsOff()
        {
            // Arrange
            RTorrentTorrent torrent = new() { Hash = "HASH1", Name = "Test", Label = "manual,sonarr" };

            // Act
            RTorrentItemWrapper wrapper = new(torrent, null, TimeProvider.System, false);

            // Assert
            wrapper.Tags.ShouldBeEmpty();
        }

        [Fact]
        public void IsDecoded_WhenFloodTagsOn()
        {
            // Arrange
            RTorrentTorrent torrent = new() { Hash = "HASH1", Name = "Test", Label = "TrackerName%20API,sonarr" };

            // Act
            RTorrentItemWrapper wrapper = new(torrent, null, TimeProvider.System, true);

            // Assert
            wrapper.Tags.ShouldBe(["TrackerName API", "sonarr"]);
            wrapper.Category.ShouldBe("TrackerName%20API,sonarr");
        }

        [Fact]
        public void IsIgnored_MatchesFloodTag_OnlyWhenFloodTagsOn()
        {
            // Arrange
            RTorrentTorrent torrent = new() { Hash = "HASH1", Name = "Test", Label = "example,sonarr" };
            RTorrentItemWrapper flood = new(torrent, null, TimeProvider.System, true);
            RTorrentItemWrapper plain = new(torrent, null, TimeProvider.System, false);
            List<string> ignored = ["SONARR"];

            // Act & Assert
            flood.IsIgnored(ignored).ShouldBeTrue();
            plain.IsIgnored(ignored).ShouldBeFalse();
        }

        [Fact]
        public void IsReparsed_WhenCategoryIsSet_AndFloodTagsOn()
        {
            // Arrange
            RTorrentTorrent torrent = new() { Hash = "HASH1", Name = "Test", Label = "sonarr" };
            RTorrentItemWrapper wrapper = new(torrent, null, TimeProvider.System, true);

            // Act
            wrapper.Category = "sonarr,cleanuparr-unlinked";

            // Assert
            wrapper.Tags.ShouldBe(["sonarr", "cleanuparr-unlinked"]);
        }

        [Fact]
        public void StaysEmpty_WhenCategoryIsSet_AndFloodTagsOff()
        {
            // Arrange
            RTorrentTorrent torrent = new() { Hash = "HASH1", Name = "Test", Label = "sonarr" };
            RTorrentItemWrapper wrapper = new(torrent, null, TimeProvider.System, false);

            // Act
            wrapper.Category = "sonarr,cleanuparr-unlinked";

            // Assert
            wrapper.Tags.ShouldBeEmpty();
        }
    }
}

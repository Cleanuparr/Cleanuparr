using Cleanuparr.Domain.Enums;
using Cleanuparr.Domain.Exceptions;
using Cleanuparr.Persistence.Models.Configuration.DownloadCleaner;
using Shouldly;
using Xunit;

namespace Cleanuparr.Persistence.Tests.Models.Configuration.DownloadCleaner;

public sealed class AmuleSeedingRuleTests
{
    private static AmuleSeedingRule CreateValidRule() => new()
    {
        Name = "test-category",
        Categories = ["test-category"],
        MaxRatio = 2.0,
        MaxSeedTime = -1,
        DeleteSourceFiles = true,
        Action = SeedingRuleAction.Delete,
    };

    [Fact]
    public void PrivacyType_DefaultsToPublic()
    {
        new AmuleSeedingRule().PrivacyType.ShouldBe(TorrentPrivacyType.Public);
    }

    [Fact]
    public void Validate_WithValidRule_DoesNotThrow()
    {
        Should.NotThrow(() => CreateValidRule().Validate());
    }

    [Theory]
    [InlineData(TorrentPrivacyType.Public)]
    [InlineData(TorrentPrivacyType.Both)]
    public void Validate_WithAcceptedPrivacyType_DoesNotThrow(TorrentPrivacyType privacyType)
    {
        AmuleSeedingRule rule = CreateValidRule() with { PrivacyType = privacyType };

        Should.NotThrow(() => rule.Validate());
    }

    [Fact]
    public void Validate_WithPrivateOnlyPrivacyType_ThrowsValidationException()
    {
        AmuleSeedingRule rule = CreateValidRule() with { PrivacyType = TorrentPrivacyType.Private };

        Should.Throw<CustomValidationException>(() => rule.Validate());
    }

    [Fact]
    public void Validate_WithStopAction_ThrowsValidationException()
    {
        AmuleSeedingRule rule = CreateValidRule() with { Action = SeedingRuleAction.Stop };

        Should.Throw<CustomValidationException>(() => rule.Validate());
    }

    [Fact]
    public void Validate_WithoutDeletingSourceFiles_ThrowsValidationException()
    {
        AmuleSeedingRule rule = CreateValidRule() with { DeleteSourceFiles = false };

        Should.Throw<CustomValidationException>(() => rule.Validate());
    }

    [Fact]
    public void Validate_WithTrackerPatterns_ThrowsValidationException()
    {
        AmuleSeedingRule rule = CreateValidRule() with { TrackerPatterns = ["tracker.example.com"] };

        Should.Throw<CustomValidationException>(() => rule.Validate());
    }

    [Fact]
    public void Validate_WithNoCategories_ThrowsValidationException()
    {
        AmuleSeedingRule rule = CreateValidRule() with { Categories = [] };

        Should.Throw<CustomValidationException>(() => rule.Validate());
    }
}

using Cleanuparr.Domain.Enums;
using Cleanuparr.Domain.Exceptions;
using Cleanuparr.Persistence.Models.Configuration.DownloadCleaner;
using Shouldly;
using Xunit;

namespace Cleanuparr.Persistence.Tests.Models.Configuration.DownloadCleaner;

public sealed class QBitSeedingRuleTests
{
    #region Default Values

    [Fact]
    public void PrivacyType_DefaultsToPublic()
    {
        var rule = new QBitSeedingRule
        {
            Name = "test",
            MaxRatio = -1,
            MinSeedTime = 0,
            MaxSeedTime = 24,
            DeleteSourceFiles = false
        };

        rule.PrivacyType.ShouldBe(TorrentPrivacyType.Public);
    }

    [Fact]
    public void MinSeeders_DefaultsToDisabled()
    {
        var rule = new QBitSeedingRule
        {
            Name = "test",
            MaxRatio = -1,
            MinSeedTime = 0,
            MaxSeedTime = 24,
            DeleteSourceFiles = false
        };

        rule.MinSeeders.ShouldBe(0);
    }

    #endregion

    #region Validate - Valid Configurations

    [Fact]
    public void Validate_WithValidMaxRatio_DoesNotThrow()
    {
        var config = new QBitSeedingRule
        {
            Name = "test-category",
            Categories = ["test-category"],
            MaxRatio = 2.0,
            MinSeedTime = 0,
            MaxSeedTime = -1,
            DeleteSourceFiles = true
        };

        Should.NotThrow(() => config.Validate());
    }

    [Fact]
    public void Validate_WithValidMaxSeedTime_DoesNotThrow()
    {
        var config = new QBitSeedingRule
        {
            Name = "test-category",
            Categories = ["test-category"],
            MaxRatio = -1,
            MinSeedTime = 0,
            MaxSeedTime = 24,
            DeleteSourceFiles = true
        };

        Should.NotThrow(() => config.Validate());
    }

    [Fact]
    public void Validate_WithBothMaxRatioAndMaxSeedTime_DoesNotThrow()
    {
        var config = new QBitSeedingRule
        {
            Name = "test-category",
            Categories = ["test-category"],
            MaxRatio = 2.0,
            MinSeedTime = 1,
            MaxSeedTime = 48,
            DeleteSourceFiles = true
        };

        Should.NotThrow(() => config.Validate());
    }

    [Fact]
    public void Validate_WithZeroMaxRatio_DoesNotThrow()
    {
        var config = new QBitSeedingRule
        {
            Name = "test-category",
            Categories = ["test-category"],
            MaxRatio = 0,
            MinSeedTime = 0,
            MaxSeedTime = -1,
            DeleteSourceFiles = true
        };

        Should.NotThrow(() => config.Validate());
    }

    [Fact]
    public void Validate_WithZeroMaxSeedTime_DoesNotThrow()
    {
        var config = new QBitSeedingRule
        {
            Name = "test-category",
            Categories = ["test-category"],
            MaxRatio = -1,
            MinSeedTime = 0,
            MaxSeedTime = 0,
            DeleteSourceFiles = true
        };

        Should.NotThrow(() => config.Validate());
    }

    #endregion

    #region Validate - Categories Validation

    [Fact]
    public void Validate_WithEmptyCategories_ThrowsValidationException()
    {
        var config = new QBitSeedingRule
        {
            Name = "test-category",
            Categories = [],
            MaxRatio = 2.0,
            MinSeedTime = 0,
            MaxSeedTime = -1,
            DeleteSourceFiles = true
        };

        var exception = Should.Throw<CustomValidationException>(() => config.Validate());
        exception.Message.ShouldBe("At least one category must be specified");
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public void Validate_WithBlankCategory_ThrowsValidationException(string category)
    {
        QBitSeedingRule config = new()
        {
            Name = "test-category",
            Categories = ["movies", category],
            MaxRatio = 2.0,
            MinSeedTime = 0,
            MaxSeedTime = -1,
            DeleteSourceFiles = true
        };

        CustomValidationException exception = Should.Throw<CustomValidationException>(() => config.Validate());
        exception.Message.ShouldBe("Categories can not be empty");
    }

    #endregion

    #region Validate - Name Validation

    [Fact]
    public void Validate_WithEmptyName_ThrowsValidationException()
    {
        var config = new QBitSeedingRule
        {
            Name = "",
            MaxRatio = 2.0,
            MinSeedTime = 0,
            MaxSeedTime = -1,
            DeleteSourceFiles = true
        };

        var exception = Should.Throw<CustomValidationException>(() => config.Validate());
        exception.Message.ShouldBe("Rule name can not be empty");
    }

    [Fact]
    public void Validate_WithWhitespaceName_ThrowsValidationException()
    {
        var config = new QBitSeedingRule
        {
            Name = "   ",
            MaxRatio = 2.0,
            MinSeedTime = 0,
            MaxSeedTime = -1,
            DeleteSourceFiles = true
        };

        var exception = Should.Throw<CustomValidationException>(() => config.Validate());
        exception.Message.ShouldBe("Rule name can not be empty");
    }

    [Fact]
    public void Validate_WithTabOnlyName_ThrowsValidationException()
    {
        var config = new QBitSeedingRule
        {
            Name = "\t",
            MaxRatio = 2.0,
            MinSeedTime = 0,
            MaxSeedTime = -1,
            DeleteSourceFiles = true
        };

        var exception = Should.Throw<CustomValidationException>(() => config.Validate());
        exception.Message.ShouldBe("Rule name can not be empty");
    }

    #endregion

    #region Validate - MaxRatio and MaxSeedTime Validation

    [Fact]
    public void Validate_WithBothNegative_ThrowsValidationException()
    {
        var config = new QBitSeedingRule
        {
            Name = "test-category",
            Categories = ["test-category"],
            MaxRatio = -1,
            MinSeedTime = 0,
            MaxSeedTime = -1,
            DeleteSourceFiles = true
        };

        var exception = Should.Throw<CustomValidationException>(() => config.Validate());
        exception.Message.ShouldBe("Either max ratio or max seed time must be set to a non-negative value");
    }

    [Theory]
    [InlineData(-1, -0.1)]
    [InlineData(-0.5, -1)]
    [InlineData(-100, -100)]
    public void Validate_WithVariousNegativeValues_ThrowsValidationException(double maxRatio, double maxSeedTime)
    {
        var config = new QBitSeedingRule
        {
            Name = "test-category",
            Categories = ["test-category"],
            MaxRatio = maxRatio,
            MinSeedTime = 0,
            MaxSeedTime = maxSeedTime,
            DeleteSourceFiles = true
        };

        var exception = Should.Throw<CustomValidationException>(() => config.Validate());
        exception.Message.ShouldBe("Either max ratio or max seed time must be set to a non-negative value");
    }

    [Theory]
    [InlineData(-0.5)]
    [InlineData(-2)]
    public void Validate_WithInvalidMaxRatio_ThrowsValidationException(double maxRatio)
    {
        var config = new QBitSeedingRule
        {
            Name = "test-category",
            Categories = ["test-category"],
            MaxRatio = maxRatio,
            MinSeedTime = 0,
            MaxSeedTime = 24,
            DeleteSourceFiles = true
        };

        var exception = Should.Throw<CustomValidationException>(() => config.Validate());
        exception.Message.ShouldBe("Max ratio must be -1 (disabled) or a non-negative number");
    }

    [Theory]
    [InlineData(-0.5)]
    [InlineData(-2)]
    public void Validate_WithInvalidMaxSeedTime_ThrowsValidationException(double maxSeedTime)
    {
        var config = new QBitSeedingRule
        {
            Name = "test-category",
            Categories = ["test-category"],
            MaxRatio = 2.0,
            MinSeedTime = 0,
            MaxSeedTime = maxSeedTime,
            DeleteSourceFiles = true
        };

        var exception = Should.Throw<CustomValidationException>(() => config.Validate());
        exception.Message.ShouldBe("Max seed time must be -1 (disabled) or a non-negative number");
    }

    #endregion

    #region Validate - MinSeedTime Validation

    [Fact]
    public void Validate_WithNegativeMinSeedTime_ThrowsValidationException()
    {
        var config = new QBitSeedingRule
        {
            Name = "test-category",
            Categories = ["test-category"],
            MaxRatio = 2.0,
            MinSeedTime = -1,
            MaxSeedTime = -1,
            DeleteSourceFiles = true
        };

        var exception = Should.Throw<CustomValidationException>(() => config.Validate());
        exception.Message.ShouldBe("Min seed time can not be negative");
    }

    [Theory]
    [InlineData(-0.1)]
    [InlineData(-1)]
    [InlineData(-100)]
    public void Validate_WithVariousNegativeMinSeedTime_ThrowsValidationException(double minSeedTime)
    {
        var config = new QBitSeedingRule
        {
            Name = "test-category",
            Categories = ["test-category"],
            MaxRatio = 2.0,
            MinSeedTime = minSeedTime,
            MaxSeedTime = -1,
            DeleteSourceFiles = true
        };

        var exception = Should.Throw<CustomValidationException>(() => config.Validate());
        exception.Message.ShouldBe("Min seed time can not be negative");
    }

    [Fact]
    public void Validate_WithZeroMinSeedTime_DoesNotThrow()
    {
        var config = new QBitSeedingRule
        {
            Name = "test-category",
            Categories = ["test-category"],
            MaxRatio = 2.0,
            MinSeedTime = 0,
            MaxSeedTime = -1,
            DeleteSourceFiles = true
        };

        Should.NotThrow(() => config.Validate());
    }

    [Fact]
    public void Validate_WithPositiveMinSeedTime_DoesNotThrow()
    {
        var config = new QBitSeedingRule
        {
            Name = "test-category",
            Categories = ["test-category"],
            MaxRatio = 2.0,
            MinSeedTime = 24,
            MaxSeedTime = -1,
            DeleteSourceFiles = true
        };

        Should.NotThrow(() => config.Validate());
    }

    #endregion

    #region Validate - MinSeeders Validation

    [Theory]
    [InlineData(0)]
    [InlineData(5)]
    public void Validate_WithValidMinSeeders_DoesNotThrow(int minSeeders)
    {
        var config = new QBitSeedingRule
        {
            Name = "test-category",
            Categories = ["test-category"],
            MaxRatio = 2.0,
            MinSeedTime = 0,
            MaxSeedTime = -1,
            MinSeeders = minSeeders,
            DeleteSourceFiles = true
        };

        Should.NotThrow(() => config.Validate());
    }

    [Fact]
    public void Validate_WithMinSeedersLessThanDisabled_ThrowsValidationException()
    {
        var config = new QBitSeedingRule
        {
            Name = "test-category",
            Categories = ["test-category"],
            MaxRatio = 2.0,
            MinSeedTime = 0,
            MaxSeedTime = -1,
            MinSeeders = -1,
            DeleteSourceFiles = true
        };

        var exception = Should.Throw<CustomValidationException>(() => config.Validate());
        exception.Message.ShouldBe("Min seeders can not be less than 0");
    }

    #endregion

    #region Validate - MaxInactiveDays Validation

    [Fact]
    public void MaxInactiveDays_DefaultsToDisabled()
    {
        var rule = new QBitSeedingRule
        {
            Name = "test",
            MaxRatio = -1,
            MinSeedTime = 0,
            MaxSeedTime = 24,
            DeleteSourceFiles = false
        };

        rule.MaxInactiveDays.ShouldBe(-1);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(30)]
    public void Validate_WithValidMaxInactiveDays_DoesNotThrow(double maxInactiveDays)
    {
        var config = new QBitSeedingRule
        {
            Name = "test-category",
            Categories = ["test-category"],
            MaxRatio = 2.0,
            MinSeedTime = 0,
            MaxSeedTime = -1,
            MaxInactiveDays = maxInactiveDays,
            DeleteSourceFiles = true
        };

        Should.NotThrow(() => config.Validate());
    }

    [Theory]
    [InlineData(-2)]
    [InlineData(-0.5)]
    public void Validate_WithInvalidMaxInactiveDays_ThrowsValidationException(double maxInactiveDays)
    {
        var config = new QBitSeedingRule
        {
            Name = "test-category",
            Categories = ["test-category"],
            MaxRatio = 2.0,
            MinSeedTime = 0,
            MaxSeedTime = -1,
            MaxInactiveDays = maxInactiveDays,
            DeleteSourceFiles = true
        };

        var exception = Should.Throw<CustomValidationException>(() => config.Validate());
        exception.Message.ShouldBe("Max inactive days must be -1 (disabled) or a non-negative number");
    }

    #endregion

    [Fact]
    public void DeleteSourceFiles_CanBeSetToFalse()
    {
        var config = new QBitSeedingRule
        {
            Name = "test-category",
            Categories = ["test-category"],
            MaxRatio = 2.0,
            MinSeedTime = 0,
            MaxSeedTime = -1,
            DeleteSourceFiles = false
        };

        config.DeleteSourceFiles.ShouldBeFalse();
    }
}

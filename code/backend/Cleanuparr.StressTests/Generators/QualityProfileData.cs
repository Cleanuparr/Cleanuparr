using Cleanuparr.Domain.Entities.Arr;

namespace Cleanuparr.StressTests.Generators;

public static class QualityProfileData
{
    public static IReadOnlyList<ArrQualityProfile> Generate()
    {
        return
        [
            new ArrQualityProfile { Id = 1, Name = "Any", UpgradeAllowed = true, CutoffFormatScore = 0 },
            new ArrQualityProfile { Id = 2, Name = "HD-1080p", UpgradeAllowed = true, CutoffFormatScore = 100 },
            new ArrQualityProfile { Id = 3, Name = "UHD-2160p", UpgradeAllowed = true, CutoffFormatScore = 200 },
        ];
    }
}

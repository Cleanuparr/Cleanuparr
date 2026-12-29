using Cleanuparr.Domain.Enums;
using Cleanuparr.StressTests.Driver;
using Shouldly;

namespace Cleanuparr.StressTests.Tests;

public sealed class SkipReasonTests
{
    [Theory]
    [InlineData(DownloadClientTypeName.Sabnzbd)]
    [InlineData(DownloadClientTypeName.Amule)]
    [InlineData((DownloadClientTypeName)99)]
    public void Malware_blocker_patterns_uses_the_same_skips_as_malware_blocker(DownloadClientTypeName client)
    {
        string? blocker = StressDriver.GetSkipReason(client, ScenarioKind.MalwareBlocker);
        string? patterns = StressDriver.GetSkipReason(client, ScenarioKind.MalwareBlockerPatterns);

        patterns.ShouldNotBeNull();
        patterns.ShouldBe(blocker);
    }

    [Fact]
    public void All_features_applies_client_limits_only_for_selected_features()
    {
        AllFeaturesFeature[] seekerOnly = [AllFeaturesFeature.Seeker];
        AllFeaturesFeature[] malware = [AllFeaturesFeature.MalwareBlocker];
        AllFeaturesFeature[] download = [AllFeaturesFeature.DownloadCleaner];
        AllFeaturesFeature[] queue = [AllFeaturesFeature.QueueCleaner];

        StressDriver.GetSkipReason(DownloadClientTypeName.Sabnzbd, ScenarioKind.AllFeatures, seekerOnly).ShouldBeNull();
        StressDriver.GetSkipReason(DownloadClientTypeName.Amule, ScenarioKind.AllFeatures, seekerOnly).ShouldBeNull();
        StressDriver.GetSkipReason(DownloadClientTypeName.Sabnzbd, ScenarioKind.AllFeatures, malware).ShouldNotBeNull();
        StressDriver.GetSkipReason(DownloadClientTypeName.Amule, ScenarioKind.AllFeatures, malware).ShouldNotBeNull();
        StressDriver.GetSkipReason(DownloadClientTypeName.Sabnzbd, ScenarioKind.AllFeatures, queue).ShouldNotBeNull();
        StressDriver.GetSkipReason(DownloadClientTypeName.Sabnzbd, ScenarioKind.AllFeatures, download).ShouldNotBeNull();
        StressDriver.GetSkipReason(DownloadClientTypeName.qBittorrent, ScenarioKind.AllFeatures, AllFeaturesSelection.All).ShouldBeNull();
    }
}

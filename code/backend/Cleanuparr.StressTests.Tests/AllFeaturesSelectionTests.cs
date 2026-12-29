using Cleanuparr.StressTests.Driver;
using Shouldly;

namespace Cleanuparr.StressTests.Tests;

[Collection("DriverOptions")]
public sealed class AllFeaturesSelectionTests
{
    [Fact]
    public void Default_selects_all_five_features_in_fixed_order()
    {
        DriverOptions? options = ParseWithoutFeaturesEnvironment("--scenario", "all-features", "--output", "out");
        DriverOptions? otherScenario = ParseWithoutFeaturesEnvironment("--scenario", "idle", "--output", "out");

        options.ShouldNotBeNull();
        options.Features.ShouldBe(AllFeaturesSelection.All);
        otherScenario.ShouldNotBeNull();
        otherScenario.Features.ShouldBe(AllFeaturesSelection.All);
    }

    [Fact]
    public void Subset_selects_only_the_named_features()
    {
        DriverOptions? options = ParseWithoutFeaturesEnvironment(
            "--scenario", "all-features", "--output", "out", "--features", "seeker,cfsync");

        options.ShouldNotBeNull();
        options.Features.ShouldBe([AllFeaturesFeature.Seeker, AllFeaturesFeature.CustomFormatScoreSync]);
    }

    [Fact]
    public void Subset_order_is_normalised_to_the_fixed_order()
    {
        DriverOptions? options = ParseWithoutFeaturesEnvironment(
            "--scenario", "all-features", "--output", "out", "--features", "cfsync,queue-cleaner,seeker");

        options.ShouldNotBeNull();
        options.Features.ShouldBe(
        [
            AllFeaturesFeature.QueueCleaner,
            AllFeaturesFeature.Seeker,
            AllFeaturesFeature.CustomFormatScoreSync,
        ]);
    }

    [Fact]
    public void Subset_parses_from_environment()
    {
        string? previous = Environment.GetEnvironmentVariable("STRESS_FEATURES");
        try
        {
            Environment.SetEnvironmentVariable("STRESS_FEATURES", "malware-blocker,seeker");

            DriverOptions? options = DriverOptions.Parse(["--scenario", "all-features", "--output", "out"]);

            options.ShouldNotBeNull();
            options.Features.ShouldBe([AllFeaturesFeature.MalwareBlocker, AllFeaturesFeature.Seeker]);
        }
        finally
        {
            Environment.SetEnvironmentVariable("STRESS_FEATURES", previous);
        }
    }

    [Fact]
    public void Unknown_feature_is_a_usage_error()
    {
        DriverOptions? options = ParseWithoutFeaturesEnvironment(
            "--scenario", "all-features", "--output", "out", "--features", "seeker,nope");

        options.ShouldBeNull();
        AllFeaturesSelection.TryParse("seeker,nope", out _, out string error).ShouldBeFalse();
        error.ShouldContain("unknown feature 'nope'");
    }

    [Fact]
    public void Duplicate_feature_is_a_usage_error()
    {
        DriverOptions? options = ParseWithoutFeaturesEnvironment(
            "--scenario", "all-features", "--output", "out", "--features", "seeker,seeker");

        options.ShouldBeNull();
        AllFeaturesSelection.TryParse("seeker,seeker", out _, out string error).ShouldBeFalse();
        error.ShouldContain("duplicate feature 'seeker'");
    }

    [Fact]
    public void Features_with_another_scenario_is_a_usage_error()
    {
        DriverOptions? options = ParseWithoutFeaturesEnvironment(
            "--scenario", "idle", "--output", "out", "--features", "seeker");

        options.ShouldBeNull();
    }

    [Fact]
    public void Cfsync_without_seeker_is_a_usage_error()
    {
        DriverOptions? options = ParseWithoutFeaturesEnvironment(
            "--scenario", "all-features", "--output", "out", "--features", "cfsync");

        options.ShouldBeNull();
        AllFeaturesSelection.TryParse("cfsync", out _, out string error).ShouldBeFalse();
        error.ShouldContain("cfsync requires seeker");
    }

    [Fact]
    public void Report_name_lists_a_subset_in_fixed_order()
    {
        AllFeaturesSelection.FormatScenarioName(AllFeaturesSelection.All).ShouldBe("all-features");
        AllFeaturesSelection.FormatScenarioName(
            [AllFeaturesFeature.CustomFormatScoreSync, AllFeaturesFeature.Seeker]).ShouldBe("all-features (seeker+cfsync)");
        AllFeaturesSelection.FormatScenarioName(
            [AllFeaturesFeature.DownloadCleaner, AllFeaturesFeature.QueueCleaner]).ShouldBe("all-features (queue-cleaner+download-cleaner)");
    }

    private static DriverOptions? ParseWithoutFeaturesEnvironment(params string[] args)
    {
        string? previous = Environment.GetEnvironmentVariable("STRESS_FEATURES");
        try
        {
            Environment.SetEnvironmentVariable("STRESS_FEATURES", null);
            return DriverOptions.Parse(args);
        }
        finally
        {
            Environment.SetEnvironmentVariable("STRESS_FEATURES", previous);
        }
    }
}

using Cleanuparr.StressTests.Driver;
using Shouldly;

namespace Cleanuparr.StressTests.Tests;

[Collection("DriverOptions")]
public sealed class DriverOptionsTests
{
    [Fact]
    public void Repeat_below_one_is_a_usage_error()
    {
        DriverOptions? zero = DriverOptions.Parse(["--scenario", "startup", "--output", "out", "--repeat", "0"]);
        DriverOptions? one = DriverOptions.Parse(["--scenario", "startup", "--output", "out", "--repeat", "1"]);

        zero.ShouldBeNull();
        one.ShouldNotBeNull();
        one.Repeat.ShouldBe(1);
    }

    [Fact]
    public void Radarr_scenarios_default_items_from_movies_variable()
    {
        string? movies = Environment.GetEnvironmentVariable("STRESS_ITEMS_MOVIES");
        string? moviesAlias = Environment.GetEnvironmentVariable("STRESS_MOVIES");
        string? series = Environment.GetEnvironmentVariable("STRESS_ITEMS_SERIES");
        try
        {
            Environment.SetEnvironmentVariable("STRESS_ITEMS_MOVIES", "123");
            Environment.SetEnvironmentVariable("STRESS_MOVIES", "456");
            Environment.SetEnvironmentVariable("STRESS_ITEMS_SERIES", "789");

            DriverOptions? radarr = DriverOptions.Parse(["--scenario", "seeker-radarr", "--output", "out"]);
            DriverOptions? explicitItems = DriverOptions.Parse(
                ["--scenario", "seeker-radarr", "--output", "out", "--items", "55"]);
            DriverOptions? sonarr = DriverOptions.Parse(["--scenario", "seeker-sonarr", "--output", "out"]);

            radarr.ShouldNotBeNull();
            radarr.Items.ShouldBe(123);
            explicitItems.ShouldNotBeNull();
            explicitItems.Items.ShouldBe(55);
            sonarr.ShouldNotBeNull();
            sonarr.Items.ShouldBe(789);
        }
        finally
        {
            Environment.SetEnvironmentVariable("STRESS_ITEMS_MOVIES", movies);
            Environment.SetEnvironmentVariable("STRESS_MOVIES", moviesAlias);
            Environment.SetEnvironmentVariable("STRESS_ITEMS_SERIES", series);
        }
    }
}

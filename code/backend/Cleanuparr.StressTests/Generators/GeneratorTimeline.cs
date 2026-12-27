using System.Globalization;
using Cleanuparr.StressTests.Common;

namespace Cleanuparr.StressTests.Generators;

/// <summary>
/// Deterministic timeline helpers shared by the mock arr generators.
/// </summary>
public static class GeneratorTimeline
{
    private static readonly DateTimeOffset Origin = new(2020, 1, 1, 0, 0, 0, TimeSpan.Zero);

    public static DateTimeOffset PastDate(ref DeterministicRandom random, int maxDaysAgo)
    {
        return Origin.AddMinutes(random.NextInt(maxDaysAgo * 24 * 60));
    }

    public static string FormatAirDate(DateTimeOffset value)
    {
        return value.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }
}

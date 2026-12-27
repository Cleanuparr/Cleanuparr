using System.Globalization;
using System.Text.RegularExpressions;

namespace Cleanuparr.StressTests.Driver;

public static class DockerTimestampParser
{
    private static readonly Regex FractionRegex = new(@"\.(\d{7})\d+", RegexOptions.Compiled, TimeSpan.FromSeconds(1));

    public static DateTimeOffset Parse(string timestamp)
    {
        string trimmed = FractionRegex.Replace(timestamp.Trim(), ".$1");
        return DateTimeOffset.Parse(trimmed, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);
    }
}

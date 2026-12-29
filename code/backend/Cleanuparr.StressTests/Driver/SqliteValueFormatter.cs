using System.Globalization;

namespace Cleanuparr.StressTests.Driver;

public static class SqliteValueFormatter
{
    private const string DateFormat = "yyyy-MM-dd HH:mm:ss.fffffff";

    public static string Format(object? value)
    {
        return value switch
        {
            null => string.Empty,
            DateTimeOffset timestamp => timestamp.UtcDateTime.ToString(DateFormat, CultureInfo.InvariantCulture),
            IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
            _ => value.ToString() ?? string.Empty,
        };
    }
}

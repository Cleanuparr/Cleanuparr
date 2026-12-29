using System.Globalization;

namespace Cleanuparr.StressTests.Driver;

public static class ProcessMetricParser
{
    public static long ParseProcStatusBytes(string status, string key)
    {
        foreach (string line in status.Split('\n'))
        {
            int separator = line.IndexOf(':');
            if (separator <= 0 || !string.Equals(line[..separator].Trim(), key, StringComparison.Ordinal))
            {
                continue;
            }

            string[] parts = line[(separator + 1)..].Split(
                [' ', '\t'],
                StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0 || !long.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out long kilobytes))
            {
                throw new InvalidOperationException($"status '{key}' has no numeric value");
            }

            return kilobytes * 1024;
        }

        throw new InvalidOperationException($"status missing '{key}' line");
    }

    public static long ParseProcStatCpuUsec(string stat, long clockTicksPerSecond)
    {
        if (clockTicksPerSecond <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(clockTicksPerSecond));
        }

        int closeParen = stat.LastIndexOf(')');
        if (closeParen < 0)
        {
            throw new InvalidOperationException("stat missing process name terminator");
        }

        string[] fields = stat[(closeParen + 1)..].Split(
            [' ', '\t', '\n', '\r'],
            StringSplitOptions.RemoveEmptyEntries);
        if (fields.Length < 13)
        {
            throw new InvalidOperationException("stat has too few fields");
        }

        long userTicks = long.Parse(fields[11], CultureInfo.InvariantCulture);
        long systemTicks = long.Parse(fields[12], CultureInfo.InvariantCulture);
        return checked((userTicks + systemTicks) * 1_000_000L / clockTicksPerSecond);
    }

    public static ProcessSample ParsePsOutput(string output)
    {
        string? line = output
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(value => value.Trim())
            .FirstOrDefault(value => value.Length > 0);
        if (line is null)
        {
            throw new InvalidOperationException("ps returned no process rows");
        }

        string[] parts = line.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2)
        {
            throw new InvalidOperationException("ps row has fewer than two columns");
        }

        if (!long.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out long rssKilobytes))
        {
            throw new InvalidOperationException($"ps rss is not a number: '{parts[0]}'");
        }

        return new ProcessSample(rssKilobytes * 1024, ParseCpuTimeUsec(parts[1]));
    }

    public static long ParseCpuTimeUsec(string value)
    {
        string trimmed = value.Trim();
        if (trimmed.Length == 0)
        {
            throw new InvalidOperationException("ps cputime is empty");
        }

        long days = 0;
        int daySeparator = trimmed.IndexOf('-');
        if (daySeparator > 0)
        {
            days = long.Parse(trimmed[..daySeparator], CultureInfo.InvariantCulture);
            trimmed = trimmed[(daySeparator + 1)..];
        }

        string[] parts = trimmed.Split(':');
        long hours = 0;
        long minutes = 0;
        string secondsText;
        switch (parts.Length)
        {
            case 1:
                secondsText = parts[0];
                break;
            case 2:
                minutes = long.Parse(parts[0], CultureInfo.InvariantCulture);
                secondsText = parts[1];
                break;
            case 3:
                hours = long.Parse(parts[0], CultureInfo.InvariantCulture);
                minutes = long.Parse(parts[1], CultureInfo.InvariantCulture);
                secondsText = parts[2];
                break;
            default:
                throw new InvalidOperationException($"ps cputime has too many parts: '{value}'");
        }

        double seconds = double.Parse(secondsText, NumberStyles.Float, CultureInfo.InvariantCulture);
        double totalSeconds = days * 86400.0 + hours * 3600.0 + minutes * 60.0 + seconds;
        return (long)Math.Round(totalSeconds * 1_000_000.0, MidpointRounding.AwayFromZero);
    }
}

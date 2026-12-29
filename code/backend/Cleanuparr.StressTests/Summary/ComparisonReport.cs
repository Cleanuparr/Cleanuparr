using System.Globalization;
using System.Text;
using System.Text.Json;
using Cleanuparr.StressTests.Driver;

namespace Cleanuparr.StressTests.Summary;

public static class ComparisonReport
{
    public static async Task<string> BuildAsync(IReadOnlyList<ComparisonRoot> roots)
    {
        List<(ComparisonRoot Root, Dictionary<string, ComparisonScenario> Scenarios)> loaded = [];
        HashSet<string> scenarioNames = new(StringComparer.Ordinal);
        foreach (ComparisonRoot root in roots)
        {
            Dictionary<string, ComparisonScenario> scenarios = await LoadRootAsync(root);
            loaded.Add((root, scenarios));
            foreach (string name in scenarios.Keys)
            {
                scenarioNames.Add(name);
            }
        }

        StringBuilder markdown = new();
        markdown.AppendLine("# Stress comparison");
        foreach (string scenarioName in scenarioNames.OrderBy(name => name, StringComparer.Ordinal))
        {
            markdown.AppendLine();
            await AppendScenarioTableAsync(markdown, scenarioName, loaded);
        }

        return markdown.ToString();
    }

    private static async Task AppendScenarioTableAsync(
        StringBuilder markdown,
        string scenarioName,
        IReadOnlyList<(ComparisonRoot Root, Dictionary<string, ComparisonScenario> Scenarios)> loaded)
    {
        markdown.Append("## ").AppendLine(scenarioName).AppendLine();
        markdown.Append("| Metric |");
        foreach ((ComparisonRoot root, Dictionary<string, ComparisonScenario> _) in loaded)
        {
            markdown.Append(' ').Append(Escape(root.Label)).Append(" |");
        }

        markdown.AppendLine();
        markdown.Append("| --- |");
        for (int index = 0; index < loaded.Count; index++)
        {
            markdown.Append(" --- |");
        }

        markdown.AppendLine();

        List<ComparisonScenario?> cells = [];
        foreach ((ComparisonRoot _, Dictionary<string, ComparisonScenario> scenarios) in loaded)
        {
            cells.Add(scenarios.GetValueOrDefault(scenarioName));
        }

        AppendRow(markdown, "Result", cells.Select(FormatResult).ToList());

        if (cells.Any(cell => cell?.AppSizeBytes is not null))
        {
            AppendRow(markdown, "App size", cells.Select(cell => FormatValue(cell?.AppSizeBytes, FormatBytes)).ToList());
        }

        if (cells.Any(cell => cell?.StartupMs is not null))
        {
            AppendRow(markdown, "Startup time", cells.Select(cell => FormatValue(cell?.StartupMs, FormatMilliseconds)).ToList());
        }

        if (cells.Any(cell => cell?.MemoryAfterOneMinuteBytes is not null))
        {
            AppendRow(markdown, "Memory after 1 min", cells.Select(cell => FormatValue(cell?.MemoryAfterOneMinuteBytes, FormatBytes)).ToList());
        }

        AppendRow(markdown, "Peak memory", cells.Select(cell => FormatAggregateOrHeadline(cell, "peakAnonBytes", cell?.PeakAnonBytes, FormatBytes)).ToList());
        AppendRow(markdown, "Settled memory", cells.Select(cell => FormatAggregateOrHeadline(cell, "settledAnonBytes", cell?.SettledAnonBytes, FormatBytes)).ToList());
        AppendRow(markdown, "CPU time", cells.Select(cell => FormatScenarioMeasurement(cell, "cpuTimeMs", "apiCpuTimeMs", cell?.CpuTimeMs, FormatMilliseconds)).ToList());
        AppendRow(markdown, "Duration", cells.Select(cell => FormatScenarioMeasurement(cell, "durationMs", "apiDurationMs", cell?.DurationMs, FormatMilliseconds)).ToList());

        bool hasRequests = cells.Any(cell => cell is not null && cell.ScenarioMetrics.ContainsKey("apiRequests"));
        if (hasRequests)
        {
            AppendRow(markdown, "Requests per second", cells.Select(FormatRequestsPerSecond).ToList());
        }

        AppendLatencyRows(markdown, cells);
        AppendRow(markdown, "Database size", cells.Select(FormatDatabaseSize).ToList());
    }

    private static void AppendLatencyRows(StringBuilder markdown, IReadOnlyList<ComparisonScenario?> cells)
    {
        SortedSet<string> endpoints = new(StringComparer.Ordinal);
        foreach (ComparisonScenario? cell in cells)
        {
            if (cell is null)
            {
                continue;
            }

            foreach (string key in cell.ScenarioMetrics.Keys)
            {
                if (key.StartsWith("api.", StringComparison.Ordinal)
                    && (key.EndsWith(".median", StringComparison.Ordinal) || key.EndsWith(".p95", StringComparison.Ordinal)))
                {
                    string withoutPrefix = key[4..];
                    int suffixSeparator = withoutPrefix.LastIndexOf('.');
                    if (suffixSeparator > 0)
                    {
                        endpoints.Add(withoutPrefix[..suffixSeparator]);
                    }
                }
            }
        }

        foreach (string endpoint in endpoints)
        {
            foreach (string statistic in new[] { "median", "p95" })
            {
                string key = $"api.{endpoint}.{statistic}";
                if (cells.Any(cell => cell is not null && cell.ScenarioMetrics.ContainsKey(key)))
                {
                    AppendRow(markdown, $"Latency {endpoint} {statistic}", cells.Select(cell =>
                    {
                        if (cell is null || !cell.ScenarioMetrics.TryGetValue(key, out double value))
                        {
                            return "-";
                        }

                        return FormatMilliseconds(value);
                    }).ToList());
                }
            }
        }
    }

    private static void AppendRow(StringBuilder markdown, string metric, IReadOnlyList<string> values)
    {
        markdown.Append("| ").Append(Escape(metric)).Append(" |");
        foreach (string value in values)
        {
            markdown.Append(' ').Append(Escape(value)).Append(" |");
        }

        markdown.AppendLine();
    }

    private static string FormatResult(ComparisonScenario? scenario)
    {
        if (scenario is null)
        {
            return "-";
        }

        if (scenario.Skipped)
        {
            return "SKIP";
        }

        if (scenario.Invalid)
        {
            return "FAIL (invalid)";
        }

        int failed = Math.Max(scenario.Failures, scenario.FailedChecks);
        if (failed > 0)
        {
            return $"FAIL ({failed.ToString(CultureInfo.InvariantCulture)})";
        }

        return "PASS";
    }

    private static string FormatValue(double? value, Func<double, string> formatter)
    {
        return value is null ? "-" : formatter(value.Value);
    }

    private static string FormatScenarioMeasurement(
        ComparisonScenario? scenario,
        string aggregateKey,
        string apiMetricKey,
        double? fallback,
        Func<double, string> formatter)
    {
        if (scenario is not null
            && string.Equals(scenario.Scenario, "api-pages", StringComparison.Ordinal)
            && scenario.ScenarioMetrics.TryGetValue(apiMetricKey, out double apiValue))
        {
            return formatter(apiValue);
        }

        return FormatAggregateOrHeadline(scenario, aggregateKey, fallback, formatter);
    }

    private static string FormatAggregateOrHeadline(
        ComparisonScenario? scenario,
        string aggregateKey,
        double? fallback,
        Func<double, string> formatter)
    {
        if (scenario is null)
        {
            return "-";
        }

        if (scenario.Aggregates.TryGetValue(aggregateKey, out MetricStatistics? statistics))
        {
            string median = formatter(statistics.Median);
            if (scenario.Repeat > 1)
            {
                return $"{median} [{formatter(statistics.Min)}, {formatter(statistics.Max)}]";
            }

            return median;
        }

        return fallback is null ? "-" : formatter(fallback.Value);
    }

    private static string FormatRequestsPerSecond(ComparisonScenario? scenario)
    {
        if (scenario is null
            || !scenario.ScenarioMetrics.TryGetValue("apiRequests", out double requests)
            || !scenario.ScenarioMetrics.TryGetValue("apiDurationMs", out double durationMs)
            || durationMs <= 0)
        {
            return "-";
        }

        double perSecond = requests / (durationMs / 1000.0);
        return $"{perSecond.ToString("0.##", CultureInfo.InvariantCulture)} req/s";
    }

    private static string FormatDatabaseSize(ComparisonScenario? scenario)
    {
        if (scenario is null)
        {
            return "-";
        }

        return FormatAggregateOrHeadline(
            scenario,
            "databaseSizeAfterBytes",
            scenario.DatabaseSizeAfterBytes ?? scenario.DatabaseSizeBeforeBytes,
            FormatBytes);
    }

    private static string FormatBytes(double bytes)
    {
        double megabytes = bytes / (1024.0 * 1024.0);
        return $"{megabytes.ToString("0.##", CultureInfo.InvariantCulture)} MB";
    }

    private static string FormatMilliseconds(double milliseconds)
    {
        return $"{milliseconds.ToString("0.##", CultureInfo.InvariantCulture)} ms";
    }

    private static string Escape(string value)
    {
        return value.Replace("|", "\\|", StringComparison.Ordinal).Replace("\n", " ", StringComparison.Ordinal);
    }

    private static async Task<Dictionary<string, ComparisonScenario>> LoadRootAsync(ComparisonRoot root)
    {
        Dictionary<string, ComparisonScenario> scenarios = new(StringComparer.Ordinal);
        if (!Directory.Exists(root.Path))
        {
            return scenarios;
        }

        string rootSummary = Path.Combine(root.Path, "summary.json");
        if (File.Exists(rootSummary))
        {
            await AddScenarioFileAsync(scenarios, rootSummary, Path.GetFileName(root.Path));
        }

        foreach (string directory in Directory.EnumerateDirectories(root.Path))
        {
            string summaryPath = Path.Combine(directory, "summary.json");
            if (File.Exists(summaryPath))
            {
                await AddScenarioFileAsync(scenarios, summaryPath, Path.GetFileName(directory));
            }
        }

        return scenarios;
    }

    private static async Task AddScenarioFileAsync(
        Dictionary<string, ComparisonScenario> scenarios,
        string summaryPath,
        string fallbackName)
    {
        string text = await File.ReadAllTextAsync(summaryPath);
        try
        {
            using JsonDocument document = JsonDocument.Parse(text);
            ComparisonScenario scenario = ParseScenario(document.RootElement, fallbackName);
            scenarios[scenario.Scenario] = scenario;
        }
        catch (JsonException)
        {
            scenarios[fallbackName] = new ComparisonScenario(
                fallbackName,
                false,
                true,
                1,
                0,
                0,
                1,
                new Dictionary<string, MetricStatistics>(),
                new Dictionary<string, double>(),
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                null);
        }
    }

    private static ComparisonScenario ParseScenario(JsonElement root, string fallbackName)
    {
        string scenario = ReadString(root, "scenario") ?? fallbackName;
        bool skipped = !string.IsNullOrWhiteSpace(ReadString(root, "skipReason"));
        int failures = 0;
        if (root.TryGetProperty("failures", out JsonElement failuresElement) && failuresElement.ValueKind is JsonValueKind.Array)
        {
            failures = failuresElement.GetArrayLength();
        }

        int checks = 0;
        int failedChecks = 0;
        if (root.TryGetProperty("checks", out JsonElement checksElement) && checksElement.ValueKind is JsonValueKind.Array)
        {
            foreach (JsonElement check in checksElement.EnumerateArray())
            {
                checks++;
                if (check.TryGetProperty("passed", out JsonElement passed) && passed.ValueKind is JsonValueKind.False)
                {
                    failedChecks++;
                }
            }
        }

        int repeat = ReadInt(root, "repeat") ?? 1;
        if (repeat < 1)
        {
            repeat = 1;
        }

        Dictionary<string, MetricStatistics> aggregates = new(StringComparer.Ordinal);
        if (root.TryGetProperty("aggregates", out JsonElement aggregatesElement) && aggregatesElement.ValueKind is JsonValueKind.Object)
        {
            foreach (JsonProperty property in aggregatesElement.EnumerateObject())
            {
                if (property.Value.ValueKind is not JsonValueKind.Object)
                {
                    continue;
                }

                double? min = ReadDouble(property.Value, "min");
                double? median = ReadDouble(property.Value, "median");
                double? max = ReadDouble(property.Value, "max");
                if (min is not null && median is not null && max is not null)
                {
                    aggregates[property.Name] = new MetricStatistics(min.Value, median.Value, max.Value);
                }
            }
        }

        Dictionary<string, double> scenarioMetrics = new(StringComparer.Ordinal);
        if (root.TryGetProperty("scenarioMetrics", out JsonElement metricsElement) && metricsElement.ValueKind is JsonValueKind.Object)
        {
            foreach (JsonProperty property in metricsElement.EnumerateObject())
            {
                if (property.Value.ValueKind is JsonValueKind.Number && property.Value.TryGetDouble(out double value))
                {
                    scenarioMetrics[property.Name] = value;
                }
            }
        }

        return new ComparisonScenario(
            scenario,
            skipped,
            false,
            failures,
            failedChecks,
            checks,
            repeat,
            aggregates,
            scenarioMetrics,
            ReadDouble(root, "peakAnonBytes"),
            ReadDouble(root, "settledAnonBytes"),
            ReadDouble(root, "cpuTimeMs"),
            ReadDouble(root, "durationMs"),
            ReadDouble(root, "databaseSizeAfterBytes"),
            ReadDouble(root, "databaseSizeBeforeBytes"),
            ReadDouble(root, "appSizeBytes"),
            ReadDouble(root, "startupMs"),
            ReadDouble(root, "memoryAfterOneMinuteBytes"));
    }

    private static string? ReadString(JsonElement element, string name)
    {
        return element.TryGetProperty(name, out JsonElement value) && value.ValueKind is JsonValueKind.String
            ? value.GetString()
            : null;
    }

    private static double? ReadDouble(JsonElement element, string name)
    {
        return element.TryGetProperty(name, out JsonElement value)
            && value.ValueKind is JsonValueKind.Number
            && value.TryGetDouble(out double number)
            ? number
            : null;
    }

    private static int? ReadInt(JsonElement element, string name)
    {
        return element.TryGetProperty(name, out JsonElement value)
            && value.ValueKind is JsonValueKind.Number
            && value.TryGetInt32(out int number)
            ? number
            : null;
    }
}

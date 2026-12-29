using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Cleanuparr.StressTests.Summary;

public static class SummaryEntryPoint
{
    public static async Task<int> RunAsync(string[] args, TextWriter? output = null)
    {
        string? root = null;
        List<string> scenarios = [];
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--root" && i + 1 < args.Length)
            {
                root = args[++i];
                continue;
            }

            if (!args[i].StartsWith("--", StringComparison.Ordinal))
            {
                scenarios.Add(args[i]);
            }
        }

        if (root is null || scenarios.Count == 0)
        {
            await Console.Error.WriteLineAsync("Usage: --mode summary --root <reports-dir> <scenario> [scenario ...]");
            return 2;
        }

        List<SummaryRow> rows = [];
        foreach (string scenario in scenarios)
        {
            rows.Add(await ReadRowAsync(root, scenario));
        }

        PrintTable(rows, output ?? Console.Out);
        return rows.All(row => row.Passed || row.Skipped) ? 0 : 1;
    }

    private static async Task<SummaryRow> ReadRowAsync(string root, string scenario)
    {
        string summaryPath = Path.Combine(root, scenario, "summary.json");
        if (!File.Exists(summaryPath))
        {
            return new SummaryRow(scenario, false, 0, "-", "summary.json missing");
        }

        string text = await File.ReadAllTextAsync(summaryPath);
        try
        {
            using JsonDocument document = JsonDocument.Parse(text);
            return BuildRow(scenario, document.RootElement);
        }
        catch (JsonException ex)
        {
            return new SummaryRow(scenario, false, 0, "-", $"summary.json invalid: {ex.Message}");
        }
    }

    private static SummaryRow BuildRow(string scenario, JsonElement rootElement)
    {
        string rowScenario = ReadScenarioName(rootElement) ?? scenario;
        if (rootElement.TryGetProperty("skipReason", out JsonElement skipElement)
            && skipElement.ValueKind is JsonValueKind.String
            && !string.IsNullOrWhiteSpace(skipElement.GetString()))
        {
            return new SummaryRow(rowScenario, false, 0, "-", skipElement.GetString()!, Skipped: true);
        }

        List<string> failures = [];
        if (rootElement.TryGetProperty("failures", out JsonElement failuresElement) && failuresElement.ValueKind is JsonValueKind.Array)
        {
            foreach (JsonElement failure in failuresElement.EnumerateArray())
            {
                failures.Add(failure.GetString() ?? "unknown failure");
            }
        }

        int checks = 0;
        if (rootElement.TryGetProperty("checks", out JsonElement checksElement) && checksElement.ValueKind is JsonValueKind.Array)
        {
            checks = checksElement.GetArrayLength();
        }

        JsonElement scenarioMetrics = rootElement.TryGetProperty("scenarioMetrics", out JsonElement metricsElement)
            ? metricsElement
            : default;
        JsonElement aggregates = rootElement.TryGetProperty("aggregates", out JsonElement aggregatesElement)
            ? aggregatesElement
            : default;
        string keyMetric = ReadKeyMetric(scenario, scenarioMetrics, aggregates);

        return new SummaryRow(rowScenario, failures.Count == 0, checks, keyMetric, failures.Count == 0 ? string.Empty : failures[0]);
    }

    private static string? ReadScenarioName(JsonElement rootElement)
    {
        return rootElement.TryGetProperty("scenario", out JsonElement scenarioElement)
            && scenarioElement.ValueKind is JsonValueKind.String
            && !string.IsNullOrWhiteSpace(scenarioElement.GetString())
            ? scenarioElement.GetString()
            : null;
    }

    private static string ReadKeyMetric(string scenario, JsonElement metrics, JsonElement aggregates)
    {
        string? name = scenario switch
        {
            "startup" => "startupMs",
            "event-cleanup" => "cleanupMs",
            "queue-cleaner" => "queueDeletedItems",
            "malware-blocker" => "malwareDeletedItems",
            "malware-blocker-patterns" => "malwareDeletedItems",
            "download-cleaner" => "downloadCleanerCleanups",
            "orphaned-files" => "orphanedMoved",
            "hardlinks" => "hardlinksChanged",
            "idle" => "idleMemoryGrowthBytes",
            "long-run" => "longRunMemoryGrowthPerHourSecondHalf",
            _ => null,
        };

        if (name is not null)
        {
            return FormatMetric(name, ReadMetric(metrics, name));
        }

        if (scenario == "api-pages" && metrics.ValueKind is JsonValueKind.Object)
        {
            double worstP95 = double.MinValue;
            string? worstName = null;
            foreach (JsonProperty property in metrics.EnumerateObject())
            {
                if (property.Name.EndsWith(".p95", StringComparison.Ordinal) && property.Value.TryGetDouble(out double value))
                {
                    if (value > worstP95)
                    {
                        worstP95 = value;
                        worstName = property.Name;
                    }
                }
            }

            if (worstName is not null)
            {
                return $"{worstName}={worstP95.ToString("0.##", CultureInfo.InvariantCulture)}ms";
            }

            return "-";
        }

        if (aggregates.ValueKind is JsonValueKind.Object &&
            aggregates.TryGetProperty("jobDurationMs", out JsonElement jobDuration) &&
            jobDuration.ValueKind is JsonValueKind.Object &&
            jobDuration.TryGetProperty("max", out JsonElement maxValue) &&
            maxValue.TryGetDouble(out double max))
        {
            return $"jobDurationMs={max.ToString("0.##", CultureInfo.InvariantCulture)}";
        }

        return "-";
    }

    private static double? ReadMetric(JsonElement metrics, string name)
    {
        if (metrics.ValueKind is not JsonValueKind.Object)
        {
            return null;
        }

        if (!metrics.TryGetProperty(name, out JsonElement value))
        {
            return null;
        }

        return value.TryGetDouble(out double number) ? number : null;
    }

    private static string FormatMetric(string name, double? value)
    {
        return value is null
            ? "-"
            : $"{name}={value.Value.ToString("0.##", CultureInfo.InvariantCulture)}";
    }

    private static void PrintTable(IReadOnlyList<SummaryRow> rows, TextWriter output)
    {
        string[][] cells =
        [
            ["Scenario", "Result", "Checks", "Key metric", "Failure"],
            .. rows.Select(row => new[]
            {
                row.Scenario,
                row.Skipped ? "SKIP" : row.Passed ? "PASS" : "FAIL",
                row.Checks.ToString(CultureInfo.InvariantCulture),
                row.KeyMetric,
                row.Failure,
            }),
        ];

        int columns = cells[0].Length;
        int[] widths = new int[columns];
        for (int column = 0; column < columns; column++)
        {
            widths[column] = cells.Max(row => row[column].Length);
        }

        StringBuilder builder = new();
        AppendRow(builder, cells[0], widths);
        builder.AppendLine(string.Join("-+-", widths.Select(width => new string('-', width))));
        foreach (string[] row in cells.Skip(1))
        {
            AppendRow(builder, row, widths);
        }

        output.Write(builder.ToString());
    }

    private static void AppendRow(StringBuilder builder, string[] row, int[] widths)
    {
        for (int column = 0; column < row.Length; column++)
        {
            if (column > 0)
            {
                builder.Append(" | ");
            }

            builder.Append(row[column].PadRight(widths[column]));
        }

        builder.Append('\n');
    }
}

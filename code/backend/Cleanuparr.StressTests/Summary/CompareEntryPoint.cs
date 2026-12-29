namespace Cleanuparr.StressTests.Summary;

public static class CompareEntryPoint
{
    public static async Task<int> RunAsync(string[] args, TextWriter? console = null)
    {
        string? output = null;
        List<ComparisonRoot> roots = [];
        for (int index = 0; index < args.Length; index++)
        {
            string arg = args[index];
            if (arg == "--output" && index + 1 < args.Length)
            {
                output = args[++index];
                continue;
            }

            int separator = arg.IndexOf('=');
            if (separator <= 0 || separator == arg.Length - 1)
            {
                await Console.Error.WriteLineAsync($"expected LABEL=ROOT, got '{arg}'");
                return 2;
            }

            roots.Add(new ComparisonRoot(arg[..separator], arg[(separator + 1)..]));
        }

        if (output is null || roots.Count == 0)
        {
            await Console.Error.WriteLineAsync("Usage: --mode compare --output FILE LABEL=ROOT [LABEL=ROOT ...]");
            return 2;
        }

        string markdown = await ComparisonReport.BuildAsync(roots);
        string? directory = Path.GetDirectoryName(Path.GetFullPath(output));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        await File.WriteAllTextAsync(output, markdown);
        (console ?? Console.Out).WriteLine($"comparison written to {output}");
        return 0;
    }
}

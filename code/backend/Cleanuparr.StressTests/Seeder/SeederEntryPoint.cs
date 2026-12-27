namespace Cleanuparr.StressTests.Seeder;

public static class SeederEntryPoint
{
    public static async Task<int> RunAsync(string[] args)
    {
        SeederOptions? options;
        try
        {
            options = SeederOptions.Parse(args);
        }
        catch (ArgumentException ex)
        {
            await Console.Error.WriteLineAsync(ex.Message);
            return 2;
        }

        if (options is null)
        {
            await Console.Error.WriteLineAsync("Usage: --mode seed [--preset small|medium|large] [--seed N] [--now ISO8601] [--config DIR] [--db sqlite|postgres] [--force] [--verify] [--items-<table> N]");
            return 2;
        }

        SeederExecutionResult result = await SeederRunner.ExecuteAsync(options, Console.Out);
        if (!result.Success)
        {
            await Console.Error.WriteLineAsync(result.Error);
            return 1;
        }

        return 0;
    }
}

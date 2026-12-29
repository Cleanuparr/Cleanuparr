namespace Cleanuparr.StressTests.Files;

public static class FilesEntryPoint
{
    public static Task<int> RunAsync(string[] args)
    {
        FilesOptions options;
        try
        {
            options = FilesOptions.Parse(args);
        }
        catch (ArgumentException ex)
        {
            return FailAsync(ex.Message);
        }

        try
        {
            FilesRunner.Run(options);
            Console.Out.WriteLine($"files layout {options.Layout} written under {options.Root}");
            return Task.FromResult(0);
        }
        catch (Exception ex)
        {
            return FailAsync(ex.Message);
        }
    }

    private static async Task<int> FailAsync(string message)
    {
        await Console.Error.WriteLineAsync(message);
        return 1;
    }
}

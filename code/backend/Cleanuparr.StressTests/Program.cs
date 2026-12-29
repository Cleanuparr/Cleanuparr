using Cleanuparr.StressTests.Driver;
using Cleanuparr.StressTests.Files;
using Cleanuparr.StressTests.Mock;
using Cleanuparr.StressTests.Seeder;
using Cleanuparr.StressTests.Summary;

string? mode = null;
for (int i = 0; i < args.Length; i++)
{
    if (args[i] == "--mode" && i + 1 < args.Length)
    {
        mode = args[i + 1];
        break;
    }
}

List<string> rest = new(args.Length);
for (int i = 0; i < args.Length; i++)
{
    if (args[i] == "--mode")
    {
        i++;
        continue;
    }

    rest.Add(args[i]);
}

switch (mode)
{
    case "mock":
        return await MockEntryPoint.RunAsync();
    case "driver":
        return await StressDriver.RunAsync(rest.ToArray());
    case "seed":
        return await SeederEntryPoint.RunAsync(rest.ToArray());
    case "summary":
        return await SummaryEntryPoint.RunAsync(rest.ToArray());
    case "compare":
        return await CompareEntryPoint.RunAsync(rest.ToArray());
    case "files":
        return await FilesEntryPoint.RunAsync(rest.ToArray());
    default:
        await Console.Error.WriteLineAsync("Usage: Cleanuparr.StressTests --mode <mock|driver|seed|summary|compare|files> [options]");
        return 2;
}

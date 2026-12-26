using Cleanuparr.StressTests.Driver;
using Cleanuparr.StressTests.Mock;
using Cleanuparr.StressTests.Seeder;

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
        return await MockEntryPoint.RunAsync(rest.ToArray());
    case "driver":
        return await StressDriver.RunAsync(rest.ToArray());
    case "seed":
        return await SeederEntryPoint.RunAsync(rest.ToArray());
    default:
        Console.Error.WriteLine("Usage: Cleanuparr.StressTests --mode <mock|driver|seed> [options]");
        return 2;
}

using System.Diagnostics;
using System.Reflection;

namespace Cleanuparr.StressTests.Driver;

public static class HarnessProcess
{
    public static ProcessStartInfo CreateStartInfo(
        IReadOnlyList<string> arguments,
        IReadOnlyDictionary<string, string?>? environment = null)
    {
        string processPath = Environment.ProcessPath
            ?? throw new InvalidOperationException("cannot determine the harness executable");
        string entryAssembly = Assembly.GetEntryAssembly()?.Location
            ?? throw new InvalidOperationException("cannot determine the harness assembly");

        ProcessStartInfo info = new()
        {
            UseShellExecute = false,
        };

        if (string.Equals(Path.GetFileNameWithoutExtension(processPath), "dotnet", StringComparison.OrdinalIgnoreCase))
        {
            info.FileName = processPath;
            info.ArgumentList.Add(entryAssembly);
        }
        else
        {
            info.FileName = processPath;
        }

        foreach (string argument in arguments)
        {
            info.ArgumentList.Add(argument);
        }

        if (environment is not null)
        {
            foreach (KeyValuePair<string, string?> pair in environment)
            {
                if (pair.Value is null)
                {
                    info.Environment.Remove(pair.Key);
                }
                else
                {
                    info.Environment[pair.Key] = pair.Value;
                }
            }
        }

        return info;
    }
}

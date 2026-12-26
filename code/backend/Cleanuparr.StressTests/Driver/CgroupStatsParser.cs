namespace Cleanuparr.StressTests.Driver;

public static class CgroupStatsParser
{
    public static long ParseUsageUsec(string cpuStat)
    {
        foreach (string line in cpuStat.Split('\n'))
        {
            string[] parts = line.Split(' ', 2);
            if (parts.Length == 2 && parts[0] == "usage_usec")
            {
                return long.Parse(parts[1].Trim());
            }
        }

        throw new InvalidOperationException("cpu.stat missing 'usage_usec' line");
    }

    public static long ParseMemoryStat(string statOutput, string key)
    {
        foreach (string line in statOutput.Split('\n'))
        {
            string[] parts = line.Split(' ', 2);
            if (parts.Length == 2 && parts[0] == key)
            {
                return long.Parse(parts[1].Trim());
            }
        }

        throw new InvalidOperationException($"memory.stat missing '{key}' line");
    }
}

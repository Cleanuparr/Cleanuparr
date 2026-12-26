using Cleanuparr.StressTests.Driver;
using Shouldly;

namespace Cleanuparr.StressTests.Tests;

public sealed class CgroupStatsParserTests
{
    [Fact]
    public void Parses_cpu_usage_usec()
    {
        string stat = "usage_usec 123456\nuser_usec 100000\nsystem_usec 23456\n";

        CgroupStatsParser.ParseUsageUsec(stat).ShouldBe(123456);
    }

    [Fact]
    public void Parses_memory_stat_line()
    {
        string stat = "anon 1024\nfile 2048\nkernel_stack 4096\n";

        CgroupStatsParser.ParseMemoryStat(stat, "anon").ShouldBe(1024);
        CgroupStatsParser.ParseMemoryStat(stat, "file").ShouldBe(2048);
    }

    [Fact]
    public void Throws_when_metric_is_missing()
    {
        Should.Throw<InvalidOperationException>(() => CgroupStatsParser.ParseUsageUsec("user_usec 1\n"));
        Should.Throw<InvalidOperationException>(() => CgroupStatsParser.ParseMemoryStat("file 1\n", "anon"));
    }
}

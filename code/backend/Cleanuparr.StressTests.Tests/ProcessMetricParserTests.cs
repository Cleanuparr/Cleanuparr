using Cleanuparr.StressTests.Driver;
using Shouldly;

namespace Cleanuparr.StressTests.Tests;

public sealed class ProcessMetricParserTests
{
    private const string ProcStatusSample = """
        Name:	Cleanuparr
        Umask:	0022
        State:	S (sleeping)
        Tgid:	12345
        Ngid:	0
        Pid:	12345
        PPid:	1
        TracerPid:	0
        Uid:	1000	1000	1000	1000
        Gid:	1000	1000	1000	1000
        FDSize:	128
        Groups:	1000
        VmPeak:	  245760 kB
        VmSize:	  240128 kB
        VmLck:	       0 kB
        VmPin:	       0 kB
        VmHWM:	   87264 kB
        VmRSS:	   76832 kB
        RssAnon:	   51200 kB
        RssFile:	   25632 kB
        RssShmem:	       0 kB
        VmData:	  103424 kB
        VmStk:	     132 kB
        VmExe:	     512 kB
        VmLib:	   18432 kB
        VmPTE:	     864 kB
        VmSwap:	       0 kB
        Threads:	24
        SigQ:	0/123456
        """;

    private const string ProcStatSample = "12345 (Cleanuparr (service)) S 1 12345 12345 0 -1 4194304 1234 0 0 0 250 50 0 0 20 0 10 0 123456 987654321 1234 18446744073709551615 1 1 0 0 0 0 0 0 0 0 0 0 17 3 0 0 0 0 0 0 0 0 0 0 0 0 0";

    [Fact]
    public void Parses_proc_status_rss_and_high_water_mark()
    {
        ProcessMetricParser.ParseProcStatusBytes(ProcStatusSample, "VmRSS").ShouldBe(76832L * 1024);
        ProcessMetricParser.ParseProcStatusBytes(ProcStatusSample, "VmHWM").ShouldBe(87264L * 1024);
    }

    [Fact]
    public void Throws_when_proc_status_metric_is_missing()
    {
        Should.Throw<InvalidOperationException>(() => ProcessMetricParser.ParseProcStatusBytes(ProcStatusSample, "VmNope"));
    }

    [Fact]
    public void Parses_proc_stat_cpu_time_with_spaces_and_parentheses_in_name()
    {
        ProcessMetricParser.ParseProcStatCpuUsec(ProcStatSample, 100).ShouldBe(3_000_000);
        ProcessMetricParser.ParseProcStatCpuUsec(ProcStatSample, 250).ShouldBe(1_200_000);
    }

    [Fact]
    public void Parses_ps_rss_and_cputime()
    {
        ProcessSample sample = ProcessMetricParser.ParsePsOutput("  20480  0:01.50\n");

        sample.RssBytes.ShouldBe(20480L * 1024);
        sample.CpuUsec.ShouldBe(1_500_000);
    }

    [Fact]
    public void Parses_ps_cputime_with_days_and_fractions()
    {
        ProcessMetricParser.ParseCpuTimeUsec("0:00.00").ShouldBe(0);
        ProcessMetricParser.ParseCpuTimeUsec("1:02.34").ShouldBe(62_340_000);
        ProcessMetricParser.ParseCpuTimeUsec("02:03:04.50").ShouldBe(7_384_500_000);
        ProcessMetricParser.ParseCpuTimeUsec("1-01:00:00").ShouldBe(90_000_000_000);
    }

    [Fact]
    public void Throws_when_ps_output_is_empty()
    {
        Should.Throw<InvalidOperationException>(() => ProcessMetricParser.ParsePsOutput("\n"));
    }
}

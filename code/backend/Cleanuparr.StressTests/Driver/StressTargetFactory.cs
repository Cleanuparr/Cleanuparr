namespace Cleanuparr.StressTests.Driver;

public static class StressTargetFactory
{
    public static IStressTarget Create(DriverOptions options)
    {
        return options.Target switch
        {
            StressTargetKind.Container => new ContainerStressTarget(options),
            StressTargetKind.Process => new ProcessStressTarget(options),
            _ => throw new ArgumentOutOfRangeException(nameof(options), $"unknown stress target {options.Target}"),
        };
    }
}

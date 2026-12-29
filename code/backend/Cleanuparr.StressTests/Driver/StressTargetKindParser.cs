namespace Cleanuparr.StressTests.Driver;

public static class StressTargetKindParser
{
    public static bool TryParse(string? raw, out StressTargetKind kind)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            kind = StressTargetKind.Container;
            return true;
        }

        switch (raw.Trim().ToLowerInvariant())
        {
            case "container":
                kind = StressTargetKind.Container;
                return true;
            case "process":
                kind = StressTargetKind.Process;
                return true;
            default:
                kind = StressTargetKind.Container;
                return false;
        }
    }
}

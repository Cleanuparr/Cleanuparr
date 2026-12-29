namespace Cleanuparr.StressTests.Common;

public static class InstancePartition
{
    public static (int Offset, int Count) Slice(int total, int instances, int index)
    {
        if (instances < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(instances), "instance count must be at least 1");
        }

        if (index < 0 || index >= instances)
        {
            throw new ArgumentOutOfRangeException(nameof(index), "instance index is outside the instance count");
        }

        if (total < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(total), "total must not be negative");
        }

        int baseSize = total / instances;
        int remainder = total % instances;
        int offset = index * baseSize + Math.Min(index, remainder);
        int count = baseSize + (index < remainder ? 1 : 0);
        return (offset, count);
    }
}

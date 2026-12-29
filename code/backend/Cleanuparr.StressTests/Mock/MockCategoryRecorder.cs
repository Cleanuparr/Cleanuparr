using System.Collections.Concurrent;

namespace Cleanuparr.StressTests.Mock;

public sealed class MockCategoryRecorder
{
    private readonly ConcurrentQueue<CategoryChange> _changes = new();

    public void Record(string hash, string category, bool isTag)
    {
        _changes.Enqueue(new CategoryChange(hash, category, isTag));
    }

    public IReadOnlyList<CategoryChange> Snapshot()
    {
        return _changes.ToArray();
    }
}

namespace Cleanuparr.StressTests.Generators;

internal sealed class PatternPool
{
    private readonly List<string> _items = [];
    private readonly HashSet<string> _seen = new(StringComparer.Ordinal);

    public void Add(string item)
    {
        if (_seen.Add(item))
        {
            _items.Add(item);
        }
    }

    public string Next(int index)
    {
        return _items[index % _items.Count];
    }
}

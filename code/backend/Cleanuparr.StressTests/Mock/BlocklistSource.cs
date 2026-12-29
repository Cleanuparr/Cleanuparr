using System.Collections.Concurrent;
using Cleanuparr.StressTests.Generators;

namespace Cleanuparr.StressTests.Mock;

public sealed class BlocklistSource
{
    private readonly int _seed;
    private readonly int _torrentCount;
    private readonly int _filesPerTorrent;
    private readonly double _blockedFileShare;
    private readonly int _defaultPatternCount;
    private readonly ConcurrentDictionary<int, string> _cache = new();

    public BlocklistSource(
        int seed,
        int torrentCount,
        int filesPerTorrent,
        double blockedFileShare,
        int defaultPatternCount)
    {
        _seed = seed;
        _torrentCount = torrentCount;
        _filesPerTorrent = filesPerTorrent;
        _blockedFileShare = blockedFileShare;
        _defaultPatternCount = defaultPatternCount;
    }

    public string GetText(int? patternCount)
    {
        int count = patternCount ?? _defaultPatternCount;
        return _cache.GetOrAdd(
            count,
            value => string.Join('\n', BlocklistGenerator.Generate(_seed, _torrentCount, _filesPerTorrent, _blockedFileShare, value)));
    }
}

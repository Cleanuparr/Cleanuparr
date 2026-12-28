using System.Collections.Concurrent;
using Cleanuparr.StressTests.Generators;

namespace Cleanuparr.StressTests.Mock;

/// <summary>
/// Holds the generated torrents and the serialized large replies for one mock client,
/// so repeated requests do not rebuild them during a measured run.
/// </summary>
public sealed class MockClientSource
{
    private readonly TorrentDataGenerator _generator;
    private readonly Lazy<IReadOnlyList<TorrentData>> _torrents;
    private readonly ConcurrentDictionary<string, Lazy<byte[]>> _bodyCache = new(StringComparer.Ordinal);

    public MockClientSource(TorrentDataGenerator generator)
    {
        _generator = generator;
        _torrents = new Lazy<IReadOnlyList<TorrentData>>(() => generator.GenerateTorrents().ToList());
    }

    public IReadOnlyList<TorrentData> Torrents => _torrents.Value;

    public TorrentData? Find(string hash) => _generator.FindTorrent(hash);

    public IReadOnlyList<TorrentFileData> Files(long index) => _generator.GenerateFiles(index);

    public byte[] Cached(string key, Func<byte[]> build)
    {
        Lazy<byte[]> value = _bodyCache.GetOrAdd(key, _ => new Lazy<byte[]>(build));
        return value.Value;
    }
}

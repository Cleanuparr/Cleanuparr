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
    private readonly bool _mutable;
    private readonly long _nowUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    private readonly object _gate = new();
    private readonly HashSet<string> _deleted = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _categories = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyList<TorrentData>? _current;

    public MockClientSource(TorrentDataGenerator generator, bool mutable = false)
    {
        _generator = generator;
        _mutable = mutable;
        _torrents = new Lazy<IReadOnlyList<TorrentData>>(() => generator.GenerateTorrents().ToList());
    }

    public IReadOnlyList<TorrentData> Torrents
    {
        get
        {
            if (!_mutable)
            {
                return _torrents.Value;
            }

            lock (_gate)
            {
                if (_current is null)
                {
                    _current = _torrents.Value
                        .Where(torrent => !_deleted.Contains(torrent.Hash))
                        .Select(ApplyCategory)
                        .ToList();
                }

                return _current;
            }
        }
    }

    public TorrentData? Find(string hash)
    {
        if (_mutable && IsDeleted(hash))
        {
            return null;
        }

        TorrentData? torrent = _generator.FindTorrent(hash);
        return torrent is null ? null : ApplyCategory(torrent);
    }

    public TorrentData? FindByIndex(long index)
    {
        TorrentData? torrent = _generator.FindTorrentByIndex(index);
        if (torrent is null || (_mutable && IsDeleted(torrent.Hash)))
        {
            return null;
        }

        return ApplyCategory(torrent);
    }

    public void Delete(string hash)
    {
        if (!_mutable)
        {
            return;
        }

        lock (_gate)
        {
            _deleted.Add(hash);
            _current = null;
            _bodyCache.Clear();
        }
    }

    public void SetCategory(string hash, string category)
    {
        if (!_mutable)
        {
            return;
        }

        lock (_gate)
        {
            _categories[hash] = category;
            _current = null;
            _bodyCache.Clear();
        }
    }

    /// <summary>
    /// Completion time for clients whose seeding time the app derives from it.
    /// </summary>
    public long FinishedUnix(TorrentData torrent) => torrent.IsCompleted ? _nowUnix - torrent.SeedingTimeSeconds : 0;

    public IReadOnlyList<TorrentFileData> Files(long index) => _generator.GenerateFiles(index);

    public byte[] Cached(string key, Func<byte[]> build)
    {
        Lazy<byte[]> value = _bodyCache.GetOrAdd(key, _ => new Lazy<byte[]>(build));
        return value.Value;
    }

    private bool IsDeleted(string hash)
    {
        lock (_gate)
        {
            return _deleted.Contains(hash);
        }
    }

    private TorrentData ApplyCategory(TorrentData torrent)
    {
        if (!_mutable)
        {
            return torrent;
        }

        lock (_gate)
        {
            return _categories.TryGetValue(torrent.Hash, out string? category) && category != torrent.Category
                ? torrent with { Category = category }
                : torrent;
        }
    }
}

namespace Cleanuparr.StressTests.Generators;

public static class BlocklistGenerator
{
    public const int DefaultPatternCount = 5000;
    private const string RegexPrefix = "regex:";
    private const string Token = "sample";

    public static IReadOnlyList<string> Generate(
        int seed,
        int torrentCount,
        int filesPerTorrent,
        double blockedFileShare,
        int patternCount)
    {
        if (patternCount < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(patternCount), "pattern count must not be negative");
        }

        QueueDataGenerator queue = new(seed, 0, isSonarr: true, 0, 1);
        TorrentDataGenerator generator = new(seed, torrentCount, filesPerTorrent, blockedFileShare, queue);
        List<string> blockedNames = new();
        for (long torrentIndex = 0; torrentIndex < torrentCount; torrentIndex++)
        {
            foreach (TorrentFileData file in generator.GenerateFiles(torrentIndex))
            {
                if (file.Name.Contains(Token, StringComparison.Ordinal))
                {
                    blockedNames.Add(file.Name);
                }
            }
        }

        if (blockedNames.Count == 0)
        {
            blockedNames.Add($"torrent-0000/{Token}-000.mkv");
        }

        PatternPool contains = BuildContainsPool(blockedNames);
        PatternPool leading = BuildLeadingPool(blockedNames);
        PatternPool trailing = BuildTrailingPool(blockedNames);
        PatternPool exact = BuildExactPool(blockedNames);
        List<string> regexes = BuildRegexes(patternCount / 10);

        List<string> lines = new(patternCount);
        int containsIndex = 0;
        int leadingIndex = 0;
        int trailingIndex = 0;
        int exactIndex = 0;
        for (int i = 0; i < patternCount; i++)
        {
            switch (i % 10)
            {
                case 0:
                    lines.Add(regexes[(i / 10) % regexes.Count]);
                    break;
                case 1:
                    lines.Add(exact.Next(exactIndex++));
                    break;
                case 2:
                case 3:
                case 4:
                case 5:
                    lines.Add(contains.Next(containsIndex++));
                    break;
                case 6:
                case 7:
                    lines.Add(leading.Next(leadingIndex++));
                    break;
                default:
                    lines.Add(trailing.Next(trailingIndex++));
                    break;
            }
        }

        return lines;
    }

    private static PatternPool BuildContainsPool(IReadOnlyList<string> blockedNames)
    {
        PatternPool pool = new();
        foreach (string name in blockedNames)
        {
            int tokenIndex = name.IndexOf(Token, StringComparison.Ordinal);
            int tokenEnd = tokenIndex + Token.Length;
            for (int start = 0; start <= tokenIndex; start++)
            {
                for (int end = tokenEnd; end <= name.Length; end++)
                {
                    pool.Add($"*{name[start..end]}*");
                }
            }
        }

        return pool;
    }

    private static PatternPool BuildLeadingPool(IReadOnlyList<string> blockedNames)
    {
        PatternPool pool = new();
        foreach (string name in blockedNames)
        {
            int tokenIndex = name.IndexOf(Token, StringComparison.Ordinal);
            for (int start = 0; start <= tokenIndex; start++)
            {
                pool.Add($"*{name[start..]}");
            }
        }

        return pool;
    }

    private static PatternPool BuildTrailingPool(IReadOnlyList<string> blockedNames)
    {
        PatternPool pool = new();
        foreach (string name in blockedNames)
        {
            int tokenIndex = name.IndexOf(Token, StringComparison.Ordinal);
            for (int end = tokenIndex + Token.Length; end <= name.Length; end++)
            {
                pool.Add($"{name[..end]}*");
            }
        }

        return pool;
    }

    private static PatternPool BuildExactPool(IReadOnlyList<string> blockedNames)
    {
        PatternPool pool = new();
        foreach (string name in blockedNames)
        {
            pool.Add(name);
        }

        return pool;
    }

    private static List<string> BuildRegexes(int count)
    {
        List<string> regexes = new(count);
        for (int i = 0; i < count; i++)
        {
            int insertAt = i % (Token.Length + 1);
            int repeat = i / (Token.Length + 1);
            string pattern = $"{Token[..insertAt]}(?:x){{{repeat}}}{Token[insertAt..]}";
            regexes.Add(RegexPrefix + pattern);
        }

        if (regexes.Count == 0)
        {
            regexes.Add(RegexPrefix + Token);
        }

        return regexes;
    }
}

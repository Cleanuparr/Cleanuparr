namespace Cleanuparr.StressTests.Common;

/// <summary>
/// Small deterministic PRNG whose sequence does not depend on the runtime version.
/// </summary>
public struct DeterministicRandom
{
    private ulong _state;

    public DeterministicRandom(ulong seed)
    {
        _state = seed;
    }

    public static DeterministicRandom Create(int seed, string tag, params long[] values)
    {
        ulong state = Mix((ulong)(uint)seed ^ 0x9E3779B97F4A7C15UL);
        state = Mix(state ^ HashTag(tag));
        foreach (long value in values)
        {
            state = Mix(state ^ (ulong)value);
        }

        return new DeterministicRandom(state);
    }

    public static DeterministicRandom Create(int seed, params long[] values)
    {
        ulong state = Mix((ulong)(uint)seed ^ 0x9E3779B97F4A7C15UL);
        foreach (long value in values)
        {
            state = Mix(state ^ (ulong)value);
        }

        return new DeterministicRandom(state);
    }

    public static ulong Mix(ulong value)
    {
        unchecked
        {
            value += 0x9E3779B97F4A7C15UL;
            value = (value ^ (value >> 30)) * 0xBF58476D1CE4E5B9UL;
            value = (value ^ (value >> 27)) * 0x94D049BB133111EBUL;
            return value ^ (value >> 31);
        }
    }

    public static ulong HashTag(string tag)
    {
        ulong hash = 14695981039346656037UL;
        foreach (char c in tag)
        {
            hash ^= c;
            hash *= 1099511628211UL;
        }

        return hash;
    }

    public ulong NextUInt64()
    {
        unchecked
        {
            _state += 0x9E3779B97F4A7C15UL;
            ulong z = _state;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            return z ^ (z >> 31);
        }
    }

    public double NextDouble()
    {
        return (NextUInt64() >> 11) * (1.0 / (1UL << 53));
    }

    public bool NextBool(double probability)
    {
        return NextDouble() < probability;
    }

    public int NextInt(int maxExclusive)
    {
        if (maxExclusive <= 1)
        {
            return 0;
        }

        return (int)(NextUInt64() % (ulong)maxExclusive);
    }

    public int NextInt(int minInclusive, int maxExclusive)
    {
        if (maxExclusive <= minInclusive)
        {
            return minInclusive;
        }

        return minInclusive + (int)(NextUInt64() % (ulong)(maxExclusive - minInclusive));
    }

    public long NextInt64(long maxExclusive)
    {
        if (maxExclusive <= 1)
        {
            return 0;
        }

        return (long)(NextUInt64() % (ulong)maxExclusive);
    }

    public long NextInt64(long minInclusive, long maxExclusive)
    {
        if (maxExclusive <= minInclusive)
        {
            return minInclusive;
        }

        return minInclusive + (long)(NextUInt64() % (ulong)(maxExclusive - minInclusive));
    }

    public Guid NextGuid()
    {
        byte[] bytes = new byte[16];
        ulong first = NextUInt64();
        ulong second = NextUInt64();
        BitConverter.TryWriteBytes(bytes.AsSpan(0, 8), first);
        BitConverter.TryWriteBytes(bytes.AsSpan(8, 8), second);
        bytes[7] = (byte)((bytes[7] & 0x0F) | 0x40);
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);
        return new Guid(bytes);
    }

    public string NextHex(int byteCount)
    {
        char[] chars = new char[byteCount * 2];
        const string alphabet = "0123456789abcdef";
        for (int i = 0; i < byteCount; i++)
        {
            byte value = (byte)(NextUInt64() >> 56);
            chars[i * 2] = alphabet[value >> 4];
            chars[i * 2 + 1] = alphabet[value & 0x0F];
        }

        return new string(chars);
    }
}

using System;

// Numeric domains are part of the generation format. Never renumber them.
public enum SeedDomain
{
    Map = 100, MapBranches = 110, MapRoomTypes = 120, MapExtraConnections = 130, Room = 200, Topology = 300, GraphStructure = 310,
    NodeAttributes = 320, NodeDifficulty = 321, NodeTerrainType = 322, DifficultyBudget = 330,
    Layout = 400, Terrain = 500, Route = 600, Encounter = 700,
    Reward = 800, Attempt = 900, Underside = 510,
    SupplementaryField = 1000, Structures = 1010, SupplementaryPlatforms = 1020
}

public static class SeedUtility
{
    // All 32 bits are retained, including negative int seeds.
    public static int Derive(int parent, int key)
    {
        unchecked
        {
            uint x = (uint)parent;
            x ^= (uint)key + 0x9E3779B9u + (x << 6) + (x >> 2);
            return (int)Mix(x);
        }
    }

    public static int Derive(int parent, SeedDomain domain)
    {
        return Derive(parent, (int)domain);
    }

    public static int Stage(int worldSeed, int stageNumber)
    {
        if (stageNumber < 1) throw new ArgumentOutOfRangeException(nameof(stageNumber));
        return Derive(Derive(worldSeed, SeedDomain.Map), stageNumber);
    }

    public static int NewWorldSeed() => BitConverter.ToInt32(Guid.NewGuid().ToByteArray(), 0);

    public static int Room(int worldSeed, int roomId)
    {
        return Derive(Derive(worldSeed, SeedDomain.Room), roomId);
    }

    // Canonical ordering makes A-B and B-A the same undirected edge.
    public static int Edge(int roomSeed, int a, int b)
    {
        return Derive(Derive(Derive(roomSeed, SeedDomain.Route),
            Math.Min(a, b)), Math.Max(a, b));
    }

    public static int Attempt(int parentSeed, int attemptIndex)
    {
        if (attemptIndex < 0) throw new ArgumentOutOfRangeException(nameof(attemptIndex));
        return Derive(Derive(parentSeed, SeedDomain.Attempt), attemptIndex);
    }

    internal static uint Mix(uint x)
    {
        unchecked
        {
            x ^= x >> 16;
            x *= 0x85EBCA6Bu;
            x ^= x >> 13;
            x *= 0xC2B2AE35u;
            x ^= x >> 16;
            return x;
        }
    }
}

// Explicit, fixed 32-bit generator. No Unity random state or runtime-dependent
// System.Random implementation. Unbiased bounded integer sampling.
public sealed class SeededRandom
{
    private uint state;

    public SeededRandom(int seed) { state = unchecked((uint)seed); }

    public uint NextUInt()
    {
        unchecked { state += 0x9E3779B9u; return SeedUtility.Mix(state); }
    }

    public double NextDouble() { return NextUInt() / 4294967296.0; }

    public int Next(int maxExclusive)
    {
        if (maxExclusive <= 0) throw new ArgumentOutOfRangeException(nameof(maxExclusive));
        uint bound = (uint)maxExclusive;
        uint threshold = unchecked(0u - bound) % bound;
        uint value;
        do { value = NextUInt(); } while (value < threshold);
        return (int)(value % bound);
    }

    public int Next(int minInclusive, int maxExclusive)
    {
        long range = (long)maxExclusive - minInclusive;
        if (range <= 0 || range > int.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(maxExclusive));
        return minInclusive + Next((int)range);
    }
}

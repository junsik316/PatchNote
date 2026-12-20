using System;
using Random = UnityEngine.Random;

// Stable derivation: never use object.GetHashCode(), visit order or the ambient
// Unity random stream as a room identity. Keep existing stream IDs unchanged.
public static class GenerationSeed
{
    public enum Stream
    {
        Stage = 1,
        Graph = 2,
        Room = 3,
        Layout = 4,
        Terrain = 5,
        Encounters = 6,
        AlternateRoutes = 7,
        Infill = 8,
        EnemySpawn = 9,
        StructureContent = 10,
        RewardContent = 11,
        CombatBudget = 12,
        LargePlatform = 13
    }

    public static int NewRunSeed() => BitConverter.ToInt32(Guid.NewGuid().ToByteArray(), 0);

    public static int Derive(int seed, Stream stream, int index = 0)
    {
        unchecked
        {
            uint domain = Mix((uint)seed ^ ((uint)stream * 0x9e3779b9u));
            return (int)Mix(domain ^ ((uint)index * 0x85ebca6bu));
        }
    }

    private static uint Mix(uint value)
    {
        unchecked
        {
            value ^= value >> 16;
            value *= 0x7feb352du;
            value ^= value >> 15;
            value *= 0x846ca68bu;
            return value ^ (value >> 16);
        }
    }

    // The existing generators use UnityEngine.Random synchronously.
    // Nested scopes keep their substreams independent and restore the ambient
    // game/card RNG even if generation throws. Never span frames or coroutines.
    public sealed class Scope : IDisposable
    {
        private readonly Random.State previous;
        private bool disposed;

        public Scope(int seed)
        {
            previous = Random.state;
            Random.InitState(seed);
        }

        public void Dispose()
        {
            if (disposed) return;
            Random.state = previous;
            disposed = true;
        }
    }
}

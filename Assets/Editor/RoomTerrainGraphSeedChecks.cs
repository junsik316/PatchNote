using System;
using UnityEditor;
using UnityEngine;

// No external test packages required. Run from the Unity Editor menu.
public static class RoomTerrainGraphSeedChecks
{
    [MenuItem("PatchNote/Diagnostics/Run room graph seed checks")]
    public static void Run()
    {
        int cases = 0;
        foreach (RoomTopologyType topology in Enum.GetValues(typeof(RoomTopologyType)))
        for (int doors = 0; doors <= 7; doors++)
        {
            if (!RoomTerrainGraphGenerator.Supports(topology, doors)) continue;
            for (int seed = -32; seed < 32; seed++)
            {
                var context = new RoomGraphGenerationContext
                {
                    WorldSeed = seed, RoomId = 4, AutoChooseTopology = false,
                    Topology = topology, DoorCount = doors, TargetDifficulty = 1
                };
                var a = RoomTerrainGraphGenerator.Generate(context);
                var b = RoomTerrainGraphGenerator.Generate(a.Context);
                Require(JsonUtility.ToJson(a) == JsonUtility.ToJson(b), "replay mismatch");
                context.TargetDifficulty = 5;
                var hard = RoomTerrainGraphGenerator.Generate(context);
                Require(a.Context.TargetDifficulty == 1, "context mutated");
                Require(a.Topology == hard.Topology && a.EntryNodeId == hard.EntryNodeId &&
                    a.CenterNodeId == hard.CenterNodeId && a.Nodes.Count == hard.Nodes.Count &&
                    a.Edges.Count == hard.Edges.Count && a.Routes.Count == hard.Routes.Count,
                    "difficulty changed graph structure");
                for (int i = 0; i < a.Nodes.Count; i++)
                    Require(a.Nodes[i].Role == hard.Nodes[i].Role &&
                        a.Nodes[i].DoorIndex == hard.Nodes[i].DoorIndex &&
                        a.Nodes[i].TerrainSeed == hard.Nodes[i].TerrainSeed,
                        "difficulty changed node identity or seed");
                for (int i = 0; i < a.Edges.Count; i++)
                    Require(a.Edges[i].A == hard.Edges[i].A && a.Edges[i].B == hard.Edges[i].B &&
                        a.Edges[i].RouteSeed == hard.Edges[i].RouteSeed &&
                        a.Edges[i].RouteSeed == SeedUtility.Edge(a.Seed, a.Edges[i].B, a.Edges[i].A),
                        "edge identity or seed changed");
                cases++;
            }
        }
        var auto = new RoomGraphGenerationContext
        {
            WorldSeed = int.MinValue, RoomId = 7, DoorCount = 4,
            TopologyWeights = new[] { 0, 0, 0, 0, 1 }
        };
        var chosen = RoomTerrainGraphGenerator.Generate(auto);
        auto.TopologyWeights[4] = 0;
        Require(chosen.Topology == RoomTopologyType.ChordedRing &&
            chosen.Context.TopologyWeights[4] == 1, "topology selection or snapshot mismatch");
        Require(JsonUtility.ToJson(chosen) ==
            JsonUtility.ToJson(RoomTerrainGraphGenerator.Generate(chosen.Context)), "auto replay mismatch");
        var legacy = RoomTerrainGraphGenerator.Generate(RoomTopologyType.Ring, 2, 3, -7);
        Require(legacy.Seed == -7 && JsonUtility.ToJson(legacy) ==
            JsonUtility.ToJson(RoomTerrainGraphGenerator.Generate(legacy.Context)), "explicit seed replay mismatch");
        Require(SeedUtility.Attempt(123, 0) == SeedUtility.Attempt(123, 0) &&
            SeedUtility.Attempt(123, 0) != SeedUtility.Attempt(123, 1), "attempt seed mismatch");
        var rng = new SeededRandom(0);
        Require(rng.NextUInt() == 0x92CA2F0Eu, "fixed PRNG reference vector changed");
        Debug.Log("[RoomGraphSeedChecks] Passed " + cases + " topology/door/seed cases plus replay checks.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException("[RoomGraphSeedChecks] " + message);
    }
}

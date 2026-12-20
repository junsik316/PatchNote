using System;
using System.Collections.Generic;
using System.Text;
using UnityEditor;
using UnityEngine;
using Random = UnityEngine.Random;

public static class RoomSeedChecks
{
    [MenuItem("PatchNote/Diagnostics/Check seeded room replay")]
    public static void Check()
    {
        if (Application.isPlaying)
            throw new InvalidOperationException("Run outside Play Mode.");

        Random.State original = Random.state;
        var root = new GameObject("Seed replay check (temporary)");
        root.SetActive(false);
        try
        {
            CheckScope();
            var tree = root.AddComponent<MapTree>();
            var manager = root.AddComponent<MapManager>();
            var maker = root.AddComponent<RoomMaker>();
            manager.mapTree = tree;
            manager.roomMaker = maker;
            maker.mapTree = tree;
            maker.mapManager = manager;

            // First exercise graph replay with ordinary branching settings.
            int stageSeed = GenerationSeed.Derive(20261220, GenerationSeed.Stream.Stage, 1);
            Random.InitState(123);
            Random.State beforeGraph = Random.state;
            tree.GenerateMap(stageSeed);
            Require(Random.state.Equals(beforeGraph), "Graph changed ambient RNG.");
            string firstGraph = GraphSignature(tree.GetRooms());
            Random.InitState(-456);
            beforeGraph = Random.state;
            tree.GenerateMap(stageSeed);
            Require(firstGraph == GraphSignature(tree.GetRooms()), "Graph replay differs.");
            Require(Random.state.Equals(beforeGraph), "Graph replay changed ambient RNG.");
            Require(GenerationSeed.Derive(20261220, GenerationSeed.Stream.Stage, 2)
                != stageSeed, "Two stages received the same seed.");

            // Small fixture with two non-start rooms and a boss. Use the real
            // room generator, not a mock, without creating scene geometry.
            tree.MapDepth = 3;
            tree.BranchCount = 0;
            tree.ExtraConnectionCount = 0;
            tree.GenerateMap(stageSeed);
            var rooms = tree.GetRooms();
            rooms[2].type = MapTree.NodeType.reward;
            // This fixture changes a room type after generation; update its
            // planned budget/count before creating its RoomData.
            MapDifficultyPlanner.Assign(rooms, tree.difficulty);
            RoomPlatformPlanner.Assign(rooms, tree.largePlatforms);
            RoomData a = manager.GetRoomData(rooms[1]);
            RoomData b = manager.GetRoomData(rooms[2]);
            RoomData boss = manager.GetRoomData(rooms[3]);
            Require(a.roomSeed != b.roomSeed, "Rooms have identical seeds.");
            Require(a.roomSeed == rooms[1].roomSeed, "Room data lost its node seed.");

            Random.InitState(101);
            Random.State beforeLayout = Random.state;
            maker.GenerateLayoutFromSeed(a);
            string firstA = LayoutSignature(a);
            var firstSlots = a.largePlatformSlots;
            Require(firstSlots.Count == rooms[1].plannedLargePlatformCount, "Logical island count mismatch.");
            Require(Random.state.Equals(beforeLayout), "Room generation changed ambient RNG.");
            a.isCleared = true;
            a.collectedRewardPlatforms.Add(1);
            Require(a.platforms.Count > 0, "Non-boss room has no platforms.");

            maker.GenerateLayoutFromSeed(b);
            string firstB = LayoutSignature(b);
            maker.GenerateLayoutFromSeed(boss);
            string firstBoss = LayoutSignature(boss);
            Require(boss.platforms.Count == 0, "Boss retained previous room platforms.");

            // Change both ambient RNG and generation order, including the
            // maker's previous working buffers, then rebuild without snapshots.
            Random.InitState(-202);
            beforeLayout = Random.state;
            maker.GenerateLayoutFromSeed(boss);
            Require(firstBoss == LayoutSignature(boss), "Boss replay differs.");
            maker.GenerateLayoutFromSeed(b);
            Require(firstB == LayoutSignature(b), "Reward room replay differs.");
            maker.GenerateLayoutFromSeed(a);
            Require(firstA == LayoutSignature(a), "Room replay differs.");
            Require(ReferenceEquals(firstSlots, a.largePlatformSlots), "Layout rebuild replaced logical islands.");
            Require(Random.state.Equals(beforeLayout), "Rebuild changed ambient RNG.");
            Require(a.isCleared && a.collectedRewardPlatforms.Count == 1 &&
                a.collectedRewardPlatforms[0] == 1, "Rebuild reset room progress.");
            Debug.Log("[RoomSeedChecks] PASS: graph, normal/reward/boss replay, RNG isolation and progress.");
        }
        finally
        {
            Random.state = original;
            UnityEngine.Object.DestroyImmediate(root);
        }
    }

    private static void CheckScope()
    {
        Random.InitState(42);
        Random.State ambient = Random.state;
        float expected;
        using (new GenerationSeed.Scope(0))
        {
            Random.State outer = Random.state;
            using (new GenerationSeed.Scope(-1))
                _ = Random.value;
            Require(Random.state.Equals(outer), "Nested scope changed outer RNG.");
            expected = Random.value;
        }
        Require(Random.state.Equals(ambient), "Scope changed ambient RNG.");
        using (new GenerationSeed.Scope(0))
            Require(Random.value == expected, "Seed zero did not replay.");
        try
        {
            using (new GenerationSeed.Scope(-7))
                throw new InvalidOperationException("Test scope exception.");
        }
        catch (InvalidOperationException)
        {
            Require(Random.state.Equals(ambient), "Exception leaked RNG state.");
        }
    }

    private static string GraphSignature(List<MapTree.Node> nodes)
    {
        var signature = new StringBuilder();
        var seeds = new HashSet<int>();
        for (int i = 0; i < nodes.Count; i++)
        {
            MapTree.Node node = nodes[i];
            Require(node.roomIndex == i && seeds.Add(node.roomSeed), "Unstable node identity.");
            signature.Append(node.roomIndex).Append(':').Append(node.roomSeed).Append(':')
                .Append(node.type).Append(':').Append(node.isMainRoute).Append(':')
                .Append(node.branchLength).Append(':').Append(node.mainRouteLength).Append(':');
            foreach (MapTree.Node connected in node.connections)
                signature.Append(connected.roomIndex).Append(',');
            signature.AppendLine();
        }
        return signature.ToString();
    }

    private static string LayoutSignature(RoomData data)
    {
        var signature = new StringBuilder();
        signature.Append(data.roomSeed).Append('|').Append(data.roomSize.x).Append(',')
            .Append(data.roomSize.y).Append('|').Append(data.floorTileY).Append('|')
            .Append(data.layoutType).AppendLine();
        foreach (RoomMaker.Platform p in data.platforms)
        {
            signature.Append(p.position.x).Append(',').Append(p.position.y).Append('|')
                .Append(p.width).Append('|').Append(p.thickness).Append('|')
                .Append(p.type).Append('|').Append(p.shape).Append('|').Append(p.noiseSeed).Append('|')
                .Append(p.targetNode != null ? p.targetNode.roomIndex : -1).Append('|')
                .Append(p.structureKind).Append('|').Append(p.structureGroup).Append('|')
                .Append(p.structureFootprint).Append('|').Append(string.Join(",", p.elements)).Append('|')
                .Append(string.Join(",", p.enemyRuleSlots)).Append('|')
                .Append(string.Join(",", p.mainRouteIds)).Append('|')
                .Append(string.Join(",", p.mainRouteOrders)).AppendLine();
        }
        return signature.ToString();
    }

    private static void Require(bool condition, string reason)
    {
        if (!condition) throw new InvalidOperationException("[RoomSeedChecks] " + reason);
    }
}

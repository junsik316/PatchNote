using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using Random = UnityEngine.Random;

public static class MapDifficultyChecks
{
    [MenuItem("PatchNote/Diagnostics/Check map budgets and routes")]
    public static void Check()
    {
        if (Application.isPlaying) throw new InvalidOperationException("Run outside Play Mode.");
        var root = new GameObject("Map difficulty checks (temporary)");
        root.SetActive(false);
        Random.State original = Random.state;
        try
        {
            MapTree tree = root.AddComponent<MapTree>();
            CheckStageBudgets(tree);
            CheckAllocationStages();
            CheckLargePlatformCounts();
            CheckRoutes();
            CheckFit();
            CheckLabels();
            Debug.Log("[MapDifficultyChecks] PASS: 256 stage seeds, type budgets, degree/adjacency/seed variation, large platform counts and slot replay, route operations, fit and text labels.");
        }
        finally
        {
            Random.state = original;
            UnityEngine.Object.DestroyImmediate(root);
        }
    }

    private static void CheckStageBudgets(MapTree tree)
    {
        bool sawVariation = false;
        for (int i = 0; i < 256; i++)
        {
            Random.InitState(i * 13);
            Random.State before = Random.state;
            tree.GenerateMap(i);
            Require(Random.state.Equals(before), "Ambient random stream was changed.");
            var saved = new List<float>();
            var savedCounts = new List<int>();
            var totals = new Dictionary<MapTree.NodeType, double>();
            var counts = new Dictionary<MapTree.NodeType, int>();
            float firstCommon = -1f;
            foreach (MapTree.Node node in tree.GetRooms())
            {
                saved.Add(node.combatBudget);
                savedCounts.Add(node.plannedLargePlatformCount);
                Require(node.plannedLargePlatformCount == RoomPlatformPlanner.CalculateCount(node, tree.largePlatforms),
                    "Stage platform count differs from policy.");
                if (node.isStart || node.type == MapTree.NodeType.boss)
                {
                    Require(node.combatBudget == 0f, "Start/Boss consumed procedural budget.");
                    Require(node.combatGrade == (node.isStart ? 0 : 5), "Special room grade.");
                    continue;
                }
                var band = tree.difficulty.GetBand(node.type);
                Require(!float.IsNaN(node.combatBudget) && node.combatBudget >= band.minimum - 0.001f &&
                    node.combatBudget <= band.maximum + 0.001f, "Budget bound violated.");
                Require(node.combatGrade == tree.difficulty.Grade(node.combatBudget), "Grade mismatch.");
                totals.TryGetValue(node.type, out double total);
                counts.TryGetValue(node.type, out int count);
                totals[node.type] = total + node.combatBudget;
                counts[node.type] = count + 1;
                if (node.type == MapTree.NodeType.common)
                {
                    if (firstCommon < 0f) firstCommon = node.combatBudget;
                    else if (Mathf.Abs(firstCommon - node.combatBudget) > 0.001f) sawVariation = true;
                }
            }
            foreach (var entry in totals)
                Require(Math.Abs(entry.Value - counts[entry.Key] *
                    tree.difficulty.GetBand(entry.Key).baseline) < 0.002d, "Type pool changed.");

            Random.InitState(-i - 100);
            before = Random.state;
            tree.GenerateMap(i);
            Require(Random.state.Equals(before), "Replay changed ambient RNG.");
            Require(tree.GetRooms().Count == saved.Count, "Graph replay changed count.");
            for (int j = 0; j < saved.Count; j++)
            {
                Require(tree.GetRooms()[j].combatBudget == saved[j], "Budget replay changed.");
                Require(tree.GetRooms()[j].plannedLargePlatformCount == savedCounts[j], "Platform count replay changed.");
            }
        }
        Require(sawVariation, "No common room variation.");
    }

    private static void CheckAllocationStages()
    {
        var settings = new MapDifficultyPlanner.Settings { adjacencyStrength = 0f, seedVariation = 0f };
        var a = Node(0); var b = Node(1); var c = Node(2); var hard = Node(3, MapTree.NodeType.hard);
        Connect(a, b); Connect(a, c); Connect(a, hard);
        MapDifficultyPlanner.Assign(new[] { a, b, c, hard }, settings);
        Require(a.combatBudget < b.combatBudget && b.combatBudget == c.combatBudget,
            "Degree weighting should favor lower-degree rooms.");
        Require(Math.Abs(a.combatBudget + b.combatBudget + c.combatBudget - 225f) < 0.001f,
            "Degree allocation lost budget.");

        a = Node(0); b = Node(1); hard = Node(2, MapTree.NodeType.hard);
        var reward = Node(3, MapTree.NodeType.reward);
        Connect(a, hard); Connect(b, reward);
        settings.adjacencyStrength = 0.3f;
        MapDifficultyPlanner.Assign(new[] { a, b, hard, reward }, settings);
        Require(a.combatBudget < b.combatBudget, "Hard neighbor did not reduce adjacent common budget.");

        a = Node(0); b = Node(1);
        settings.adjacencyStrength = 0f;
        settings.seedVariation = 0.15f;
        MapDifficultyPlanner.Assign(new[] { a, b }, settings);
        Require(a.combatBudget != b.combatBudget, "Seed variation was lost.");
        float value = a.combatBudget;
        MapDifficultyPlanner.Assign(new[] { b, a }, settings);
        Require(value == a.combatBudget, "Enumeration order changed allocation.");
    }

    private static void CheckLargePlatformCounts()
    {
        var settings = new RoomPlatformPlanner.Settings();
        var node = Node(0);
        foreach (var type in new[] { MapTree.NodeType.common, MapTree.NodeType.hard,
            MapTree.NodeType.reward, MapTree.NodeType.elite })
        {
            node.type = type;
            int previous = 0;
            for (int budget = 0; budget <= 1000; budget++)
            {
                node.combatBudget = budget;
                int count = RoomPlatformPlanner.CalculateCount(node, settings);
                Require(count >= previous, "Count must not decrease as budget increases.");
                previous = count;
            }
        }

        node.type = MapTree.NodeType.common;
        node.combatBudget = 30f;
        Require(RoomPlatformPlanner.CalculateCount(node, settings) == 3, "Common low count.");
        node.combatBudget = 75f;
        Require(RoomPlatformPlanner.CalculateCount(node, settings) == 4, "Common reference count.");
        node.combatBudget = 120f;
        Require(RoomPlatformPlanner.CalculateCount(node, settings) == 5, "Common high count.");
        node.type = MapTree.NodeType.hard;
        node.combatBudget = 90f;
        Require(RoomPlatformPlanner.CalculateCount(node, settings) == 2, "Hard low count.");
        node.combatBudget = 210f;
        Require(RoomPlatformPlanner.CalculateCount(node, settings) == 4, "Hard high count.");
        node.type = MapTree.NodeType.reward;
        node.combatBudget = 30f;
        Require(RoomPlatformPlanner.CalculateCount(node, settings) == 1, "Reward reference count.");
        node.combatBudget = 60f;
        Require(RoomPlatformPlanner.CalculateCount(node, settings) == 2, "Reward high count.");
        node.type = MapTree.NodeType.elite;
        Require(RoomPlatformPlanner.CalculateCount(node, settings) == 1, "Elite must use a single arena.");
        node.type = MapTree.NodeType.boss;
        Require(RoomPlatformPlanner.CalculateCount(node, settings) == 0, "Boss uses separate geometry.");
        node.type = MapTree.NodeType.common;
        node.isStart = true;
        Require(RoomPlatformPlanner.CalculateCount(node, settings) == 0, "Start uses separate geometry.");
        node.isStart = false;
        node.combatBudget = 75f;
        RoomPlatformPlanner.Assign(new[] { node }, settings);

        var room = new RoomData { node = node, roomSeed = node.roomSeed };
        var replay = new RoomData { node = node, roomSeed = node.roomSeed };
        Random.State before = Random.state;
        RoomPlatformPlanner.EnsurePlan(room);
        RoomPlatformPlanner.EnsurePlan(replay);
        Require(Random.state.Equals(before), "Planning slots changed the ambient RNG.");
        Require(room.largePlatformSlots.Count == 4, "Incorrect number of logical slots.");
        var seeds = new HashSet<int>();
        for (int i = 0; i < room.largePlatformSlots.Count; i++)
        {
            var slot = room.largePlatformSlots[i];
            Require(slot.slotId == i && seeds.Add(slot.seed), "Slot ID/seed is not unique.");
            Require(slot.seed == replay.largePlatformSlots[i].seed, "Slot seed did not replay.");
        }
        var original = room.largePlatformSlots;
        RoomPlatformPlanner.EnsurePlan(room);
        Require(ReferenceEquals(original, room.largePlatformSlots), "Replanning replaced slots.");
    }

    private static void CheckRoutes()
    {
        var a = Node(0); var b = Node(1); var c = Node(2); var d = Node(3, MapTree.NodeType.boss);
        var remote = Node(4);
        Connect(a, b); Connect(b, c); Connect(a, c); Connect(c, d); Connect(a, remote);
        var planner = new MapRoutePlanner();
        planner.Reset(a);
        Require(!planner.Select(a, d), "Non-adjacent selection accepted.");
        Require(planner.Select(a, b) && planner.Select(a, c) && planner.Select(a, d), "Route append failed.");
        Require(planner.Next == b, "Wrong next room.");
        Require(!MapRoutePlanner.IsConsecutiveEdge(planner.Nodes, a, c), "Chord highlighted as reserved.");
        Require(MapRoutePlanner.IsConsecutiveEdge(planner.Nodes, b, c), "Reserved edge missing.");
        Require(planner.Select(a, b) && planner.Nodes.Count == 2, "Suffix cancellation failed.");
        Require(planner.Select(a, c) && planner.Select(a, d), "Route reappend failed.");
        planner.Arrive(b);
        Require(planner.Nodes[0] == b && planner.Next == c, "Arrival did not consume prefix.");
        planner.Arrive(remote);
        Require(planner.Nodes.Count == 1 && planner.Nodes[0] == remote, "Detour failed to reset.");
        planner.Reset(a);
        Require(planner.Next == null, "Stage reset retained a plan.");
    }

    private static void CheckFit()
    {
        foreach (float aspect in new[] { 0.5f, 1f, 16f / 9f, 2.5f })
        {
            Vector2Int size = MiniMapDrag.CalculateRenderResolution(new Vector2Int(1920, 1080), aspect);
            Require(size.x <= 1920 && size.y <= 1080, "RT exceeds cap.");
            Require(Mathf.Abs(size.x / (float)size.y - aspect) < 0.01f, "RT aspect mismatch.");
            foreach (Vector2 bounds in new[] { new Vector2(500f, 12f), new Vector2(12f, 500f), new Vector2(4f, 4f) })
            {
                float fit = MiniMap.CalculateFitSize(bounds, aspect, 1.15f);
                Require(fit * 2f >= bounds.y && fit * 2f * aspect >= bounds.x,
                    "Full map cropped a wide/tall graph.");
            }
        }
    }

    private static void CheckLabels()
    {
        Require(NodeUI.RomanGrade(0) == "-" && NodeUI.RomanGrade(1) == "I" &&
            NodeUI.RomanGrade(2) == "II" && NodeUI.RomanGrade(3) == "III" &&
            NodeUI.RomanGrade(4) == "IV" && NodeUI.RomanGrade(5) == "V",
            "Roman numeral mapping.");
    }

    private static MapTree.Node Node(int index, MapTree.NodeType type = MapTree.NodeType.common)
    {
        return new MapTree.Node { roomIndex = index, roomSeed = index * 12345 + 7, type = type };
    }

    private static void Connect(MapTree.Node a, MapTree.Node b)
    {
        a.connections.Add(b); b.connections.Add(a);
    }

    private static void Require(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }
}

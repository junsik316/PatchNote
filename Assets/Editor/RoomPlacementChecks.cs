using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using UnityEditor;
using UnityEngine;
using Debug = UnityEngine.Debug;

// Tests the actual saved room geometry, not just the logical graph.
// No scene transitions, tilemaps, spawned enemies or live room-cache writes.
public static class RoomPlacementChecks
{
    private sealed class Counts
    {
        public int Total, Normal, Fallback, Error;
        public void Add(int result)
        {
            Total++;
            if (result == 0) Normal++;
            else if (result == 1) Fallback++;
            else Error++;
        }
        public string Summary()
        {
            return $"normal={Normal}/{Total} ({Rate(Normal, Total):F2}%), " +
                $"fallback={Fallback}/{Total} ({Rate(Fallback, Total):F2}%), " +
                $"error={Error}/{Total}, failure={Rate(Fallback + Error, Total):F2}%";
        }
    }

    private static double Rate(int n, int total) => total == 0 ? 0 : 100.0 * n / total;

    [MenuItem("PatchNote/Diagnostics/Run room placement checks (100)")]
    public static void Run100() => Run(100);

    [MenuItem("PatchNote/Diagnostics/Run room placement checks (1000)")]
    public static void Run1000() => Run(1000);

    private static RoomMaker FindSource()
    {
        if (Selection.activeGameObject != null)
        {
            var selected = Selection.activeGameObject.GetComponent<RoomMaker>();
            if (selected != null && selected.gameObject.scene.IsValid() &&
                selected.gameObject.scene.isLoaded) return selected;
        }
        RoomMaker found = null;
        foreach (var maker in UnityEngine.Object.FindObjectsByType<RoomMaker>(
            FindObjectsInactive.Include, FindObjectsSortMode.None))
        {
            if (!maker.gameObject.scene.IsValid() || !maker.gameObject.scene.isLoaded) continue;
            if (found != null) return null; // don't silently choose among multiple scenes
            found = maker;
        }
        return found;
    }

    private static void Tally(Dictionary<string, Counts> groups, string key, int result)
    {
        if (!groups.TryGetValue(key, out Counts counts))
            groups[key] = counts = new Counts();
        counts.Add(result);
    }

    private static void Run(int requested)
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode)
        { Debug.LogError("[RoomPlacementChecks] Run in Edit Mode."); return; }
        var source = FindSource();
        if (source == null || source.mapTree == null || source.mapManager == null ||
            !source.UseGraphTerrainGeneration)
        {
            Debug.LogError("[RoomPlacementChecks] Open the gameplay scene and select its configured RoomMaker (graph generation enabled).");
            return;
        }
        if (source.mapManager.playerPrefab == null || source.mapManager.enemySpawner == null)
        {
            Debug.LogWarning("[RoomPlacementChecks] Missing player prefab or enemy spawner: default movement or empty enemy slots will be used. Results may differ from gameplay.");
        }
        var all = new Counts();
        var groups = new Dictionary<string, Counts>();
        var attempts = new SortedDictionary<int, int>();
        var failures = new List<string>();
        var reasons = new Dictionary<string, int>();
        long totalTicks = 0;
        int structures = 0, extras = 0, bridges = 0, recoveryLedges = 0;
        bool cancelled = false;
        var go = new GameObject("Temporary room placement diagnostics");
        go.hideFlags = HideFlags.HideAndDontSave;
        go.SetActive(false);
        try
        {
            var map = go.AddComponent<MapTree>();
            EditorUtility.CopySerialized(source.mapTree, map);
            var maker = go.AddComponent<RoomMaker>();
            EditorUtility.CopySerialized(source, maker);
            maker.mapTree = map;
            maker.mapManager = source.mapManager;
            maker.LogRoomGeneration = false;
            // No renderer references should be used by the shared data path.
            maker.tilemap = null; maker.tileset = null; maker.doorPrefab = null;
            Debug.Log($"[RoomPlacementChecks] requested={requested}, seed sequence=0.., carving={maker.CarvingStrength}, extras={maker.UseGraphSupplementaryTerrain}, attempts={maker.GraphPlacementAttempts}, checks={maker.GraphPlacementChecks}, version={RoomMaker.GraphPlacementVersion}, anchor iterations={maker.GraphAnchorRelaxIterations}");
            for (int world = 0; all.Total < requested && !cancelled; world++)
            {
                int stage = 1 + world % 3;
                map.GenerateMap(map.CaptureGenerationContext(world, stage));
                foreach (var node in map.GetRooms())
                {
                    if (node.type == MapTree.NodeType.boss) continue;
                    if (all.Total >= requested) break;
                    if (EditorUtility.DisplayCancelableProgressBar("Room placement diagnostics",
                        $"{all.Total}/{requested} | world {world} stage {stage} room {node.roomId}",
                        all.Total / (float)requested))
                    { cancelled = true; break; }

                    RoomData data = null;
                    int result = 2;
                    string reason = null;
                    long start = Stopwatch.GetTimestamp();
                    try
                    {
                        data = maker.GenerateRoomForDiagnostics(node);
                        if (!data.isGenerated || data.platforms.Count == 0)
                            reason = "empty/unsaved room";
                        else if (data.layoutType == RoomMaker.RoomLayoutType.GraphTerrain)
                        {
                            result = 0;
                            int attempt = data.graphPlacementAttempt + 1;
                            attempts.TryGetValue(attempt, out int count);
                            attempts[attempt] = count + 1;
                            foreach (var p in data.platforms)
                            {
                                if (!string.IsNullOrEmpty(p.structureKind)) structures++;
                                if (p.isFloorRecovery) recoveryLedges++;
                                if (p.graphNodeId < 0 && p.mainRouteIds.Count > 0) bridges++;
                                if (!p.isFloorRecovery && p.graphNodeId < 0 && p.mainRouteIds.Count == 0 && p.structureGroup == 0 &&
                                    p.generatedBlockKind == RoomMaker.GeneratedBlockKind.None) extras++;
                            }
                        }
                        else if (data.layoutType == RoomMaker.RoomLayoutType.SafeFallback)
                        {
                            result = 1;
                            reason = data.graphPlacementFailure ?? "unspecified fallback";
                        }
                        else reason = "unexpected layout " + data.layoutType;
                    }
                    catch (Exception e) { reason = e.GetType().Name + ": " + e.Message; }
                    finally { totalTicks += Stopwatch.GetTimestamp() - start; }
                    string topology = data?.terrainGraph == null ? "unknown" : data.terrainGraph.Topology.ToString();
                    all.Add(result);
                    Tally(groups, "topology/" + topology, result);
                    Tally(groups, "doors/" + node.connections.Count, result);
                    Tally(groups, "room/" + node.type, result);
                    Tally(groups, "difficulty/" + node.targetDifficulty, result);
                    if (result != 0)
                    {
                        reason = reason ?? "unknown failure";
                        failures.Add($"world={world} stage={stage} room={node.roomId} roomSeed={node.roomSeed} topology={topology} doors={node.connections.Count} result={(result == 1 ? "SafeFallback" : "ERROR")} reason={reason}");
                        // Aggregate exhausted-search messages independently of check count.
                        int sep = reason.IndexOf(", checks=", StringComparison.Ordinal);
                        string key = sep < 0 ? reason : reason.Substring(0, sep);
                        reasons.TryGetValue(key, out int n); reasons[key] = n + 1;
                    }
                }
            }
        }
        catch (Exception e)
        {
            Debug.LogError("[RoomPlacementChecks] Run interrupted: " + e);
        }
        finally
        {
            EditorUtility.ClearProgressBar();
            UnityEngine.Object.DestroyImmediate(go);
        }

        var report = new StringBuilder("[RoomPlacementChecks] ");
        report.Append(cancelled ? "Cancelled" : all.Total == requested ? "Completed" : "Incomplete");
        report.Append(" | ").Append(all.Summary());
        double avgMs = all.Total == 0 ? 0 : totalTicks * 1000.0 / Stopwatch.Frequency / all.Total;
        report.Append($" | mean generation={avgMs:F1}ms");
        if (all.Normal > 0)
            report.Append($" | mean structures={structures/(double)all.Normal:F2}, mean supplementary={extras/(double)all.Normal:F2}, mean route bridges={bridges/(double)all.Normal:F2}, floor recovery ledges={recoveryLedges}");
        foreach (var pair in attempts) report.Append($"\n  successful attempt {pair.Key}: {pair.Value}");
        var keys = new List<string>(groups.Keys); keys.Sort(StringComparer.Ordinal);
        foreach (var key in keys) report.Append("\n  ").Append(key).Append(": ").Append(groups[key].Summary());
        foreach (var pair in reasons) report.Append($"\n  failure reason ({pair.Value}): {pair.Key}");
        Debug.Log(report.ToString());
        // Chunk seed logs so a large run does not exceed one console entry.
        for (int i = 0; i < failures.Count; i += 20)
            Debug.Log("[RoomPlacementChecks] Failure seeds\n" +
                string.Join("\n", failures.GetRange(i, Math.Min(20, failures.Count - i))));
    }
}

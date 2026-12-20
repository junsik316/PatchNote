using System;
using System.Collections.Generic;
using UnityEngine;

// Three snapshots: type baseline -> degree allocation -> adjacency correction.
// The seed offset is added to the correction, then projected onto the same
// bounded type pool. No ambient RNG, visit order or physical state is used.
public static class MapDifficultyPlanner
{
    [Serializable]
    public class BudgetBand
    {
        [Min(0f)] public float minimum;
        [Min(0f)] public float baseline;
        [Min(0f)] public float maximum;

        public BudgetBand(float min, float mean, float max)
        {
            minimum = min; baseline = mean; maximum = max;
        }
    }

    [Serializable]
    public class Settings
    {
        public BudgetBand common = new BudgetBand(30f, 75f, 120f);
        public BudgetBand hard = new BudgetBand(90f, 150f, 210f);
        public BudgetBand elite = new BudgetBand(100f, 160f, 220f);
        public BudgetBand reward = new BudgetBand(10f, 30f, 60f);
        [Range(0f, 2f)] public float degreeExponent = 0.4f;
        [Range(0f, 1f)] public float adjacencyStrength = 0.3f;
        [Min(0f)] public float adjacencyReference = 75f;
        [Range(0f, 0.5f)] public float seedVariation = 0.15f;
        [Min(0f)] public float gradeII = 40f;
        [Min(0f)] public float gradeIII = 80f;
        [Min(0f)] public float gradeIV = 120f;
        [Min(0f)] public float gradeV = 180f;

        public BudgetBand GetBand(MapTree.NodeType type)
        {
            switch (type)
            {
                case MapTree.NodeType.common: return common;
                case MapTree.NodeType.hard: return hard;
                case MapTree.NodeType.elite: return elite;
                case MapTree.NodeType.reward: return reward;
                default: return null;
            }
        }

        public int Grade(float budget)
        {
            float b2 = Mathf.Max(0f, gradeII);
            float b3 = Mathf.Max(b2, gradeIII);
            float b4 = Mathf.Max(b3, gradeIV);
            float b5 = Mathf.Max(b4, gradeV);
            if (budget <= 0f) return 0;
            if (budget >= b5) return 5;
            if (budget >= b4) return 4;
            if (budget >= b3) return 3;
            return budget >= b2 ? 2 : 1;
        }
    }

    public static void Assign(IReadOnlyList<MapTree.Node> rooms, Settings settings)
    {
        if (rooms == null) return;
        settings = settings ?? new Settings();
        var groups = new Dictionary<MapTree.NodeType, List<MapTree.Node>>();
        var degreeBudgets = new Dictionary<MapTree.Node, double>();

        foreach (MapTree.Node node in rooms)
        {
            // Start has no fight; boss is an authored encounter, not a consumer
            // of the procedural room budget (always displays V).
            node.combatBudget = 0f;
            node.combatGrade = node.type == MapTree.NodeType.boss ? 5 : 0;
            if (node.isStart || settings.GetBand(node.type) == null) continue;
            if (!groups.TryGetValue(node.type, out List<MapTree.Node> group))
            {
                group = new List<MapTree.Node>();
                groups.Add(node.type, group);
            }
            group.Add(node);
        }

        // Stage 1 + 2: each type owns baseline * count budget. Redistribute
        // it by inverse degree to reduce the load on shared crossroads.
        foreach (var entry in groups)
        {
            List<MapTree.Node> group = entry.Value;
            group.Sort((a, b) => a.roomIndex.CompareTo(b.roomIndex));
            GetBounds(settings.GetBand(entry.Key), out double min, out double mean, out double max);
            var raw = new double[group.Count];
            double sum = 0d;
            for (int i = 0; i < group.Count; i++)
            {
                int degree = Math.Max(1, group[i].connections.Count);
                raw[i] = Math.Pow(2d / degree, Mathf.Clamp(settings.degreeExponent, 0f, 2f));
                sum += raw[i];
            }

            double target = mean * group.Count;
            for (int i = 0; i < raw.Length; i++) raw[i] *= target / sum;
            double[] bounded = Project(raw, min, max, target);
            for (int i = 0; i < group.Count; i++) degreeBudgets.Add(group[i], bounded[i]);
        }

        // Stage 3: use the complete degree snapshot, never already corrected
        // nodes. Exclude Start/Boss from the adjacent combat average.
        foreach (var entry in groups)
        {
            List<MapTree.Node> group = entry.Value;
            GetBounds(settings.GetBand(entry.Key), out double min, out double mean, out double max);
            var raw = new double[group.Count];
            for (int i = 0; i < group.Count; i++)
            {
                MapTree.Node node = group[i];
                double sum = 0d;
                int count = 0;
                foreach (MapTree.Node neighbor in node.connections)
                {
                    if (!degreeBudgets.TryGetValue(neighbor, out double value)) continue;
                    sum += value;
                    count++;
                }
                double correction = count == 0 ? 0d :
                    Mathf.Clamp01(settings.adjacencyStrength) *
                    (Math.Max(0f, settings.adjacencyReference) - sum / count);

                // A deterministic signed offset, derived from the stable room seed.
                uint bits = unchecked((uint)GenerationSeed.Derive(
                    node.roomSeed, GenerationSeed.Stream.CombatBudget));
                double jitter = (bits / (double)uint.MaxValue * 2d - 1d) *
                    mean * Mathf.Clamp(settings.seedVariation, 0f, 0.5f);
                raw[i] = degreeBudgets[node] + correction + jitter;
            }

            double[] bounded = Project(raw, min, max, mean * group.Count);
            for (int i = 0; i < group.Count; i++)
            {
                MapTree.Node node = group[i];
                node.combatBudget = (float)bounded[i];
                node.combatGrade = settings.Grade(node.combatBudget);
            }
        }
    }

    private static void GetBounds(BudgetBand band, out double min, out double mean, out double max)
    {
        min = Math.Max(0d, band.minimum);
        max = Math.Max(min, band.maximum);
        mean = Math.Max(min, Math.Min(max, band.baseline));
    }

    // Find a shared offset x so sum(clamp(raw[i] + x, min, max))
    // equals target. Unlike clamp-then-rescale, this respects both caps.
    // A deterministic fixed iteration count keeps replay independent of timing.
    private static double[] Project(double[] raw, double min, double max, double target)
    {
        double low = double.PositiveInfinity, high = double.NegativeInfinity;
        foreach (double value in raw)
        {
            low = Math.Min(low, min - value);
            high = Math.Max(high, max - value);
        }
        for (int pass = 0; pass < 64; pass++)
        {
            double offset = (low + high) * 0.5d;
            double sum = 0d;
            foreach (double value in raw) sum += Math.Max(min, Math.Min(max, value + offset));
            if (sum < target) low = offset;
            else high = offset;
        }
        var result = new double[raw.Length];
        for (int i = 0; i < raw.Length; i++)
            result[i] = Math.Max(min, Math.Min(max, raw[i] + (low + high) * 0.5d));
        return result;
    }
}

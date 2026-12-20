using System;
using System.Collections.Generic;
using UnityEngine;

// Logical content plan, deliberately independent of the current small-platform
// realizer. Counts are fixed at stage creation, before buildings/enemies,
// physical movement parameters or actual island placement.
public static class RoomPlatformPlanner
{
    [Serializable]
    public class CountPolicy
    {
        [Min(0.001f)] public float referenceBudget;
        [Min(0f)] public float referenceCount;
        [Range(0f, 2f)] public float exponent;
        [Min(1)] public int minimum;
        [Min(1)] public int maximum;

        public CountPolicy(float budget, float count, float power, int min, int max)
        {
            referenceBudget = budget;
            referenceCount = count;
            exponent = power;
            minimum = min;
            maximum = max;
        }

        public int Calculate(float budget)
        {
            int min = Mathf.Max(1, minimum);
            int max = Mathf.Max(min, maximum);
            double b = float.IsNaN(budget) || float.IsInfinity(budget)
                ? 0d : Math.Max(0d, budget);
            double reference = float.IsNaN(referenceBudget) || float.IsInfinity(referenceBudget)
                ? 1d : Math.Max(0.001d, referenceBudget);
            double count = float.IsNaN(referenceCount) || float.IsInfinity(referenceCount)
                ? min : Math.Max(0d, referenceCount);
            double power = float.IsNaN(exponent) || float.IsInfinity(exponent)
                ? 0.5d : Mathf.Clamp(exponent, 0f, 2f);
            double scaled = count * Math.Pow(b / reference, power);
            // Bound before converting to int; midpoint rounding is explicitly up.
            if (scaled <= min) return min;
            if (scaled >= max) return max;
            return (int)Math.Floor(scaled + 0.5d);
        }
    }

    [Serializable]
    public class Settings
    {
        public CountPolicy common = new CountPolicy(75f, 4f, 0.5f, 2, 6);
        // Hard rooms favor concentrated encounters rather than more islands.
        public CountPolicy hard = new CountPolicy(150f, 3f, 0.5f, 2, 4);
        // A storage site is the primary content; a high budget can add a second.
        public CountPolicy reward = new CountPolicy(30f, 1.25f, 0.5f, 1, 2);
    }

    // Stable local identity within the room, usable by the future building,
    // encounter and terrain planners without relying on insertion order or
    // on the indices of physical connector/door platforms.
    [Serializable]
    public class LargePlatformSlot
    {
        public int slotId;
        public int seed;

        public LargePlatformSlot(int slotId, int seed)
        {
            this.slotId = slotId;
            this.seed = seed;
        }
    }

    public static int CalculateCount(MapTree.Node node, Settings settings)
    {
        if (node == null || node.isStart || node.type == MapTree.NodeType.boss)
            return 0;
        settings = settings ?? new Settings();
        switch (node.type)
        {
            case MapTree.NodeType.common:
                return (settings.common ?? new CountPolicy(75f, 4f, 0.5f, 2, 6))
                    .Calculate(node.combatBudget);
            case MapTree.NodeType.hard:
                return (settings.hard ?? new CountPolicy(150f, 3f, 0.5f, 2, 4))
                    .Calculate(node.combatBudget);
            case MapTree.NodeType.reward:
                return (settings.reward ?? new CountPolicy(30f, 1.25f, 0.5f, 1, 2))
                    .Calculate(node.combatBudget);
            case MapTree.NodeType.elite:
                return 1; // One arena, plus separate door platforms.
            default:
                return 0;
        }
    }

    public static void Assign(IReadOnlyList<MapTree.Node> rooms, Settings settings)
    {
        if (rooms == null) return;
        foreach (MapTree.Node node in rooms)
            if (node != null)
                node.plannedLargePlatformCount = CalculateCount(node, settings);
    }

    // Only initialize once. Gravity-driven layout rebuilds must not replace
    // the logical slots or their future content assignments.
    public static void EnsurePlan(RoomData room)
    {
        if (room == null || room.node == null || room.largePlatformPlanCreated)
            return;

        int count = Mathf.Max(0, room.node.plannedLargePlatformCount);
        var slots = new List<LargePlatformSlot>(count);
        for (int i = 0; i < count; i++)
        {
            int seed = GenerationSeed.Derive(room.roomSeed, GenerationSeed.Stream.LargePlatform, i);
            slots.Add(new LargePlatformSlot(i, seed));
        }

        room.largePlatformSlots = slots;
        room.largePlatformPlanCreated = true;
    }
}

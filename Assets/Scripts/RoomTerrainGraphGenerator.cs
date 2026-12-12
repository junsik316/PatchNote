using System;
using System.Collections.Generic;

// Logical room graph only. Each node is one planned terrain platform.
// This module intentionally does not depend on Unity, tilemaps, or enemy AI.
public enum RoomTopologyType { Separate, Convergence, Branching, Ring, ChordedRing }
public enum PlannedTerrainType { Flat, Hill, Terrace, Valley, Uneven }
public enum TerrainNodeRole { Normal, Start, Door, Hub, Branch, Ring, Shortcut }
public enum TerrainRouteKind { Main, Trunk, Ring, Chord }

// Role policy is separate from terrain shape and from the room budget.
[Serializable]
public sealed class TerrainRoleProfile
{
    public TerrainNodeRole Role;
    // Preferred floor is funded before optional upgrades; a hard room budget
    // or global cap can still reduce it. MaxDifficulty is a hard cap.
    public int PreferredMinDifficulty = 1;
    public int MaxDifficulty = 5;
    public int DifficultyBias;
    public bool UseDifficultyWeights;
    // Flat, Hill, Terrace, Valley, Uneven. Zero forbids that shape.
    public int[] TerrainWeights = { 1, 1, 1, 1, 1 };

    private static TerrainRoleProfile Make(TerrainNodeRole role, int min, int max,
        int bias, bool byDifficulty, params int[] weights)
    {
        return new TerrainRoleProfile { Role = role, PreferredMinDifficulty = min,
            MaxDifficulty = max, DifficultyBias = bias, UseDifficultyWeights = byDifficulty,
            TerrainWeights = weights };
    }

    public static TerrainRoleProfile[] Defaults()
    {
        return new[]
        {
            Make(TerrainNodeRole.Normal,   1, 5,  0, true,   1,  1,  1,  1,  1),
            Make(TerrainNodeRole.Start,    1, 1,  0, false,100,  0,  0,  0,  0),
            Make(TerrainNodeRole.Door,     1, 1,  0, false,100,  0,  0,  0,  0),
            Make(TerrainNodeRole.Hub,      3, 5,  2, false, 70, 15,  5, 10,  0),
            Make(TerrainNodeRole.Branch,   1, 2, -1, false, 65, 20, 15,  0,  0),
            Make(TerrainNodeRole.Ring,     1, 3, -1, false, 40, 25, 25,  5,  5),
            Make(TerrainNodeRole.Shortcut, 2, 5,  1, false, 10, 20, 35, 15, 20)
        };
    }

    public static TerrainRoleProfile[] SnapshotProfiles(TerrainRoleProfile[] profiles)
    {
        if (profiles == null || profiles.Length == 0) return Defaults();
        var copy = new TerrainRoleProfile[profiles.Length];
        for (int i = 0; i < profiles.Length; i++)
        {
            if (profiles[i] == null) continue;
            copy[i] = (TerrainRoleProfile)profiles[i].MemberwiseClone();
            copy[i].TerrainWeights = profiles[i].TerrainWeights == null ? null :
                (int[])profiles[i].TerrainWeights.Clone();
        }
        return copy;
    }

    public static bool Valid(TerrainRoleProfile[] profiles)
    {
        int roleCount = Enum.GetValues(typeof(TerrainNodeRole)).Length;
        if (profiles == null || profiles.Length != roleCount) return false;
        var seen = new bool[roleCount];
        foreach (var p in profiles)
        {
            if (p == null || (int)p.Role < 0 || (int)p.Role >= roleCount ||
                seen[(int)p.Role] || p.PreferredMinDifficulty < 1 ||
                p.MaxDifficulty > 5 || p.MaxDifficulty < p.PreferredMinDifficulty ||
                p.DifficultyBias < -4 || p.DifficultyBias > 4 ||
                p.TerrainWeights == null || p.TerrainWeights.Length != 5) return false;
            seen[(int)p.Role] = true;
            int sum = 0;
            foreach (int w in p.TerrainWeights)
            {
                if (w < 0 || w > 10000) return false;
                sum += w;
            }
            if (sum == 0) return false;
            // Arrival platforms always remain safe.
            if (p.Role == TerrainNodeRole.Start || p.Role == TerrainNodeRole.Door)
            {
                if (p.PreferredMinDifficulty != 1 || p.MaxDifficulty != 1 ||
                    p.TerrainWeights[0] == 0 || sum != p.TerrainWeights[0]) return false;
            }
        }
        return true;
    }

    public static TerrainRoleProfile Find(TerrainRoleProfile[] profiles, TerrainNodeRole role)
    {
        foreach (var p in profiles)
            if (p.Role == role) return p;
        throw new ArgumentException("Missing terrain role profile: " + role);
    }
}

// Complete input snapshot for the logical graph stage (not physical terrain).
[Serializable]
public sealed class RoomGraphGenerationContext
{
    public int GenerationVersion = RoomTerrainGraphGenerator.GenerationVersion;
    public int WorldSeed;
    public int StageNumber = 1;
    public int RoomId;
    public bool UseExplicitRoomSeed;
    public int ExplicitRoomSeed;
    public bool AutoChooseTopology = true;
    public RoomTopologyType Topology = RoomTopologyType.Separate;
    public int DoorCount;
    public int TargetDifficulty = 3;
    public int DifficultyBudget = -1; // -1: automatic, otherwise hard cap
    public int MaxNodeDifficulty = 5;
    public int MinInterior = 1;
    public int MaxInterior = 3;
    // Order: Separate, Convergence, Branching, Ring, ChordedRing.
    public int[] TopologyWeights = { 25, 15, 25, 25, 10 };
    public TerrainRoleProfile[] RoleProfiles = TerrainRoleProfile.Defaults();

    public int ResolveRoomSeed()
    {
        return UseExplicitRoomSeed ? ExplicitRoomSeed : SeedUtility.Room(SeedUtility.Stage(WorldSeed, StageNumber), RoomId);
    }

    public RoomGraphGenerationContext Snapshot()
    {
        var copy = (RoomGraphGenerationContext)MemberwiseClone();
        copy.TopologyWeights = TopologyWeights == null ?
            new[] { 25, 15, 25, 25, 10 } : (int[])TopologyWeights.Clone();
        copy.RoleProfiles = TerrainRoleProfile.SnapshotProfiles(RoleProfiles);
        return copy;
    }
}

[Serializable]
public sealed class TerrainGraphNode
{
    public int Id;
    public PlannedTerrainType TerrainType;
    public int Difficulty;
    public TerrainNodeRole Role;
    public int DoorIndex = -1;
    public int AttributeSeed;
    public int TerrainSeed;
}

[Serializable]
public sealed class TerrainGraphEdge
{
    public int A, B; // Undirected required connection, not verified physics.
    public int RouteSeed;
}

[Serializable]
public sealed class TerrainGraphRoute
{
    public TerrainRouteKind Kind;
    public List<int> NodeIds = new List<int>();
}

[Serializable]
public sealed class RoomTerrainGraph
{
    public RoomTopologyType Topology;
    public int Seed, TargetDifficulty, EntryNodeId; // Seed is the effective room seed.
    public int TopologySeed, GraphStructureSeed, LayoutSeed, TerrainSeed;
    public int RouteSeed, EncounterSeed, RewardSeed;
    public RoomGraphGenerationContext Context;
    public int DifficultyBudget, DifficultySpent;
    public int PreferredDifficultyShortfall; // unmet role floors, after global cap
    // Separate: optional central door. Hub/branch: a non-door anchor.
    public int CenterNodeId = -1;
    public List<TerrainGraphNode> Nodes = new List<TerrainGraphNode>();
    public List<TerrainGraphEdge> Edges = new List<TerrainGraphEdge>();
    public List<TerrainGraphRoute> Routes = new List<TerrainGraphRoute>();
}

public static class RoomTerrainGraphGenerator
{
    public const int GenerationVersion = 4;
    public static bool Supports(RoomTopologyType type, int doors)
    {
        switch (type)
        {
            case RoomTopologyType.Separate: return doors >= 0;
            case RoomTopologyType.Convergence: return doors >= 2;
            case RoomTopologyType.Branching: return doors >= 3;
            case RoomTopologyType.Ring: return doors >= 2;
            case RoomTopologyType.ChordedRing: return doors >= 3;
            default: return false;
        }
    }

    // Order: Separate, Convergence, Branching, Ring, ChordedRing.
    // Callers may supply a different room-category distribution.
    public static RoomTopologyType ChooseTopology(int doors, int seed, int[] weights = null)
    {
        if (doors < 0) throw new ArgumentOutOfRangeException(nameof(doors));
        weights = weights ?? new[] { 25, 15, 25, 25, 10 };
        if (weights.Length != 5) throw new ArgumentException("Five topology weights required.");
        double total = 0;
        for (int i = 0; i < 5; i++)
        {
            if (weights[i] < 0) throw new ArgumentException("Negative topology weight.");
            if (Supports((RoomTopologyType)i, doors)) total += weights[i];
        }
        if (total <= 0) return RoomTopologyType.Separate;
        double roll = new SeededRandom(seed).NextDouble() * total;
        for (int i = 0; i < 5; i++)
        {
            if (!Supports((RoomTopologyType)i, doors) || weights[i] == 0) continue;
            roll -= weights[i];
            if (roll < 0) return (RoomTopologyType)i;
        }
        return RoomTopologyType.Separate;
    }

    public static RoomTerrainGraph Generate(RoomTopologyType topology, int doorCount,
        int targetDifficulty, int seed, int minInterior = 1, int maxInterior = 3)
    {
        // Compatibility entry point: the supplied seed is already a room seed.
        return Generate(new RoomGraphGenerationContext
        {
            UseExplicitRoomSeed = true, ExplicitRoomSeed = seed,
            AutoChooseTopology = false, Topology = topology, DoorCount = doorCount,
            TargetDifficulty = targetDifficulty, MinInterior = minInterior,
            MaxInterior = maxInterior
        });
    }

    public static RoomTerrainGraph Generate(RoomGraphGenerationContext context)
    {
        if (context == null) throw new ArgumentNullException(nameof(context));
        var input = context.Snapshot();
        if (input.GenerationVersion != GenerationVersion)
            throw new NotSupportedException("Unsupported room graph generation version.");
        if (input.StageNumber < 1 || input.DifficultyBudget < -1 ||
            input.MaxNodeDifficulty < 1 || input.MaxNodeDifficulty > 5)
            throw new ArgumentException("Invalid stage or difficulty budget.");
        if (input.DoorCount < 0) throw new ArgumentOutOfRangeException(nameof(input.DoorCount));
        if (!input.UseExplicitRoomSeed && input.RoomId < 0)
            throw new ArgumentOutOfRangeException(nameof(input.RoomId));

        if (!TerrainRoleProfile.Valid(input.RoleProfiles))
            throw new ArgumentException("Invalid terrain role profiles.");
        int seed = input.ResolveRoomSeed();
        int topologySeed = SeedUtility.Derive(seed, SeedDomain.Topology);
        var topology = input.AutoChooseTopology ?
            ChooseTopology(input.DoorCount, topologySeed, input.TopologyWeights) : input.Topology;
        int doorCount = input.DoorCount, targetDifficulty = input.TargetDifficulty;
        int minInterior = input.MinInterior, maxInterior = input.MaxInterior;
        if (!Supports(topology, doorCount))
            throw new ArgumentException("Topology is incompatible with the door count.");
        if (targetDifficulty < 1 || targetDifficulty > 5)
            throw new ArgumentOutOfRangeException(nameof(targetDifficulty));
        if (minInterior < 1 || maxInterior < minInterior || maxInterior > 64)
            throw new ArgumentException("Interior count must be between 1 and 64.");
        var g = new RoomTerrainGraph
        {
            Topology = topology, Seed = seed, TargetDifficulty = targetDifficulty,
            Context = input, TopologySeed = topologySeed,
            GraphStructureSeed = SeedUtility.Derive(seed, SeedDomain.GraphStructure),
            LayoutSeed = SeedUtility.Derive(seed, SeedDomain.Layout),
            TerrainSeed = SeedUtility.Derive(seed, SeedDomain.Terrain),
            RouteSeed = SeedUtility.Derive(seed, SeedDomain.Route),
            EncounterSeed = SeedUtility.Derive(seed, SeedDomain.Encounter),
            RewardSeed = SeedUtility.Derive(seed, SeedDomain.Reward)
        };
        var random = new SeededRandom(g.GraphStructureSeed);
        for (int i = 0; i < doorCount; i++)
            AddNode(g, TerrainNodeRole.Door, i);
        g.EntryNodeId = doorCount > 0 ? 0 : AddNode(g, TerrainNodeRole.Start);

        if (doorCount == 0) return Checked(g, doorCount);
        if (doorCount == 1)
        {
            g.EntryNodeId = AddNode(g, TerrainNodeRole.Start);
            AddRoute(g, random, g.EntryNodeId, 0, TerrainRouteKind.Main,
                minInterior, maxInterior);
            return Checked(g, doorCount);
        }

        switch (topology)
        {
            case RoomTopologyType.Separate:
                // Central door is allowed, not mandatory. No extra shared
                // non-door hub, and internal nodes are unique to each route.
                if (random.Next(2) == 0)
                {
                    int center = random.Next(doorCount);
                    g.CenterNodeId = center;
                    g.EntryNodeId = center;
                    for (int i = 0; i < doorCount; i++)
                        if (i != center) AddRoute(g, random, center, i,
                            TerrainRouteKind.Main, minInterior, maxInterior);
                }
                else
                    for (int i = 1; i < doorCount; i++)
                        AddRoute(g, random, i - 1, i, TerrainRouteKind.Main,
                            minInterior, maxInterior);
                break;
            case RoomTopologyType.Convergence:
                g.CenterNodeId = AddNode(g, TerrainNodeRole.Hub);
                for (int i = 0; i < doorCount; i++)
                    AddRoute(g, random, i, g.CenterNodeId, TerrainRouteKind.Main,
                        minInterior, maxInterior);
                break;
            case RoomTopologyType.Branching:
                g.CenterNodeId = AddNode(g, TerrainNodeRole.Branch);
                int trunkDoor = random.Next(doorCount);
                AddRoute(g, random, trunkDoor, g.CenterNodeId, TerrainRouteKind.Trunk,
                    minInterior + 1, maxInterior + 1);
                for (int i = 0; i < doorCount; i++)
                    if (i != trunkDoor) AddRoute(g, random, g.CenterNodeId, i,
                        TerrainRouteKind.Main, minInterior, maxInterior);
                break;
            case RoomTopologyType.Ring:
            case RoomTopologyType.ChordedRing:
                // With two doors the two arcs still have distinct terrain nodes.
                for (int i = 0; i < doorCount; i++)
                    AddRoute(g, random, i, (i + 1) % doorCount,
                        TerrainRouteKind.Ring, minInterior, maxInterior);
                if (topology == RoomTopologyType.ChordedRing)
                {
                    int a, b;
                    if (doorCount == 3)
                    {
                        // Every pair of triangle doors is adjacent, so connect
                        // a genuine interior ring node to the opposite door.
                        var first = g.Routes[0].NodeIds;
                        a = first[first.Count / 2];
                        b = 2;
                    }
                    else
                    {
                        a = random.Next(doorCount);
                        b = (a + doorCount / 2) % doorCount;
                    }
                    AddRoute(g, random, a, b, TerrainRouteKind.Chord,
                        minInterior, maxInterior);
                }
                break;
        }
        return Checked(g, doorCount);
    }

    private static int AddNode(RoomTerrainGraph g,
        TerrainNodeRole role, int doorIndex = -1)
    {
        int id = g.Nodes.Count;
        int attributes = SeedUtility.Derive(
            SeedUtility.Derive(g.Seed, SeedDomain.NodeAttributes), id);
        g.Nodes.Add(new TerrainGraphNode
        {
            Id = id, Role = role, DoorIndex = doorIndex,
            TerrainType = PlannedTerrainType.Flat, Difficulty = 1,
            AttributeSeed = attributes,
            TerrainSeed = SeedUtility.Derive(g.TerrainSeed, id)
        });
        return id;
    }

    private static void AddRoute(RoomTerrainGraph g, SeededRandom random, int from, int to,
        TerrainRouteKind kind, int minInterior, int maxInterior)
    {
        var route = new TerrainGraphRoute { Kind = kind };
        route.NodeIds.Add(from);
        int previous = from;
        int count = random.Next(minInterior, maxInterior + 1);
        for (int i = 0; i < count; i++)
        {
            TerrainNodeRole role = kind == TerrainRouteKind.Ring ? TerrainNodeRole.Ring :
                kind == TerrainRouteKind.Chord ? TerrainNodeRole.Shortcut : TerrainNodeRole.Normal;
            int next = AddNode(g, role);
            AddEdge(g, previous, next);
            route.NodeIds.Add(next);
            previous = next;
        }
        AddEdge(g, previous, to);
        route.NodeIds.Add(to);
        g.Routes.Add(route);
    }

    private static void AddEdge(RoomTerrainGraph g, int a, int b)
    {
        g.Edges.Add(new TerrainGraphEdge { A = a, B = b,
            RouteSeed = SeedUtility.Edge(g.Seed, a, b) });
    }

    private sealed class DifficultyIncrement
    {
        public int NodeId, Level, Score;
    }

    private static int NodeMax(RoomTerrainGraph g, TerrainGraphNode n)
    {
        return Math.Min(Profile(g, n).MaxDifficulty, g.Context.MaxNodeDifficulty);
    }

    private static TerrainRoleProfile Profile(RoomTerrainGraph g, TerrainGraphNode n)
    {
        return TerrainRoleProfile.Find(g.Context.RoleProfiles, n.Role);
    }

    private static int PreferredMin(RoomTerrainGraph g, TerrainGraphNode n)
    {
        return Math.Min(Profile(g, n).PreferredMinDifficulty, NodeMax(g, n));
    }

    private static int ResolveBudget(RoomTerrainGraph g)
    {
        if (g.Context.DifficultyBudget >= 0) return g.Context.DifficultyBudget;
        long count = 0, minimum = 0;
        foreach (var n in g.Nodes)
        {
            if (n.Role != TerrainNodeRole.Door && n.Role != TerrainNodeRole.Start) count++;
            minimum += PreferredMin(g, n) - 1;
        }
        return (int)Math.Min(int.MaxValue, Math.Max(minimum, count * (g.TargetDifficulty - 1)));
    }

    private static void AssignDifficultyBudget(RoomTerrainGraph g)
    {
        // Lv.1 costs zero, each level increment costs one. Priorities for
        // each node strictly decrease with level, preserving prerequisites.
        g.DifficultyBudget = ResolveBudget(g);
        var increments = new List<DifficultyIncrement>();
        foreach (var n in g.Nodes)
        {
            n.Difficulty = 1;
            var random = new SeededRandom(SeedUtility.Derive(n.AttributeSeed, SeedDomain.NodeDifficulty));
            var priority = new SeededRandom(SeedUtility.Derive(n.AttributeSeed, SeedDomain.DifficultyBudget));
            var profile = Profile(g, n);
            int preferred = Math.Max(PreferredMin(g, n), Math.Min(NodeMax(g, n),
                g.TargetDifficulty + profile.DifficultyBias + random.Next(-1, 2)));
            int jitter = priority.Next(100);
            for (int level = 2; level <= NodeMax(g, n); level++)
                increments.Add(new DifficultyIncrement
                {
                    NodeId = n.Id, Level = level,
                    Score = (level <= PreferredMin(g, n) ? 10000 : 0) +
                        (preferred - level) * 100 + jitter
                });
        }
        increments.Sort((a, b) =>
        {
            int cmp = b.Score.CompareTo(a.Score);
            if (cmp != 0) return cmp;
            cmp = a.NodeId.CompareTo(b.NodeId);
            return cmp != 0 ? cmp : a.Level.CompareTo(b.Level);
        });
        g.DifficultySpent = Math.Min(g.DifficultyBudget, increments.Count);
        for (int i = 0; i < g.DifficultySpent; i++)
        {
            var item = increments[i];
            g.Nodes[item.NodeId].Difficulty = item.Level;
        }
        g.PreferredDifficultyShortfall = 0;
        foreach (var n in g.Nodes)
            g.PreferredDifficultyShortfall += Math.Max(0, PreferredMin(g, n) - n.Difficulty);
        int[][] weights = {
            new[] {45, 25, 15, 10, 5}, new[] {32, 26, 20, 14, 8},
            new[] {20, 22, 23, 20, 15}, new[] {12, 18, 25, 24, 21},
            new[] {8, 12, 25, 28, 27}
        };
        foreach (var n in g.Nodes)
        {
            n.TerrainType = PlannedTerrainType.Flat;
            if (n.Role == TerrainNodeRole.Door || n.Role == TerrainNodeRole.Start ||
                g.Context.MaxNodeDifficulty == 1) continue;
            var profile = Profile(g, n);
            var random = new SeededRandom(SeedUtility.Derive(n.AttributeSeed, SeedDomain.NodeTerrainType));
            int[] choices = new int[5];
            int total = 0;
            for (int i = 0; i < 5; i++)
            {
                choices[i] = profile.TerrainWeights[i] *
                    (profile.UseDifficultyWeights ? weights[n.Difficulty - 1][i] : 1);
                total += choices[i];
            }
            int roll = random.Next(total);
            for (int i = 0; i < 5; i++)
            {
                roll -= choices[i];
                if (roll < 0) { n.TerrainType = (PlannedTerrainType)i; break; }
            }
        }
    }

    private static RoomTerrainGraph Checked(RoomTerrainGraph g, int doors)
    {
        AssignDifficultyBudget(g);
        if (!Validate(g, doors, out string reason))
            throw new InvalidOperationException("Invalid logical terrain graph: " + reason);
        return g;
    }

    public static bool Validate(RoomTerrainGraph g, int expectedDoors, out string reason)
    {
        reason = null;
        if (g == null || expectedDoors < 0 || g.Nodes.Count == 0 ||
            !Supports(g.Topology, expectedDoors) || g.EntryNodeId < 0 ||
            g.EntryNodeId >= g.Nodes.Count)
        { reason = "invalid graph header"; return false; }
        if (g.Context == null || g.Context.GenerationVersion != GenerationVersion ||
            g.Context.StageNumber < 1 || g.Context.DifficultyBudget < -1 ||
            g.Context.MaxNodeDifficulty < 1 || g.Context.MaxNodeDifficulty > 5 ||
            g.Context.DoorCount != expectedDoors || g.Context.ResolveRoomSeed() != g.Seed ||
            g.Context.TargetDifficulty != g.TargetDifficulty ||
            (!g.Context.AutoChooseTopology && g.Context.Topology != g.Topology) ||
            g.TopologySeed != SeedUtility.Derive(g.Seed, SeedDomain.Topology) ||
            g.GraphStructureSeed != SeedUtility.Derive(g.Seed, SeedDomain.GraphStructure) ||
            g.LayoutSeed != SeedUtility.Derive(g.Seed, SeedDomain.Layout) ||
            g.TerrainSeed != SeedUtility.Derive(g.Seed, SeedDomain.Terrain) ||
            g.RouteSeed != SeedUtility.Derive(g.Seed, SeedDomain.Route) ||
            g.EncounterSeed != SeedUtility.Derive(g.Seed, SeedDomain.Encounter) ||
            g.RewardSeed != SeedUtility.Derive(g.Seed, SeedDomain.Reward))
        { reason = "invalid generation context or seed"; return false; }
        if (!TerrainRoleProfile.Valid(g.Context.RoleProfiles))
        { reason = "invalid role profiles"; return false; }
        long spent = 0, capacity = 0, minimum = 0, shortfall = 0;
        var doorIds = new HashSet<int>();
        var adjacency = new List<int>[g.Nodes.Count];
        for (int i = 0; i < g.Nodes.Count; i++)
        {
            var n = g.Nodes[i];
            if (n == null || n.Id != i || n.Difficulty < 1 || n.Difficulty > 5 ||
                !Enum.IsDefined(typeof(TerrainNodeRole), n.Role) ||
                !Enum.IsDefined(typeof(PlannedTerrainType), n.TerrainType))
            { reason = "invalid node"; return false; }
            if (n.TerrainSeed != SeedUtility.Derive(g.TerrainSeed, n.Id) ||
                n.AttributeSeed != SeedUtility.Derive(
                    SeedUtility.Derive(g.Seed, SeedDomain.NodeAttributes), n.Id))
            { reason = "invalid node seed"; return false; }
            if (n.Difficulty > NodeMax(g, n))
            { reason = "node exceeds difficulty cap"; return false; }
            if (g.Context.MaxNodeDifficulty == 1 ?
                n.TerrainType != PlannedTerrainType.Flat :
                Profile(g, n).TerrainWeights[(int)n.TerrainType] <= 0)
            { reason = "terrain type forbidden by role"; return false; }
            minimum += PreferredMin(g, n) - 1;
            shortfall += Math.Max(0, PreferredMin(g, n) - n.Difficulty);
            spent += n.Difficulty - 1;
            capacity += NodeMax(g, n) - 1;
            adjacency[i] = new List<int>();
            if (n.Role == TerrainNodeRole.Door)
            {
                if (n.DoorIndex < 0 || n.DoorIndex >= expectedDoors ||
                    !doorIds.Add(n.DoorIndex) || n.TerrainType != PlannedTerrainType.Flat ||
                    n.Difficulty != 1)
                { reason = "invalid door"; return false; }
            }
            else if (n.DoorIndex != -1)
            { reason = "non-door owns door index"; return false; }
        }
        if (g.DifficultyBudget != ResolveBudget(g) || g.DifficultySpent != spent ||
            spent != Math.Min((long)g.DifficultyBudget, capacity) ||
            g.PreferredDifficultyShortfall != shortfall ||
            shortfall != Math.Max(0L, minimum - g.DifficultyBudget))
        { reason = "difficulty budget mismatch"; return false; }
        if (doorIds.Count != expectedDoors)
        { reason = "missing door"; return false; }
        foreach (var e in g.Edges)
        {
            if (e == null || e.A < 0 || e.B < 0 || e.A >= g.Nodes.Count ||
                e.B >= g.Nodes.Count || e.A == e.B || adjacency[e.A].Contains(e.B))
            { reason = "invalid or duplicate edge"; return false; }
            if (e.RouteSeed != SeedUtility.Edge(g.Seed, e.A, e.B))
            { reason = "invalid edge seed"; return false; }
            adjacency[e.A].Add(e.B);
            adjacency[e.B].Add(e.A);
        }
        var visited = new HashSet<int> { g.EntryNodeId };
        var queue = new Queue<int>();
        queue.Enqueue(g.EntryNodeId);
        while (queue.Count > 0)
            foreach (int next in adjacency[queue.Dequeue()])
                if (visited.Add(next)) queue.Enqueue(next);
        if (visited.Count != g.Nodes.Count)
        { reason = "disconnected terrain"; return false; }
        int cycles = g.Edges.Count - g.Nodes.Count + 1;
        int wanted = g.Topology == RoomTopologyType.Ring ? 1 :
            g.Topology == RoomTopologyType.ChordedRing ? 2 : 0;
        if (cycles != wanted)
        { reason = "wrong independent cycle count"; return false; }
        if (g.Topology == RoomTopologyType.Convergence || g.Topology == RoomTopologyType.Branching)
        {
            var role = g.Topology == RoomTopologyType.Convergence ? TerrainNodeRole.Hub : TerrainNodeRole.Branch;
            if (g.CenterNodeId < 0 || g.CenterNodeId >= g.Nodes.Count ||
                g.Nodes[g.CenterNodeId].Role != role ||
                adjacency[g.CenterNodeId].Count != expectedDoors)
            { reason = "invalid hub or branch"; return false; }
        }
        var routeEdges = new HashSet<long>();
        foreach (var route in g.Routes)
        {
            if (route == null || route.NodeIds.Count < 2)
            { reason = "empty route"; return false; }
            var seen = new HashSet<int>();
            for (int i = 0; i < route.NodeIds.Count; i++)
            {
                int id = route.NodeIds[i];
                if (id < 0 || id >= g.Nodes.Count || !seen.Add(id))
                { reason = "invalid route node"; return false; }
                if (i == 0) continue;
                int prior = route.NodeIds[i - 1];
                if (!adjacency[prior].Contains(id) ||
                    !routeEdges.Add((long)Math.Min(prior, id) * g.Nodes.Count + Math.Max(prior, id)))
                { reason = "route edge missing or reused"; return false; }
            }
        }
        if (routeEdges.Count != g.Edges.Count)
        { reason = "unrecorded edge"; return false; }
        return true;
    }
}

using System;
using System.Collections.Generic;
using UnityEngine;

// The graph stays logical. Layout hints guide a bounded, deterministic
// constraint search; the caller validates the actual player collision arcs.
public static class RoomGraphPlatformPlacer
{
    private struct Candidate { public Vector2Int Position; public double Key; }

    public static Vector2[] LayoutHints(RoomTerrainGraph g, float step, int attempt)
    {
        var hints = new Vector2[g.Nodes.Count];
        int count = g.Context.DoorCount;
        if (count == 0) return hints;
        var rng = new SeededRandom(SeedUtility.Attempt(g.LayoutSeed, attempt));
        float rotation = (float)(rng.NextDouble() * Math.PI * 2);
        float radius = step * Mathf.Max(1.5f, (g.Context.MinInterior + g.Context.MaxInterior + 2) * .5f);
        if (g.Topology == RoomTopologyType.Ring || g.Topology == RoomTopologyType.ChordedRing)
            radius = Mathf.Max(radius, count * step / Mathf.PI);
        var set = new bool[hints.Length];
        if (g.CenterNodeId >= 0) set[g.CenterNodeId] = true;
        int trunk = -1;
        foreach (var route in g.Routes)
            if (route.Kind == TerrainRouteKind.Trunk) trunk = route.NodeIds[0];
        int ordinal = 0;
        for (int i = 0; i < count; i++)
        {
            if (set[i]) continue;
            float angle;
            if (g.Topology == RoomTopologyType.Branching)
                angle = i == trunk ? rotation + Mathf.PI :
                    rotation + (ordinal++ / (float)Mathf.Max(1, count - 2) - .5f) * 1.9f;
            else
            {
                int distributed = count - (g.CenterNodeId >= 0 && g.CenterNodeId < count ? 1 : 0);
                angle = rotation + ordinal++ * Mathf.PI * 2 / Mathf.Max(1, distributed);
            }
            float r = radius * (.88f + .24f * (float)rng.NextDouble());
            hints[i] = new Vector2(Mathf.Cos(angle) * r, Mathf.Sin(angle) * r * .65f);
            set[i] = true;
        }
        if (g.Topology == RoomTopologyType.Separate && g.CenterNodeId < 0 && count > 1)
        {
            Vector2 axis = new Vector2(Mathf.Cos(rotation), Mathf.Sin(rotation) * .5f);
            for (int i = 0; i < count; i++)
                hints[i] = axis * (i * step * 2) + new Vector2(0, (i % 2 == 0 ? -1 : 1) * step * .4f);
        }
        if (count == 1 && g.EntryNodeId != 0)
        {
            hints[g.EntryNodeId] = hints[0] - new Vector2(radius, step);
            set[g.EntryNodeId] = true;
        }
        foreach (var route in g.Routes)
        {
            int first = route.NodeIds[0], last = route.NodeIds[route.NodeIds.Count - 1];
            for (int i = 1; i < route.NodeIds.Count - 1; i++)
            {
                int id = route.NodeIds[i];
                if (set[id]) continue;
                float t = i / (float)(route.NodeIds.Count - 1);
                Vector2 p = Vector2.Lerp(hints[first], hints[last], t);
                if (route.Kind == TerrainRouteKind.Ring && count == 2)
                {
                    Vector2 d = hints[last] - hints[first];
                    p += new Vector2(-d.y, d.x).normalized * step * 1.5f * Mathf.Sin(t * Mathf.PI);
                }
                else p.y += ((float)rng.NextDouble() - .5f) * step * .35f;
                hints[id] = p; set[id] = true;
            }
        }
        return hints;
    }

    public static bool TryPlace(RoomTerrainGraph graph, RoomMaker.Platform[] shapes,
        Vector2[] hints, int rootX, int floorY, int doorSpacing, int safeRise,
        float bodySpan, Func<float, float> safeReach, int attempt, int maxChecks,
        Func<int, RoomMaker.Platform, List<RoomMaker.Platform>, bool> accept,
        Action<RoomMaker.Platform> undo, out int checks)
    {
        var placed = new RoomMaker.Platform[shapes.Length];
        var links = new List<int>[shapes.Length];
        for (int i = 0; i < links.Length; i++) links[i] = new List<int>();
        foreach (var e in graph.Edges) { links[e.A].Add(e.B); links[e.B].Add(e.A); }
        int root = graph.EntryNodeId;
        // Pick the lowest planned door, or the explicit start if lower.
        for (int i = 0; i < graph.Context.DoorCount; i++)
            if (hints[i].y < hints[root].y) root = i;
        var p = shapes[root];
        p.position = new Vector2Int(rootX, floorY);
        p.thickness = 1; // start/door is flat and rests on room floor
        var search = new Search
        {
            Graph = graph, Shapes = shapes, Hints = hints,
            Origin = (Vector2)p.position - hints[root], Placed = placed, Links = links,
            DoorSpacing = doorSpacing, SafeRise = safeRise, BodySpan = bodySpan,
            SafeReach = safeReach, Attempt = attempt, MaxChecks = maxChecks,
            Accept = accept, Undo = undo
        };
        if (!accept(root, p, new List<RoomMaker.Platform>())) { checks = 0; return false; }
        placed[root] = p;
        bool ok = search.Grow(1);
        if (!ok) undo(p);
        checks = search.Checks;
        return ok;
    }

    private sealed class Search
    {
        public RoomTerrainGraph Graph;
        public RoomMaker.Platform[] Shapes, Placed;
        public Vector2[] Hints;
        public Vector2 Origin;
        public List<int>[] Links;
        public int DoorSpacing, SafeRise, Attempt, MaxChecks, Checks;
        public float BodySpan;
        public Func<float, float> SafeReach;
        public Func<int, RoomMaker.Platform, List<RoomMaker.Platform>, bool> Accept;
        public Action<RoomMaker.Platform> Undo;

        public bool Grow(int count)
        {
            if (count == Placed.Length) return true;
            if (Checks >= MaxChecks) return false;
            int id = -1, best = 0;
            for (int i = 0; i < Placed.Length; i++)
            {
                if (Placed[i] != null) continue;
                int n = 0;
                foreach (int other in Links[i]) if (Placed[other] != null) n++;
                if (n > best) { id = i; best = n; }
            }
            if (id < 0) return false;
            var neighbours = new List<RoomMaker.Platform>();
            foreach (int other in Links[id])
                if (Placed[other] != null) neighbours.Add(Placed[other]);
            var shape = Shapes[id];
            foreach (var c in Candidates(id, shape, neighbours))
            {
                if (Checks++ >= MaxChecks) return false;
                shape.position = c.Position;
                if (shape.type == RoomMaker.Platform.PlatformType.Door)
                {
                    bool tooClose = false;
                    foreach (var p in Placed)
                        if (p != null && p.type == RoomMaker.Platform.PlatformType.Door &&
                            Vector2Int.Distance(p.position, shape.position) < DoorSpacing)
                        { tooClose = true; break; }
                    if (tooClose) continue;
                }
                if (!Accept(id, shape, neighbours)) continue;
                Placed[id] = shape;
                if (Grow(count + 1)) return true;
                Placed[id] = null;
                Undo(shape);
            }
            return false;
        }

        private List<Candidate> Candidates(int id, RoomMaker.Platform shape, List<RoomMaker.Platform> neighbours)
        {
            int key = SeedUtility.Derive(Graph.Nodes[id].TerrainSeed, SeedDomain.Route);
            foreach (var p in neighbours)
            {
                key = SeedUtility.Derive(key, p.position.x);
                key = SeedUtility.Derive(key, p.position.y);
            }
            var rng = new SeededRandom(SeedUtility.Attempt(key, Attempt));
            var source = neighbours[0];
            var aSurfaces = RoomTerrainGeometry.Surfaces(source);
            shape.position = Vector2Int.zero;
            var bSurfaces = RoomTerrainGeometry.Surfaces(shape);
            var seen = new HashSet<Vector2Int>();
            var result = new List<Candidate>();
            Vector2 goal = Origin + Hints[id];
            for (int k = 0; k < 144; k++)
            {
                var a = aSurfaces[rng.Next(aSurfaces.Count)];
                var b = bSurfaces[rng.Next(bSurfaces.Count)];
                int rise = rng.Next(-SafeRise, SafeRise + 1);
                if (k % 4 == 0)
                    rise = Mathf.Clamp(Mathf.RoundToInt(goal.y + b.TopY - a.TopY), -SafeRise, SafeRise);
                float reach = Mathf.Min(SafeReach(rise), SafeReach(-rise));
                int maxGap = Mathf.FloorToInt(reach - BodySpan);
                if (maxGap < 1) continue;
                int gap = k % 5 == 0 ? 1 : rng.Next(1, maxGap + 1);
                bool right = k % 3 == 0 ? goal.x >= source.position.x : rng.Next(2) == 0;
                int x = right ? a.MaxX + gap - b.MinX : a.MinX - gap - b.MaxX;
                if (k % 6 == 0)
                    x = Mathf.RoundToInt((a.MinX + a.MaxX - b.MinX - b.MaxX) * .5f);
                if (k % 12 == 1) x = Mathf.RoundToInt(goal.x);
                var pos = new Vector2Int(x, a.TopY + rise - b.TopY);
                if (!seen.Add(pos)) continue;
                float d = Vector2.Distance(pos, goal);
                float other = 0;
                foreach (var p in neighbours) other += Vector2.Distance(pos, p.position);
                float noise = Noise(Graph.LayoutSeed, pos);
                double weight = (.4 + .6 * noise) / (1 + d * .07 + other * .025);
                result.Add(new Candidate { Position = pos,
                    Key = -Math.Log(Math.Max(1e-12, rng.NextDouble())) / weight });
            }
            result.Sort((a,b) =>
            {
                int c = a.Key.CompareTo(b.Key);
                if (c != 0) return c;
                c = a.Position.x.CompareTo(b.Position.x);
                return c != 0 ? c : a.Position.y.CompareTo(b.Position.y);
            });
            if (result.Count > 48) result.RemoveRange(48, result.Count - 48);
            return result;
        }

        private static float Noise(int seed, Vector2Int p)
        {
            const float scale = 24f;
            int x = Mathf.FloorToInt(p.x / scale), y = Mathf.FloorToInt(p.y / scale);
            float u = p.x / scale - x, v = p.y / scale - y;
            u = u*u*(3-2*u); v = v*v*(3-2*v);
            return Mathf.Lerp(Mathf.Lerp(Value(seed,x,y),Value(seed,x+1,y),u),
                Mathf.Lerp(Value(seed,x,y+1),Value(seed,x+1,y+1),u),v);
        }

        private static float Value(int seed, int x, int y)
        {
            return (float)new SeededRandom(SeedUtility.Derive(SeedUtility.Derive(seed,x),y)).NextDouble();
        }
    }
}

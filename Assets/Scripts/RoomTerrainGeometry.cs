using System.Collections.Generic;
using UnityEngine;

// Geometry is generated in local tile coordinates, then translated by the placer.
public static class RoomTerrainGeometry
{
    public struct Surface
    {
        public int MinX, MaxX, TopY;
        public int Width => MaxX - MinX;
        public Surface(int min, int max, int top) { MinX = min; MaxX = max; TopY = top; }
    }

    public static int TopAt(RoomMaker.Platform p, int x)
    {
        int i = x - p.Bounds.xMin;
        return p.position.y + (p.surfaceOffsets != null &&
            p.surfaceOffsets.Length == p.width && i >= 0 && i < p.width ? p.surfaceOffsets[i] : 0);
    }

    // Saved local column profiles are the shared collision/render source.
    public static bool HasProfileTile(RoomMaker.Platform p, int x, int y)
    {
        RectInt b = p.Bounds;
        if (x < b.xMin || x >= b.xMax || y < b.yMin || y >= b.yMax) return false;
        int top = TopAt(p, x), i = x - b.xMin;
        int trim = p.bottomTrim != null && p.bottomTrim.Length == p.width ?
            Mathf.Clamp(p.bottomTrim[i], 0, Mathf.Max(0, top - b.yMin)) : 0;
        return y <= top && y >= b.yMin + trim;
    }

    public static float ValueNoise(int seed, float x)
    {
        int a = Mathf.FloorToInt(x);
        float t = x - a;
        t = t*t*(3f-2f*t);
        float l = (float)new SeededRandom(SeedUtility.Derive(seed,a)).NextDouble();
        float r = (float)new SeededRandom(SeedUtility.Derive(seed,a+1)).NextDouble();
        return Mathf.Lerp(l,r,t);
    }

    // Remove tiles only from the underside. Every column keeps its top
    // layers and a common horizontal solid row; no detached fragments.
    // Bounds and offsets are already fixed before collision validation.
    public static void CarveUnderside(RoomMaker.Platform p, int seed,
        float strength, float scale, int topLayers)
    {
        if (p.type == RoomMaker.Platform.PlatformType.Door || p.thickness <= 1) return;
        if (p.surfaceOffsets == null || p.surfaceOffsets.Length != p.width)
            p.surfaceOffsets = new int[p.width];
        int bottom = 1-p.thickness, lowest = 0;
        foreach (int h in p.surfaceOffsets) lowest = Mathf.Min(lowest,h);
        p.bottomTrim = new int[p.width];
        float s = Mathf.Clamp01(strength);
        scale = Mathf.Max(.01f,scale);
        topLayers = Mathf.Clamp(topLayers,1,3);
        for (int i=0;i<p.width;i++)
        {
            int cap = Mathf.Max(0,Mathf.Min(lowest-bottom,
                p.surfaceOffsets[i]-bottom+1-topLayers));
            float u = p.width<=1 ? .5f : i/(float)(p.width-1);
            float edge = Mathf.Abs(2f*u-1f);
            float n = .6f*ValueNoise(seed,i*scale*.5f) +
                .4f*ValueNoise(SeedUtility.Derive(seed,1),i*scale);
            float depth = .10f+.50f*edge*edge+.40f*n;
            p.bottomTrim[i] = Mathf.Clamp(Mathf.RoundToInt(cap*s*depth),0,cap);
        }
    }

    public static List<Surface> Surfaces(RoomMaker.Platform p)
    {
        var result = new List<Surface>();
        int start = p.Bounds.xMin, y = TopAt(p, start);
        for (int x = start + 1; x < p.Bounds.xMax; x++)
        {
            int next = TopAt(p, x);
            if (next == y) continue;
            result.Add(new Surface(start, x, y)); start = x; y = next;
        }
        result.Add(new Surface(start, p.Bounds.xMax, y));
        return result;
    }

    // Existing formation controller assumes one flat surface. Reserve a
    // contiguous high plateau and use it for encounter slots.
    public static Surface EncounterSurface(RoomMaker.Platform p)
    {
        var surfaces = Surfaces(p);
        Surface best = surfaces[0];
        foreach (var s in surfaces)
            if (s.TopY > best.TopY || (s.TopY == best.TopY && s.Width > best.Width)) best = s;
        return best;
    }

    public static RoomMaker.Platform Generate(TerrainGraphNode n, int attempt, int minWidth,
        int maxWidth, int doorWidth, int startWidth, int landingWidth, int safeRise, int encounterWidth,
        float carveStrength = .7f, float carveScale = .37f, int solidTopLayers = 2)
    {
        var rng = new SeededRandom(SeedUtility.Attempt(n.TerrainSeed, attempt));
        int unit = Mathf.Max(3, landingWidth);
        int baseWidth = rng.Next(Mathf.Max(unit, minWidth), Mathf.Max(Mathf.Max(unit, minWidth), maxWidth) + 1);
        int relief = Mathf.Max(1, Mathf.Min(safeRise, 1 + (n.Difficulty - 1) / 2));
        // Retry preserves the type, but permits shallower variants.
        if (attempt > 0) relief = Mathf.Max(1, relief - 1);
        int[] h;
        switch (n.TerrainType)
        {
            case PlannedTerrainType.Hill: h = new[] {0, relief, 0}; break;
            case PlannedTerrainType.Valley: h = new[] {relief, 0, relief}; break;
            case PlannedTerrainType.Terrace:
                h = new[] {0, relief, relief * 2};
                if (rng.Next(2) == 0) System.Array.Reverse(h);
                break;
            case PlannedTerrainType.Uneven:
                h = new[] {0, relief, 0, relief};
                if (rng.Next(2) == 0) System.Array.Reverse(h);
                break;
            default: h = new[] {0}; break;
        }
        int peak = 0;
        foreach (int y in h) peak = Mathf.Max(peak, y);
        int[] widths = new int[h.Length];
        int width = 0;
        bool reserved = false;
        for (int i = 0; i < h.Length; i++)
        {
            widths[i] = Mathf.Max(unit, baseWidth / h.Length) + rng.Next(0, 3);
            if (!reserved && h[i] == peak)
            {
                widths[i] = Mathf.Max(widths[i], encounterWidth);
                if (n.Role == TerrainNodeRole.Hub) widths[i] = Mathf.Max(widths[i], 18);
                reserved = true;
            }
            width += widths[i];
        }
        if (n.Role == TerrainNodeRole.Door) width = Mathf.Max(doorWidth, unit);
        if (n.Role == TerrainNodeRole.Start) width = Mathf.Max(startWidth, unit);
        if (h.Length == 1) widths[0] = width;
        int undersideSeed = SeedUtility.Derive(n.TerrainSeed, SeedDomain.Underside);
        var undersideRandom = new SeededRandom(SeedUtility.Attempt(undersideSeed, attempt));
        bool natural = n.Role != TerrainNodeRole.Start && n.Role != TerrainNodeRole.Door;
        // A modest deeper base provides room for carving. The larger bounds
        // are included in the original placement/clearance checks.
        int thickness = peak + (natural && carveStrength > 0f ?
            Mathf.Max(3, undersideRandom.Next(4,7)-attempt) : 2);
        var p = new RoomMaker.Platform(Vector2Int.zero, width,
            n.Role == TerrainNodeRole.Door ? RoomMaker.Platform.PlatformType.Door :
            RoomMaker.Platform.PlatformType.Normal, thickness, RoomMaker.PlatformShape.Solid, n.TerrainSeed);
        p.graphNodeId = n.Id;
        p.surfaceOffsets = new int[width];
        int col = 0;
        for (int i = 0; i < h.Length; i++)
            for (int k = 0; k < widths[i]; k++) p.surfaceOffsets[col++] = h[i] - peak;
        if (natural && carveStrength > 0f)
            CarveUnderside(p, SeedUtility.Attempt(undersideSeed,attempt),
                carveStrength,carveScale,solidTopLayers);
        return p;
    }
}

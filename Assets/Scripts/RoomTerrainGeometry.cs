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
        int maxWidth, int doorWidth, int startWidth, int landingWidth, int safeRise, int encounterWidth)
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
        var p = new RoomMaker.Platform(Vector2Int.zero, width,
            n.Role == TerrainNodeRole.Door ? RoomMaker.Platform.PlatformType.Door :
            RoomMaker.Platform.PlatformType.Normal, peak + 2, RoomMaker.PlatformShape.Solid, n.TerrainSeed);
        p.graphNodeId = n.Id;
        p.surfaceOffsets = new int[width];
        int col = 0;
        for (int i = 0; i < h.Length; i++)
            for (int k = 0; k < widths[i]; k++) p.surfaceOffsets[col++] = h[i] - peak;
        return p;
    }
}

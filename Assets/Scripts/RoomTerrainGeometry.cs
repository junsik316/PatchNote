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

    // Width requirements in tiles. These are conservative design priors,
    // not a new enemy budget or a change to the current formation AI.
    public static int EnemyLaneWidth(EnemyArchetype type)
    {
        switch(type)
        {
            case EnemyArchetype.Charger: return 16;
            case EnemyArchetype.Skirmisher: return 8;
            case EnemyArchetype.Armored: return 8;
            case EnemyArchetype.Guardian: return 6;
            case EnemyArchetype.Boss: return 20;
            default: return 6;
        }
    }

    public static int EncounterWidth(IList<EnemyArchetype> enemies, int edgePadding, float formationGap)
    {
        if(enemies==null||enemies.Count==0)return 0;
        int lane=0,occupied=0;
        foreach(var type in enemies)
        {
            lane=Mathf.Max(lane,EnemyLaneWidth(type));
            occupied+=type==EnemyArchetype.Armored||type==EnemyArchetype.Guardian?3:2;
        }
        // One shared maneuver lane, bodies, spacing and player room.
        // Do not sum the full maneuver lane once for every enemy.
        int padding=Mathf.Max(1,edgePadding)*2;
        return Mathf.Max(enemies.Count*4+4,
            Mathf.Max(lane+padding,occupied+Mathf.CeilToInt(Mathf.Max(0,formationGap)*Mathf.Max(0,enemies.Count-1))+padding+4));
    }

    // Assign incident connections to contiguous height runs. The center
    // arena keeps its combat width; other runs can serve entry and transit.
    // Directions are not known yet: this is a capacity allocation, not a
    // hard assignment of a graph edge to a world-space landing point.
    public static int[] PlanSurfaceWidths(TerrainGraphNode n,int[] heights,int[] baseline,
        int landingWidth,int encounterWidth,int degree,int entryWidth,int edgeMargin)
    {
        int[] result=(int[])baseline.Clone();
        int unit=Mathf.Max(3,landingWidth);
        int combat=0;
        for(int i=1;i<heights.Length;i++)
            if(heights[i]>heights[combat])combat=i;
        if(n.Role==TerrainNodeRole.Hub)
            encounterWidth=Mathf.Max(encounterWidth,18+3*Mathf.Max(0,n.Difficulty-3));
        result[combat]=Mathf.Max(result[combat],encounterWidth);
        for(int i=0;i<result.Length;i++)result[i]=Mathf.Max(result[i],unit);
        // Ordinary degree-two nodes need only the usual two landing ends.
        // A junction has additional access demand. Spread it over runs
        // rather than adding the full demand to each plateau.
        if(degree>=3)
        {
            int[] ports=new int[result.Length];
            for(int k=0;k<degree;k++)
            {
                int i=degree==1?combat:Mathf.RoundToInt(k*(result.Length-1f)/(degree-1));
                ports[i]++;
            }
            int per=Mathf.Max(unit,entryWidth);
            int margin=Mathf.Max(0,edgeMargin);
            for(int i=0;i<result.Length;i++)
                if(ports[i]>0)
                    result[i]=Mathf.Max(result[i],ports[i]*per+margin);
            // A shared arena can double as landing space. Require at least
            // the total connection capacity without double counting it.
            int target=degree*per+margin;
            int sum=0;foreach(int w in result)sum+=w;
            int missing=Mathf.Max(0,target-sum);
            result[combat]+=missing;
        }
        return result;
    }

    public static RoomMaker.Platform Generate(TerrainGraphNode n, int attempt, int minWidth,
        int maxWidth, int doorWidth, int startWidth, int landingWidth, int safeRise, int encounterWidth,
        float carveStrength = .7f, float carveScale = .37f, int solidTopLayers = 2,
        int degree = 0, int connectionEntryWidth = 6, int connectionEdgeMargin = 6)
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
        int[] baseline = new int[h.Length];
        for(int k=0;k<h.Length;k++)
            baseline[k]=Mathf.Max(unit,baseWidth/h.Length)+rng.Next(0,3);
        if(n.Role==TerrainNodeRole.Door||n.Role==TerrainNodeRole.Start)
            baseline[0]=Mathf.Max(unit,n.Role==TerrainNodeRole.Door?doorWidth:startWidth);
        int[] widths=PlanSurfaceWidths(n,h,baseline,unit,encounterWidth,degree,
            connectionEntryWidth,connectionEdgeMargin);
        int width=0;foreach(int w in widths)width+=w;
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

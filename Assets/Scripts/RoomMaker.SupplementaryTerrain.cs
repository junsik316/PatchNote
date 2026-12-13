using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Tilemaps;

// Optional spatial content. The validated graph remains the permanent skeleton.
public partial class RoomMaker
{
    [Header("Graph supplementary terrain")]
    public bool UseGraphSupplementaryTerrain = true;
    [Range(0,8)] public int GraphStructureLimit = 3;
    [Range(0,40)] public int GraphSupplementaryLimit = 12;
    [Min(60)] public int GraphAreaPerStructure = 480;
    [Range(0f,1f)] public float GraphFieldNoiseWeight = .30f;
    [Min(1)] public int GraphStructurePadding = 2;
    [Range(0,3)] public int GraphPreferredLoops = 2;
    public bool GraphSliceSupplementary = true;
    [Range(4,32)] public int GraphSliceCellSize = 12;
    public TileBase GraphStructuralTile;
    public TileBase GraphDestructibleTile;

    // Coarse spatial broad phase: complete platform/occupied bounds are
    // registered in every touched cell, not just their centres.
    // Stable insertion IDs keep the reference traversal order.
    private sealed class SupplementarySlices
    {
        public sealed class Entry
        {
            public RectInt Bounds;
            public Platform Platform;
            public bool Reachable;
        }
        private readonly int size;
        private readonly Dictionary<Vector2Int,List<int>> cells=new Dictionary<Vector2Int,List<int>>();
        private readonly List<Entry> entries=new List<Entry>();
        private readonly HashSet<int> seen=new HashSet<int>();
        private readonly List<int> ids=new List<int>();
        private readonly List<Entry> results=new List<Entry>();
        private readonly RoomGraphPlatformPlacer.Report report;
        public readonly Dictionary<Platform,List<RoomTerrainGeometry.Surface>> Surfaces=
            new Dictionary<Platform,List<RoomTerrainGeometry.Surface>>();
        public readonly Dictionary<Platform,int> Order=new Dictionary<Platform,int>();

        public SupplementarySlices(int size,RoomGraphPlatformPlacer.Report report)
        {this.size=Mathf.Max(1,size);this.report=report;}
        private int Cell(int n)
        {
            int q=n/size;
            return n<0&&n%size!=0?q-1:q;
        }
        public void Add(RectInt bounds,Platform p,bool reachable)
        {
            int id=entries.Count;
            entries.Add(new Entry{Bounds=bounds,Platform=p,Reachable=reachable});
            if(p!=null)
            {
                Order.Add(p,id);
                Surfaces.Add(p,RoomTerrainGeometry.Surfaces(p));
            }
            if(bounds.width<=0||bounds.height<=0)return;
            for(int y=Cell(bounds.yMin);y<=Cell(bounds.yMax-1);y++)
            for(int x=Cell(bounds.xMin);x<=Cell(bounds.xMax-1);x++)
            {
                var key=new Vector2Int(x,y);
                if(!cells.TryGetValue(key,out var bucket))
                    cells.Add(key,bucket=new List<int>());
                bucket.Add(id);
            }
        }

        // Returned buffer is valid until the next Query. No nested queries.
        public List<Entry> Query(RectInt bounds)
        {
            seen.Clear();ids.Clear();results.Clear();
            if(bounds.width>0&&bounds.height>0)
            {
                for(int y=Cell(bounds.yMin);y<=Cell(bounds.yMax-1);y++)
                for(int x=Cell(bounds.xMin);x<=Cell(bounds.xMax-1);x++)
                    if(cells.TryGetValue(new Vector2Int(x,y),out var bucket))
                        foreach(int id in bucket)
                            if(seen.Add(id)&&entries[id].Bounds.Overlaps(bounds))ids.Add(id);
                ids.Sort();
                foreach(int id in ids)results.Add(entries[id]);
            }
            report.SliceQueries++;
            report.SliceFullEntries+=entries.Count;
            report.SliceReturnedEntries+=results.Count;
            return results;
        }
    }
    private SupplementarySlices graphSlices;

    private RectInt SupplementaryOccupied(Platform p)
    {
        RectInt b=p.Bounds;
        b.yMax+=Mathf.CeilToInt(PlayerHeight+CollisionMargin);
        return b;
    }
    private static RectInt ExpandSlice(RectInt b,int x,int y)
    {
        b.xMin-=x;b.xMax+=x;b.yMin-=y;b.yMax+=y;return b;
    }
    private RectInt ParentSlice(Platform p)
    {
        // SafeHorizontalReach is capped by this designer limit. Every
        // surface lies within its platform bounds; +1 includes boundaries.
        int x=Mathf.CeilToInt((float)Mathf.Max(1,MaxJumpDistance)*movement.maxJumpCount)+1;
        return ExpandSlice(p.Bounds,x,MaximumSafeRise()+1);
    }
    private List<RoomTerrainGeometry.Surface> SupplementarySurfaces(Platform p)
    {
        if(graphSlices!=null&&graphSlices.Surfaces.TryGetValue(p,out var list))return list;
        return RoomTerrainGeometry.Surfaces(p);
    }
    private void AddSupplementaryPlatform(Platform p)
    {
        AddPlatform(p,false);
        if(graphSlices!=null)graphSlices.Add(SupplementaryOccupied(p),p,true);
        IndexPlatform(p,1);
    }

    private sealed class FieldCandidate
    {
        public Platform Base;
        public RectInt Region;
        public double Key;
    }

    private static readonly string[] GraphStructureKinds =
        { "Camp", "Outpost", "Storage", "Mineshaft", "Stronghold", "Treasury" };

    private string PickGraphStructure(SeededRandom rng)
    {
        int[] weights;
        switch (currentNode.type)
        {
            case MapTree.NodeType.hard: weights = new[] {25,30,10,20,15,0}; break;
            case MapTree.NodeType.elite: weights = new[] {5,15,5,10,50,15}; break;
            case MapTree.NodeType.reward: weights = new[] {0,0,40,10,0,50}; break;
            default: weights = new[] {50,20,20,8,2,0}; break;
        }
        int roll=rng.Next(100);
        for(int i=0;i<weights.Length;i++)
        { roll-=weights[i]; if(roll<0) return GraphStructureKinds[i]; }
        return GraphStructureKinds[0];
    }

    private void GenerateGraphSupplementaryTerrain(RoomTerrainGraph graph)
    {
        if(platforms.Count==0 || currentNode==mapTree.GetStartNode()) return;
        // Coordinates have already been compacted. Never reuse the
        // mandatory-route index across the floor/compaction translation.
        try
        {
            if(GraphOptimizeCollision&&GraphSliceSupplementary)
            {
                graphSlices=new SupplementarySlices(Mathf.Clamp(GraphSliceCellSize,4,32),currentGraphReport);
                graphCollision=new GraphCollisionState();
                var reachable=new HashSet<Platform>(reachablePlatforms);
                foreach(var p in platforms)
                {
                    graphSlices.Add(SupplementaryOccupied(p),p,reachable.Contains(p));
                    IndexPlatform(p,1);
                }
                foreach(var b in reservedStructures)graphSlices.Add(b,null,false);
            }
            GenerateGraphSupplementaryTerrainCore(graph);
        }
        finally {graphSlices=null;graphCollision=null;}
    }

    private void GenerateGraphSupplementaryTerrainCore(RoomTerrainGraph graph)
    {
        int top=0;
        foreach(var p in platforms) top=Mathf.Max(top,p.Bounds.yMax);
        int head=Mathf.CeilToInt(PlayerHeight+CollisionMargin);
        int ceiling=Mathf.Max(top+MaximumSafeRise()+head+6,
            Mapsize.y-Mathf.Max(4,TopEmptyMargin/2));
        int margin=Mathf.Max(2,PlatformMargin);
        var field=new RectInt(margin,FloorClearanceRow,
            Mathf.Max(0,Mapsize.x-2*margin),Mathf.Max(0,ceiling-FloorClearanceRow));
        if(field.width==0 || field.height==0) return;
        Mapsize.y=Mathf.Max(Mapsize.y,ceiling+TopEmptyMargin+head+4);
        int seed=SeedUtility.Derive(graph.Seed,SeedDomain.SupplementaryField);
        var buildings=new SeededRandom(SeedUtility.Derive(graph.Seed,SeedDomain.Structures));
        var extras=new SeededRandom(SeedUtility.Derive(graph.Seed,SeedDomain.SupplementaryPlatforms));
        int structureBudget=Mathf.Min(Mathf.Clamp(GraphStructureLimit,0,8),
            Mathf.CeilToInt(GraphFreeArea(field)/(float)Mathf.Max(60,GraphAreaPerStructure)));
        int structures=0;
        for(int i=0;i<structureBudget;i++)
        {
            if(buildings.NextDouble()>=Mathf.Clamp01(StructureChance)) continue;
            if(TryGraphStructure(field,seed,buildings,PickGraphStructure(buildings),structures+1))
                structures++;
        }
        int optionalBudget=Mathf.Min(Mathf.Clamp(GraphSupplementaryLimit,0,40),
            Mathf.Min(Mathf.Max(0,DensityPlatformLimit),
                Mathf.CeilToInt(GraphFreeArea(field)/(float)Mathf.Max(60,DensityAreaPerPlatform))));
        optionalBudget=Mathf.CeilToInt(optionalBudget*Mathf.Clamp01(OptionalPlatformDensity));
        int loops=0, misses=0;
        for(int i=0;i<optionalBudget && misses<3;i++)
        {
            if(TryGraphExtra(field,seed,extras,loops<Mathf.Clamp(GraphPreferredLoops,0,3),out bool loop))
            {
                infillCount++; misses=0;
                if(loop) { loops++; extraRouteCount++; }
            }
            else misses++;
        }
        if(LogRoomGeneration) Debug.Log($"[RoomExtras] seed={graph.Seed} structures={structures}/{structureBudget} infill={infillCount}/{optionalBudget} loops={loops}",this);
    }

    private List<RectInt> GraphOccupiedBounds()
    {
        var result=new List<RectInt>();
        foreach(var p in platforms)
        {
            RectInt b=p.Bounds;
            b.yMax+=Mathf.CeilToInt(PlayerHeight+CollisionMargin);
            result.Add(b);
        }
        result.AddRange(reservedStructures);
        return result;
    }

    private int GraphFreeArea(RectInt field)
    {
        const int cell=6;
        int free=0;
        var occupied=graphSlices==null?GraphOccupiedBounds():null;
        for(int y=field.yMin;y<field.yMax;y+=cell)
            for(int x=field.xMin;x<field.xMax;x+=cell)
            {
                var r=new RectInt(x,y,Mathf.Min(cell,field.xMax-x),Mathf.Min(cell,field.yMax-y));
                bool clear=true;
                if(graphSlices!=null)clear=graphSlices.Query(r).Count==0;
                else foreach(var b in occupied) if(r.Overlaps(b)) { clear=false;break; }
                if(clear) free+=r.width*r.height;
            }
        return free;
    }

    private static float GraphRectGap(RectInt a,RectInt b)
    {
        float dx=Mathf.Max(0,Mathf.Max(a.xMin-b.xMax,b.xMin-a.xMax));
        float dy=Mathf.Max(0,Mathf.Max(a.yMin-b.yMax,b.yMin-a.yMax));
        return Mathf.Sqrt(dx*dx+dy*dy);
    }

    private static bool GraphContains(RectInt outer,RectInt inner)
    {
        return inner.xMin>=outer.xMin && inner.xMax<=outer.xMax &&
            inner.yMin>=outer.yMin && inner.yMax<=outer.yMax;
    }

    private float GraphFieldNoise(int seed,Vector2Int p)
    {
        float scale=Mathf.Max(.005f,DistributionNoiseScale);
        float x=p.x*scale,y=p.y*scale;
        int row=Mathf.FloorToInt(y);
        float t=y-row;t=t*t*(3-2*t);
        return Mathf.Lerp(RoomTerrainGeometry.ValueNoise(SeedUtility.Derive(seed,row),x),
            RoomTerrainGeometry.ValueNoise(SeedUtility.Derive(seed,row+1),x),t);
    }

    private bool GraphNaturalParent(Platform p)
    {
        return p.structureGroup==0 && p.generatedBlockKind==GeneratedBlockKind.None;
    }

    private bool GraphReachEnvelope(Platform a,Platform b)
    {
        float span=PlayerWidth+2f*CollisionMargin;
        var targets=SupplementarySurfaces(b);
        foreach(var s in SupplementarySurfaces(a))
            foreach(var t in targets)
            {
                if(s.Width<=span || t.Width<=span) continue;
                int rise=t.TopY-s.TopY;
                if(Mathf.Abs(rise)>MaximumSafeRise()) continue;
                float gap=Mathf.Max(0,Mathf.Max(s.MinX-t.MaxX,t.MinX-s.MaxX));
                if(gap+span<=Mathf.Min(SafeHorizontalReach(rise),SafeHorizontalReach(-rise))) return true;
            }
        return false;
    }

    private float GraphCandidateWeight(Platform p,RectInt region,List<RectInt> occupied,int seed)
    {
        float nearest=float.PositiveInfinity;
        int nearby=0,reach=0;
        if(graphSlices!=null)
        {
            // Beyond this cutoff distance the score is saturated and the
            // density/minimum-distance decisions cannot change.
            int radius=Mathf.Max(18,DensityMinEdgeDistance)+1;
            foreach(var e in graphSlices.Query(ExpandSlice(region,radius,radius)))
            {
                if(region.Overlaps(e.Bounds))return 0;
                float d=GraphRectGap(region,e.Bounds);
                nearest=Mathf.Min(nearest,d);
                if(d<18f)nearby++;
            }
        }
        else foreach(var b in occupied)
        {
            if(region.Overlaps(b)) return 0;
            float d=GraphRectGap(region,b);
            nearest=Mathf.Min(nearest,d);
            if(d<18f) nearby++;
        }
        if(nearest<Mathf.Max(1,DensityMinEdgeDistance)) return 0;
        if(graphSlices!=null)
        {
            foreach(var e in graphSlices.Query(ParentSlice(p)))
                if(e.Reachable&&GraphNaturalParent(e.Platform)&&GraphReachEnvelope(e.Platform,p))
                {
                    reach++;
                    if(reach>=3)break; // existing weight clamps to 3
                }
        }
        else foreach(var a in reachablePlatforms)
            if(GraphNaturalParent(a) && GraphReachEnvelope(a,p)) reach++;
        if(reach==0) return 0;
        float w=Mathf.Clamp01(GraphFieldNoiseWeight);
        return (.20f+.45f*Mathf.Min(nearest,18f)/18f+.35f/(1f+nearby)) *
            (.45f+.55f*Mathf.Min(reach,3)/3f) *
            (1f-w+w*(.2f+.8f*GraphFieldNoise(seed,p.position)));
    }

    private List<FieldCandidate> GraphFieldCandidates(RectInt field,int seed,SeededRandom rng,
        int minWidth,int maxWidth,int height,bool structure)
    {
        var result=new List<FieldCandidate>();
        var occupied=graphSlices==null?GraphOccupiedBounds():null;
        var parents=reachablePlatforms.FindAll(GraphNaturalParent);
        if(parents.Count==0) return result;
        int padding=structure?Mathf.Max(1,GraphStructurePadding):0;
        int head=Mathf.CeilToInt(PlayerHeight+CollisionMargin);
        int landing=Mathf.CeilToInt(PlayerWidth+2f*CollisionMargin)+2;
        minWidth=Mathf.Max(landing,minWidth);maxWidth=Mathf.Max(minWidth,maxWidth);
        for(int i=0;i<Mathf.Clamp(CandidateTries*4,80,320);i++)
        {
            int width=rng.Next(minWidth,maxWidth+1);
            int thickness=rng.Next(3,7);
            int minX=field.xMin+width/2+padding;
            int maxX=field.xMax-(width-width/2)-padding;
            int minY=field.yMin+thickness-1;
            int maxY=field.yMax-height-head-padding-1;
            if(minX>maxX||minY>maxY) continue;
            int x,y;
            if(i%3==0) { x=rng.Next(minX,maxX+1);y=rng.Next(minY,maxY+1); }
            else
            {
                var a=parents[rng.Next(parents.Count)];
                var surfaces=SupplementarySurfaces(a);
                var s=surfaces[rng.Next(surfaces.Count)];
                int rise=rng.Next(-MaximumSafeRise(),MaximumSafeRise()+1);
                int gapMax=Mathf.FloorToInt(Mathf.Min(SafeHorizontalReach(rise),SafeHorizontalReach(-rise))
                    -PlayerWidth-2f*CollisionMargin);
                if(gapMax<2) continue;
                int gap=rng.Next(2,gapMax+1);
                x=rng.Next(2)==0?s.MaxX+gap+width/2:s.MinX-gap-(width-width/2);
                if(i%5==0) x=(s.MinX+s.MaxX)/2+rng.Next(-width,width+1);
                y=s.TopY+rise;
                if(x<minX||x>maxX||y<minY||y>maxY) continue;
            }
            int shapeSeed=unchecked((int)rng.NextUInt());
            var p=new Platform(new Vector2Int(x,y),width,Platform.PlatformType.Normal,
                thickness,PlatformShape.Solid,shapeSeed);
            RoomTerrainGeometry.CarveUnderside(p,SeedUtility.Derive(shapeSeed,SeedDomain.Underside),
                CarvingStrength,CarvingNoiseScale,SolidTopLayers);
            RectInt region=p.Bounds;
            region.xMin-=padding;region.xMax+=padding;region.yMax+=height+head+padding;
            if(!GraphContains(field,region)||!IsInsideRoom(p)) continue;
            float weight=GraphCandidateWeight(p,region,occupied,seed);
            if(weight<=0) continue;
            result.Add(new FieldCandidate{Base=p,Region=region,
                Key=-Math.Log(Math.Max(1e-12,rng.NextDouble()))/weight});
        }
        result.Sort((a,b)=>a.Key.CompareTo(b.Key));
        if(result.Count>32) result.RemoveRange(32,result.Count-32);
        return result;
    }

    private bool GraphProtectedWalking(Platform candidate)
    {
        // Preserve all external natural standing strips, not only sampled arcs.
        if(graphSlices!=null)
        {
            foreach(var e in graphSlices.Query(candidate.Bounds))
                if(e.Platform!=null&&!GraphWalkingClear(e.Platform,candidate))return false;
        }
        else foreach(var p in platforms)
            if(!GraphWalkingClear(p,candidate))return false;
        return true;
    }

    private bool GraphWalkingClear(Platform p,Platform candidate)
    {
        if(!GraphNaturalParent(p)&&p.connectiveGroup==0)return true;
        foreach(var s in SupplementarySurfaces(p))
        {
            if(s.Width<=PlayerWidth+2f*CollisionMargin)continue;
            var r=Rect.MinMaxRect(s.MinX,s.TopY+1f+CollisionMargin,
                s.MaxX,s.TopY+1f+PlayerHeight+CollisionMargin);
            if(IntersectsPlatform(r,candidate))return false;
        }
        return true;
    }

    private List<Platform> GraphFieldParents(Platform p)
    {
        List<Platform> parents;
        if(graphSlices!=null)
        {
            parents=new List<Platform>();
            foreach(var e in graphSlices.Query(ParentSlice(p)))
                if(e.Reachable&&GraphNaturalParent(e.Platform)&&GraphReachEnvelope(e.Platform,p))
                    parents.Add(e.Platform);
        }
        else parents=reachablePlatforms.FindAll(q=>GraphNaturalParent(q)&&GraphReachEnvelope(q,p));
        parents.Sort((a,b)=>
        {
            int c=Vector2Int.Distance(a.position,p.position).CompareTo(Vector2Int.Distance(b.position,p.position));
            return c!=0?c:graphSlices!=null?
                graphSlices.Order[a].CompareTo(graphSlices.Order[b]):
                platforms.IndexOf(a).CompareTo(platforms.IndexOf(b));
        });
        if(parents.Count>8) parents.RemoveRange(8,parents.Count-8);
        return parents;
    }

    private bool TryGraphExtra(RectInt field,int seed,SeededRandom rng,bool preferLoop,out bool loop)
    {
        loop=false;
        Platform fallback=null;
        JumpArc f=default(JumpArc),r=default(JumpArc);
        foreach(var c in GraphFieldCandidates(field,seed,rng,NormalPlatformMinWidth,NormalPlatformMaxWidth,0,false))
        {
            Platform p=c.Base;
            if(BlocksProtectedJump(p)||!GraphProtectedWalking(p)) continue;
            Platform first=null;
            JumpArc forward=default(JumpArc),back=default(JumpArc);
            foreach(var parent in GraphFieldParents(p))
            {
                if(!TryFindJump(parent,p,out JumpArc a)||!TryFindJump(p,parent,out JumpArc b)) continue;
                if(first==null)
                {
                    first=parent;forward=a;back=b;
                    if(fallback==null){fallback=p;f=a;r=b;}
                    if(!preferLoop) break;
                }
                else if(mainPath.Contains(first)&&mainPath.Contains(parent))
                {
                    AddSupplementaryPlatform(p);
                    protectedJumps.Add(forward);protectedJumps.Add(back);
                    protectedJumps.Add(a);protectedJumps.Add(b);
                    loop=true;return true;
                }
            }
            if(!preferLoop&&first!=null) break;
        }
        if(fallback==null)return false;
        AddSupplementaryPlatform(fallback);protectedJumps.Add(f);protectedJumps.Add(r);
        return true;
    }

    private bool TryGraphStructure(RectInt field,int seed,SeededRandom rng,string kind,int group)
    {
        int side=Mathf.Max(3,Mathf.CeilToInt(PlayerWidth+2f*CollisionMargin)+1);
        int width=Mathf.Max(side*4+4,kind=="Camp"?16:kind=="Stronghold"?24:20);
        int rise=Mathf.Max(1,Mathf.Min(MaximumSafeRise(),kind=="Outpost"?5:
            kind=="Stronghold"||kind=="Mineshaft"?4:3));
        foreach(var c in GraphFieldCandidates(field,seed,rng,width,width+4,rise,true))
        {
            Platform host=c.Base;
            if(BlocksProtectedJump(host)||!GraphProtectedWalking(host))continue;
            int left=host.Bounds.xMin,right=host.Bounds.xMax,top=host.position.y;
            int low=Mathf.Max(1,rise/2);
            var entry=new RoomTerrainGeometry.Surface(left+side,right-side,top);
            if(entry.Width<=PlayerWidth+2f*CollisionMargin)continue;
            var pieces=new List<Platform>();
            int lh=1,rh=1;
            GeneratedBlockKind rightKind=GeneratedBlockKind.Destructible;
            switch(kind)
            {
                case "Outpost":lh=rise;rh=low;rightKind=GeneratedBlockKind.Structural;break;
                case "Storage":lh=low;rh=rise;break;
                case "Mineshaft":lh=rise;rh=low;break;
                case "Stronghold":lh=rise;rh=rise;rightKind=GeneratedBlockKind.Structural;break;
                case "Treasury":lh=low;rh=rise;break;
            }
            pieces.Add(GraphBlock(left,top+1,side,lh,group,GeneratedBlockKind.Structural));
            pieces.Add(GraphBlock(right-side,top+1,side,rh,group,rightKind));
            bool clear=true;
            foreach(var p in pieces)
                if(!GraphContains(c.Region,p.Bounds)||BlocksProtectedJump(p)||!GraphProtectedWalking(p))
                {clear=false;break;}
            if(!clear)continue;
            var parents=GraphFieldParents(host);
            int oldCount=platforms.Count;
            var arcs=new List<JumpArc>();
            bool linked=false;
            int indexed=0;
            try
            {
            platforms.Add(host);IndexPlatform(host,1);indexed++;
            foreach(var piece in pieces)
            {
                platforms.Add(piece);IndexPlatform(piece,1);indexed++;
            }
            foreach(var parent in parents)
            {
                foreach(var s in SupplementarySurfaces(parent))
                {
                    if(!TrySurfaceJump(parent,s,host,entry,out JumpArc a)||
                        !TrySurfaceJump(host,entry,parent,s,out JumpArc b))continue;
                    arcs.Add(a);arcs.Add(b);linked=true;break;
                }
                if(linked)break;
            }
            if(linked)
                foreach(var p in pieces)
                {
                    var surface=RoomTerrainGeometry.Surfaces(p)[0];
                    if(!TrySurfaceJump(host,entry,p,surface,out JumpArc a)||
                        !TrySurfaceJump(p,surface,host,entry,out JumpArc b))
                    {linked=false;break;}
                    if(p.generatedBlockKind==GeneratedBlockKind.Structural)
                    {arcs.Add(a);arcs.Add(b);}
                }
            }
            finally
            {
                for(int i=indexed-1;i>=0;i--)IndexPlatform(platforms[oldCount+i],-1);
                platforms.RemoveRange(oldCount,platforms.Count-oldCount);
            }
            if(!linked)continue;
            host.structureGroup=group;host.structureKind=kind;host.structureFootprint=c.Region;
            AddSupplementaryPlatform(host);
            foreach(var p in pieces)AddSupplementaryPlatform(p);
            reservedStructures.Add(c.Region);
            if(graphSlices!=null)graphSlices.Add(c.Region,null,false);
            protectedJumps.AddRange(arcs);
            // Reward placement deliberately omitted here: existing item
            // placement assumes the host centre is free, and runs later.
            return true;
        }
        return false;
    }

    private static Platform GraphBlock(int left,int bottom,int width,int height,int group,GeneratedBlockKind kind)
    {
        var p=new Platform(new Vector2Int(left+width/2,bottom+height-1),
            width,Platform.PlatformType.Normal,height,PlatformShape.Solid);
        p.structureGroup=group;p.generatedBlockKind=kind;return p;
    }
}

#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using UnityEngine;

public partial class RoomMaker
{
    public sealed class V12PhysicalResult
    {
        public RoomV12Graph Graph;
        public RoomSpatialHierarchy Hierarchy=new RoomSpatialHierarchy();
        public List<Platform> Terrain=new List<Platform>();
        public List<int> Owners=new List<int>();
        public List<bool> Field=new List<bool>();
        public int[] Budget,MainBudget,FieldBudget,MovementTarget;
        public int GrowthRoot;
        public int[] AreaStarts;
        public List<V12Port> Ports=new List<V12Port>();
        public Vector2[] Goals, AreaSize;
        public Rect[] ActualAreaBounds;
        public float MovementUnitX,MovementUnitY;
        public PlannedTerrainType[] Preference;
        public int Attempts,Checks,MainCount,FieldCount,RoomBudget,UnallocatedBudget;
        public string Failure;
        public bool Success=>Failure==null;
    }

    [Serializable] public sealed class V12Port
    {
        public int Owner, Neighbor, PhysicalId;
    }

    // Isolated preview only; existing runtime generation is unchanged.
    public V12PhysicalResult GenerateV12PhysicalForDiagnostics(MapTree.Node node,bool fields=true,RoomTopologyType? topologyOverride=null)
    {
        currentNode=node;ResetGraphPlacement();CacheBaseMovementProfile();
        try
        {
            var input=mapTree.CreateRoomGraphContext(node);
            int seed=input.ResolveRoomSeed(),doors=input.DoorCount;
            var topology=topologyOverride??input.Topology;
            if(topologyOverride.HasValue&&!RoomV12GraphGenerator.Supports(topology,doors))
                throw new ArgumentException("Topology "+topology+" does not support "+doors+" doors.");
            if(!topologyOverride.HasValue&&input.AutoChooseTopology)
            {
                var random=new SeededRandom(SeedUtility.Derive(seed,SeedDomain.Topology));
                double total=0;
                for(int i=0;i<5;i++)if(RoomV12GraphGenerator.Supports((RoomTopologyType)i,doors))
                    total+=input.TopologyWeights[i];
                double roll=random.NextDouble()*total;
                topology=RoomTopologyType.Separate;
                for(int i=0;i<5;i++)
                {
                    if(!RoomV12GraphGenerator.Supports((RoomTopologyType)i,doors))continue;
                    roll-=input.TopologyWeights[i];
                    if(roll<0){topology=(RoomTopologyType)i;break;}
                }
            }
            int minimum=RoomV12GraphGenerator.MinimumAreas(topology,doors);
            // Preview tuning: explicit budget if provided, otherwise scale by room stage and doors.
            int budget=input.DifficultyBudget>=0?input.DifficultyBudget:
                Math.Max(4,Math.Max(1,doors)*Math.Max(1,input.TargetDifficulty)*3);
            int areas=Math.Max(minimum,Math.Min(minimum+8,budget/6));
            var graph=RoomV12GraphGenerator.Generate(topology,doors,areas,seed,Mathf.Clamp(3+budget/30,3,6));
            var r=new V12PhysicalResult{Graph=graph};
            EvaluateV12(r,budget);
            int rise=MaximumSafeRise();
            int landing=Mathf.Max(4,Mathf.CeilToInt(PlayerWidth+2*CollisionMargin)+2);
            int head=Mathf.CeilToInt(PlayerHeight+CollisionMargin);
            var reach=new float[2*rise+1];
            for(int dy=-rise;dy<=rise;dy++)reach[dy+rise]=SafeHorizontalReach(dy);
            for(int attempt=0;attempt<6;attempt++)
            {
                r.Attempts=attempt+1;r.Failure=null;r.Terrain.Clear();r.Owners.Clear();r.Field.Clear();
                r.MainCount=r.FieldCount=0;r.Hierarchy=new RoomSpatialHierarchy();
                var growth=new V12GrowthPreview(this,r,landing,head,rise,reach,attempt);
                if(!growth.Build()){r.Failure=growth.Failure;continue;}
                r.MainCount=r.Terrain.Count;
                if(fields)growth.AddFields();
                growth.ResolveFieldMembership();
                r.FieldCount=r.Terrain.Count-r.MainCount;
                if(!TryReserveRegionAirspace(r.Hierarchy,r.Terrain,out var failure))
                {r.Failure="final physics: "+failure;continue;}
                if(!growth.ValidatePhysical()){r.Failure=growth.Failure??"physical ownership or required edge invariant";continue;}
                return r;
            }
            return r;
        }
        finally
        {
            ResetGraphPlacement();graphMotion=null;graphEntranceWitnesses=null;
            graphCollision=null;currentGraphReport=null;
        }
    }

    static void EvaluateV12(V12PhysicalResult r,int budget)
    {
        r.RoomBudget=budget;
        int n=r.Graph.Nodes.Count;
        r.Budget=new int[n];r.MainBudget=new int[n];r.FieldBudget=new int[n];
        r.Preference=new PlannedTerrainType[n];
        r.MovementTarget=new int[n];
        long sum=0;
        foreach(var node in r.Graph.Nodes)if(node.Type==RoomV12NodeType.Area)sum+=Math.Max(1,node.Degree-1);
        var order=new List<int>();var remainder=new long[n];int used=0;
        foreach(var node in r.Graph.Nodes)
        {
            if(node.Type!=RoomV12NodeType.Area)continue;
            int id=node.Id;long scaled=(long)budget*Math.Max(1,node.Degree-1);
            r.Budget[id]=(int)(scaled/sum);remainder[id]=scaled%sum;used+=r.Budget[id];order.Add(id);
        }
        order.Sort((a,b)=>remainder[a]!=remainder[b]?remainder[b].CompareTo(remainder[a]):a.CompareTo(b));
        for(int i=0;i<budget-used&&i<order.Count;i++)r.Budget[order[i]]++;
        r.UnallocatedBudget=order.Count==0?budget:0;
        foreach(int id in order)
        {
            r.MainBudget[id]=(int)(((long)r.Budget[id]*3+4)/5);
            r.FieldBudget[id]=r.Budget[id]-r.MainBudget[id];
            var rng=new SeededRandom(r.Graph.Nodes[id].Seed);
            r.Preference[id]=(PlannedTerrainType)rng.Next(5);
            r.MovementTarget[id]=Math.Min(6,(r.Preference[id]==PlannedTerrainType.Flat?2:3)+Math.Max(0,r.Graph.Nodes[id].Degree-2));
        }
    }

    sealed class V12GrowthPreview
    {
        readonly RoomMaker maker;readonly V12PhysicalResult r;
        readonly int landing,head,rise,attempt;readonly float[] reach;
        readonly List<int>[] members;
        readonly SeededRandom rng;
        readonly float ux,uy,singleGapX,singleGapY,singleRise,minJumpFraction;
        readonly float[] singleReach;
        int[] treeParents;
        Vector2[] treeHeadings,treePlan;
        int activePortNeighbor=-1;
        int activePortOwner=-1;
        List<int> pendingPorts;
        readonly List<List<PortOption>> jointPortOptions=new List<List<PortOption>>();
        const int PortOptionsPerExit=8;
        const float JointPortWeight=1.5f;
        sealed class PortOption
        {
            public Platform P;
            public Rect Future;
            public bool HasFuture;
            public float Score;
        }
        int[] chordLane;
        // A single sampled, movement-metric skeleton is shared by both cycle types.
        sealed class CyclePath
        {
            public Vector2[] Points;
            public float[] Lengths;
            public float Total=>Lengths[Lengths.Length-1];
            public Vector2 At(float t)
            {
                float distance=Mathf.Clamp01(t)*Total;
                int i=1;
                while(i<Lengths.Length-1&&Lengths[i]<distance)i++;
                return Vector2.Lerp(Points[i-1],Points[i],
                    (distance-Lengths[i-1])/Mathf.Max(.0001f,Lengths[i]-Lengths[i-1]));
            }
        }
        sealed class CycleSlice
        {
            public CyclePath Path;
            public float Begin,End;
            public Vector2 Entry=>Path.At(Begin);
            public Vector2 Exit=>Path.At(End);
        }
        CycleSlice[] cycleSlices;
        readonly Dictionary<long,CycleSlice> cyclePorts=new Dictionary<long,CycleSlice>();
        const float CycleCorridor=.55f;
        const float SpecialGrowthWeight=3f;
        readonly List<int>[] neighbors;
        readonly Dictionary<long,int> ports=new Dictionary<long,int>();
        int arcDestination=-1,arcRemaining,arcLastDoor=-1;
        Vector2 arcEnd;
        Vector2 ringCenter;
        float ringRx,ringRy;
        bool onOuterRing;
        public string Failure;
        public V12GrowthPreview(RoomMaker m,V12PhysicalResult result,int l,int h,int up,float[] horizontal,int variant)
        {
            maker=m;r=result;landing=l;head=h;rise=up;reach=horizontal;attempt=variant;
            rng=new SeededRandom(SeedUtility.Attempt(r.Graph.Seed,variant));
            ux=Mathf.Max(1,reach[rise]);uy=Mathf.Max(1,rise);
            // Use the same baseline movement snapshot and designer limits as the exact verifier.
            // A single-jump-only character still needs a nonempty legal movement band.
            minJumpFraction=maker.movement.maxJumpCount>=2?1f:.60f;
            float v=maker.movement.jumpVelocity,g=maker.movement.gravity;
            singleRise=Mathf.Max(.1f,Mathf.Min(rise,Mathf.Min(maker.MaxJumpHeight,
                v*v/(2f*Mathf.Max(.001f,g))*maker.JumpSafetyFactor)));
            singleReach=new float[2*rise+1];
            for(int dy=-rise;dy<=rise;dy++)
                singleReach[dy+rise]=Mathf.Min(Mathf.Max(1,maker.MaxJumpDistance),
                    maker.SolveLandingTime(dy,-1f)*maker.movement.RunSpeed*maker.JumpSafetyFactor);
            float span=maker.PlayerWidth+2*maker.CollisionMargin;
            singleGapX=Mathf.Max(1,singleReach[rise]-span)*minJumpFraction;
            singleGapY=Mathf.Max(1,singleRise-1f)*minJumpFraction;
            members=new List<int>[r.Graph.Nodes.Count];
            r.AreaStarts=new int[members.Length];r.Ports.Clear();
            neighbors=new List<int>[members.Length];
            for(int i=0;i<members.Length;i++){neighbors[i]=new List<int>();r.AreaStarts[i]=-1;}
            foreach(var e in r.Graph.Edges){neighbors[e.A].Add(e.B);neighbors[e.B].Add(e.A);}
            r.MovementUnitX=ux;r.MovementUnitY=uy;
            r.AreaSize=new Vector2[members.Length];r.ActualAreaBounds=new Rect[members.Length];
            foreach(var node in r.Graph.Nodes)
            {
                int id=node.Id;if(node.Type!=RoomV12NodeType.Area)continue;
                float w=1.15f,height=.9f;
                switch(r.Preference[id])
                {
                    case PlannedTerrainType.Flat:w=1.35f;height=.35f;break;
                    case PlannedTerrainType.Hill:w=1.15f;height=1.25f;break;
                    case PlannedTerrainType.Valley:w=1.4f;height=1.1f;break;
                    case PlannedTerrainType.Terrace:w=1.35f;height=1.25f;break;
                    case PlannedTerrainType.Uneven:w=1.25f;height=1.25f;break;
                }
                float extra=Mathf.Max(0,r.MovementTarget[id]-2);
                r.AreaSize[id]=new Vector2((Width(id)+Mathf.Max(ux*.65f,singleGapX))*(w+.35f*extra),Mathf.Max(head,Mathf.Max(uy*height,singleGapY)+uy*.25f*extra));
            }
            for(int i=0;i<members.Length;i++)
            {
                members[i]=new List<int>();
                r.Hierarchy.Regions.Add(new RoomSpatialHierarchy.SpatialRegion{Id=i,DifficultyBudget=r.Budget[i],
                    TerrainType=r.Preference[i],Role=r.Graph.Nodes[i].Type==RoomV12NodeType.Door?TerrainNodeRole.Door:
                    r.Graph.Nodes[i].Type==RoomV12NodeType.Start?TerrainNodeRole.Start:TerrainNodeRole.Normal});
            }
        }
        int Width(int owner)
        {
            var node=r.Graph.Nodes[owner];
            if(node.Type==RoomV12NodeType.Door)return Mathf.Max(landing,maker.DoorPlatformWidth);
            if(node.Type==RoomV12NodeType.Start)return Mathf.Max(landing,maker.StartPlatformWidth);
            return landing+Mathf.Min(4,Mathf.Max(0,node.Degree-2)+new SeededRandom(node.Seed).Next(3));
        }
        Platform Make(int owner,Vector2Int pos,int width)
        {
            return new Platform(pos,width,r.Graph.Nodes[owner].Type==RoomV12NodeType.Door?Platform.PlatformType.Door:Platform.PlatformType.Normal);
        }
        void Publish(Platform p,int owner,bool field)
        {
            int id=r.Terrain.Count;
            r.Terrain.Add(p);r.Owners.Add(owner);r.Field.Add(field);
            members[owner].Add(id);
            if(r.AreaStarts[owner]<0)r.AreaStarts[owner]=id;
            p.terrainRegionIds.Add(owner);
            var physical=new RoomSpatialHierarchy.PhysicalNode{Id=id,SavedPlatformIndex=id};
            physical.RegionIds.Add(owner);r.Hierarchy.PhysicalNodes.Add(physical);
            var region=r.Hierarchy.Regions[owner];
            region.PhysicalNodeIds.Add(id);
            var b=p.Bounds;
            if(!field)r.ActualAreaBounds[owner]=members[owner].Count==1?new Rect(b.xMin,p.position.y,b.width,0):Expanded(r.ActualAreaBounds[owner],p);
            region.Cells.Add(new RectInt(b.xMin,b.yMin,b.width,b.height+head));
        }
        bool Fits(Platform p)
        {
            var b=p.Bounds;var top=new RectInt(b.xMin,b.yMax,b.width,head);
            foreach(var other in r.Terrain)
            {
                var c=other.Bounds;
                if(b.Overlaps(c)||top.Overlaps(c)||b.Overlaps(new RectInt(c.xMin,c.yMax,c.width,head)))return false;
            }
            return !maker.BlocksRegionAirspace(r.Hierarchy,p);
        }
        bool Coarse(Platform a,Platform b)
        {
            int dy=b.position.y-a.position.y;
            if(Mathf.Abs(dy)>rise)return false;
            float half=maker.PlayerWidth*.5f+maker.CollisionMargin;
            return a.width>2*half&&b.width>2*half&&RequiredGap(a,b)<=Mathf.Min(reach[dy+rise],reach[-dy+rise])+.0001f;
        }
        bool Verify(int from,Platform candidate,int owner,bool field,out int id,int also=-1)
        {
            id=-1;if(!Coarse(r.Terrain[from],candidate)||!MinimumJump(r.Terrain[from],candidate)||!Fits(candidate)||!SeparationAllowed(candidate,from,also))return false;
            if(also>=0&&(!Coarse(candidate,r.Terrain[also])||!MinimumJump(candidate,r.Terrain[also])))return false;
            var preview=new RoomSpatialHierarchy();
            for(int i=0;i<=r.Terrain.Count;i++)preview.PhysicalNodes.Add(new RoomSpatialHierarchy.PhysicalNode{Id=i,SavedPlatformIndex=i});
            var link=new RoomSpatialHierarchy.PhysicalLink{A=from,B=r.Terrain.Count};
            preview.Links.Add(link);
            if(also>=0&&also!=from)preview.Links.Add(new RoomSpatialHierarchy.PhysicalLink{A=r.Terrain.Count,B=also});
            r.Terrain.Add(candidate);r.Checks++;
            bool ok;
            try{ok=maker.TryReserveRegionAirspace(preview,r.Terrain,out _);}
            finally{r.Terrain.RemoveAt(r.Terrain.Count-1);}
            if(!ok)return false;
            id=r.Terrain.Count;Publish(candidate,owner,field);r.Hierarchy.Links.AddRange(preview.Links);return true;
        }
        bool Link(int a,int b)
        {
            if(a==b)return true;
            foreach(var l in r.Hierarchy.Links)if((l.A==a&&l.B==b)||(l.B==a&&l.A==b))return true;
            if(!Coarse(r.Terrain[a],r.Terrain[b])||!MinimumJump(r.Terrain[a],r.Terrain[b]))return false;
            var preview=new RoomSpatialHierarchy();
            for(int i=0;i<r.Terrain.Count;i++)preview.PhysicalNodes.Add(new RoomSpatialHierarchy.PhysicalNode{Id=i,SavedPlatformIndex=i});
            var link=new RoomSpatialHierarchy.PhysicalLink{A=a,B=b};preview.Links.Add(link);r.Checks++;
            if(!maker.TryReserveRegionAirspace(preview,r.Terrain,out _))return false;
            r.Hierarchy.Links.Add(link);return true;
        }
        // Surface extent is independent of clearance cells and jump reservations.
        static Rect Expanded(Rect a,Platform p)
        {
            var b=p.Bounds;
            return Rect.MinMaxRect(Mathf.Min(a.xMin,b.xMin),Mathf.Min(a.yMin,p.position.y),
                Mathf.Max(a.xMax,b.xMax),Mathf.Max(a.yMax,p.position.y));
        }
        Vector2 Normalized(Vector2 p)=>new Vector2(p.x/ux,p.y/uy);
        float Distance(Vector2 a,Vector2 b)=>Normalized(a-b).magnitude;
        // Six independent quality factors in (0,1]. Hard constraints are separate.
        const float QualityFloor=.015f;
        static float Q(float x)=>Mathf.Clamp(x,QualityFloor,1f);
        static float Falloff(float x,float k)=>Q(Mathf.Exp(-k*x*x));
        float RequiredGap(Platform a,Platform b)
        {
            float half=maker.PlayerWidth*.5f+maker.CollisionMargin;
            return Mathf.Max(0,Mathf.Max(a.Bounds.xMin+half-(b.Bounds.xMax-half),
                b.Bounds.xMin+half-(a.Bounds.xMax-half)));
        }
        float MovementQuality(Platform a,Platform b)
        {
            int dy=b.position.y-a.position.y;
            if(Mathf.Abs(dy)>rise)return QualityFloor;
            float safe=Mathf.Min(reach[dy+rise],reach[-dy+rise]);
            float x=Mathf.Clamp01(RequiredGap(a,b)/Mathf.Max(.001f,safe));
            float y=Mathf.Clamp01(Mathf.Abs(dy)/uy);
            float utilization=Mathf.Sqrt(y*y+(1-y*y)*x*x);
            return Falloff(Mathf.Max(0,.82f-utilization),5f)*Falloff(Mathf.Max(0,utilization-.92f),12f);
        }
        static Rect SolidRect(Platform p)
        {
            var b=p.Bounds;return new Rect(b.xMin,b.yMin,b.width,b.height);
        }
        float EdgeDistance(Rect a,Rect b)
        {
            float dx=Mathf.Max(0,Mathf.Max(a.xMin-b.xMax,b.xMin-a.xMax))/ux;
            float dy=Mathf.Max(0,Mathf.Max(a.yMin-b.yMax,b.yMin-a.yMax))/uy;
            return Mathf.Sqrt(dx*dx+dy*dy);
        }
        // Physical empty gap measured on the scale of one safe jump, not the
        // double-jump envelope. All platform pairs obey the same spacing floor.
        float SingleSpacing(Rect a,Rect b)
        {
            float dx=Mathf.Max(0,Mathf.Max(a.xMin-b.xMax,b.xMin-a.xMax))/singleGapX;
            float dy=Mathf.Max(0,Mathf.Max(a.yMin-b.yMax,b.yMin-a.yMax))/singleGapY;
            return Mathf.Sqrt(dx*dx+dy*dy);
        }
        bool MinimumJump(Platform a,Platform b)
        {
            int dy=b.position.y-a.position.y;
            if(Mathf.Abs(dy)>rise)return false;
            if(SingleSpacing(SolidRect(a),SolidRect(b))+.0001f<1f)return false;
            // Both directions must fit the double-jump envelope (Coarse).
            // Lower bound follows the harder direction's single-jump envelope.
            if(Mathf.Abs(dy)>=singleRise*minJumpFraction)return true;
            float minimum=Mathf.Min(singleReach[dy+rise],singleReach[-dy+rise])*minJumpFraction;
            return RequiredGap(a,b)+.0001f>=minimum;
        }
        bool SeparationAllowed(Platform p,int parent,int also=-1)
        {
            var b=SolidRect(p);
            for(int i=0;i<r.Terrain.Count;i++)
            {
                var other=r.Terrain[i];
                if(SingleSpacing(SolidRect(other),b)+.0001f<1f)return false;
                if((i==parent||i==also)&&!MinimumJump(other,p))return false;
            }
            return true;
        }
        float PlatformQuality(Platform p)
        {
            var b=SolidRect(p);float nearest=2f,pressure=0;
            foreach(var other in r.Terrain)
            {
                float d=SingleSpacing(SolidRect(other),b);
                nearest=Mathf.Min(nearest,d);
                float q=Mathf.Max(0,1-d/2f);pressure+=q*q;
            }
            return Q(Mathf.Min(1,nearest/1.45f))*Falloff(Mathf.Sqrt(pressure),.55f);
        }
        // A local goal is selected from the actual bidirectional jump envelope.
        // heading is expressed in normalized movement coordinates.
        Vector2 LocalStepGoal(Platform from,int owner,int width,Vector2 heading)
        {
            if(heading.sqrMagnitude<.001f)heading=Vector2.right;
            heading.Normalize();
            Vector2 best=from.position;float bestScore=float.NegativeInfinity;
            float body=maker.PlayerWidth+2*maker.CollisionMargin;
            for(int dy=-rise;dy<=rise;dy++)
            {
                float safe=Mathf.Min(reach[dy+rise],reach[-dy+rise]);
                float min=Mathf.Min(singleReach[dy+rise],singleReach[-dy+rise])*minJumpFraction;
                for(int side=-1;side<=1;side+=2)
                for(int sample=0;sample<5;sample++)
                {
                    float fraction=sample==0?.87f:sample==1?.72f:sample==2?1f:sample==3?Mathf.Min(1,(min+1f)/Mathf.Max(.001f,safe)):0f;
                    int gap=Mathf.Max(1,Mathf.FloorToInt(safe*fraction-body+.0001f));
                    if(sample==4&&Mathf.Abs(dy)<head+1)continue;
                    int x=sample==4?from.position.x+side*Mathf.Max(1,width/3):
                        side>0?from.Bounds.xMax+gap+width/2:from.Bounds.xMin-gap-width+width/2;
                    var p=Make(owner,new Vector2Int(x,from.position.y+dy),width);
                    if(!Coarse(from,p)||!MinimumJump(from,p))continue;
                    Vector2 delta=Normalized((Vector2)p.position-from.position);
                    float score=2.5f*Vector2.Dot(delta.normalized,heading)+Mathf.Log(MovementQuality(from,p));
                    if(score>bestScore){bestScore=score;best=p.position;}
                }
            }
            return best;
        }
        Rect RoomBounds()
        {
            if(r.Terrain.Count==0)return new Rect();
            Rect b=SolidRect(r.Terrain[0]);
            for(int i=1;i<r.Terrain.Count;i++)
            {
                Rect q=SolidRect(r.Terrain[i]);
                b=Union(b,q);
            }
            return b;
        }
        static Rect Union(Rect a,Rect b)=>Rect.MinMaxRect(Mathf.Min(a.xMin,b.xMin),Mathf.Min(a.yMin,b.yMin),Mathf.Max(a.xMax,b.xMax),Mathf.Max(a.yMax,b.yMax));
        float ShapeQuality(Rect b)
        {
            float w=Mathf.Max(head,b.width),h=Mathf.Max(head,b.height);
            // Symmetric in world tile coordinates, not in movement units.
            return Falloff(Mathf.Max(0,Mathf.Abs(Mathf.Log(w/h))-Mathf.Log(1.5f)),.45f);
        }
        Vector2 SeparateHeading(int parent,int owner,Vector2 preferred,int steps)
        {
            Platform from=r.Terrain[parent];Rect bounds=RoomBounds();
            Vector2 best=preferred;float bestScore=float.NegativeInfinity;
            for(int i=0;i<16;i++)
            {
                float angle=i*Mathf.PI/8f+attempt*.19f;
                Vector2 d=new Vector2(Mathf.Cos(angle),Mathf.Sin(angle));
                Vector2 goal=LocalStepGoal(from,owner,Width(owner),d);
                Vector2 delta=goal-(Vector2)from.position;
                if(delta.sqrMagnitude<.001f)continue;
                var first=Make(owner,Vector2Int.RoundToInt(goal),Width(owner));
                if(!SeparationAllowed(first,parent)||!Fits(first))continue;
                float pressure=0;Rect predicted=SolidRect(first);
                for(int k=1;k<=Mathf.Clamp(steps,1,4);k++)
                {
                    var p=Make(owner,Vector2Int.RoundToInt((Vector2)from.position+delta*k),Width(owner));
                    Rect b=SolidRect(p);predicted=Union(predicted,b);
                    foreach(var node in r.Graph.Nodes)
                    {
                        int j=node.Id;
                        if(j==owner||j==r.Owners[parent]||node.Type!=RoomV12NodeType.Area||members[j].Count==0)continue;
                        Rect area=r.ActualAreaBounds[j];area.yMin-=head*.5f;area.yMax+=head*.5f;
                        pressure+=3f*OverlapRatio(b,area)+Mathf.Pow(Mathf.Max(0,1-SingleSpacing(b,area)),2);
                    }
                }
                Rect expanded=Union(bounds,predicted);
                float areaGrowth=(expanded.width*expanded.height-bounds.width*bounds.height)/Mathf.Max(1,ux*uy);
                float score=3f*Mathf.Log(ShapeQuality(expanded))-.12f*areaGrowth-2f*pressure
                    +.25f*Vector2.Dot(d,preferred.normalized);
                if(score>bestScore){bestScore=score;best=d;}
            }
            return best.sqrMagnitude>.001f?best.normalized:Vector2.right;
        }
        bool ForwardAllowed(int parent,int owner,Platform p,bool field,int portNeighbor,int also)
        {
            if(field||also>=0)return true; // closure uses the two actual endpoints
            int prior=r.Owners[parent];
            if(treeParents!=null&&r.Graph.Topology!=RoomTopologyType.Separate)
            {
                // Check only transitions and terminal ports, not every internal zigzag.
                if(prior!=owner&&treeParents[owner]==prior)
                {
                    if(Vector2.Dot(Normalized((Vector2)p.position-r.Terrain[parent].position),treeHeadings[owner])<=0)return false;
                    int ancestor=prior;
                    while(ancestor>=0&&r.Graph.Nodes[ancestor].Type!=RoomV12NodeType.Area)ancestor=treeParents[ancestor];
                    if(ancestor>=0&&r.Graph.Nodes[owner].Type==RoomV12NodeType.Area)
                    {
                        Vector2 planned=Normalized(treePlan[owner]-treePlan[ancestor]).normalized;
                        if(planned.sqrMagnitude>.001f&&Vector2.Dot(Normalized((Vector2)p.position-r.Terrain[r.AreaStarts[ancestor]].position),planned)<=0)return false;
                    }
                }
                if(portNeighbor>=0&&treeParents[portNeighbor]==owner)
                {
                    var delta=Normalized((Vector2)p.position-r.Terrain[r.AreaStarts[owner]].position);
                    if(Vector2.Dot(delta,treeHeadings[portNeighbor])<=0)return false;
                }
            }
            else if(onOuterRing&&prior!=owner)
            {
                if(RingSegmentRadius(r.Terrain[parent].position,p.position)<.35f)return false;
                Vector2 a=(Vector2)r.Terrain[parent].position-ringCenter,b=(Vector2)p.position-ringCenter;
                float aa=Mathf.Atan2(a.y/ringRy,a.x/ringRx)*Mathf.Rad2Deg;
                float bb=Mathf.Atan2(b.y/ringRy,b.x/ringRx)*Mathf.Rad2Deg;
                // A small local angular correction is allowed; a reversed arc is not.
                if(Mathf.DeltaAngle(aa,bb)<-20f)return false;
            }
            else if(arcDestination>=0&&prior!=owner)
            {
                Vector2 planned=Normalized(r.Goals[owner]-r.Goals[prior]).normalized;
                if(planned.sqrMagnitude>.001f&&Vector2.Dot(Normalized((Vector2)p.position-r.Terrain[parent].position),planned)<-.25f)return false;
            }
            if(prior!=owner&&r.Graph.Nodes[owner].Type==RoomV12NodeType.Area)
            {
                foreach(var node in r.Graph.Nodes)
                {
                    int j=node.Id;
                    if(j==owner||j==prior||node.Type!=RoomV12NodeType.Area||members[j].Count==0)continue;
                    var bounds=r.ActualAreaBounds[j];
                    if(bounds.width>0&&bounds.height>0&&bounds.Contains(p.position))return false;
                }
            }
            return true;
        }
        void RebaseTree(int owner,Vector2 actual)
        {
            if(treeParents==null)return;
            Vector2 shift=actual-r.Goals[owner];
            for(int i=0;i<treeParents.Length;i++)
            {
                int v=i;
                while(v>=0&&v!=owner)v=treeParents[v];
                if(v==owner)r.Goals[i]+=shift;
            }
        }
        Rect Footprint(int owner,Platform p)
        {
            Rect b=members[owner].Count==0?new Rect(p.Bounds.xMin,p.position.y,p.width,0):Expanded(r.ActualAreaBounds[owner],p);
            return new Rect(b.xMin,b.yMin-head*.5f,b.width,b.height+head);
        }
        static float OverlapRatio(Rect a,Rect b)
        {
            float x=Mathf.Max(0,Mathf.Min(a.xMax,b.xMax)-Mathf.Max(a.xMin,b.xMin));
            float y=Mathf.Max(0,Mathf.Min(a.yMax,b.yMax)-Mathf.Max(a.yMin,b.yMin));
            return x*y/Mathf.Max(1,Mathf.Min(a.width*a.height,b.width*b.height));
        }
        float AreaPressure(Rect footprint,int owner,int ignore=-1)
        {
            float pressure=0;
            foreach(var node in r.Graph.Nodes)
            {
                int j=node.Id;
                if(j==owner||j==ignore||node.Type!=RoomV12NodeType.Area)continue;
                bool actual=members[j].Count>0;
                if(!actual&&r.Goals==null)continue;
                var size=r.AreaSize[j]*.65f;var b=r.ActualAreaBounds[j];
                Rect q=actual?new Rect(b.xMin,b.yMin-head*.5f,b.width,b.height+head):new Rect(r.Goals[j]-size*.5f,size);
                float near=Mathf.Max(0,1-SingleSpacing(footprint,q));
                pressure+=(actual?1f:.45f)*(3f*OverlapRatio(footprint,q)+1.25f*near*near);
            }
            return pressure;
        }
        // All connected main platforms inside an Area are legal starting points.
        // Fields never become backbone parents, and terminals remain distinct.
        List<int> AreaParents(int owner)
        {
            var result=new List<int>();
            foreach(int id in members[owner])
                if(!r.Field[id]&&r.Owners[id]==owner)result.Add(id);
            return result;
        }
        Vector2 PortHeading(int owner,int neighbor,Vector2 origin)
        {
            var slice=SliceFor(owner,neighbor);
            Vector2 d=slice!=null?Normalized(slice.Exit-origin):treeParents!=null&&treeParents[neighbor]==owner?
                treeHeadings[neighbor]:Normalized(r.Goals[neighbor]-origin);
            return d.sqrMagnitude>.001f?d.normalized:Vector2.right;
        }
        bool FuturePortFootprint(int owner,int neighbor,Platform p,out Rect future)
        {
            future=new Rect();
            int nextOwner=neighbor;
            if(r.Graph.Nodes[neighbor].Type==RoomV12NodeType.Door)
            {
                nextOwner=-1;
                foreach(int next in neighbors[neighbor])
                    if(next!=owner&&members[next].Count==0&&r.Graph.Nodes[next].Type==RoomV12NodeType.Area)
                    {nextOwner=next;break;}
            }
            if(nextOwner<0||members[nextOwner].Count!=0||r.Graph.Nodes[nextOwner].Type!=RoomV12NodeType.Area)return false;
            Vector2 d=treeParents!=null?treeHeadings[nextOwner]:Normalized(r.Goals[nextOwner]-(Vector2)p.position).normalized;
            if(d.sqrMagnitude<.001f)d=Vector2.right;
            Vector2 size=r.AreaSize[nextOwner]*.75f;
            Vector2 center=(Vector2)p.position+new Vector2(d.x*(ux*.65f+size.x*.5f+p.width*.5f),d.y*(uy*.75f+size.y*.5f));
            future=new Rect(center-size*.5f,size);
            return true;
        }
        // Bounded, cheap joint lookahead: construct several legal approximate
        // terminal options for every outstanding sibling. Never publish these
        // speculative platforms or reserve their airspace.
        void PrepareJointPorts(int owner,bool field)
        {
            jointPortOptions.Clear();
            if(field||owner!=activePortOwner||pendingPorts==null||pendingPorts.Count<2)return;
            var parents=AreaParents(owner);
            Vector2 origin=r.Terrain[r.AreaStarts[owner]].position;
            foreach(int neighbor in pendingPorts)
            {
                if(neighbor==activePortNeighbor)continue;
                Vector2 heading=PortHeading(owner,neighbor,origin);
                var options=new List<PortOption>();
                var seen=new HashSet<Vector2Int>();
                // Best outward parents first; cap the preview work, not real Grow.
                var ordered=new List<int>(parents);
                ordered.Sort((a,b)=>
                {
                    float da=Vector2.Dot(Normalized((Vector2)r.Terrain[a].position-origin),heading);
                    float db=Vector2.Dot(Normalized((Vector2)r.Terrain[b].position-origin),heading);
                    int c=db.CompareTo(da);return c!=0?c:a.CompareTo(b);
                });
                if(ordered.Count>4)ordered.RemoveRange(4,ordered.Count-4);
                int anchor=r.AreaStarts[owner];
                if(!ordered.Contains(anchor))ordered.Add(anchor);
                foreach(int parent in ordered)
                {
                    for(int turn=-2;turn<=2;turn++)
                    {
                        float angle=Mathf.Atan2(heading.y,heading.x)+turn*.35f;
                        Vector2 d=new Vector2(Mathf.Cos(angle),Mathf.Sin(angle));
                        Vector2 goal=LocalStepGoal(r.Terrain[parent],owner,Width(owner),d);
                        var pos=Vector2Int.RoundToInt(goal);
                        if(seen.Contains(pos))continue;
                        var p=Make(owner,pos,Width(owner));
                        if(!Coarse(r.Terrain[parent],p)||!MinimumJump(r.Terrain[parent],p)||
                            !SeparationAllowed(p,parent)||!Fits(p))continue;
                        Vector2 outward=Normalized((Vector2)p.position-origin);
                        float alignment=Vector2.Dot(outward.normalized,heading);
                        if(alignment<.05f)continue;
                        seen.Add(pos);
                        var option=new PortOption{P=p,Score=alignment+.35f*MovementQuality(r.Terrain[parent],p)};
                        option.HasFuture=FuturePortFootprint(owner,neighbor,p,out option.Future);
                        options.Add(option);
                    }
                }
                options.Sort((a,b)=>b.Score.CompareTo(a.Score));
                if(options.Count>PortOptionsPerExit)options.RemoveRange(PortOptionsPerExit,options.Count-PortOptionsPerExit);
                jointPortOptions.Add(options);
            }
            // Reserve the most constrained exits first in the greedy joint preview.
            jointPortOptions.Sort((a,b)=>a.Count.CompareTo(b.Count));
        }
        bool PortPairFits(Platform a,Platform b)
        {
            var x=a.Bounds;var y=b.Bounds;
            return SingleSpacing(SolidRect(a),SolidRect(b))+.0001f>=1f&&
                !x.Overlaps(y)&&!x.Overlaps(new RectInt(y.xMin,y.yMax,b.width,head))&&
                !y.Overlaps(new RectInt(x.xMin,x.yMax,a.width,head));
        }
        float PortPairQuality(PortOption a,PortOption b)
        {
            if(!PortPairFits(a.P,b.P))return 0f;
            float pressure=0;
            if(a.HasFuture)pressure+=2f*OverlapRatio(a.Future,SolidRect(b.P));
            if(b.HasFuture)pressure+=2f*OverlapRatio(b.Future,SolidRect(a.P));
            if(a.HasFuture&&b.HasFuture)
                pressure+=3f*OverlapRatio(a.Future,b.Future)+.5f*Mathf.Pow(Mathf.Max(0,1-SingleSpacing(a.Future,b.Future)),2);
            return Q(Mathf.Exp(-pressure));
        }
        float JointPortQuality(int owner,Platform p,bool field)
        {
            if(field||owner!=activePortOwner||activePortNeighbor<0||jointPortOptions.Count==0)return 1f;
            var current=new PortOption{P=p};
            current.HasFuture=FuturePortFootprint(owner,activePortNeighbor,p,out current.Future);
            var chosen=new List<PortOption>{current};
            float sum=0,worst=1;
            foreach(var group in jointPortOptions)
            {
                // A missing preview is uncertain, not proof that the port cannot
                // be grown from a later transit. Keep it a soft preference.
                float best=group.Count==0?.7f:QualityFloor;
                PortOption winner=null;
                foreach(var option in group)
                {
                    float quality=1;
                    foreach(var previous in chosen)quality=Mathf.Min(quality,PortPairQuality(option,previous));
                    if(quality>best){best=quality;winner=option;}
                }
                if(winner!=null)chosen.Add(winner);
                sum+=Mathf.Log(Q(best));worst=Mathf.Min(worst,best);
            }
            return Q(Mathf.Sqrt(Mathf.Exp(sum/jointPortOptions.Count)*worst));
        }
        float AreaQuality(int owner,Platform p,bool field,int portNeighbor)
        {
            Rect footprint=field||r.Graph.Nodes[owner].Type!=RoomV12NodeType.Area?SolidRect(p):Footprint(owner,p);
            float pressure=AreaPressure(footprint,owner);
            int futureOwner=portNeighbor;
            if(portNeighbor>=0&&r.Graph.Nodes[portNeighbor].Type==RoomV12NodeType.Door)
            {
                futureOwner=-1;
                foreach(int next in neighbors[portNeighbor])
                    if(next!=owner&&members[next].Count==0&&r.Graph.Nodes[next].Type==RoomV12NodeType.Area)
                    {futureOwner=next;break;}
            }
            if(futureOwner>=0&&members[futureOwner].Count==0&&r.Graph.Nodes[futureOwner].Type==RoomV12NodeType.Area)
            {
                Vector2 d=treeParents!=null?treeHeadings[futureOwner]:Normalized(r.Goals[futureOwner]-(Vector2)p.position).normalized;
                if(d.sqrMagnitude<.001f)d=Vector2.right;
                Vector2 size=r.AreaSize[futureOwner]*.75f;
                Vector2 center=(Vector2)p.position+new Vector2(d.x*(ux*.65f+size.x*.5f+p.width*.5f),d.y*(uy*.75f+size.y*.5f));
                var future=new Rect(center-size*.5f,size);
                pressure+=AreaPressure(future,futureOwner,owner)+2f*OverlapRatio(future,footprint);
                float near=Mathf.Max(0,1-EdgeDistance(future,footprint)/.3f);
                pressure+=.5f*near*near;
            }
            return Q(Mathf.Exp(-pressure));
        }
        float RingRadius(Vector2 p)
        {
            Vector2 d=p-ringCenter;
            return new Vector2(d.x/ringRx,d.y/ringRy).magnitude;
        }
        float GrowthQuality(Platform parent,Platform p,Vector2 direction,Vector2? target,bool field)
        {
            if(field)return 1f;
            if(target.HasValue)
                return Falloff(Distance(p.position,target.Value),1.1f);
            if(direction.sqrMagnitude>.001f)
                return Q(.5f+.5f*Vector2.Dot(Normalized((Vector2)p.position-parent.position).normalized,Normalized(direction).normalized));
            return 1f;
        }
        float SeparateGrowthQuality(int parent,int owner,Platform p,int neighbor)
        {
            Rect before=RoomBounds(),after=Union(before,SolidRect(p));
            float shape=ShapeQuality(after);
            // Only penalize new elongation. A turn into unused space can win.
            float relative=Q(shape/Mathf.Max(.001f,ShapeQuality(before)));
            float pressure=0;
            foreach(var node in r.Graph.Nodes)
            {
                int j=node.Id;
                if(j==owner||j==r.Owners[parent]||node.Type!=RoomV12NodeType.Area||members[j].Count==0)continue;
                Rect area=r.ActualAreaBounds[j];area.yMin-=head*.5f;area.yMax+=head*.5f;
                pressure+=2f*OverlapRatio(SolidRect(p),area)+Mathf.Pow(Mathf.Max(0,1-SingleSpacing(SolidRect(p),area)),2);
            }
            return Q(Mathf.Sqrt(relative)*Falloff(Mathf.Sqrt(pressure),1.5f));
        }
        float HubAngleQuality(int owner,Platform p,int neighbor)
        {
            int degree=neighbors[owner].Count;
            if(treeParents==null||neighbor<0||degree<3||r.AreaStarts[owner]<0)return 1f;
            Vector2 origin=r.Terrain[r.AreaStarts[owner]].position;
            Vector2 proposed=Normalized((Vector2)p.position-origin);
            if(proposed.sqrMagnitude<.001f)return QualityFloor;
            float proposedAngle=Mathf.Atan2(proposed.y,proposed.x)*Mathf.Rad2Deg;
            float ideal=360f/degree;
            var angles=new List<float>(degree);
            float anchor=0;
            foreach(int v in neighbors[owner])
            {
                Vector2 d;
                if(v==neighbor)d=proposed;
                else
                {
                    int port=Source(owner,v);
                    if(port>=0)d=Normalized((Vector2)r.Terrain[port].position-origin);
                    else if(treeParents[owner]==v)
                    {
                        int from=Source(v,owner);
                        d=from>=0?Normalized((Vector2)r.Terrain[from].position-origin):-treeHeadings[owner];
                    }
                    else d=treeHeadings[v];
                }
                if(d.sqrMagnitude<.001f)continue;
                angles.Add(Mathf.Repeat(Mathf.Atan2(d.y,d.x)*Mathf.Rad2Deg,360f));
                if(v==neighbor)
                {
                    Vector2 expected=treeHeadings[v];
                    if(expected.sqrMagnitude>.001f)anchor=Mathf.Abs(Mathf.DeltaAngle(Mathf.Atan2(expected.y,expected.x)*Mathf.Rad2Deg,proposedAngle))/ideal;
                }
            }
            if(angles.Count<2)return 1f;
            angles.Sort();float error=0,minGap=360f;
            for(int i=0;i<angles.Count;i++)
            {
                float gap=(i+1<angles.Count?angles[i+1]:angles[0]+360f)-angles[i];
                minGap=Mathf.Min(minGap,gap);
                float d=gap/ideal-1f;error+=d*d;
            }
            return Q(Falloff(Mathf.Sqrt(error/angles.Count),1.7f)*Falloff(Mathf.Max(0,.6f-minGap/ideal),4f)*Falloff(anchor,.45f));
        }
        float ConvergenceGrowthQuality(int owner,Platform p,int neighbor)
        {
            return HubAngleQuality(owner,p,neighbor);
        }
        float BranchingGrowthQuality(int parent,int owner,Platform p,int neighbor)
        {
            float angle=HubAngleQuality(owner,p,neighbor);
            // Existing and prospective area separation is scored by common A;
            // this term protects distinct branch directions without double-counting A.
            return angle;
        }
        float RingSegmentRadius(Vector2 a,Vector2 b)
        {
            Vector2 u=new Vector2((a.x-ringCenter.x)/ringRx,(a.y-ringCenter.y)/ringRy);
            Vector2 v=new Vector2((b.x-ringCenter.x)/ringRx,(b.y-ringCenter.y)/ringRy);
            Vector2 d=v-u;
            float t=d.sqrMagnitude>.00001f?Mathf.Clamp01(-Vector2.Dot(u,d)/d.sqrMagnitude):0;
            return (u+d*t).magnitude;
        }
        CycleSlice SliceFor(int owner,int neighbor)
        {
            if(cycleSlices==null)return null;
            if(neighbor>=0&&cyclePorts.TryGetValue(PortKey(owner,neighbor),out var port))return port;
            return cycleSlices[owner];
        }
        float SliceDistance(CycleSlice slice,Vector2 pos)
        {
            Vector2 q=Normalized(pos),a=Normalized(slice.Entry);
            float best=(q-a).sqrMagnitude;
            for(int i=1;i<=8;i++)
            {
                Vector2 b=Normalized(slice.Path.At(Mathf.Lerp(slice.Begin,slice.End,i/8f)));
                Vector2 d=b-a;
                float t=d.sqrMagnitude>.00001f?Mathf.Clamp01(Vector2.Dot(q-a,d)/d.sqrMagnitude):0;
                best=Mathf.Min(best,(q-a-d*t).sqrMagnitude);a=b;
            }
            return Mathf.Sqrt(best);
        }
        float SkeletonQuality(int parent,int owner,Platform p,int neighbor,int also)
        {
            var slice=SliceFor(owner,neighbor);
            if(slice==null)return 1f;
            float distance=SliceDistance(slice,p.position);
            float q=Falloff(Mathf.Max(0,distance-CycleCorridor),1.6f);
            // A segment which cuts across the inside of a curved corridor
            // should not win merely because its landing point is in the slice.
            if(r.Owners[parent]==owner&&r.Graph.Nodes[owner].Degree<3)
            {
                Vector2 mid=((Vector2)r.Terrain[parent].position+p.position)*.5f;
                q*=Falloff(Mathf.Max(0,SliceDistance(slice,mid)-CycleCorridor),1.2f);
            }
            // The terminal must approach its allocated exit, rather than
            // simply remaining somewhere inside a long region.
            if(neighbor>=0&&cyclePorts.ContainsKey(PortKey(owner,neighbor)))
                q*=Falloff(Mathf.Max(0,Distance(p.position,slice.Exit)-.65f),.7f);
            return Q(q);
        }
        float RingGrowthQuality(int parent,int owner,Platform p,int neighbor,int also)
        {
            if(!onOuterRing)return 1f;
            var a=r.Terrain[parent];
            Vector2 u=(Vector2)a.position-ringCenter,v=(Vector2)p.position-ringCenter;
            float aa=Mathf.Atan2(u.y/ringRy,u.x/ringRx)*Mathf.Rad2Deg;
            float bb=Mathf.Atan2(v.y/ringRy,v.x/ringRx)*Mathf.Rad2Deg;
            float turn=Mathf.DeltaAngle(aa,bb);
            float radius=RingSegmentRadius(a.position,p.position);
            if(also>=0)radius=Mathf.Min(radius,RingSegmentRadius(p.position,r.Terrain[also].position));
            return Q(SkeletonQuality(parent,owner,p,neighbor,also)
                *Falloff(Mathf.Max(0,.68f-radius),5f)
                *Falloff(Mathf.Max(0,5f-turn)/45f,1.3f));
        }
        float ChordedRingGrowthQuality(int parent,int owner,Platform p,int neighbor,int also)
        {
            return SkeletonQuality(parent,owner,p,neighbor,also);
        }
        float TopologyGrowthQuality(int parent,int owner,Platform p,bool field,int also,int portNeighbor)
        {
            if(field)return 1f;
            int neighbor=portNeighbor>=0?portNeighbor:activePortNeighbor;
            switch(r.Graph.Topology)
            {
                case RoomTopologyType.Separate:return SeparateGrowthQuality(parent,owner,p,neighbor);
                case RoomTopologyType.Convergence:return ConvergenceGrowthQuality(owner,p,neighbor);
                case RoomTopologyType.Branching:return BranchingGrowthQuality(parent,owner,p,neighbor);
                case RoomTopologyType.Ring:return RingGrowthQuality(parent,owner,p,neighbor,also);
                case RoomTopologyType.ChordedRing:return ChordedRingGrowthQuality(parent,owner,p,neighbor,also);
                default:return 1f;
            }
        }
        float TerrainQuality(int owner,Platform parent,Platform p,bool field)
        {
            // Later: actual upper/lower geometry and encounter demands.
            if(field||r.Graph.Nodes[owner].Type!=RoomV12NodeType.Area)return 1;
            float y=(p.position.y-parent.position.y)/uy,shape=1;
            switch(r.Preference[owner])
            {
                case PlannedTerrainType.Flat:shape=Falloff(Mathf.Abs(y),.8f);break;
                case PlannedTerrainType.Hill:shape=.65f+.35f*Mathf.Clamp01((y+1)*.5f);break;
                case PlannedTerrainType.Valley:shape=.65f+.35f*Mathf.Clamp01(((members[owner].Count<=1?-y:y)+1)*.5f);break;
                case PlannedTerrainType.Terrace:shape=Falloff(y-(members[owner].Count%2==0?.65f:0),.65f);break;
                case PlannedTerrainType.Uneven:shape=.65f+.35f*Mathf.Abs(y);break;
            }
            var b=Footprint(owner,p);var size=r.AreaSize[owner];
            float excess=Mathf.Max(0,b.width/Mathf.Max(1,size.x)-1.5f)+Mathf.Max(0,b.height/Mathf.Max(head,size.y)-1.5f);
            return Q(shape*Falloff(excess,.2f));
        }
        float ClosureQuality(Platform p,int also,int portNeighbor)
        {
            float c=1;
            if(arcDestination>=0)
            {
                float remaining=Mathf.Max(1,arcRemaining)*1.1f;
                if(arcLastDoor>=0&&portNeighbor==arcLastDoor)remaining=2.5f;
                c=Falloff(Mathf.Max(0,Distance(p.position,arcEnd)-remaining),1.2f);
            }
            if(also>=0)c*=MovementQuality(p,r.Terrain[also]);
            return Q(c);
        }
        float CandidateScore(int parent,int owner,Platform p,Vector2 direction,Vector2? target,bool field,int also,int portNeighbor)
        {
            var a=r.Terrain[parent];
            // log(product) is monotonic, avoids underflow, and is not an additive quality model.
            return .8f*Mathf.Log(MovementQuality(a,p))+1.6f*Mathf.Log(PlatformQuality(p))
                +Mathf.Log(GrowthQuality(a,p,direction,target,field))
                +SpecialGrowthWeight*Mathf.Log(TopologyGrowthQuality(parent,owner,p,field,also,portNeighbor))
                +(portNeighbor>=0?1.25f:.75f)*Mathf.Log(AreaQuality(owner,p,field,portNeighbor))
                +JointPortWeight*Mathf.Log(JointPortQuality(owner,p,field))
                +.55f*Mathf.Log(TerrainQuality(owner,a,p,field))
                +1.5f*Mathf.Log(ClosureQuality(p,also,portNeighbor))
                +Mathf.Log(1f-.025f*(float)rng.NextDouble());
        }
        bool TryPublishClosurePair(Platform port,int portOwner,int doorOwner,int destination,int parent,out int id)
        {
            id=-1;Platform witness=null;RoomSpatialHierarchy verified=null;
            var end=r.Terrain[destination];int width=Width(doorOwner);
            var half=maker.PlayerWidth*.5f+maker.CollisionMargin;
            var candidates=new List<Platform>();
            int minY=Mathf.Max(port.position.y,end.position.y)-rise;
            int maxY=Mathf.Min(port.position.y,end.position.y)+rise;
            for(int y=minY;y<=maxY;y++)
            {
                int dp=y-port.position.y,de=y-end.position.y;
                float rp=Mathf.Min(reach[dp+rise],reach[-dp+rise]);
                float re=Mathf.Min(reach[de+rise],reach[-de+rise]);
                // Intersection of allowable center intervals at this height.
                int lo=Mathf.CeilToInt(Mathf.Max(port.Bounds.xMin+2*half-rp-width+width/2,
                    end.Bounds.xMin+2*half-re-width+width/2));
                int hi=Mathf.FloorToInt(Mathf.Min(port.Bounds.xMax-2*half+rp+width/2,
                    end.Bounds.xMax-2*half+re+width/2));
                for(int x=lo;x<=hi;x++)
                {
                    var door=Make(doorOwner,new Vector2Int(x,y),width);
                    if(!Coarse(port,door)||!Coarse(end,door)||!MinimumJump(port,door)||!MinimumJump(end,door)||!Fits(door))continue;
                    var p=SolidRect(port);var b=SolidRect(door);
                    if(p.Overlaps(b))continue;
                    if(port.Bounds.Overlaps(new RectInt(door.Bounds.xMin,door.Bounds.yMax,door.width,head))||
                        door.Bounds.Overlaps(new RectInt(port.Bounds.xMin,port.Bounds.yMax,port.width,head)))continue;
                    if(!SeparationAllowed(door,destination)||!PortPairFits(port,door))continue;
                    candidates.Add(door);
                }
            }
            Vector2 mid=((Vector2)port.position+end.position)*.5f;
            candidates.Sort((a,b)=>Distance(a.position,mid).CompareTo(Distance(b.position,mid)));
            var tested=new HashSet<Vector2Int>();
            int portId=r.Terrain.Count,doorId=portId+1;
            r.Terrain.Add(port);
            try
            {
                for(int i=0,checks=0;i<candidates.Count&&checks<12;i++)
                {
                    var pos=candidates[i].position;
                    if(!tested.Add(new Vector2Int(Mathf.FloorToInt(pos.x/2f),pos.y)))continue;
                    checks++;
                    r.Terrain.Add(candidates[i]);
                    try
                    {
                        var preview=new RoomSpatialHierarchy();
                        for(int k=0;k<r.Terrain.Count;k++)
                            preview.PhysicalNodes.Add(new RoomSpatialHierarchy.PhysicalNode{Id=k,SavedPlatformIndex=k});
                        preview.Links.Add(new RoomSpatialHierarchy.PhysicalLink{A=parent,B=portId});
                        preview.Links.Add(new RoomSpatialHierarchy.PhysicalLink{A=portId,B=doorId});
                        preview.Links.Add(new RoomSpatialHierarchy.PhysicalLink{A=doorId,B=destination});
                        r.Checks++;
                        if(maker.TryReserveRegionAirspace(preview,r.Terrain,out _)){witness=candidates[i];verified=preview;break;}
                    }
                    finally{r.Terrain.RemoveAt(r.Terrain.Count-1);}
                }
            }
            finally{r.Terrain.RemoveAt(r.Terrain.Count-1);}
            if(verified==null)return false;
            id=r.Terrain.Count;
            Publish(port,portOwner,false);Publish(witness,doorOwner,false);
            r.Hierarchy.Links.AddRange(verified.Links);
            return true;
        }
        sealed class Choice { public int Parent;public Platform P;public float Score; }
        bool Grow(List<int> parents,int owner,Vector2 direction,Vector2? target,bool field,out int id,int also=-1,int portNeighbor=-1,int shortArcEnd=-1)
        {
            id=-1;var choices=new List<Choice>();int width=field?landing:Width(owner);
            PrepareJointPorts(owner,field);
            foreach(int parent in parents)
            {
                var a=r.Terrain[parent];var seen=new HashSet<Vector2Int>();
                Vector2 heading=Normalized(target.HasValue?target.Value-(Vector2)a.position:direction).normalized;
                // A shared parent's local goal must follow the port sector rather
                // than be pulled back toward a different parent's one-hop goal.
                if(parents.Count>1&&owner==activePortOwner&&activePortNeighbor>=0&&also<0&&!onOuterRing&&arcDestination<0&&Source(activePortNeighbor,owner)<0)
                    heading=Normalized(direction).normalized;
                if(heading.sqrMagnitude<.001f)heading=Normalized(direction).normalized;
                Vector2? localTarget=field?target:also>=0?target:LocalStepGoal(a,owner,width,heading);
                if(!field&&also<0&&target.HasValue&&cycleSlices!=null&&SliceFor(owner,activePortNeighbor)!=null)
                    localTarget=Vector2.Lerp(localTarget.Value,target.Value,.55f);
                int stride=Mathf.Max(1,rise/3);
                var heights=new SortedSet<int>{-rise,0,rise};
                if(localTarget.HasValue)heights.Add(Mathf.Clamp(Mathf.RoundToInt(localTarget.Value.y-a.position.y),-rise,rise));
                int singleHeight=Mathf.Clamp(Mathf.CeilToInt(singleRise*minJumpFraction),1,rise);
                heights.Add(singleHeight);heights.Add(-singleHeight);
                for(int h=-rise;h<=rise;h+=stride)heights.Add(h);
                if(also>=0||arcDestination>=0)
                    for(int h=-rise;h<=rise;h++)heights.Add(h);
                if(also>=0)
                {
                    var end=r.Terrain[also];float span=maker.PlayerWidth+2*maker.CollisionMargin;
                    for(int y=Mathf.Max(a.position.y,end.position.y)-rise;y<=Mathf.Min(a.position.y,end.position.y)+rise;y++)
                    {
                        int da=y-a.position.y,de=y-end.position.y;
                        float ra=Mathf.Min(reach[da+rise],reach[-da+rise]),re=Mathf.Min(reach[de+rise],reach[-de+rise]);
                        int lo=Mathf.CeilToInt(Mathf.Max(a.Bounds.xMin+span-ra-width+width/2,end.Bounds.xMin+span-re-width+width/2));
                        int hi=Mathf.FloorToInt(Mathf.Min(a.Bounds.xMax-span+ra+width/2,end.Bounds.xMax-span+re+width/2));
                        for(int x=lo;x<=hi;x++)
                        {
                            var p=Make(owner,new Vector2Int(x,y),width);
                            if(!Coarse(a,p)||!Coarse(end,p)||!SeparationAllowed(p,parent,also)||!Fits(p))continue;
                            choices.Add(new Choice{Parent=parent,P=p,Score=CandidateScore(parent,owner,p,direction,localTarget,field,also,portNeighbor)});
                        }
                    }
                    continue;
                }
                foreach(int dy in heights)
                for(int side=-1;side<=1;side+=2)
                {
                    float safe=Mathf.Min(reach[dy+rise],reach[-dy+rise]);
                    var fractions=new List<float>{.87f,.72f,.85f,.7f,.95f,1f,.6f,.5f,0f};
                    float minimum=Mathf.Min(singleReach[dy+rise],singleReach[-dy+rise])*minJumpFraction;
                    if(safe>.001f&&minimum<=safe)fractions.Add(Mathf.Min(1,(minimum+1f)/safe));

                    foreach(float fraction in fractions)
                    {
                        int gap=Mathf.Max(1,Mathf.FloorToInt(safe*fraction-maker.PlayerWidth-2*maker.CollisionMargin+.0001f));
                        if(fraction==0&&Mathf.Abs(dy)<head+1)continue;
                        int x=fraction==0?a.position.x+side*Mathf.Max(1,width/3):side>0?a.Bounds.xMax+gap+width/2:a.Bounds.xMin-gap-width+width/2;
                        var pos=new Vector2Int(x,a.position.y+dy);
                        if(!seen.Add(pos))continue;
                        var p=Make(owner,pos,width);
                        if(!Coarse(a,p)||(also>=0&&!Coarse(p,r.Terrain[also]))||!SeparationAllowed(p,parent,also)||!ForwardAllowed(parent,owner,p,field,portNeighbor,also)||!Fits(p))continue;
                        float score=CandidateScore(parent,owner,p,direction,localTarget,field,also,portNeighbor);
                        choices.Add(new Choice{Parent=parent,P=p,Score=score});
                    }
                }
            }
            choices.Sort((a,b)=>b.Score.CompareTo(a.Score));
            bool pair=portNeighbor>=0&&portNeighbor==arcLastDoor&&arcDestination>=0&&!field;
            if(!pair&&shortArcEnd>=0&&portNeighbor>=0&&!field)
            {
                // A short hub-Door-hub arc is a joint terminal/door constraint.
                // Do not publish an unconnectable terminal as a normal fallback.
                for(int i=0;i<choices.Count&&i<36;i++)
                    if(TryPublishClosurePair(choices[i].P,owner,portNeighbor,shortArcEnd,choices[i].Parent,out id))return true;
                return false;
            }
            int limit=pair?20:also>=0?64:36;
            for(int i=0;i<choices.Count&&i<limit;i++)
            {
                var c=choices[i];
                if(pair)
                {
                    if(TryPublishClosurePair(c.P,owner,portNeighbor,arcDestination,c.Parent,out id))return true;
                    continue;
                }
                if(Verify(c.Parent,c.P,owner,field,out id,also))return true;
            }
            return false;
        }
        long PortKey(int owner,int neighbor)=>((long)owner<<32)|(uint)neighbor;
        int Source(int owner,int neighbor)
        {
            if(r.Graph.Nodes[owner].Type!=RoomV12NodeType.Area)return r.AreaStarts[owner];
            return ports.TryGetValue(PortKey(owner,neighbor),out int p)?p:-1;
        }
        void RegisterPort(int owner,int neighbor,int id)
        {
            ports.Add(PortKey(owner,neighbor),id);
            r.Ports.Add(new V12Port{Owner=owner,Neighbor=neighbor,PhysicalId=id});
        }
        // Every outgoing edge gets its own newly grown terminal. No existing
        // anchor or transit platform is silently reclassified as an exit.
        bool GrowPorts(int owner,int incoming,int only=-1)
        {
            if(r.Graph.Nodes[owner].Type!=RoomV12NodeType.Area)return true;
            int start=r.AreaStarts[owner];
            var exits=neighbors[owner].FindAll(v=>v!=incoming);
            activePortOwner=owner;
            pendingPorts=exits.FindAll(v=>Source(owner,v)<0);
            int extra=Mathf.Max(0,r.MovementTarget[owner]-1-exits.Count);
            for(int j=0;j<exits.Count;j++)
            {
                int v=exits[j],last=start;
                if((only>=0&&v!=only)||Source(owner,v)>=0)continue;
                Vector2 origin=r.Terrain[start].position;
                Vector2 goal=r.Goals[v];
                var planned=SliceFor(owner,v);
                Vector2 d=planned!=null?Normalized(planned.Exit-origin):treeParents!=null&&treeParents[v]==owner?treeHeadings[v]:Normalized(goal-origin);
                if(d.sqrMagnitude<.001f)d=Vector2.right;
                d.Normalize();
                Vector2 direction=new Vector2(d.x*ux,d.y*uy).normalized;
                int steps=1+extra/Mathf.Max(1,exits.Count)+(j<extra%Mathf.Max(1,exits.Count)?1:0);
                if(r.Graph.Topology==RoomTopologyType.Separate)
                {
                    d=SeparateHeading(start,owner,d,steps+1);
                    if(treeParents!=null)treeHeadings[v]=d;
                }
                direction=new Vector2(d.x*ux,d.y*uy).normalized;
                activePortNeighbor=v;
                Vector2 target=origin+(LocalStepGoal(r.Terrain[start],owner,Width(owner),d)-origin)*steps;
                if(planned!=null)target=planned.Exit;
                int destination=Source(v,owner);
                if(destination>=0)target=r.Terrain[destination].position;

                for(int k=0;k<steps;k++)
                {
                    Vector2 aim=destination>=0||planned!=null||onOuterRing||arcDestination>=0?
                        Vector2.Lerp(r.Terrain[last].position,target,1f/Mathf.Max(1,steps-k)):
                        LocalStepGoal(r.Terrain[last],owner,Width(owner),d);
                    if(planned!=null&&destination<0)aim=planned.Path.At(Mathf.Lerp(planned.Begin,planned.End,(k+1f)/steps));
                    Vector2 dir=(aim-(Vector2)r.Terrain[last].position).normalized;
                    if(dir.sqrMagnitude<.001f)dir=direction;
                    int next;
                    // Share the existing connected Area at the start of each
                    // port branch. After its first hop retain the selected transit
                    // chain, so the allocated branch budget remains on the route.
                    var parents=k==0?AreaParents(owner):new List<int>{last};
                    if(destination<0&&planned==null&&!onOuterRing&&arcDestination<0)dir=direction;
                    if(destination>=0&&!onOuterRing&&k==steps-1&&
                        Grow(parents,owner,dir,aim,false,out next,destination,v))
                    {last=next;break;}
                    int shortArcEnd=-1;
                    if(k==steps-1&&chordLane!=null&&arcDestination<0&&r.Graph.Nodes[owner].Degree>=3&&r.Graph.Nodes[v].Type==RoomV12NodeType.Door&&r.AreaStarts[v]<0)
                        foreach(int other in neighbors[v])
                            if(other!=owner&&r.Graph.Nodes[other].Degree>=3)shortArcEnd=Source(other,v);
                    if(!Grow(parents,owner,dir,aim,false,out next,-1,k==steps-1?v:-1,shortArcEnd))
                    {
                        if(k==steps-1&&v==arcLastDoor&&arcDestination>=0)
                        {
                            bool repaired=false;
                            for(int extension=0;extension<2;extension++)
                            {
                                Vector2 closureGoal=arcEnd;
                                Vector2 toward=(closureGoal-(Vector2)r.Terrain[last].position).normalized;
                                if(!Grow(new List<int>{last},owner,toward,closureGoal,false,out int transit))break;
                                last=transit;
                                if(Grow(new List<int>{last},owner,toward,closureGoal,false,out next,-1,v))
                                {repaired=true;break;}
                            }
                            if(!repaired){Failure="closure port lookahead "+owner+"->"+v;return false;}
                        }
                        else {Failure="terminal port "+owner+"->"+v;return false;}
                    }
                    last=next;
                }
                // A closure terminal must end within reach of its reserved counterpart.
                // Extend only this branch, before registering its final platform.
                if(destination>=0)
                {
                    for(int k=0;k<6;k++)
                    {
                        bool perimeterOk=!onOuterRing||RingRadius(((Vector2)r.Terrain[last].position+r.Terrain[destination].position)*.5f)>=.55f;
                        if(perimeterOk&&Link(last,destination))break;
                        Vector2 aim=r.Terrain[destination].position;
                        if(!Grow(new List<int>{last},owner,(aim-(Vector2)r.Terrain[last].position).normalized,aim,false,out int next,-1,v))break;
                        last=next;
                    }
                }
                RegisterPort(owner,v,last);
                pendingPorts.Remove(v);
                activePortNeighbor=-1;
            }
            activePortOwner=-1;pendingPorts=null;jointPortOptions.Clear();
            if(exits.Count==0)ExpandArea(owner,start,Vector2.right,null);
            return true;
        }
        bool Enter(int prior,int owner,out int id)
        {
            id=-1;int from=Source(prior,owner);
            if(from<0){Failure="missing terminal port "+prior+"->"+owner;return false;}
            Vector2 goal=r.Goals[owner];
            if(treeParents!=null&&treeParents[owner]==prior)
            {
                if(r.Graph.Topology==RoomTopologyType.Separate&&r.Graph.Nodes[prior].Type!=RoomV12NodeType.Area)
                    treeHeadings[owner]=SeparateHeading(from,owner,treeHeadings[owner],Mathf.Max(1,r.MovementTarget[owner]));
                goal=LocalStepGoal(r.Terrain[from],owner,Width(owner),treeHeadings[owner]);
            }
            Vector2 dir=(goal-(Vector2)r.Terrain[from].position).normalized;
            if(dir.sqrMagnitude<.001f)dir=Vector2.right;
            if(!Grow(new List<int>{from},owner,dir,goal,false,out id))
            {Failure="port entry "+prior+"->"+owner;return false;}
            RebaseTree(owner,r.Terrain[id].position);
            return true;
        }
        public bool Build()
        {
            if(r.Graph.Topology!=RoomTopologyType.Ring&&r.Graph.Topology!=RoomTopologyType.ChordedRing)
                return BuildTree();
            if(r.Graph.Topology==RoomTopologyType.ChordedRing)return BuildChordFirst();
            r.GrowthRoot=r.Graph.EntryId;
            if(!PlanRing())return false;
            int entry=r.Graph.EntryId;
            Publish(Make(entry,Vector2Int.zero,Width(entry)),entry,false);
            r.Hierarchy.EntryPhysicalId=0;
            onOuterRing=true;
            if(!GrowPorts(entry,-1))return false;
            int stepIndex=0;
            int ringSteps=r.Graph.Growth.FindIndex(s=>s.Kind==RoomV12GrowthKind.Join);
            foreach(var step in r.Graph.Growth)
            {
                if(step.Kind==RoomV12GrowthKind.Seed){stepIndex++;continue;}
                bool join=step.Kind==RoomV12GrowthKind.Join;
                int last=step.NodeIds.Count-1;
                float angle=(stepIndex-1)*2.399963f+attempt*.71f;
                Vector2 direction=step.Kind==RoomV12GrowthKind.Extend?Vector2.right:
                    new Vector2(Mathf.Cos(angle),Mathf.Sin(angle));
                for(int k=1;k<=last;k++)
                {
                    int prior=step.NodeIds[k-1],owner=step.NodeIds[k];
                    if(join&&k==last)
                    {
                        onOuterRing=stepIndex<=ringSteps;
                        if(!Close(prior,owner))
                        {Failure="join step "+stepIndex+" "+prior+"->"+owner;return false;}
                        break;
                    }
                    onOuterRing=stepIndex<=ringSteps;
                    if(!Enter(prior,owner,out _))return false;
                    if(!GrowPorts(owner,prior))return false;
                }
                stepIndex++;
            }
            onOuterRing=false;
            return true;
        }
        List<int> OuterCycle()
        {
            var cycle=new List<int>{r.Graph.EntryId};
            int join=r.Graph.Growth.FindIndex(s=>s.Kind==RoomV12GrowthKind.Join);
            if(join<0)return null;
            for(int i=1;i<=join;i++)
            {
                var ids=r.Graph.Growth[i].NodeIds;
                for(int k=1;k<ids.Count-(i==join?1:0);k++)cycle.Add(ids[k]);
            }
            return cycle;
        }
        CyclePath SamplePath(Func<float,Vector2> curve)
        {
            var path=new CyclePath{Points=new Vector2[65],Lengths=new float[65]};
            for(int i=0;i<path.Points.Length;i++)
            {
                path.Points[i]=curve(i/64f);
                if(i>0)path.Lengths[i]=path.Lengths[i-1]+Distance(path.Points[i],path.Points[i-1]);
            }
            return path;
        }
        int CycleHops(int owner)=>r.Graph.Nodes[owner].Type==RoomV12NodeType.Area?
            Mathf.Max(2,r.MovementTarget[owner]):1;
        float SlotWeight(int owner,int hops)
        {
            // Width is additional occupied space, not another jump.
            return hops*(1f+.15f*Width(owner)/ux);
        }
        void StartCyclePlan()
        {
            r.Goals=new Vector2[members.Length];
            cycleSlices=new CycleSlice[members.Length];cyclePorts.Clear();
        }
        // Open paths include a start-hub port and (for outer arcs) an end-hub
        // port. The chord enters the second hub directly. Closed paths wrap.
        // Build the actual ordered platform slots first, then split by their
        // weighted normalized arc lengths, preserving each node's interval.
        float PathWeight(List<int> ids,bool closed,bool chord)
        {
            float total=0;
            for(int i=0;i<ids.Count;i++)
            {
                int hops=closed||i>0&&i<ids.Count-1?CycleHops(ids[i]):i==0?2:chord?0:1;
                total+=SlotWeight(ids[i],hops);
            }
            return Mathf.Max(.001f,total);
        }
        List<Platform> AllocatePath(List<int> ids,CyclePath path,bool closed,bool chord,bool save)
        {
            float total=PathWeight(ids,closed,chord),progress=0;
            var sample=new List<Platform>();
            for(int i=0;i<ids.Count;i++)
            {
                int owner=ids[i];
                bool first=!closed&&i==0,last=!closed&&i==ids.Count-1;
                int hops=first?2:last?chord?0:1:CycleHops(owner);
                float begin=progress/total;
                float unit=hops>0?SlotWeight(owner,hops)/hops/total:0;
                float end=begin+unit*Mathf.Max(0,hops-1);
                if(last&&!chord)
                {
                    // The outer arc terminates at the port, then at the hub.
                    var slice=new CycleSlice{Path=path,Begin=1f,End=begin};
                    sample.Add(Make(owner,Vector2Int.RoundToInt(path.At(begin)),Width(owner)));
                    sample.Add(Make(owner,Vector2Int.RoundToInt(path.At(1)),Width(owner)));
                    if(save)cyclePorts[PortKey(owner,ids[i-1])]=slice;
                }
                else
                {
                    for(int k=0;k<Mathf.Max(1,hops);k++)
                        sample.Add(Make(owner,Vector2Int.RoundToInt(path.At(begin+unit*k)),Width(owner)));
                    if(save)
                    {
                        var slice=new CycleSlice{Path=path,Begin=begin,End=end};
                        if(!first&&!last)
                        {
                            cycleSlices[owner]=slice;r.Goals[owner]=slice.Entry;
                        }
                        if(first||last)r.Goals[owner]=path.At(first?0:1);
                        if(!last)
                        {
                            int next=ids[(i+1)%ids.Count];
                            if(r.Graph.Nodes[owner].Type==RoomV12NodeType.Area)
                                cyclePorts[PortKey(owner,next)]=slice;
                        }
                    }
                }
                progress+=SlotWeight(owner,hops);
            }
            if(closed)sample.Add(sample[0]);
            return sample;
        }
        // This is a cheap planning estimate, not exact jump verification.
        // Score both lower and upper jump bounds at each sampled slot, and
        // discourage non-neighbor platforms from occupying the same space.
        float SkeletonPlanCost(List<Platform> sample,bool closed)
        {
            float cost=0;
            for(int i=1;i<sample.Count;i++)
            {
                var a=sample[i-1];var b=sample[i];
                if(!Coarse(a,b))cost+=3f+Mathf.Max(0,Distance(a.position,b.position)-1f);
                else if(!MinimumJump(a,b))cost+=2f;
                else cost+=.35f*(1-MovementQuality(a,b));
            }
            int count=sample.Count-(closed?1:0);
            for(int i=0;i<count;i++)for(int j=0;j<i-1;j++)
            {
                if(closed&&i==count-1&&j==0)continue;
                float d=SingleSpacing(SolidRect(sample[i]),SolidRect(sample[j]));
                cost+=Mathf.Pow(Mathf.Max(0,1-d),2);
            }
            return cost/Mathf.Max(1,sample.Count-1);
        }
        bool PlanRing()
        {
            var cycle=OuterCycle();
            if(cycle==null||cycle.Count<3){Failure="cycle skeleton missing";return false;}
            StartCyclePlan();
            float total=PathWeight(cycle,true,false);
            float phase=attempt*.8f;
            float baseX=Mathf.Max(ux*.65f,total*ux*.55f/(2*Mathf.PI));
            float baseY=Mathf.Max(uy*1.25f,total*uy*.7f/(2*Mathf.PI));
            CyclePath best=null;float bestCost=float.PositiveInfinity;
            foreach(float scale in new[]{.85f,1f,1.15f,1.3f})
            foreach(float aspect in new[]{.85f,1f,1.15f})
            {
                float rx=baseX*scale*aspect*(1f-attempt*.035f);
                float ry=baseY*scale/aspect*(1f-attempt*.035f);
                Vector2 center=-new Vector2(rx*Mathf.Cos(phase),ry*Mathf.Sin(phase));
                var path=SamplePath(t=>center+new Vector2(rx*Mathf.Cos(phase+2*Mathf.PI*t),ry*Mathf.Sin(phase+2*Mathf.PI*t)));
                float cost=SkeletonPlanCost(AllocatePath(cycle,path,true,false,false),true)
                    +.04f*Mathf.Abs(Mathf.Log(rx/ry));
                if(cost<bestCost){bestCost=cost;best=path;ringRx=rx;ringRy=ry;ringCenter=center;}
            }
            AllocatePath(cycle,best,true,false,true);
            return true;
        }
        CyclePath ArcSkeleton(Vector2 start,Vector2 end,float height,float side)
        {
            Vector2 d=Normalized(end-start).normalized;
            if(d.sqrMagnitude<.001f)d=Vector2.right;
            Vector2 normal=new Vector2(-d.y,d.x);
            if(normal.y<0)normal=-normal;
            // A polygonal arch gives each outer path an independent width and
            // height, including very short arcs. Sampling uses true arc length.
            Vector2 offset=new Vector2(normal.x*ux,normal.y*uy)*(height*side);
            Vector2 q1=Vector2.Lerp(start,end,.23f)+offset,q2=Vector2.Lerp(start,end,.77f)+offset;
            return SamplePath(t=>t<.25f?Vector2.Lerp(start,q1,t*4):
                t<.75f?Vector2.Lerp(q1,q2,(t-.25f)*2):Vector2.Lerp(q2,end,(t-.75f)*4));
        }
        CyclePath BestArc(List<int> ids,Vector2 start,Vector2 end,float side)
        {
            float length=PathWeight(ids,false,false),span=Distance(start,end);
            float height=Mathf.Max(.65f,(length-span)*.35f);
            CyclePath best=null;float bestCost=float.PositiveInfinity;
            foreach(float scale in new[]{.65f,.9f,1.15f,1.4f})
            {
                var path=ArcSkeleton(start,end,height*scale,side);
                float cost=SkeletonPlanCost(AllocatePath(ids,path,false,false,false),false);
                if(cost<bestCost){bestCost=cost;best=path;}
            }
            return best;
        }
        bool BuildChordFirst()
        {
            var chord=r.Graph.Growth[r.Graph.Growth.Count-1].NodeIds;
            int a=chord[0],b=chord[chord.Count-1];
            var outer=OuterCycle();
            if(outer==null){Failure="chord outer cycle missing";return false;}
            int ai=outer.IndexOf(a),bi=outer.IndexOf(b);
            if(ai<0||bi<0||a==b){Failure="chord endpoints missing";return false;}
            var upper=new List<int>{a};var lower=new List<int>{a};
            for(int i=(ai+1)%outer.Count;i!=bi;i=(i+1)%outer.Count)upper.Add(outer[i]);
            for(int i=(ai+outer.Count-1)%outer.Count;i!=bi;i=(i+outer.Count-1)%outer.Count)lower.Add(outer[i]);
            upper.Add(b);lower.Add(b);
            StartCyclePlan();r.GrowthRoot=a;
            chordLane=new int[members.Length];
            foreach(int v in upper)chordLane[v]=1;
            foreach(int v in lower)chordLane[v]=-1;
            foreach(int v in chord)chordLane[v]=0;
            chordLane[a]=chordLane[b]=2;
            float shortest=Mathf.Min(PathWeight(chord,false,true),
                Mathf.Min(PathWeight(upper,false,false),PathWeight(lower,false,false)));
            CyclePath bestChord=null,bestUpper=null,bestLower=null;
            float bestCost=float.PositiveInfinity;
            float sign=attempt%2==0?1:-1;
            foreach(float scale in new[]{.55f,.7f,.85f,1f})
            foreach(float tilt in new[]{0f,.25f,-.25f})
            {
                Vector2 end=new Vector2(sign*ux*shortest*scale,uy*shortest*tilt);
                var central=SamplePath(t=>end*t);
                var u=BestArc(upper,Vector2.zero,end,1);
                var l=BestArc(lower,Vector2.zero,end,-1);
                float cost=SkeletonPlanCost(AllocatePath(chord,central,false,true,false),false)
                    +SkeletonPlanCost(AllocatePath(upper,u,false,false,false),false)
                    +SkeletonPlanCost(AllocatePath(lower,l,false,false,false),false);
                if(cost<bestCost){bestCost=cost;bestChord=central;bestUpper=u;bestLower=l;}
            }
            AllocatePath(chord,bestChord,false,true,true);
            AllocatePath(upper,bestUpper,false,false,true);
            AllocatePath(lower,bestLower,false,false,true);
            Publish(Make(a,Vector2Int.zero,Width(a)),a,false);
            // Reserve budgets using all exits in their original order; only
            // materialize the chord port until both real hub anchors exist.
            neighbors[a].Remove(chord[1]);neighbors[a].Insert(0,chord[1]);
            if(!GrowPorts(a,-1,chord[1]))return false;
            for(int i=1;i<chord.Count;i++)
            {
                int prior=chord[i-1],owner=chord[i];
                if(!Enter(prior,owner,out _))return false;
                if(owner!=b&&!GrowPorts(owner,prior))return false;
            }
            // Fit the already allocated outer corridors to the actual hub
            // anchors. This is before either outer port is committed.
            Vector2 start=r.Terrain[r.AreaStarts[a]].position,endActual=r.Terrain[r.AreaStarts[b]].position;
            AllocatePath(upper,BestArc(upper,start,endActual,1),false,false,true);
            AllocatePath(lower,BestArc(lower,start,endActual,-1),false,false,true);
            List<int> first=upper,second=lower;
            if(PathWeight(lower,false,false)<PathWeight(upper,false,false)){first=lower;second=upper;}
            int incoming=chord[chord.Count-2];
            foreach(var ids in new[]{first,second})
            {
                if(!GrowPorts(a,-1,ids[1])||!GrowPorts(b,incoming,ids[ids.Count-2]))return false;
                if(!RealizeOuterArc(ids))return false;
            }
            r.Hierarchy.EntryPhysicalId=r.AreaStarts[r.Graph.EntryId];
            return true;
        }
        bool RealizeOuterArc(List<int> ids)
        {
            int first=Source(ids[0],ids[1]),last=Source(ids[ids.Count-1],ids[ids.Count-2]);
            if(first<0||last<0){Failure="missing arc endpoints";return false;}
            arcEnd=r.Terrain[last].position;arcDestination=last;
            // Keep the allocated corridor. Only the remaining reach and the
            // actual terminal anchors are updated during realization.
            for(int i=1;i<ids.Count-1;i++)
            {
                int prior=ids[i-1],owner=ids[i],from=Source(prior,owner);
                if(from<0){Failure="missing arc source";return false;}
                arcRemaining=1;arcLastDoor=i==ids.Count-3&&r.Graph.Nodes[ids[i+1]].Type==RoomV12NodeType.Door?ids[i+1]:-1;
                for(int k=i;k<ids.Count-1;k++)arcRemaining+=CycleHops(ids[k]);
                bool final=i==ids.Count-2;
                if(final&&r.Graph.Nodes[owner].Type!=RoomV12NodeType.Area)
                {
                    if(r.AreaStarts[owner]>=0)
                    {
                        if(!Link(from,r.AreaStarts[owner])||!Link(r.AreaStarts[owner],last))
                        {Failure="verified closure pair lost "+owner;return false;}
                        continue;
                    }
                    Vector2 goal=r.Goals[owner];
                    if(!Grow(new List<int>{from},owner,(goal-(Vector2)r.Terrain[from].position).normalized,goal,false,out _,last))
                    {Failure="dual endpoint door "+prior+"->"+owner+"->"+ids[ids.Count-1];return false;}
                }
                else if(!Enter(prior,owner,out _)||!GrowPorts(owner,prior))return false;
            }
            arcDestination=-1;arcRemaining=0;arcLastDoor=-1;
            if(!Close(ids[ids.Count-2],ids[ids.Count-1]))
            {Failure="chord arc closure "+ids[ids.Count-2]+"->"+ids[ids.Count-1];return false;}
            return true;
        }
        // Small deterministic core-first tree experiment. Logical entry stays
        // unchanged; only the order of physical realization changes.
        void ExpandArea(int owner,int last,Vector2 direction,Vector2? target)
        {
            int count=r.MovementTarget[owner];
            while(members[owner].Count<count)
            {
                Vector2 dir=target.HasValue?(target.Value-(Vector2)r.Terrain[last].position).normalized:direction;
                if(dir.sqrMagnitude<.001f)dir=direction;
                var parents=AreaParents(owner);
                if(!Grow(parents,owner,dir,target,false,out int next)&&
                    !Grow(parents,owner,dir,null,false,out next))break;
                last=next;
            }
        }
        bool BuildTree()
        {
            int n=r.Graph.Nodes.Count,root=r.Graph.EntryId;
            foreach(var node in r.Graph.Nodes)
                if(node.Type==RoomV12NodeType.Area&&node.Degree>=3&&
                    (r.Graph.Nodes[root].Degree<3||node.Degree>r.Graph.Nodes[root].Degree))
                    root=node.Id;
            r.GrowthRoot=root;
            var adj=new List<int>[n];
            for(int i=0;i<n;i++)adj[i]=new List<int>();
            foreach(var e in r.Graph.Edges){adj[e.A].Add(e.B);adj[e.B].Add(e.A);}
            var parent=new int[n];var depth=new int[n];
            for(int i=0;i<n;i++)parent[i]=-2;
            parent[root]=-1;
            var order=new List<int>{root};
            for(int k=0;k<order.Count;k++)
                foreach(int v in adj[order[k]])if(parent[v]==-2)
                {parent[v]=order[k];depth[v]=depth[order[k]]+1;order.Add(v);}
            // Soft goals only. Reserve different angular sectors at each fork;
            // no disconnected physical door or hub is preplaced.
            r.Goals=new Vector2[n];
            var headings=new Vector2[n];headings[root]=Vector2.right;
            treeParents=parent;treeHeadings=headings;
            float span=Mathf.Max(landing+2,Mathf.Max(ux*.82f,singleGapX)+landing);
            foreach(int u in order)
            {
                var children=adj[u].FindAll(v=>parent[v]==u);
                children.Sort((a,b)=>r.Graph.Nodes[b].Degree.CompareTo(r.Graph.Nodes[a].Degree));
                float heading=Mathf.Atan2(headings[u].y,headings[u].x);
                for(int j=0;j<children.Count;j++)
                {
                    int v=children[j];
                    float angle=u==root&&children.Count>1?
                        attempt*.65f+j*2*Mathf.PI/children.Count:
                        heading+(children.Count==1?(float)(new SeededRandom(r.Graph.Nodes[v].Seed).NextDouble()-.5)*.65f:Mathf.PI+(j+1)*2*Mathf.PI/(children.Count+1));
                    headings[v]=new Vector2(Mathf.Cos(angle),Mathf.Sin(angle));
                    float length=Mathf.Max(1,(r.MovementTarget[u]+r.MovementTarget[v])*.5f);
                    r.Goals[v]=r.Goals[u]+new Vector2(headings[v].x*span,headings[v].y*uy*.85f)*length;
                }
            }
            treePlan=(Vector2[])r.Goals.Clone();
            // Prefer the path to another junction, but always respect parent
            // dependencies. Intermediate Areas grow normally.
            var core=new bool[n];
            foreach(var node in r.Graph.Nodes)if(node.Type==RoomV12NodeType.Area&&node.Degree>=3)
                for(int v=node.Id;v>=0&&!core[v];v=parent[v])core[v]=true;
            Publish(Make(root,Vector2Int.zero,Width(root)),root,false);
            if(!GrowPorts(root,-1))return false;
            var done=new bool[n];done[root]=true;
            for(int count=1;count<n;count++)
            {
                int owner=-1;
                foreach(int v in order)
                {
                    if(done[v]||parent[v]<0||!done[parent[v]])continue;
                    if(owner<0||(core[v]&&!core[owner])||
                        (core[v]==core[owner]&&depth[v]<depth[owner]))owner=v;
                }
                if(owner<0){Failure="core growth dependencies";return false;}
                int prior=parent[owner];
                if(!Enter(prior,owner,out _))return false;
                if(!GrowPorts(owner,prior))return false;
                done[owner]=true;
            }
            r.Hierarchy.EntryPhysicalId=members[r.Graph.EntryId][0];
            return true;
        }
        bool Close(int from,int to)
        {
            int a=Source(from,to),b=Source(to,from);
            if(a<0||b<0)return false;
            if(onOuterRing&&RingSegmentRadius(r.Terrain[a].position,r.Terrain[b].position)<.55f)return false;
            return Link(a,b);
        }
        public bool ValidatePhysical()
        {
            foreach(var node in r.Graph.Nodes)if(members[node.Id].Count==0)return false;
            foreach(var edge in r.Graph.Edges)
                if(!r.Hierarchy.Links.Exists(l=>(r.Owners[l.A]==edge.A&&r.Owners[l.B]==edge.B)||
                    (r.Owners[l.A]==edge.B&&r.Owners[l.B]==edge.A)))return false;
            foreach(var l in r.Hierarchy.Links)
                {
                if(!l.BidirectionalVerified||l.ReservedAirCells.Count==0)return false;
                if(!MinimumJump(r.Terrain[l.A],r.Terrain[l.B])){Failure="minimum jump "+l.A+"->"+l.B;return false;}
            }
            for(int i=0;i<r.Terrain.Count;i++)for(int j=0;j<i;j++)
                if(SingleSpacing(SolidRect(r.Terrain[i]),SolidRect(r.Terrain[j]))+.0001f<1f){Failure="minimum spacing "+j+"->"+i;return false;}
            // Every main platform in an Area must be reachable from its entry
            // through same-owner main links. A shared hub cannot be disconnected.
            foreach(var node in r.Graph.Nodes)
            {
                if(node.Type!=RoomV12NodeType.Area)continue;
                int owner=node.Id,entry=r.AreaStarts[owner];
                var reached=new HashSet<int>{entry};var queue=new Queue<int>();queue.Enqueue(entry);
                while(queue.Count>0)
                {
                    int from=queue.Dequeue();
                    foreach(var l in r.Hierarchy.Links)
                    {
                        int to=l.A==from?l.B:l.B==from?l.A:-1;
                        if(to>=0&&r.Owners[to]==owner&&!r.Field[to]&&reached.Add(to))queue.Enqueue(to);
                    }
                }
                foreach(int id in members[owner])
                    if(r.Owners[id]==owner&&!r.Field[id]&&!reached.Contains(id))
                    {Failure="disconnected area backbone "+owner+" platform "+id;return false;}
            }
            var portIds=new HashSet<int>();
            foreach(var p in r.Ports)
            {
                if(p.PhysicalId==r.AreaStarts[p.Owner]||r.Owners[p.PhysicalId]!=p.Owner||r.Field[p.PhysicalId]||!portIds.Add(p.PhysicalId))return false;
                if(!r.Hierarchy.Links.Exists(l=>(l.A==p.PhysicalId&&r.Owners[l.B]==p.Neighbor)||(l.B==p.PhysicalId&&r.Owners[l.A]==p.Neighbor)))return false;
            }
            long budget=0;
            for(int i=0;i<r.Budget.Length;i++)
            {
                if(r.MainBudget[i]+r.FieldBudget[i]!=r.Budget[i])return false;
                budget+=r.Budget[i];
            }
            return budget+r.UnallocatedBudget==r.RoomBudget;
        }
        public void ResolveFieldMembership()
        {
            // A field surface remains owned by its growing Area. If its actual
            // occupied/clearance cells intersect another Area and a verified
            // physical link connects them, add shared membership, not a new node.
            for(int i=0;i<r.Terrain.Count;i++)
            {
                if(!r.Field[i])continue;
                var p=r.Terrain[i];var b=p.Bounds;
                var space=new RectInt(b.xMin,b.yMin,b.width,b.height+head);
                foreach(var region in r.Hierarchy.Regions)
                {
                    if(region.Id==r.Owners[i]||r.Graph.Nodes[region.Id].Type!=RoomV12NodeType.Area)continue;
                    bool overlaps=region.Cells.Exists(c=>c.Overlaps(space));
                    if(!overlaps)continue;
                    bool linked=r.Hierarchy.Links.Exists(l=>
                        (l.A==i&&region.PhysicalNodeIds.Contains(l.B))||
                        (l.B==i&&region.PhysicalNodeIds.Contains(l.A)));
                    if(!linked)continue;
                    region.PhysicalNodeIds.Add(i);region.Cells.Add(space);
                    r.Hierarchy.PhysicalNodes[i].RegionIds.Add(region.Id);
                    p.terrainRegionIds.Add(region.Id);
                }
            }
        }
        public void AddFields()
        {
            // Provisional allocation; field costs and shortcut redistribution are later stages.
            foreach(var node in r.Graph.Nodes)
            {
                if(node.Type!=RoomV12NodeType.Area)continue;
                int count=Mathf.Min(4,r.FieldBudget[node.Id]/3);
                for(int k=0;k<count;k++)
                {
                    float a=(float)rng.NextDouble()*Mathf.PI*2;
                    if(!Grow(members[node.Id],node.Id,new Vector2(Mathf.Cos(a),Mathf.Sin(a)),null,true,out int id))break;
                    // Optional extra connections are validated against the actual geometry.
                    for(int j=0;j<id;j++)
                        if(r.Owners[j]!=node.Id&&Link(id,j))break;
                }
            }
        }
    }
}
#endif

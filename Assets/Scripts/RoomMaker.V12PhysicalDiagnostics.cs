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
        readonly Vector2[] ringExit;
        readonly List<int>[] neighbors;
        readonly Dictionary<long,int> ports=new Dictionary<long,int>();
        int arcDestination=-1,arcRemaining,arcLastDoor=-1;
        Vector2 arcOrigin,arcEnd,arcNormal;
        float arcSide;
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
            ringExit=new Vector2[members.Length];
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
        Vector2 StepOffset(Vector2 heading,int fromWidth,int toWidth)
        {
            float x=Mathf.Max(singleGapX,ux*.82f-maker.PlayerWidth-2*maker.CollisionMargin);
            return new Vector2(heading.x*(x+(fromWidth+toWidth)*.5f),heading.y*uy*.85f);
        }
        bool ForwardAllowed(int parent,int owner,Platform p,bool field,int portNeighbor,int also)
        {
            if(field||also>=0)return true; // closure uses the two actual endpoints
            int prior=r.Owners[parent];
            if(treeParents!=null)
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
            float g=1;
            if(target.HasValue)
            {
                float scale=Mathf.Max(1,Distance(parent.position,target.Value)*.45f);
                g=Falloff(Distance(p.position,target.Value)/scale,.95f);
            }
            else if(!field&&direction.sqrMagnitude>.001f)
                g=Q(.5f+.5f*Vector2.Dot(Normalized((Vector2)p.position-parent.position).normalized,Normalized(direction).normalized));
            if(onOuterRing&&!field)
            {
                g*=Falloff(Mathf.Abs(RingRadius(p.position)-1),1.8f);
                g*=Falloff(Mathf.Max(0,.65f-RingRadius(((Vector2)parent.position+p.position)*.5f)),6f);
            }
            if(arcDestination>=0&&!field)
            {
                float side=Vector2.Dot(Normalized((Vector2)p.position-arcOrigin),arcNormal)*arcSide;
                g*=Falloff(Mathf.Max(0,-side),1.5f);
            }
            return Q(g);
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
                +(portNeighbor>=0?1.25f:.75f)*Mathf.Log(AreaQuality(owner,p,field,portNeighbor))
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
                    if(!SeparationAllowed(door,destination))continue;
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
        bool Grow(List<int> parents,int owner,Vector2 direction,Vector2? target,bool field,out int id,int also=-1,int portNeighbor=-1)
        {
            id=-1;var choices=new List<Choice>();int width=field?landing:Width(owner);
            foreach(int parent in parents)
            {
                var a=r.Terrain[parent];var seen=new HashSet<Vector2Int>();
                int stride=Mathf.Max(1,rise/3);
                var heights=new SortedSet<int>{-rise,0,rise};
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
                            choices.Add(new Choice{Parent=parent,P=p,Score=CandidateScore(parent,owner,p,direction,target,field,also,portNeighbor)});
                        }
                    }
                    continue;
                }
                foreach(int dy in heights)
                for(int side=-1;side<=1;side+=2)
                {
                    float safe=Mathf.Min(reach[dy+rise],reach[-dy+rise]);
                    var fractions=new List<float>{.85f,.7f,.95f,1f,.6f,.5f,0f};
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
                        float score=CandidateScore(parent,owner,p,direction,target,field,also,portNeighbor);
                        choices.Add(new Choice{Parent=parent,P=p,Score=score});
                    }
                }
            }
            choices.Sort((a,b)=>b.Score.CompareTo(a.Score));
            bool pair=portNeighbor>=0&&portNeighbor==arcLastDoor&&arcDestination>=0&&!field;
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
        bool GrowPorts(int owner,int incoming)
        {
            if(r.Graph.Nodes[owner].Type!=RoomV12NodeType.Area)return true;
            int start=r.AreaStarts[owner];
            var exits=neighbors[owner].FindAll(v=>v!=incoming);
            int extra=Mathf.Max(0,r.MovementTarget[owner]-1-exits.Count);
            for(int j=0;j<exits.Count;j++)
            {
                int v=exits[j],last=start;
                Vector2 origin=r.Terrain[start].position;
                Vector2 goal=r.Goals[v];
                Vector2 d=treeParents!=null&&treeParents[v]==owner?treeHeadings[v]:Normalized(goal-origin);
                if(d.sqrMagnitude<.001f)d=Vector2.right;
                d.Normalize();
                Vector2 direction=new Vector2(d.x*ux,d.y*uy).normalized;
                int steps=1+extra/Mathf.Max(1,exits.Count)+(j<extra%Mathf.Max(1,exits.Count)?1:0);
                Vector2 target=origin+StepOffset(d,Width(owner),Width(owner))*steps;
                if(onOuterRing&&exits.Count==1)target=ringExit[owner];
                int destination=Source(v,owner);
                if(destination>=0)target=r.Terrain[destination].position;

                for(int k=0;k<steps;k++)
                {
                    Vector2 aim=Vector2.Lerp(origin,target,(k+1f)/steps);
                    Vector2 dir=(aim-(Vector2)r.Terrain[last].position).normalized;
                    if(dir.sqrMagnitude<.001f)dir=direction;
                    int next;
                    if(destination>=0&&!onOuterRing&&k==steps-1&&
                        Grow(new List<int>{last},owner,dir,aim,false,out next,destination,v))
                    {last=next;break;}
                    if(!Grow(new List<int>{last},owner,dir,aim,false,out next,-1,k==steps-1?v:-1))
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
            }
            if(exits.Count==0)ExpandArea(owner,start,Vector2.right,null);
            return true;
        }
        bool Enter(int prior,int owner,out int id)
        {
            id=-1;int from=Source(prior,owner);
            if(from<0){Failure="missing terminal port "+prior+"->"+owner;return false;}
            Vector2 goal=r.Goals[owner];
            if(treeParents!=null&&treeParents[owner]==prior)
                goal=(Vector2)r.Terrain[from].position+StepOffset(treeHeadings[owner],r.Terrain[from].width,Width(owner));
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
            PlanRing();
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
        // The logical graph remains unchanged. The final Join is the chord;
        // realize it first, then the two disjoint outer arcs.
        bool BuildChordFirst()
        {
            var chord=r.Graph.Growth[r.Graph.Growth.Count-1].NodeIds;
            int a=chord[0],b=chord[chord.Count-1];
            var outer=new List<int>{r.Graph.EntryId};
            int firstJoin=r.Graph.Growth.FindIndex(s=>s.Kind==RoomV12GrowthKind.Join);
            for(int i=1;i<=firstJoin;i++)
            {
                var ids=r.Graph.Growth[i].NodeIds;
                for(int k=1;k<ids.Count-(i==firstJoin?1:0);k++)outer.Add(ids[k]);
            }
            int ai=outer.IndexOf(a),bi=outer.IndexOf(b);
            if(ai<0||bi<0){Failure="chord endpoints missing";return false;}
            var upper=new List<int>{a};var lower=new List<int>{a};
            for(int i=(ai+1)%outer.Count;i!=bi;i=(i+1)%outer.Count)upper.Add(outer[i]);
            for(int i=(ai+outer.Count-1)%outer.Count;i!=bi;i=(i+outer.Count-1)%outer.Count)lower.Add(outer[i]);
            upper.Add(b);lower.Add(b);
            r.GrowthRoot=a;r.Goals=new Vector2[members.Length];
            float length=Mathf.Max(ux,Mathf.Min(chord.Count-1,Mathf.Min(upper.Count-1,lower.Count-1))*ux*.65f);
            float sign=attempt%2==0?1:-1;
            for(int i=0;i<chord.Count;i++)r.Goals[chord[i]]=new Vector2(sign*length*i/(chord.Count-1),0);
            void Arc(List<int> ids,float side)
            {
                float height=Mathf.Max(uy*2,(ids.Count-1)*uy*.55f);
                for(int i=1;i<ids.Count-1;i++)
                {
                    float t=i/(float)(ids.Count-1);
                    r.Goals[ids[i]]=new Vector2(sign*length*t,side*height*Mathf.Sin(Mathf.PI*t));
                }
            }
            Arc(upper,1);Arc(lower,-1);
            Publish(Make(a,Vector2Int.zero,Width(a)),a,false);
            // Prioritize the chord branch, keeping its two outer ports distinct.
            neighbors[a].Remove(chord[1]);neighbors[a].Insert(0,chord[1]);
            if(!GrowPorts(a,-1))return false;
            if(!RealizePath(chord,false))return false;
            if(!RealizeOuterArc(upper,1)||!RealizeOuterArc(lower,-1))return false;
            r.Hierarchy.EntryPhysicalId=r.AreaStarts[r.Graph.EntryId];
            return true;
        }
        // Replan the arc after its two real endpoint ports exist. A last Door
        // must be reachable from both sides before it is published.
        bool RealizeOuterArc(List<int> ids,float side)
        {
            int first=Source(ids[0],ids[1]),last=Source(ids[ids.Count-1],ids[ids.Count-2]);
            if(first<0||last<0){Failure="missing arc endpoints";return false;}
            arcOrigin=r.Terrain[first].position;arcEnd=r.Terrain[last].position;
            Vector2 axis=Normalized(arcEnd-arcOrigin).normalized;
            if(axis.sqrMagnitude<.001f)axis=Vector2.right;
            arcNormal=new Vector2(-axis.y,axis.x);
            // Use the actual hub axis for a consistent upper/lower orientation.
            Vector2 hubAxis=Normalized((Vector2)r.Terrain[r.AreaStarts[ids[ids.Count-1]]].position-r.Terrain[r.AreaStarts[ids[0]]].position);
            if(Vector2.Dot(arcNormal,new Vector2(-hubAxis.y,hubAxis.x))<0)arcNormal=-arcNormal;
            // Both arcs use the same world-up convention as the initial plan.
            if(hubAxis.x<0)arcNormal=-arcNormal;
            arcSide=side;arcDestination=last;
            float height=Mathf.Max(1f,(ids.Count-2)*.45f)*(1f-.07f*attempt);
            for(int i=1;i<ids.Count-1;i++)
            {
                float t=i/(float)(ids.Count-1);
                Vector2 offset=arcNormal*(side*height*Mathf.Sin(Mathf.PI*t));
                r.Goals[ids[i]]=Vector2.Lerp(arcOrigin,arcEnd,t)+new Vector2(offset.x*ux,offset.y*uy);
            }
            for(int i=1;i<ids.Count-1;i++)
            {
                int prior=ids[i-1],owner=ids[i];
                int from=Source(prior,owner);
                if(from<0){Failure="missing arc source";return false;}
                arcRemaining=1;
                arcLastDoor=i==ids.Count-3&&r.Graph.Nodes[ids[i+1]].Type==RoomV12NodeType.Door?ids[i+1]:-1;
                for(int k=i;k<ids.Count-1;k++)arcRemaining+=Mathf.Max(1,r.MovementTarget[ids[k]]);
                bool final=i==ids.Count-2;
                if(final&&r.Graph.Nodes[owner].Type!=RoomV12NodeType.Area)
                {
                    Vector2 goal=Vector2.Lerp(r.Terrain[from].position,arcEnd,.5f);
                    if(r.AreaStarts[owner]>=0)
                    {
                        if(!Link(from,r.AreaStarts[owner])||!Link(r.AreaStarts[owner],last))
                        {Failure="verified closure pair lost "+owner;return false;}
                        continue;
                    }
                    if(!Grow(new List<int>{from},owner,(goal-(Vector2)r.Terrain[from].position).normalized,
                        goal,false,out _,last))
                    {Failure="dual endpoint door "+prior+"->"+owner+"->"+ids[ids.Count-1];return false;}
                }
                else if(!Enter(prior,owner,out _)||!GrowPorts(owner,prior))return false;
            }
            arcDestination=-1;arcRemaining=0;arcLastDoor=-1;
            if(!Close(ids[ids.Count-2],ids[ids.Count-1]))
            {Failure="chord arc closure "+ids[ids.Count-2]+"->"+ids[ids.Count-1];return false;}
            return true;
        }
        bool RealizePath(List<int> ids,bool close)
        {
            for(int i=1;i<ids.Count;i++)
            {
                int prior=ids[i-1],owner=ids[i];
                if(close&&i==ids.Count-1)
                {
                    if(!Close(prior,owner)){Failure="chord arc closure "+prior+"->"+owner;return false;}
                }
                else if(!Enter(prior,owner,out _)||!GrowPorts(owner,prior))return false;
            }
            return true;
        }
        void PlanRing()
        {
            r.Goals=new Vector2[members.Length];
            var cycle=new List<int>{r.Graph.EntryId};
            int firstJoin=r.Graph.Growth.FindIndex(s=>s.Kind==RoomV12GrowthKind.Join);
            for(int i=1;i<=firstJoin;i++)
            {
                var ids=r.Graph.Growth[i].NodeIds;
                for(int k=1;k<ids.Count-(i==firstJoin?1:0);k++)cycle.Add(ids[k]);
            }
            float total=0;foreach(int id in cycle)total+=Mathf.Max(1,r.MovementTarget[id]);
            float scale=1f-attempt*.07f;
            ringRx=Mathf.Max(ux*.65f,total*ux*.55f/(2*Mathf.PI))*scale;
            ringRy=Mathf.Max(uy*1.25f,total*uy*.7f/(2*Mathf.PI))*scale;
            float phase=attempt*.8f;
            ringCenter=-new Vector2(ringRx*Mathf.Cos(phase),ringRy*Mathf.Sin(phase));
            Vector2 At(float t)=>ringCenter+new Vector2(ringRx*Mathf.Cos(t),ringRy*Mathf.Sin(t));
            float progress=0;
            foreach(int id in cycle)
            {
                float arc=Mathf.Max(1,r.MovementTarget[id]);
                r.Goals[id]=At(phase+2*Mathf.PI*progress/total);
                ringExit[id]=At(phase+2*Mathf.PI*(progress+arc*.75f)/total);
                progress+=arc;
            }
            for(int i=firstJoin+1;i<r.Graph.Growth.Count;i++)
            {
                var ids=r.Graph.Growth[i].NodeIds;
                for(int k=1;k<ids.Count-1;k++)r.Goals[ids[k]]=Vector2.Lerp(r.Goals[ids[0]],r.Goals[ids[ids.Count-1]],(float)k/(ids.Count-1));
            }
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
                if(!Grow(new List<int>{last},owner,dir,target,false,out int next)&&
                    !Grow(new List<int>{last},owner,dir,null,false,out next))break;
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
                        heading+(children.Count==1?(float)(new SeededRandom(r.Graph.Nodes[v].Seed).NextDouble()-.5)*.65f:(j-(children.Count-1)*.5f)*Mathf.PI/Mathf.Max(1,children.Count-1));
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
            if(onOuterRing&&RingRadius(((Vector2)r.Terrain[a].position+r.Terrain[b].position)*.5f)<.55f)return false;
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

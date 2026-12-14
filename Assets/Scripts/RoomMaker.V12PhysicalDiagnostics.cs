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
        public Vector2[] Goals;
        public PlannedTerrainType[] Preference;
        public int Attempts,Checks,MainCount,FieldCount,RoomBudget,UnallocatedBudget;
        public string Failure;
        public bool Success=>Failure==null;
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
                if(!growth.ValidatePhysical()){r.Failure="physical ownership or required edge invariant";continue;}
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
            r.MovementTarget[id]=Math.Min(5,2+Math.Max(0,r.Graph.Nodes[id].Degree-2));
        }
    }

    sealed class V12GrowthPreview
    {
        readonly RoomMaker maker;readonly V12PhysicalResult r;
        readonly int landing,head,rise,attempt;readonly float[] reach;
        readonly List<int>[] members;
        readonly SeededRandom rng;
        public string Failure;
        public V12GrowthPreview(RoomMaker m,V12PhysicalResult result,int l,int h,int up,float[] horizontal,int variant)
        {
            maker=m;r=result;landing=l;head=h;rise=up;reach=horizontal;attempt=variant;
            rng=new SeededRandom(SeedUtility.Attempt(r.Graph.Seed,variant));
            members=new List<int>[r.Graph.Nodes.Count];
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
            p.terrainRegionIds.Add(owner);
            var physical=new RoomSpatialHierarchy.PhysicalNode{Id=id,SavedPlatformIndex=id};
            physical.RegionIds.Add(owner);r.Hierarchy.PhysicalNodes.Add(physical);
            var region=r.Hierarchy.Regions[owner];
            region.PhysicalNodeIds.Add(id);
            var b=p.Bounds;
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
            int gap=Mathf.Max(0,Mathf.Max(a.Bounds.xMin-b.Bounds.xMax,b.Bounds.xMin-a.Bounds.xMax));
            return gap+1<=Mathf.Min(reach[dy+rise],reach[-dy+rise]);
        }
        bool Verify(int from,Platform candidate,int owner,bool field,out int id)
        {
            id=-1;if(!Fits(candidate)||!Coarse(r.Terrain[from],candidate))return false;
            var preview=new RoomSpatialHierarchy();
            for(int i=0;i<=r.Terrain.Count;i++)preview.PhysicalNodes.Add(new RoomSpatialHierarchy.PhysicalNode{Id=i,SavedPlatformIndex=i});
            var link=new RoomSpatialHierarchy.PhysicalLink{A=from,B=r.Terrain.Count};
            preview.Links.Add(link);r.Terrain.Add(candidate);r.Checks++;
            bool ok;
            try{ok=maker.TryReserveRegionAirspace(preview,r.Terrain,out _);}
            finally{r.Terrain.RemoveAt(r.Terrain.Count-1);}
            if(!ok)return false;
            id=r.Terrain.Count;Publish(candidate,owner,field);r.Hierarchy.Links.Add(link);return true;
        }
        bool Link(int a,int b)
        {
            if(a==b)return true;
            foreach(var l in r.Hierarchy.Links)if((l.A==a&&l.B==b)||(l.B==a&&l.A==b))return true;
            if(!Coarse(r.Terrain[a],r.Terrain[b]))return false;
            var preview=new RoomSpatialHierarchy();
            for(int i=0;i<r.Terrain.Count;i++)preview.PhysicalNodes.Add(new RoomSpatialHierarchy.PhysicalNode{Id=i,SavedPlatformIndex=i});
            var link=new RoomSpatialHierarchy.PhysicalLink{A=a,B=b};preview.Links.Add(link);r.Checks++;
            if(!maker.TryReserveRegionAirspace(preview,r.Terrain,out _))return false;
            r.Hierarchy.Links.Add(link);return true;
        }
        sealed class Choice { public int Parent;public Platform P;public float Score; }
        bool Grow(List<int> parents,int owner,Vector2 direction,Vector2? target,bool field,out int id)
        {
            id=-1;var choices=new List<Choice>();int width=field?landing:Width(owner);
            foreach(int parent in parents)
            {
                var a=r.Terrain[parent];var seen=new HashSet<Vector2Int>();
                int stride=Mathf.Max(1,rise/3);
                var heights=new SortedSet<int>{-rise,0,rise};
                for(int h=-rise;h<=rise;h+=stride)heights.Add(h);
                foreach(int dy in heights)
                for(int side=-1;side<=1;side+=2)
                {
                    float safe=Mathf.Min(reach[dy+rise],reach[-dy+rise]);
                    foreach(float fraction in new[]{.45f,.65f,.85f,.25f})
                    {
                        int gap=Mathf.Max(1,Mathf.FloorToInt(safe*fraction)-1);
                        int x=side>0?a.Bounds.xMax+gap+width/2:a.Bounds.xMin-gap-width+width/2;
                        var pos=new Vector2Int(x,a.position.y+dy);
                        if(!seen.Add(pos))continue;
                        var p=Make(owner,pos,width);
                        if(!Fits(p)||!Coarse(a,p))continue;
                        Vector2 delta=pos-a.position;
                        float score=Vector2.Dot(delta.normalized,direction)*8+gap*.35f;
                        score+=3f*(1f-Mathf.Abs(fraction-.7f));
                        if(target.HasValue)score+=(Vector2.Distance(a.position,target.Value)-Vector2.Distance(pos,target.Value))*.45f;
                        else
                        {
                            float nearest=10000;
                            foreach(var other in r.Terrain)nearest=Mathf.Min(nearest,Vector2.Distance(pos,other.position));
                            score+=Mathf.Min(30,nearest)*.18f;
                        }
                        var pref=r.Preference[owner];
                        if(pref==PlannedTerrainType.Flat)score-=Mathf.Abs(dy)*.4f;
                        else if(pref==PlannedTerrainType.Hill)score+=dy*.65f;
                        else if(pref==PlannedTerrainType.Valley)score+=dy*(members[owner].Count==0?-.65f:.65f);
                        else if(pref==PlannedTerrainType.Terrace)score-=Mathf.Abs(dy-(members[owner].Count%2==0?rise/2:0))*.65f;
                        else if(pref==PlannedTerrainType.Uneven)score+=Mathf.Abs(dy)*.5f;
                        score+=(float)rng.NextDouble()*1.5f;
                        choices.Add(new Choice{Parent=parent,P=p,Score=score});
                    }
                }
            }
            choices.Sort((a,b)=>b.Score.CompareTo(a.Score));
            for(int i=0;i<Mathf.Min(24,choices.Count);i++)
                if(Verify(choices[i].Parent,choices[i].P,owner,field,out id))return true;
            return false;
        }
        public bool Build()
        {
            if(r.Graph.Topology!=RoomTopologyType.Ring&&r.Graph.Topology!=RoomTopologyType.ChordedRing)
                return BuildTree();
            r.GrowthRoot=r.Graph.EntryId;r.Goals=null;
            int entry=r.Graph.EntryId;
            Publish(Make(entry,Vector2Int.zero,Width(entry)),entry,false);
            r.Hierarchy.EntryPhysicalId=0;
            int stepIndex=0;
            int ringSteps=r.Graph.Growth.FindIndex(s=>s.Kind==RoomV12GrowthKind.Join);
            int ringEdges=0,ringProgress=0;
            if(ringSteps>=0)for(int i=1;i<=ringSteps;i++)ringEdges+=r.Graph.Growth[i].NodeIds.Count-1;
            foreach(var step in r.Graph.Growth)
            {
                if(step.Kind==RoomV12GrowthKind.Seed){stepIndex++;continue;}
                bool join=step.Kind==RoomV12GrowthKind.Join;
                int last=step.NodeIds.Count-1;
                int targetOwner=step.NodeIds[last];
                Vector2? target=join?(Vector2?)r.Terrain[members[targetOwner][0]].position:null;
                float angle=(stepIndex-1)*2.399963f+attempt*.71f;
                Vector2 direction=step.Kind==RoomV12GrowthKind.Extend?Vector2.right:
                    new Vector2(Mathf.Cos(angle),Mathf.Sin(angle));
                for(int k=1;k<=last;k++)
                {
                    int prior=step.NodeIds[k-1],owner=step.NodeIds[k];
                    if(join&&k==last)
                    {
                        if(!Close(prior,owner))
                        {Failure="join step "+stepIndex+" "+prior+"->"+owner;return false;}
                        break;
                    }
                    if(ringSteps>=0&&stepIndex<=ringSteps)
                    {
                        float a=2*Mathf.PI*ringProgress/Mathf.Max(3,ringEdges)+attempt*.55f;
                        direction=new Vector2(Mathf.Cos(a),Mathf.Sin(a));ringProgress++;
                    }
                    if(target.HasValue)direction=(target.Value-(Vector2)r.Terrain[members[prior][0]].position).normalized;
                    if(!Grow(members[prior],owner,direction,target,false,out int p))
                    {Failure="grow step "+stepIndex+" "+prior+"->"+owner;return false;}
                    // Keep cyclic closure growth conservative; other Areas get independent movement targets.
                    if(r.Graph.Nodes[owner].Type==RoomV12NodeType.Area&&!join)
                        ExpandArea(owner,p,direction,target);
                }
                stepIndex++;
            }
            return true;
        }
        // Small deterministic core-first tree experiment. Logical entry stays
        // unchanged; only the order of physical realization changes.
        void ExpandArea(int owner,int last,Vector2 direction,Vector2? target)
        {
            int count=r.MovementTarget[owner];
            while(members[owner].Count<count)
            {
                if(!Grow(new List<int>{last},owner,direction,target,false,out int next))break;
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
            float span=Mathf.Max(landing+2,landing+reach[rise]*.65f);
            foreach(int u in order)
            {
                var children=adj[u].FindAll(v=>parent[v]==u);
                children.Sort((a,b)=>r.Graph.Nodes[b].Degree.CompareTo(r.Graph.Nodes[a].Degree));
                float heading=Mathf.Atan2(headings[u].y,headings[u].x);
                for(int j=0;j<children.Count;j++)
                {
                    int v=children[j];
                    float angle=u==root&&children.Count>1?
                        attempt*.35f+j*2*Mathf.PI/children.Count:
                        heading+(children.Count==1?(float)(new SeededRandom(r.Graph.Nodes[v].Seed).NextDouble()-.5)*.65f:(j-(children.Count-1)*.5f)*Mathf.PI/Mathf.Max(1,children.Count-1));
                    headings[v]=new Vector2(Mathf.Cos(angle),Mathf.Sin(angle));
                    float length=span*Mathf.Max(1,r.MovementTarget[u]);
                    r.Goals[v]=r.Goals[u]+headings[v]*length;
                }
            }
            // Prefer the path to another junction, but always respect parent
            // dependencies. Intermediate Areas grow normally.
            var core=new bool[n];
            foreach(var node in r.Graph.Nodes)if(node.Type==RoomV12NodeType.Area&&node.Degree>=3)
                for(int v=node.Id;v>=0&&!core[v];v=parent[v])core[v]=true;
            Publish(Make(root,Vector2Int.zero,Width(root)),root,false);
            if(r.Graph.Nodes[root].Type==RoomV12NodeType.Area)
            {
                // Seed outward toward distinct branches before filling the rest.
                foreach(int v in adj[root])
                {
                    if(members[root].Count>=r.MovementTarget[root])break;
                    Grow(new List<int>{0},root,headings[v],r.Goals[v],false,out _);
                }
                ExpandArea(root,members[root][members[root].Count-1],headings[root],null);
            }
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
                Vector2 goal=r.Goals[owner];
                var ports=new List<int>(members[prior]);
                ports.Sort((a,b)=>Vector2.Distance(r.Terrain[a].position,goal).CompareTo(Vector2.Distance(r.Terrain[b].position,goal)));
                var shortlist=ports.GetRange(0,Mathf.Min(3,ports.Count));
                Vector2 dir=(goal-(Vector2)r.Terrain[shortlist[0]].position).normalized;
                if(dir.sqrMagnitude<.001f)dir=headings[owner];
                if(!Grow(shortlist,owner,dir,goal,false,out int p)&&
                    !Grow(ports,owner,dir,goal,false,out p))
                {Failure="core grow "+prior+"->"+owner;return false;}
                if(r.Graph.Nodes[owner].Type==RoomV12NodeType.Area)
                    ExpandArea(owner,p,headings[owner],null);
                done[owner]=true;
            }
            r.Hierarchy.EntryPhysicalId=members[r.Graph.EntryId][0];
            return true;
        }
        bool Close(int from,int to)
        {
            for(int count=0;count<=8;count++)
            {
                foreach(int a in members[from])foreach(int b in members[to])if(Link(a,b))return true;
                if(count==8)break;
                int nearest=members[to][0];
                Vector2 target=r.Terrain[nearest].position;
                if(!Grow(members[from],from,(target-(Vector2)r.Terrain[members[from][members[from].Count-1]].position).normalized,
                    target,false,out _))break;
            }
            return false;
        }
        public bool ValidatePhysical()
        {
            foreach(var node in r.Graph.Nodes)if(members[node.Id].Count==0)return false;
            foreach(var edge in r.Graph.Edges)
                if(!r.Hierarchy.Links.Exists(l=>(r.Owners[l.A]==edge.A&&r.Owners[l.B]==edge.B)||
                    (r.Owners[l.A]==edge.B&&r.Owners[l.B]==edge.A)))return false;
            foreach(var l in r.Hierarchy.Links)
                if(!l.BidirectionalVerified||l.ReservedAirCells.Count==0)return false;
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

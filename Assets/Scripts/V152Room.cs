using System;
using System.Collections.Generic;
using UnityEngine;
using Piece=V15Room.Piece;
using Shape=V15Room.Shape;

// V15.5 places complete V14 islands before routing between their edge surfaces.
// Positions use integer columns and quarter-unit elevations.
public sealed class V152Room
{
    public readonly List<Piece> pieces=new List<Piece>();
    public readonly List<Rect> steps=new List<Rect>();
    public readonly List<Vector2Int> links=new List<Vector2Int>();
    public readonly List<int> doorSteps=new List<int>();
    public int entryStep {get;private set;}

    readonly List<Rect> solids=new List<Rect>();
    readonly List<Rect> protectedFlight=new List<Rect>();
    readonly List<Piece> reservations=new List<Piece>();
    readonly V14Island.Settings s;
    readonly Shape shape;
    readonly float phase;
    readonly int span;
    readonly float rise;
    const int Width=4;
    static Vector2 Top(Rect r)=>new Vector2(r.center.x,r.yMax);

    public V152Room(MapTree.Node node,V14Island.Settings config,Shape mode,float share,int requiredDoors=0)
    {
        s=config;
        shape=V15Room.Resolve(mode,node.roomSeed);
        phase=(node.roomSeed & 65535)*.000096f;
        rise=Mathf.Floor(V14Island.DoubleJumpHeight(s)*Mathf.Clamp(s.safety,.1f,.85f)*2)/4;
        span=Mathf.FloorToInt(Mathf.Min(18,s.runSpeed*s.jumpSpeed/s.gravity*.8f*(1f/JumpGravity.RiseSpeed+JumpGravity.FallTimeScale)*s.safety));
        if(span<6 || rise<.5f || s.fixedStep<=0 || s.gravity<=0 || s.jumpSpeed<=0)
            throw new ArgumentException("V15.5 needs more jump clearance or horizontal speed");
        var slots=V14Island.Plan(node,s,true);
        var islands=slots.ConvertAll(slot=>V14Island.Build(slot,s,node.combatGrade));
        if(slots.Count==0) throw new InvalidOperationException("No islands");
        bias=Mathf.Clamp01(share);
        for(int attempt=0;attempt<4;attempt++)
        for(int strategy=0;strategy<2;strategy++)
        {
            legacy=strategy==1;
            rng=new System.Random(unchecked(node.roomSeed+attempt*7919));
            stripStarts.Clear();infill.Clear();fallbackCount=0;selectionRecoveryCount=0;
            reservations.Clear();steps.Clear();solids.Clear();links.Clear();
            protectedFlight.Clear();connections.Clear();pieces.Clear();ports.Clear();doorSteps.Clear();
            try
            {
                Layout(slots,islands,attempt);
                corridorWidth=RoomWidth();
                // Build shared ascents before the lower side branches.
                foreach(var e in connections) if(e.fromSide==e.toSide) Route(e);
                foreach(var e in connections) if(e.fromSide!=e.toSide) Route(e);
                if(steps.Count==0) Socket(0,1);
                pieces.AddRange(reservations);
                if(requiredDoors>0) ReserveDoorSteps(requiredDoors);
                Validate();
                return;
            }
            catch(InvalidOperationException ex)
            {
                if(attempt==3 && legacy) throw new InvalidOperationException($"V15.5 seed={node.roomSeed} shape={shape}",ex);
            }
        }
    }

    public struct Connection
    {
        public int a,b,fromSide,toSide;
        public Vector2 from,to;
        public float cost;
    }
    public readonly List<Connection> connections=new List<Connection>();
    readonly Dictionary<(int,int),int> ports=new Dictionary<(int,int),int>();
    public int upperCount;
    Vector2 Port(int i,int side)
    {
        var p=reservations[i];
        return p.offset+new Vector2(side<0?1:p.island.width-1,End(p.island,side>0));
    }
    void Edge(int a,int b,int sa,int sb)
    {
        connections.Add(new Connection{a=a,b=b,fromSide=sa,toSide=sb});
    }
    void Move(int i,Vector2 offset)
    {
        var p=reservations[i];
        Rect r=p.bounds;r.position+=offset-p.offset;p.bounds=r;p.offset=offset;
    }
    float Cost(Vector2 d)=>new Vector2(d.x/span,d.y/(rise*2)).magnitude;

    void Layout(List<V14Island.Slot> slots,List<V14Island.Island> islands,int attempt)
    {
        int n=slots.Count;
        bool loop=shape==Shape.Loop && n>=2;
        bool branch=shape==Shape.Branch && n>=3;
        int split=loop?(n+1)/2:branch?n-1:n;
        upperCount=n-split;
        int hub=branch && split>=3?1:0;
        float margin=24+attempt*4;
        float clearance=Mathf.Ceil(V14Island.DoubleJumpHeight(s))+8;
        var goals=new Vector2[n];
        for(int i=0;i<n;i++)
        {
            var a=islands[i];
            float top=float.MinValue,low=Mathf.Min(a.bottom)*.25f;
            foreach(var g in a.groups) top=Mathf.Max(top,Mathf.Max(g.surface)*.25f);
            reservations.Add(new Piece{slot=slots[i],island=a,bounds=new Rect(0,low,a.width,top-low)});
            bool first=i==0 || i==split;
            float x=first?0:reservations[i-1].bounds.xMax+margin;
            if(branch && i==hub && hub>0) x+=40;
            if(branch && i==split) x=reservations[hub].offset.x;
            float y=shape==Shape.Rising?x*.19f:12*Mathf.Sin(phase+x*.032f+attempt);
            if(branch && i<split) y=Mathf.Abs(i-hub)*8;
            if(first && i==split) y=0;
            Move(i,new Vector2(x,y));
            if(!first) Edge(i-1,i,1,-1);
        }
        if(upperCount>0)
        {
            float top=float.MinValue,low=float.MaxValue;
            for(int i=0;i<split;i++) top=Mathf.Max(top,reservations[i].bounds.yMax);
            for(int i=split;i<n;i++) low=Mathf.Min(low,reservations[i].bounds.yMin);
            float center=loop?(reservations[split-1].bounds.xMax-reservations[n-1].bounds.xMax)*.5f:0;
            for(int i=split;i<n;i++) Move(i,reservations[i].offset+new Vector2(center,top-low+clearance));
            Edge(hub,split,-1,-1);
            if(loop) Edge(split-1,n-1,1,1);
        }
        for(int i=0;i<n;i++) goals[i]=reservations[i].offset;
        var force=new Vector2[n];
        for(int pass=0;pass<64;pass++)
        {
            for(int i=0;i<n;i++) force[i]=(goals[i]-reservations[i].offset)*.24f;
            foreach(var e in connections)
            {
                Vector2 d=Port(e.b,e.toSide)-Port(e.a,e.fromSide);
                float cost=Cost(d);
                Vector2 pull=d.normalized*((cost-Mathf.Clamp(cost,2.2f,3.6f))*1.5f);
                if(e.fromSide!=e.toSide)
                {
                    // Keep an outward-facing corridor even on steep slopes.
                    pull.x-=Mathf.Max(0,20+Mathf.Abs(d.y)*.9f-d.x)*.6f;
                    pull.y+=d.y*.11f;
                }
                force[e.a]+=pull;force[e.b]-=pull;
            }
            for(int i=0;i<n;i++) for(int j=i+1;j<n;j++)
            {
                Rect a=reservations[i].bounds,b=reservations[j].bounds;
                Vector2 push=Vector2.zero;
                if(i<split && j>=split)
                    push.y=Mathf.Max(0,clearance-(b.yMin-a.yMax))*.7f;
                else push.x=Mathf.Max(0,17-(b.xMin-a.xMax))*.7f;
                force[i]-=push;force[j]+=push;
            }
            float largest=0;
            for(int i=0;i<n;i++)
            {
                var delta=Vector2.ClampMagnitude(force[i],5)*(.35f/(1+pass*.035f));
                largest=Mathf.Max(largest,delta.magnitude);
                Move(i,reservations[i].offset+delta);
            }
            if(largest<.01f) break;
        }
        // Project onto the grid and enforce corridor and overhead constraints.
        float ceiling=float.MinValue;
        for(int i=0;i<n;i++)
        {
            Vector2 p=reservations[i].offset;
            p.x=Mathf.Round(p.x);p.y=Mathf.Round(p.y*4)*.25f;
            Move(i,p);
            if(i!=0 && i!=split)
            {
                float dy=Mathf.Abs(Port(i,-1).y-Port(i-1,1).y);
                float gap=Mathf.Ceil(22+dy*1.25f);
                if(branch && i==hub) gap=Mathf.Max(gap,90+attempt*32);
                p.x=Mathf.Max(p.x,reservations[i-1].bounds.xMax+gap);
            }
            if(i>=split) p.y+=Mathf.Max(0,ceiling+clearance-reservations[i].bounds.yMin);
            Move(i,p);
            if(i<split) ceiling=Mathf.Max(ceiling,reservations[i].bounds.yMax);
        }
        if(branch)
        {
            var p=reservations[split].offset;
            p.x=reservations[hub].offset.x;
            Move(split,p);
        }
        for(int k=0;k<connections.Count;k++)
        {
            var e=connections[k];
            e.from=Port(e.a,e.fromSide);e.to=Port(e.b,e.toSide);
            e.cost=Cost(e.to-e.from);connections[k]=e;
        }
    }

    int Socket(int island,int side)
    {
        if(ports.TryGetValue((island,side),out int existing)) return existing;
        Vector2 p=Port(island,side);
        int id=Add(p+Vector2.right*side*6,-1);
        Protect(p,Top(steps[id]));
        links.Add(new Vector2Int(-island-1,id));
        ports.Add((island,side),id);
        return id;
    }

    void Route(Connection edge)
    {
        int a=Socket(edge.a,edge.fromSide),b=Socket(edge.b,edge.toSide);
        if(edge.fromSide==edge.toSide)
        {
            int sign=edge.fromSide;
            Vector2 goal=Top(steps[b]);
            float climb=Mathf.Floor(V14Island.DoubleJumpHeight(s)*2.4f)/4;
            // Climb outside both envelopes, then turn onto the upper lane.
            while((goal.x-Top(steps[a]).x)*sign>0)
                a=Add(Top(steps[a])+Vector2.right*sign*6,a);
            int run=Mathf.CeilToInt((V14Island.DoubleJumpHeight(s)+4)/climb);
            float height=goal.y-Top(steps[a]).y;
            int hops=Mathf.CeilToInt(height/climb);
            if(hops<run) throw new InvalidOperationException("Insufficient turn clearance");
            int skip=5*run+3;
            while((Top(steps[a]).x-goal.x)*sign+hops*5<skip+5)
                a=Add(Top(steps[a])+Vector2.right*sign*6,a);
            for(int k=hops-1;k>=0;k--)
                a=Add(new Vector2(Top(steps[a]).x+sign*5,goal.y-k*climb),a);
            // A second edge from the same port reuses the climb to its crest.
            if(shape==Shape.Branch && edge.a>0) ports[(edge.a,sign)]=a;
            a=Add(Top(steps[a])-Vector2.right*sign*skip,a);
            Connect(a,b,false);
        }
        else Connect(a,b,true);
    }

    void Bridge(int a,int b,bool vary)
    {
        Vector2 start=Top(steps[a]),goal=Top(steps[b]);
        float dx=Mathf.Abs(goal.x-start.x);
        int count=Mathf.Max(1,Mathf.CeilToInt(dx/Mathf.Max(7,span-1)),Mathf.CeilToInt(Mathf.Abs(goal.y-start.y)/(rise*1.5f)));
        count=Mathf.Min(count,Mathf.Max(1,Mathf.FloorToInt(dx/5)));
        for(int k=1;k<count;k++)
        {
            Vector2 target=Vector2.Lerp(start,goal,k/(float)count);
            target.x=Mathf.Round(target.x);target.y=Mathf.Round(target.y*4)*.25f;
            Vector2 prev=Top(steps[a]),best=target;
            float score=float.NegativeInfinity;
            foreach(int h in new[]{0,1,-1,2,-2})
            {
                if(!vary && h!=0) continue;
                Vector2 p=target+Vector2.up*(rise*h);
                if(!CanAdd(p,a) || Mathf.Abs(p.y-goal.y)>(count-k)*rise*1.75f) continue;
                if(Mathf.Abs(p.y-prev.y)>rise*2) continue;
                if(k==count-1 && !Both(p,goal)) continue;
                float single=V14Island.DoubleJumpHeight(s)*.5f;
                float jump=Mathf.Abs(p.y-prev.y);
                float value=(jump>single?1:0)-Mathf.Abs(jump/single-1.25f)-.2f*Mathf.Abs(h)-.1f*Density(p);
                if(value>score){score=value;best=p;}
            }
            if(float.IsNegativeInfinity(score)) throw new InvalidOperationException("No connector candidate");
            a=Add(best,a);
        }
        Protect(Top(steps[a]),goal);
        links.Add(new Vector2Int(a,b));
    }

    static float End(V14Island.Island a,bool right)
    {
        int x=right?a.width-1:0;
        var g=a.groups.Find(p=>!p.upper && x>=p.x && x<p.x+p.width);
        return g.surface[x-g.x]*.25f;
    }
    static Rect Block(Vector2 p)=>new Rect(p.x-Width/2,p.y-1,Width,1);
    bool Free(Rect b)
    {
        foreach(var r in solids) if(!V15Room.Clear(b,r,1)) return false;
        foreach(var p in reservations) if(!V15Room.Clear(b,p.bounds,1)) return false;
        foreach(var r in protectedFlight) if(b.Overlaps(r)) return false;
        return true;
    }
    // Semi-implicit jump with the second jump at the apex. Travel horizontally
    // only after clearing the higher lip. Reserve the swept player rectangle.
    bool Arc(Vector2 from,Vector2 to,List<Rect> save)
    {
        float dt=s.fixedStep,g=s.gravity*dt;
        var ascent=new JumpGravity.Rise(s.jumpSpeed,g);
        int apex=ascent.Ticks;
        if(apex<1 || apex>2000) return false;
        float y=from.y;
        int begin=-1,end=-1;
        for(int k=1;k<=7*apex+8;k++)
        {
            y=from.y+(k<=apex ? ascent.Height(k,dt,g) : ascent.Height(apex,dt,g)+ascent.Height(k-apex,dt,g));
            if(begin<0 && y>=Mathf.Max(from.y,to.y)+.15f) begin=k;
            if(k>2*apex && y<=to.y){end=k;break;}
        }
        if(begin<0 || end<=begin+1 || Mathf.Abs(to.x-from.x)>(end-begin-1)*dt*s.runSpeed*s.safety) return false;
        // Check conservative swept bounds in short subintervals.
        Vector2 prev=from;
        int interval=Mathf.Max(1,end/16);
        for(int k=interval;;k+=interval)
        {
            int t=Math.Min(k,end);
            float Height(int n)=>ascent.Height(n,dt,g);
            float h=from.y+Height(Math.Min(apex,t))+Height(Math.Max(0,t-apex));
            Vector2 cur=new Vector2(Mathf.Lerp(from.x,to.x,Mathf.InverseLerp(begin,end-1,t)),t==end?to.y:h);
            float ceiling=Mathf.Max(prev.y,cur.y);
            if(t-interval<=2*apex && t>=2*apex) ceiling=Mathf.Max(ceiling,from.y+2*Height(apex));
            Rect sweep=Rect.MinMaxRect(Mathf.Min(prev.x,cur.x)-.5f,Mathf.Min(prev.y,cur.y)+.001f,
                Mathf.Max(prev.x,cur.x)+.5f,ceiling+2);
            foreach(var r in solids) if(sweep.Overlaps(r)) return false;
            foreach(var p in reservations)
            {
                if(!p.bounds.Overlaps(sweep)) continue;
                foreach(var part in p.island.groups)
                for(int x=Mathf.Max(0,Mathf.FloorToInt(sweep.xMin-p.offset.x)-part.x);
                    x<part.width && p.offset.x+part.x+x<sweep.xMax;x++)
                {
                    float top=p.offset.y+part.surface[x]*.25f;
                    float baseY=part.upper?top-.5f:p.offset.y+p.island.bottom[part.x+x]*.25f;
                    if(sweep.Overlaps(new Rect(p.offset.x+part.x+x,baseY,1,top-baseY))) return false;
                }
            }
            save?.Add(sweep);
            if(t==end) return true;
            prev=cur;
        }
    }
    bool Both(Vector2 a,Vector2 b)=>Arc(a,b,null)&&Arc(b,a,null);
    void Protect(Vector2 a,Vector2 b)
    {
        if(!Arc(a,b,protectedFlight)||!Arc(b,a,protectedFlight))
            throw new InvalidOperationException($"Blocked V15.5 jump {a} to {b}");
    }
    bool CanAdd(Vector2 p,int parent)=>Free(Block(p)) && Both(Top(steps[parent]),p);
    int Add(Vector2 p,int parent)
    {
        var block=Block(p);
        if(!Free(block)) throw new InvalidOperationException("V15.5 occupied step");
        int id=steps.Count;
        stripStarts.Add(solids.Count);
        steps.Add(block);solids.Add(block);
        if(parent>=0)
        {
            Protect(Top(steps[parent]),p);
            links.Add(new Vector2Int(parent,id));
        }
        return id;
    }
    float Density(Vector2 p)
    {
        float value=0;
        foreach(Rect r in solids) value+=1/(1+(r.center-p).sqrMagnitude/(span*span));
        foreach(var b in reservations)
        {
            var r=b.bounds;
            var nearest=new Vector2(Mathf.Clamp(p.x,r.xMin,r.xMax),Mathf.Clamp(p.y,r.yMin,r.yMax));
            value+=1/(1+(nearest-p).sqrMagnitude/(span*span));
        }
        return value;
    }

    // World-space solid strips are shared by arc validation and tile generation.
    readonly List<int> stripStarts=new List<int>();
    public readonly HashSet<int> infill=new HashSet<int>();
    public int fallbackCount {get;private set;}
    public int selectionRecoveryCount {get;private set;}
    public float corridorWidth {get;private set;}
    float bias;
    System.Random rng;
    bool legacy;

    public HashSet<Vector3Int> Cells(int id)
    {
        var cells=new HashSet<Vector3Int>();
        Rect b=steps[id];
        int end=id+1<steps.Count?stripStarts[id+1]:solids.Count;
        for(int i=stripStarts[id];i<end;i++)
        {
            Rect r=solids[i];
            for(int x=0;x<(int)r.width;x++)
            for(int y=0;y<(int)r.height*4;y++)
                cells.Add(new Vector3Int((int)(r.xMin-b.xMin)+x,(int)((r.yMin-b.yMax)*4)+y,0));
        }
        return cells;
    }

    // RoomMaker.RandomShape thresholds and inward carving, in whole-tile rows.
    void Carve(Rect b)
    {
        int roll=rng.Next(100),seed=rng.Next(65536);
        int kind=roll<52?0:roll<61?52:roll<70?61:roll<77?70:roll<84?77:roll<91?84:roll<96?91:96;
        for(int d=0;d<b.height;d++)
        {
            int start=-1;
            for(int x=0;x<=b.width;x++)
            {
                if(x<b.width && Tile(kind,(int)b.width,(int)b.height,seed,x,d))
                {
                    if(start<0) start=x;
                }
                else if(start>=0)
                {
                    solids.Add(new Rect(b.xMin+start,b.yMax-d-1,x-start,1));
                    start=-1;
                }
            }
        }
    }

    float RoomWidth()
    {
        Rect r=reservations[0].bounds;
        foreach(var p in reservations)
            r=Rect.MinMaxRect(Mathf.Min(r.xMin,p.bounds.xMin),Mathf.Min(r.yMin,p.bounds.yMin),
                Mathf.Max(r.xMax,p.bounds.xMax),Mathf.Max(r.yMax,p.bounds.yMax));
        return Mathf.Clamp(Mathf.Sqrt(r.width*r.height)/Mathf.Max(1,connections.Count),12,40);
    }

    // RoomMaker.EmptyGapScore normalized by its maximum possible value.
    float Gap(Rect b)
    {
        float nearest=18;
        int count=0;
        void Visit(Rect a)
        {
            float x=Mathf.Max(0,Mathf.Max(a.xMin-b.xMax,b.xMin-a.xMax));
            float y=Mathf.Max(0,Mathf.Max(a.yMin-b.yMax,b.yMin-a.yMax));
            float d=Mathf.Sqrt(x*x+y*y);
            nearest=Mathf.Min(nearest,d);
            if(d<18) count++;
        }
        foreach(var a in steps) Visit(a);
        foreach(var a in reservations) Visit(a.bounds);
        if(nearest<2) return -1;
        float noise=Mathf.Clamp01(Mathf.PerlinNoise(b.center.x*.018f+phase*31,b.center.y*.018f+phase*47));
        return (2*nearest/18+1f/(1+count)+.25f*noise)/3.25f;
    }

    // Density uses the union of the current connected platforms' potential
    // jump ranges. Cache the collision-free travel budget for each quarter
    // height difference; Both still checks the full swept geometry.
    readonly Dictionary<int,float> densityReach=new Dictionary<int,float>();

    float DensityHorizontalReach(int heightQ)
    {
        heightQ=Mathf.Abs(heightQ);
        if(densityReach.TryGetValue(heightQ,out float cached)) return cached;
        float dt=s.fixedStep,g=s.gravity*dt;
        var ascent=new JumpGravity.Rise(s.jumpSpeed,g);
        int apex=ascent.Ticks;
        float Direction(float dy)
        {
            if(apex<1 || apex>2000) return -1;
            float y=0;
            int begin=-1;
            for(int k=1;k<=7*apex+8;k++)
            {
                y=(k<=apex ? ascent.Height(k,dt,g) : ascent.Height(apex,dt,g)+ascent.Height(k-apex,dt,g));
                if(begin<0 && y>=Mathf.Max(0,dy)+.15f) begin=k;
                if(k>2*apex && y<=dy)
                    return begin<0 || k<=begin+1 ? -1 : (k-begin-1)*dt*s.runSpeed*s.safety;
            }
            return -1;
        }
        float reach=Mathf.Min(Direction(heightQ*.25f),Direction(-heightQ*.25f));
        densityReach.Add(heightQ,reach);
        return reach;
    }

    bool WithinDensityReach(Vector2 q,List<int> parents)
    {
        foreach(int id in parents)
        {
            Vector2 delta=q-Top(steps[id]);
            int heightQ=Mathf.RoundToInt(Mathf.Abs(delta.y)*4);
            if(Mathf.Abs(delta.x)<=DensityHorizontalReach(heightQ)) return true;
        }
        return false;
    }

    void Connect(int a,int b,bool vary)
    {
        int first=steps.Count,solid=solids.Count,flight=protectedFlight.Count,link=links.Count;
        // Try the new selection in the normal and expanded corridors.
        // If neither reaches the goal, retain the previous weighted scoring
        // as a local recovery before falling back to the fixed bridge.
        int retries=bias<1?4:2;
        for(int retry=0;!legacy && retry<retries;retry++)
        {
            if(Grow(a,b,corridorWidth*(retry%2==0?1:1.35f),retry<2))
            {
                if(retry>=2) selectionRecoveryCount++;
                return;
            }
            infill.RemoveWhere(i=>i>=first);
            steps.RemoveRange(first,steps.Count-first);
            stripStarts.RemoveRange(first,stripStarts.Count-first);
            solids.RemoveRange(solid,solids.Count-solid);
            protectedFlight.RemoveRange(flight,protectedFlight.Count-flight);
            links.RemoveRange(link,links.Count-link);
        }
        fallbackCount++;
        Bridge(a,b,vary);
    }

    bool Grow(int a,int b,float width,bool useTwoStage)
    {
        Vector2 start=Top(steps[a]),goal=Top(steps[b]),axis=(goal-start).normalized;
        Vector2 normal=new Vector2(-axis.y,axis.x);
        float length=Vector2.Distance(start,goal);
        int target=Mathf.Clamp(Mathf.CeilToInt(length*width/220),1,28);
        int limit=target+Mathf.CeilToInt(length/5)+5;
        var parents=new List<int>{a};
        int stalls=0,misses=0;
        bool connected=false;
        for(int pass=0;pass<limit;pass++)
        {
            Vector2 front=Top(steps[a]);
            float remaining=Vector2.Distance(front,goal);
            if(!connected && (pass==limit-1 || remaining<=Mathf.Max(span,13) || stalls>0 || parents.Count>target) && Both(front,goal))
            {
                Protect(front,goal);
                links.Add(new Vector2Int(a,b));
                parents.Add(b);
                connected=true;
            }
            int added=parents.Count-(connected?2:1);
            if(connected && (added>=target || bias>=1)) return true;
            var pool=new List<(Rect block,float density,float penalty)>();
            float densitySum=0;
            int densitySamples=0;
            // Keep the original growth proposals, and sample around all
            // connected parents for density so the leading platform cannot
            // monopolize the search. No extra proposals at pure growth bias.
            int densityTries=bias<1?Mathf.Max(45,parents.Count):0;
            int heightLimit=Mathf.FloorToInt(V14Island.DoubleJumpHeight(s)*4);
            for(int n=0;n<90+densityTries;n++)
            {
                float Random01()=>(float)rng.NextDouble();
                bool localDensity=n>=90;
                Vector2 point;
                if(localDensity)
                {
                    Vector2 origin=Top(steps[parents[(n-90+pass)%parents.Count]]);
                    int dyQ=rng.Next(-heightLimit,heightLimit+1);
                    float reach=DensityHorizontalReach(dyQ);
                    if(reach<=0) continue;
                    point=origin+new Vector2((Random01()*2-1)*reach,dyQ*.25f);
                }
                else
                    point=n%2==0
                        ? start+axis*(length*Random01())+normal*((Random01()-.5f)*width*1.5f)
                        : front+new Vector2((Random01()*2-1)*span*1.4f,(Random01()*2-1)*rise*2.4f);
                int w=rng.Next(5,10),h=rng.Next(1,6);
                Rect block=new Rect(Mathf.Round(point.x-w*.5f),Mathf.Round(point.y*4)*.25f-h,w,h);
                Vector2 q=Top(block);
                float along=Mathf.Clamp(Vector2.Dot(q-start,axis),0,length);
                float excess=Mathf.Max(0,2*Vector2.Distance(q,start+axis*along)/width-1);
                if(excess>.75f) continue;
                // Samples beyond all current jump ranges must not increase
                // density demand or compete as placement candidates.
                bool densitySample=bias<1 && (localDensity || n%2==0);
                if(densitySample && !WithinDensityReach(q,parents)) continue;
                float penalty=Mathf.Exp(-4*excess*excess);
                if(densitySample) densitySamples++;
                float d=Gap(block);
                if(d<0 || !Free(block)) continue;
                // Gap is RoomMaker.EmptyGapScore / 3.25. Use the original
                // score's mean square, clamped to [0,1], for demand. This
                // keeps normal jump-sized gaps meaningful on the same
                // scale as growth demand. Crowded/blocked samples count zero.
                if(densitySample) densitySum+=d*d*3.25f*3.25f*penalty;
                pool.Add((block,d,penalty));
            }
            float growth=connected?0:bias*(remaining/length+.4f*stalls);
            float density=(1-bias)*(densitySamples==0?0:Mathf.Clamp01(densitySum/densitySamples));
            float priority=(growth-density)/(growth+density+.00001f);
            float weight=(1+priority)*.5f;
            int parent=-1;
            Rect best=default;
            float high=-1;
            // First establish the best reachable primary score. Only
            // candidates within its tolerance band compete on the other
            // score, so a small gain in growth cannot erase a large gain
            // in density (or vice versa).
            bool twoStage=useTwoStage && !connected && bias<1;
            bool growthFirst=priority>=0;
            float retention=Mathf.Lerp(.8f,.9f,Mathf.Abs(priority));
            float primaryBest=-1;
            var ranked=pool.ConvertAll(c=>
            {
                Vector2 q=Top(c.block);
                float advance=remaining-Vector2.Distance(q,goal);
                float alignment=.5f+.5f*Vector2.Dot((q-front).normalized,(goal-front).normalized);
                // A local hop should be judged by its jump-scale progress.
                // Using the whole segment length makes tiny aligned hops
                // score almost as well as a full step on long segments.
                float progressScale=twoStage?Mathf.Max(1,span):length;
                float g=.4f*alignment+.6f*Mathf.Clamp01(advance/progressScale);
                float primary=(growthFirst?g:c.density)*c.penalty;
                float secondary=(growthFirst?c.density:g)*c.penalty;
                // Keep pure growth and post-connection infill behavior.
                if(!twoStage)
                    primary=secondary=Mathf.Lerp(c.density,g,weight)*c.penalty;
                return (block:c.block,primary,secondary);
            });
            ranked.Sort((x,y)=>y.primary.CompareTo(x.primary));
            foreach(var candidate in ranked)
            {
                if(twoStage && primaryBest>=0 && candidate.primary<primaryBest*retention) break;
                if(!twoStage && candidate.primary*1.25f<=high) break;
                float spatial=candidate.secondary;
                if(spatial*1.25f<=high) continue;
                Vector2 q=Top(candidate.block);
                float advance=remaining-Vector2.Distance(q,goal);
                if(!connected && stalls>=2 && advance<1) continue;
                if(!connected && advance>0 && remaining-advance<span &&
                    remaining<=span*1.5f && !Both(q,goal)) continue;
                parents.Sort((i,j)=>(Top(steps[i])-q).sqrMagnitude.CompareTo((Top(steps[j])-q).sqrMagnitude));
                for(int k=0;k<Math.Min(6,parents.Count);k++)
                {
                    int id=parents[k];
                    Vector2 p=Top(steps[id]),delta=q-p;
                    float single=V14Island.DoubleJumpHeight(s)*.5f;
                    float up=Mathf.Abs(delta.y);
                    if(up>2*single || Mathf.Abs(delta.x)>2*span) continue;
                    float time=(s.jumpSpeed/JumpGravity.RiseSpeed+JumpGravity.FallTimeScale*Mathf.Sqrt(Mathf.Max(0,s.jumpSpeed*s.jumpSpeed-2*s.gravity*up)))/s.gravity;
                    bool twice=up>single || Mathf.Abs(delta.x)>time*s.runSpeed*s.safety;
                    float effort=Mathf.Max(up/(2*single),Mathf.Abs(delta.x)/(2*span));
                    float score=spatial*(1+(twice ? .18f : 0)+.07f*Mathf.Clamp01(1-Mathf.Abs(effort-.75f)*2));
                    if(score<=high || !Both(p,q)) continue;
                    if(primaryBest<0) primaryBest=candidate.primary;
                    high=score;best=candidate.block;parent=id;
                }
            }
            if(parent<0)
            {
                stalls++;
                if(++misses>=3) return connected;
                continue;
            }
            misses=0;
            int next=steps.Count;
            stripStarts.Add(solids.Count);
            Carve(best);
            Vector2 pos=Top(best);
            // The candidate's own lip can obstruct a swept trajectory.
            if(!Both(Top(steps[parent]),pos))
            {
                solids.RemoveRange(stripStarts[next],solids.Count-stripStarts[next]);
                stripStarts.RemoveAt(next);
                continue;
            }
            steps.Add(best);
            Protect(Top(steps[parent]),pos);
            links.Add(new Vector2Int(parent,next));
            if(!connected && Vector2.Distance(pos,goal)<remaining)
            {
                stalls=remaining-Vector2.Distance(pos,goal)<1?stalls+1:0;
                a=next;
            }
            else
            {
                infill.Add(next);
                stalls++;
            }
            if(connected)
                foreach(int other in parents)
                    if(other!=parent && Vector2.Distance(pos,Top(steps[other]))<=span && Both(pos,Top(steps[other])))
                    {
                        Protect(pos,Top(steps[other]));
                        links.Add(new Vector2Int(next,other));
                        break;
                    }
            parents.Add(next);
        }
        return connected;
    }

    static bool Tile(int roll,int width,int thickness,int seed,int x,int depth)
    {
        if(roll<52) return NoiseTile(width,thickness,seed,x,depth);
        int leftTrim = 0;
        int rightTrim = 0;
        if (depth > 0 && width >= 7)
        {
            switch (roll)
            {
                case 61:
                    leftTrim = rightTrim = Mathf.Min(2, (depth + 1) / 2);
                    break;
                case 70:
                    leftTrim = Mathf.Min(3, depth);
                    break;
                case 77:
                    rightTrim = Mathf.Min(3, depth);
                    break;
                case 91:
                    if (thickness >= 4 && depth >= 1 && depth < thickness - 1)
                        leftTrim = Mathf.Min(3, width / 4);
                    break;
                case 96:
                    if (thickness >= 4 && depth >= 1 && depth < thickness - 1)
                        rightTrim = Mathf.Min(3, width / 4);
                    break;
            }
        }

        if (x < leftTrim || x >= width - rightTrim)
            return false;

        // Hollow out the underside from WITHIN a rectangular base. The top
        // row stays entirely solid so doors, enemies and landing remain safe.
        if (roll == 84 && thickness >= 4 &&
            width >= 8 && depth >= thickness / 2)
        {
            int centre = width / 2;
            int cavityHalfWidth = Mathf.Min(3, (width - 4) / 2);
            if (x >= centre - cavityHalfWidth && x < centre + cavityHalfWidth)
                return false;
        }
        return true;
    }

    // Perlin detail is sampled ON THE PIXEL GRID, not drawn as a curve.
    // Top landing layers remain intact; only the interior sides and bottom
    // are removed. A central spine is always preserved.
    static bool NoiseTile(int width,int thickness,int seed,int x,int depth)
    {
        const int topLayers=2;
        const float scale=.37f, CarvingStrength=.7f;
        if(depth<topLayers || thickness<=3 || width<7) return true;
        float noiseX = seed * 0.01321f;
        float noiseY = seed * 0.02177f;
        float depthProgress = (float)(depth - topLayers + 1) /
            Mathf.Max(1, thickness - topLayers);

        // Each side evolves continuously in depth, then snaps to tile cells.
        float leftNoise = Mathf.PerlinNoise(
            noiseX + depth * scale, noiseY + 2.3f);
        float rightNoise = Mathf.PerlinNoise(
            noiseX + 13.7f, noiseY + depth * scale);
        int maxTrim = Mathf.Min((width - 4) / 2, 4);
        int leftCut = Mathf.FloorToInt(
            maxTrim * CarvingStrength * depthProgress *
            Mathf.Lerp(0.4f, 1.4f, leftNoise));
        int rightCut = Mathf.FloorToInt(
            maxTrim * CarvingStrength * depthProgress *
            Mathf.Lerp(0.4f, 1.4f, rightNoise));

        // Never carve away the central supportive column.
        if (x < leftCut || x >= width - rightCut)
            return false;

        // Add a few smaller inward pockets along the bottom edge without
        // thinning the top surface or cutting the entire block in two.
        if (depth >= thickness - 2 &&
            x > leftCut && x < width - rightCut - 1)
        {
            int center = width / 2;
            if (Mathf.Abs(x - center) >= 2)
            {
                float pocketNoise = Mathf.PerlinNoise(
                    noiseX + (x) * scale,
                    noiseY + depth * scale + 9.1f);
                if (pocketNoise < 0.20f * CarvingStrength)
                    return false;
            }
        }

        return true;
    }
    // Doors use reachable, flat connector pads rather than carving a large
    // island or moving a planned enemy. Add pads only when existing pads
    // cannot host all the graph edges, keeping protected jumps intact.
    bool DoorClear(Rect b)
    {
        var clear=Rect.MinMaxRect(b.center.x-1.6f,b.yMax+.01f,b.center.x+1.6f,b.yMax+3f);
        foreach(var r in solids) if(clear.Overlaps(r)) return false;
        foreach(var p in reservations) if(clear.Overlaps(p.bounds)) return false;
        return true;
    }

    void ReserveDoorSteps(int count)
    {
        entryStep=steps.FindIndex(b=>b.width>=Width && DoorClear(b));
        if(entryStep<0) throw new InvalidOperationException("No clear V15 entry pad");
        var selected=new List<int>{entryStep};
        while(doorSteps.Count<count)
        {
            int best=-1;
            float score=-1;
            for(int i=0;i<steps.Count;i++)
            {
                if(selected.Contains(i) || steps[i].width<Width || !DoorClear(steps[i])) continue;
                float distance=float.MaxValue;
                foreach(int j in selected) distance=Mathf.Min(distance,Vector2.Distance(Top(steps[i]),Top(steps[j])));
                if(distance>score){score=distance;best=i;}
            }
            if(best<0)
            {
                // Single-island rooms may only have a socket. Extend from
                // an already verified pad using the same arc validator.
                int parents=steps.Count;
                for(int i=0;i<parents && best<0;i++)
                for(int dx=6;dx<=span && best<0;dx++)
                for(int side=-1;side<=1 && best<0;side+=2)
                for(int dy=0;dy<=Mathf.FloorToInt(rise*4) && best<0;dy++)
                {
                    Vector2 point=Top(steps[i])+new Vector2(side*dx,dy*.25f);
                    Rect b=Block(point);
                    if(!DoorClear(b) || !CanAdd(point,i)) continue;
                    int oldSolids=solids.Count,oldFlights=protectedFlight.Count,oldLinks=links.Count;
                    try {best=Add(point,i);}
                    catch(InvalidOperationException)
                    {
                        if(steps.Count>parents) steps.RemoveAt(steps.Count-1);
                        if(stripStarts.Count>parents) stripStarts.RemoveAt(stripStarts.Count-1);
                        solids.RemoveRange(oldSolids,solids.Count-oldSolids);
                        protectedFlight.RemoveRange(oldFlights,protectedFlight.Count-oldFlights);
                        links.RemoveRange(oldLinks,links.Count-oldLinks);
                    }
                }
            }
            if(best<0) throw new InvalidOperationException("Insufficient accessible V15 door pads");
            selected.Add(best);
            doorSteps.Add(best);
        }
    }
    public void Validate()
    {
        foreach(var pair in ports)
        {
            // Shared junctions can be above the original socket.
            var point=Port(pair.Key.Item1,pair.Key.Item2);
            if(!steps.Contains(Block(point+Vector2.right*pair.Key.Item2*6)))
                throw new InvalidOperationException("Missing port");
        }
        var seen=new HashSet<int>{0};
        bool changed=true;
        while(changed)
        {
            changed=false;
            foreach(var link in links)
            {
                if(seen.Contains(link.x)) changed|=seen.Add(link.y);
                if(seen.Contains(link.y)) changed|=seen.Add(link.x);
            }
        }
        foreach(var link in links)
        {
            if(link.x<0)
            {
                var end=Top(steps[link.y]);
                int id=-link.x-1;
                if(!Both(Port(id,end.x<reservations[id].offset.x?-1:1),end))
                    throw new InvalidOperationException("Obstructed island port");
            }
            if(link.x>=0 && link.y>=0 && !Both(Top(steps[link.x]),Top(steps[link.y])))
                throw new InvalidOperationException("V15.5 path obstructed after infill");
        }
        if(seen.Count!=steps.Count+pieces.Count) throw new InvalidOperationException("Disconnected V15.5 room");
    }
}

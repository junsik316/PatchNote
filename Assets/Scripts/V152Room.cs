using System;
using System.Collections.Generic;
using UnityEngine;
using Piece=V15Room.Piece;
using Shape=V15Room.Shape;

// V15.4 places complete V14 islands before routing between their edge surfaces.
// Positions use integer columns and quarter-unit elevations.
public sealed class V152Room
{
    public readonly List<Piece> pieces=new List<Piece>();
    public readonly List<Rect> steps=new List<Rect>();
    public readonly List<Vector2Int> links=new List<Vector2Int>();
    public int infillStart;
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

    public V152Room(MapTree.Node node,V14Island.Settings config,Shape mode,float share)
    {
        s=config;
        shape=V15Room.Resolve(mode,node.roomSeed);
        phase=(node.roomSeed & 65535)*.000096f;
        rise=Mathf.Floor(V14Island.DoubleJumpHeight(s)*Mathf.Clamp(s.safety,.1f,.85f)*2)/4;
        span=Mathf.FloorToInt(Mathf.Min(18,s.runSpeed*s.jumpSpeed/s.gravity*1.6f*s.safety));
        if(span<6 || rise<.5f || s.fixedStep<=0 || s.gravity<=0 || s.jumpSpeed<=0)
            throw new ArgumentException("V15.4 needs more jump clearance or horizontal speed");
        var slots=V14Island.Plan(node,s,true);
        var islands=slots.ConvertAll(slot=>V14Island.Build(slot,s,node.combatGrade));
        if(slots.Count==0) throw new InvalidOperationException("No islands");
        for(int attempt=0;attempt<4;attempt++)
        {
            reservations.Clear();steps.Clear();solids.Clear();links.Clear();
            protectedFlight.Clear();connections.Clear();pieces.Clear();ports.Clear();
            try
            {
                Layout(slots,islands,attempt);
                // Build shared ascents before the lower side branches.
                foreach(var e in connections) if(e.fromSide==e.toSide) Route(e);
                foreach(var e in connections) if(e.fromSide!=e.toSide) Route(e);
                if(steps.Count==0) Socket(0,1);
                pieces.AddRange(reservations);
                infillStart=steps.Count;
                int extras=Mathf.Min(24,Mathf.RoundToInt(steps.Count*(1-Mathf.Clamp01(share))));
                for(int i=0;i<extras;i++) if(!Fill()) break;
                Validate();
                return;
            }
            catch(InvalidOperationException ex)
            {
                if(attempt==3) throw new InvalidOperationException($"V15.4 seed={node.roomSeed} shape={shape}",ex);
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
            Bridge(a,b,false);
        }
        else Bridge(a,b,true);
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

    Vector2 Field(Vector2 p,int dir)
    {
        float wave=Mathf.Sin(p.x*.048f+phase);
        float noise=.18f*Mathf.Sin(p.y*.13f+p.x*.09f+phase);
        switch(shape)
        {
            case Shape.Horizontal:
                return new Vector2(dir,Mathf.Clamp((14*wave-p.y)*.075f,-1,1)+noise).normalized;
            case Shape.Rising:
                return new Vector2(.65f+.42f*wave,1+noise).normalized;
            case Shape.Branch:
                return new Vector2(dir*(.45f+Mathf.Abs((float)Math.Tanh(p.x/45))),1.1f+noise).normalized;
            default:return Vector2.right;
        }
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
        int apex=Mathf.FloorToInt(s.jumpSpeed/g);
        if(apex<1 || apex>2000) return false;
        float y=from.y,v=s.jumpSpeed;
        int begin=-1,end=-1;
        for(int k=1;k<=5*apex+8;k++)
        {
            if(k==apex+1) v=s.jumpSpeed;
            v-=g;y+=v*dt;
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
            float Height(int n)=>dt*n*(s.jumpSpeed-g*(n+1)*.5f);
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
                for(int x=0;x<part.width;x++)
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
            throw new InvalidOperationException($"Blocked V15.4 jump {a} to {b}");
    }
    bool CanAdd(Vector2 p,int parent)=>Free(Block(p)) && Both(Top(steps[parent]),p);
    int Add(Vector2 p,int parent)
    {
        var block=Block(p);
        if(!Free(block)) throw new InvalidOperationException("V15.4 occupied step");
        int id=steps.Count;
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
    float Quality(Vector2 start,Vector2 p,int dir)
    {
        Vector2 d=p-start;
        float alignment=Vector2.Dot(d.normalized,Field(start,dir));
        float single=V14Island.DoubleJumpHeight(s)*.5f;
        float up=Mathf.Abs(d.y);
        float singleTime=(s.jumpSpeed+Mathf.Sqrt(Mathf.Max(0,s.jumpSpeed*s.jumpSpeed-2*s.gravity*up)))/s.gravity;
        bool needsTwo=up>single || Mathf.Abs(d.x)>s.runSpeed*singleTime;
        float effort=Mathf.Max(up/(2*single),Mathf.Abs(d.x)/(3*s.runSpeed*s.jumpSpeed/s.gravity));
        float movement=(needsTwo ? .8f : 0)-Mathf.Abs(effort-.65f);
        int connections=0;
        foreach(var r in steps)
            if((Top(r)-p).sqrMagnitude<span*span && Both(p,Top(r))) connections++;
        return 4*alignment+movement+.12f*Mathf.Min(3,connections);
    }

    bool Fill()
    {
        var pool=new List<(int parent,Vector2 p,float density)>();
        float min=float.MaxValue,max=float.MinValue;
        foreach(var r in steps){min=Mathf.Min(min,r.xMin);max=Mathf.Max(max,r.xMax);}
        for(int i=0;i<infillStart;i++)
        foreach(int sign in new[]{-1,1})
        foreach(int h in new[]{-1,1})
        {
            Vector2 p=Top(steps[i])+new Vector2(sign*6,rise*h);
            if(p.x<min || p.x>max || !CanAdd(p,i)) continue;
            pool.Add((i,p,Density(p)));
        }
        pool.Sort((a,b)=>a.density.CompareTo(b.density));
        if(pool.Count==0) return false;
        int best=-1;float bestValue=float.NegativeInfinity;
        var neighbors=new List<int>();
        for(int k=0;k<Math.Min(6,pool.Count);k++)
        {
            var found=new List<int>();
            for(int j=0;j<steps.Count;j++)
                if(Vector2.Distance(pool[k].p,Top(steps[j]))<=span && Both(pool[k].p,Top(steps[j]))) found.Add(j);
            var start=Top(steps[pool[k].parent]);
            float score=Quality(start,pool[k].p,pool[k].p.x<start.x?-1:1)+found.Count*.4f;
            if(score>bestValue){bestValue=score;best=k;neighbors=found;}
        }
        var c=pool[best];
        int id=Add(c.p,c.parent);
        foreach(int j in neighbors) if(j!=c.parent)
        {
            if(!Both(c.p,Top(steps[j]))) continue;
            Protect(c.p,Top(steps[j]));links.Add(new Vector2Int(id,j));
        }
        return true;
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
                throw new InvalidOperationException("V15.4 path obstructed after infill");
        }
        if(seen.Count!=steps.Count+pieces.Count) throw new InvalidOperationException("Disconnected V15.4 room");
    }
}

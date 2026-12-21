using System;
using System.Collections.Generic;
using UnityEngine;
using Piece=V15Room.Piece;
using Shape=V15Room.Shape;

// Plan the small route and reserve the complete V14 footprint at each socket.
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
            throw new ArgumentException("V15.3 needs more jump clearance or horizontal speed");
        var slots=V14Island.Plan(node,s,true);
        var islands=slots.ConvertAll(slot=>V14Island.Build(slot,s,node.combatGrade));
        int root=Add(new Vector2(0,0),-1);
        int left=root,right=root;
        // Split the closed skeleton before growing either lane. The spatial
        // field is independent of the player's movement parameters.
        int split=shape==Shape.Loop?(slots.Count+1)/2:slots.Count;
        for(int i=0;i<split;i++)
        {
            int dir=ChooseFront(left,right);
            int tail=dir<0?left:right;
            Vector2 goal=Top(steps[tail])+Field(Top(steps[tail]),dir)*34;
            for(int j=0;j<5;j++)
            {
                tail=Grow(tail,dir,islands[i]);
                if((Top(steps[tail]).x-goal.x)*dir>=0) break;
            }
            int next=Dock(tail,dir,islands[i],slots[i]);
            if(dir<0) left=next; else right=next;
        }
        if(shape==Shape.Loop && slots.Count>0)
            CloseLoop(left,right,slots,islands,split);
        if(shape==Shape.Branch && slots.Count>0)
        {
            // Split below the first connector, preserving its overhead flight.
            foreach(int dx in new[]{5,6,7,-5,-6,-7})
            {
                Vector2 fork=new Vector2(dx,-rise);
                if(!CanAdd(fork,root)) continue;
                Add(fork,root);
                break;
            }
        }
        pieces.AddRange(reservations);
        infillStart=steps.Count;
        int extras=Mathf.Min(24,Mathf.RoundToInt(steps.Count*(1-Mathf.Clamp01(share))));
        for(int i=0;i<extras;i++) if(!Fill()) break;
        Validate();
    }

    int ChooseFront(int left,int right)
    {
        if(shape==Shape.Loop || shape==Shape.Rising) return 1;
        Vector2 l=Top(steps[left]),r=Top(steps[right]);
        // Spatial balance only. No trajectory tests or jump stats here.
        return -l.x+3*Mathf.Sin(phase)<r.x ? -1:1;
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

    int Dock(int tail,int dir,V14Island.Island a,V14Island.Slot slot)
    {
            int i=reservations.Count;
            Vector2 start=Top(steps[tail]);
            float edge=start.x+dir*5;
            float near=End(a,dir<0),far=End(a,dir>0);
            Vector2 offset=new Vector2(dir>0?edge:edge-a.width,start.y-near);
            float high=float.MinValue;
            foreach(var g in a.groups) high=Mathf.Max(high,Mathf.Max(g.surface)*.25f);
            float low=Mathf.Min(a.bottom)*.25f;
            var bounds=new Rect(offset.x,offset.y+low,a.width,high-low);
            if(!Free(bounds)) throw new InvalidOperationException("V15.3 blocked reservation");
            reservations.Add(new Piece{slot=slot,island=a,offset=offset,bounds=bounds});
            // The solid envelope reserves space. Only actual end surfaces
            // participate in the two inbound/outbound jump tests.
            Vector2 entry=new Vector2(edge+dir,start.y);
            Vector2 exit=new Vector2(edge+dir*(a.width-1),offset.y+far);
            int next=Add(exit+Vector2.right*dir*6,-1);
            Protect(start,entry);
            Protect(exit,Top(steps[next]));
            // Negative indices denote an island whose internal traversal is
            // supplied by the V14 terrain generator.
            links.Add(new Vector2Int(tail,-i-1));
            links.Add(new Vector2Int(-i-1,next));
            return next;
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
            throw new InvalidOperationException($"Blocked V15.3 jump {a} to {b}");
    }
    bool CanAdd(Vector2 p,int parent)=>Free(Block(p)) && Both(Top(steps[parent]),p);
    int Add(Vector2 p,int parent)
    {
        var block=Block(p);
        if(!Free(block)) throw new InvalidOperationException("V15.3 occupied step");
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

    int Grow(int parent,int dir,V14Island.Island island)
    {
        Vector2 start=Top(steps[parent]);
        var list=new List<(Vector2 point,float growth,float density)>();
        for(int dx=6;dx<=span+6;dx+=2)
        for(int k=-4;k<=4;k++)
        {
            float dy=Mathf.Round(k*rise*2)*.25f;
            Vector2 p=start+new Vector2(dx*dir,dy);
            if(!CanAdd(p,parent)) continue;
            // Average over the projected terrain, so a long island cannot
            // dominate just because it contributed more samples.
            float agreement=0;
            int samples=0;
            Vector2 movement=(p-start).normalized;
            float originX=p.x+dir*5-(dir<0?island.width:0);
            float originY=p.y-End(island,dir<0);
            foreach(var group in island.groups)
            {
                if(group.upper) continue;
                for(int x=0;x<group.width;x+=4)
                {
                    Vector2 surface=new Vector2(originX+group.x+x+.5f,originY+group.surface[x]*.25f);
                    agreement+=Vector2.Dot(movement,Field(surface,dir));
                    samples++;
                }
            }
            list.Add((p,Quality(start,p,dir)+agreement/Mathf.Max(1,samples),Density(p)));
        }
        if(list.Count==0) throw new InvalidOperationException("No V15.3 growth candidate");
        list.Sort((a,b)=>b.growth.CompareTo(a.growth));
        int best=0;
        for(int j=1;j<Math.Min(4,list.Count);j++)
            if(list[j].density<list[best].density) best=j;
        return Add(list[best].point,parent);
    }
    public int upperCount;
    void CloseLoop(int left,int right,List<V14Island.Slot> slots,List<V14Island.Island> islands,int split)
    {
        float roof=Mathf.Max(Top(steps[left]).y,Top(steps[right]).y);
        foreach(var p in reservations) roof=Mathf.Max(roof,p.bounds.yMax);
        float delta=0,depth=0;
        int required=24;
        for(int i=split;i<slots.Count;i++)
        {
            var island=islands[i];
            required+=island.width+10;
            depth=Mathf.Max(depth,End(island,false)-delta-Mathf.Min(island.bottom)*.25f);
            delta+=End(island,true)-End(island,false);
        }
        while(Top(steps[right]).x-Top(steps[left]).x<required)
            right=Add(Top(steps[right])+Vector2.right*6,right);
        roof+=Mathf.Ceil(V14Island.DoubleJumpHeight(s))+5+depth;
        int Ascend(int id,int dir,float target)
        {
            while(Top(steps[id]).y<target)
            {
                Vector2 p=Top(steps[id]);
                id=Add(new Vector2(p.x+dir*6,Mathf.Min(target,p.y+rise)),id);
            }
            return id;
        }
        int l=Ascend(left,-1,roof),r=Ascend(right,1,roof+delta);
        // Leave enough clearance above the ramps before bridging back.
        // A direct jump skips the final ramp steps at either end.
        float turnRise=Mathf.Floor(V14Island.DoubleJumpHeight(s)*2.4f)/4;
        int run=Mathf.CeilToInt((V14Island.DoubleJumpHeight(s)+4)/turnRise);
        int a=l,b=r;
        for(int i=0;i<run;i++)
        {
            a=Add(Top(steps[a])+new Vector2(-5,turnRise),a);
            b=Add(Top(steps[b])+new Vector2(5,turnRise),b);
        }
        int crossing=5*run+3;
        a=Add(Top(steps[a])+Vector2.right*crossing,a);
        b=Add(Top(steps[b])+Vector2.left*crossing,b);
        // Distribute islands across the upper side instead of leaving an
        // empty return bridge. Account for each island's actual exit height.
        upperCount=slots.Count-split;
        int spare=Mathf.RoundToInt(Top(steps[b]).x-Top(steps[a]).x)-required+24;
        int gap=spare/(upperCount+1);
        for(int i=split;i<slots.Count;i++)
        {
            int count=gap/7;
            for(int k=0;k<count;k++) a=Add(Top(steps[a])+Vector2.right*7,a);
            a=Dock(a,1,islands[i],slots[i]);
        }
        int distance=Mathf.RoundToInt(Top(steps[b]).x-Top(steps[a]).x);
        int n=Mathf.CeilToInt(distance/(float)span);
        Vector2 origin=Top(steps[a]);
        for(int i=1;i<n;i++) a=Add(origin+Vector2.right*Mathf.Round(distance*i/(float)n),a);
        Protect(Top(steps[a]),Top(steps[b]));
        links.Add(new Vector2Int(a,b));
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
            if(link.x>=0 && link.y>=0 && !Both(Top(steps[link.x]),Top(steps[link.y])))
                throw new InvalidOperationException("V15.3 path obstructed after infill");
        }
        if(seen.Count!=steps.Count+pieces.Count) throw new InvalidOperationException("Disconnected V15.3 room");
    }
}

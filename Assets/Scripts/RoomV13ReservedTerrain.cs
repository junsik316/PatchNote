using System;
using System.Collections.Generic;
using System.Linq;

// Local coordinates are in quarter steps on Y. A five-rise cell has a
// lower landing, two middle banks, two upper banks and optional seam pads.
internal sealed class RoomV13ReservedTerrain
{
    readonly RoomV13CompositionResult room;
    readonly RoomV13Reservation plan;
    readonly V13Motion body;
    readonly V13TerrainPolicy policy;
    readonly RoomV13Jump solver;
    readonly int pitch,h,outer,inner,corner;
    readonly RoomV13TerrainRoute route=new RoomV13TerrainRoute();

    public static RoomV13TerrainRoute Build(RoomV13CompositionResult room,V13Motion body,V13TerrainPolicy policy)
        => new RoomV13ReservedTerrain(room,body,policy).Generate();

    RoomV13ReservedTerrain(RoomV13CompositionResult room,V13Motion motion,V13TerrainPolicy policy)
    {
        policy.Validate();
        this.room=room;this.policy=policy;body=motion;
        solver=new RoomV13Jump(body,policy.HorizontalPower);
        plan=new RoomV13Reservation(room.Graph,policy);
        // Five equally spaced levels. Keep the reverse descent below the
        // fall-damage threshold, including the last jump across a seam.
        double fall=(body.SafeLandingSpeed*body.SafeLandingSpeed-body.Jump*body.Jump)/(2*body.Gravity);
        h=(int)Math.Floor(4*Math.Min(fall,Math.Min(body.Rise,body.PhysicalSingleRise*1.2)));
        h=Math.Min(h,24);
        if(h<=0 || body.Jumps<2) throw new InvalidOperationException("Reserved routes need reversible double jumps.");
        double reach=Math.Min(solver.Reach(h*.25),solver.Reach(-h*.25));
        pitch=Math.Max(30,2*(int)Math.Round((.90*reach+2*6+body.Pad-2*body.Half-.5)/2));
        corner=(int)Math.Round((pitch-body.Pad+2*body.Half+.5-.9*reach)/2);
        outer=Math.Max(12,corner+body.Pad+1);inner=outer-body.Pad-1;
    }

    RoomV13TerrainRoute Generate()
    {
        var graph=room.Graph;
        foreach(var n in graph.Nodes)
        {
            var cell=plan.Cells[n.Id];
            var a=new V13Area{NodeId=n.Id,Seed=n.Seed,Role=room.Plan.Roles[n.Id],Side=pitch,
                Movement=room.Plan.Budgets[n.Id].MovementBudget,Combat=room.Plan.Budgets[n.Id].CombatBudget};
            a.Difficulty=policy.Difficulty(a.Movement);
            route.Areas.Add(new V13PlacedArea{Area=a,X=cell.x*pitch,YQ=cell.y*5*h});
            Grow(a);
            if(a.Platforms.Count==0) throw new InvalidOperationException("No safe bank layout at "+n.Id);
        }
        route.Grid=new RoomV13Grid(plan,pitch,5*h*.25,route.Areas.Sum(p=>p.Area.Platforms.Count));
        foreach(var p in route.Areas)
        {
            route.Grid.Record(p);
            foreach(var box in p.Area.Solids) route.Solids.Add(p.World(box));
        }
        foreach(var e in graph.Edges)
        {
            var l=route.Areas[e.A];var r=route.Areas[e.B];
            if(l.YQ>r.YQ || l.YQ==r.YQ && l.X>r.X){var tmp=l;l=r;r=tmp;}
            var start=l.Area.PortTo(r.Area.NodeId);var end=r.Area.PortTo(l.Area.NodeId);
            var s=l.World(start.Surface);var t=r.World(end.Surface);
            var c=new V13Crossing{FromNode=l.Area.NodeId,ToNode=r.Area.NodeId,Start=start,End=end,
                GoalX=r.X-l.X,GoalY=(r.YQ-l.YQ)*.25};
            if(l.YQ==r.YQ)
            {
                c.Bridge=V13Platform.Flat(V13PlatformKind.Bridge,(int)(t.Left-s.Right),(int)s.Right,(int)(s.Top*4));
                c.Bridge.BottomQ=-2;c.Bridge.AddSolids(route.Solids);
            }
            route.Crossings.Add(c);
        }
        foreach(var c in route.Crossings.Where(e=>e.Bridge==null))
        {
            var s=route.Areas[c.FromNode].World(c.Start.Surface);
            var t=route.Areas[c.ToNode].World(c.End.Surface);
            c.Forward=Flight(s,t,route.Solids);c.Reverse=Flight(t,s,route.Solids);
            if(c.Forward==null || c.Reverse==null)
                throw new InvalidOperationException($"Blocked seam {c.FromNode}-{c.ToNode} at {s.Left},{s.Top} -> {t.Left},{t.Top}");
            c.Score=Math.Abs(c.Forward.EndX-c.Forward.StartX)/Math.Min(solver.Reach(t.Top-s.Top),solver.Reach(s.Top-t.Top));
        }
        route.EntryIndex=graph.EntryId;route.GrowthRootIndex=graph.GrowthRootId;
        GrowField();
        if(!route.Clear()) throw new InvalidOperationException("Late obstruction of reserved route");
        return route;
    }

    // A separate growth stream cannot consume a route node or its budget.
    // Only reachable surfaces enter the frontier, including prior field pads.
    void GrowField()
    {
        if(policy.FieldDensity<=0) return;
        var grid=route.Grid;
        var rng=new SeededRandom(SeedUtility.Attempt(room.Graph.Seed,17019));
        var frontier=new List<V13Box>();
        var protectedSpace=new List<V13Box>();
        void Protect(V13Flight f,V13PlacedArea owner=null)
        {
            if(f==null) return;
            foreach(var b in f.Sweep) protectedSpace.Add(owner==null ? b : owner.World(b));
        }
        foreach(var p in route.Areas)
        {
            foreach(var platform in p.Area.Platforms)
                for(int g=0;g<platform.Groups.Count;g++) frontier.Add(p.World(platform.Pad(g)));
            foreach(var l in p.Area.Links){Protect(l.Forward,p);Protect(l.Reverse,p);}
        }
        foreach(var c in route.Crossings){Protect(c.Forward);Protect(c.Reverse);}
        int cells=grid.Columns*grid.Rows;
        int target=(int)Math.Round((cells-route.Areas.Count)*policy.SpaceUnits*policy.FieldDensity);
        int cap=(int)Math.Ceiling(policy.SpaceUnits*policy.FieldDensity);
        var counts=new int[cells];
        for(int i=frontier.Count-1;i>0;i--)
        {
            int j=rng.Next(i+1);
            var temp=frontier[j];frontier[j]=frontier[i];frontier[i]=temp;
        }
        // Spread across empty cells before trying a second shelf in each.
        for(int level=1;level<=cap && route.Field.Count<target;level++)
        for(int i=0;i<frontier.Count && route.Field.Count<target;i++)
        {
            var s=frontier[i];
            for(int attempt=0;attempt<18;attempt++)
            {
                int width=rng.Next(body.Pad,body.Pad+4);
                int dx=rng.Next(2)==0 ? -1 : 1;
                int gap=rng.Next(4,Math.Max(5,(int)solver.Reach(0)));
                int x=dx>0 ? (int)s.Right+gap : (int)s.Left-gap-width;
                int q=(int)(s.Top*4)+rng.Next(-h,h+1);
                var t=new V13Box(x,q*.25-.5,x+width,q*.25);
                int cell=grid.Index(t.Left,t.Bottom);
                if(cell<0 || grid.Index(t.Right-.001,t.Top)!=cell || counts[cell]>=level ||
                    grid.Count(cell%grid.Columns,cell/grid.Columns)!=0) continue;
                if(Math.Abs(t.Top-s.Top)<1 && gap<10) continue;
                bool blocked=false;
                foreach(var b in route.Solids)
                    if(t.Left<b.Right+2 && b.Left<t.Right+2 &&
                        Math.Max(t.Bottom-b.Top,b.Bottom-t.Top)<Math.Max(3,body.BodyHeight+body.Margin))
                    {blocked=true;break;}
                if(blocked || protectedSpace.Exists(b=>b.Overlaps(t))) continue;
                route.Solids.Add(t);
                var f=Flight(s,t,route.Solids);
                var r=f==null ? null : Flight(t,s,route.Solids);
                if(r==null){route.Solids.RemoveAt(route.Solids.Count-1);continue;}
                var shelf=V13Platform.Flat(V13PlatformKind.Field,width,x,q);
                shelf.BottomQ=-2;
                route.Field.Add(new V13FieldShelf{Platform=shelf,Source=s,Forward=f,Reverse=r});
                counts[cell]++;
                frontier.Add(t);Protect(f);Protect(r);
                break;
            }
        }
    }

    V13Flight Flight(V13Box s,V13Box t,List<V13Box> solids)
    {
        if(!solver.Sample(s,t,t,solids,true,out var arc)) return null;
        var f=solver.Materialize(arc);
        return f.Clear(solids) ? f : null;
    }

    void Grow(V13Area a)
    {
        var pos=plan.Cells[a.NodeId];
        var targets=new Dictionary<int,(int side,int level)>();
        foreach(var e in room.Graph.Edges)
        {
            int v=e.A==a.NodeId ? e.B : e.B==a.NodeId ? e.A : -1;
            if(v<0) continue;
            var q=plan.Cells[v];
            targets[v]=q.y==pos.y ? (q.x-pos.x,1) : (plan.Banks[(a.NodeId,v)],2*(q.y-pos.y));
        }
        // Compare independent growth and free contiguous extensions. Keep
        // the layouts local, so losing trials cannot alter global occupancy.
        double best=double.PositiveInfinity;
        for(int trial=0;trial<6;trial++)
        {
            var candidate=new V13Area{Seed=a.Seed,NodeId=a.NodeId,Movement=a.Movement,Difficulty=a.Difficulty,Role=a.Role,Combat=a.Combat};
            if(!TryShape(candidate,targets,new SeededRandom(SeedUtility.Attempt(a.Seed,trial)),trial)) continue;
            var growth=candidate.Links.Where(l=>l.From!=l.To && candidate.Platforms[l.To].Kind==V13PlatformKind.Growth).ToList();
            double baseline=.18+.50*a.Difficulty;
            double desired=baseline;
            double error=0;
            foreach(var l in growth)
            {
                double effort=Math.Max(l.Forward.Precision,l.Reverse.Precision)/5;
                error+=Math.Abs(desired-effort)+(l.Forward.SecondAt<0 ? .2*a.Difficulty : 0);
                desired=baseline-.25*Math.Max(0,effort-.4);
            }
            double width=candidate.Platforms.Where(p=>p.Kind!=V13PlatformKind.Port).Sum(p=>p.Width);
            double targetWidth=body.Pad*policy.SpaceUnits;
            var box=candidate.CoreBounds();
            double ratio=(box.Right-box.Left)/(box.Top-box.Bottom);
            double score=error/growth.Count+.5*Math.Abs(width/targetWidth-1)+.15*Math.Abs(Math.Log(ratio));
            if(score>=best) continue;
            best=score;
            a.Platforms.Clear();a.Solids.Clear();a.Links.Clear();a.Ports.Clear();
            a.Platforms.AddRange(candidate.Platforms);a.Solids.AddRange(candidate.Solids);
            a.Links.AddRange(candidate.Links);a.Ports.AddRange(candidate.Ports);
            a.Spent=candidate.Spent;a.Filled=candidate.Filled;
        }
    }

    bool TryShape(V13Area a,Dictionary<int,(int side,int level)> targets,SeededRandom rng,int trial)
    {
        var slots=new Dictionary<(int,int),int>();
        void Add(int x,int q,int parent,V13PlatformKind kind)
        {
            var p=V13Platform.Flat(kind,body.Pad,x-body.Pad/2,q);p.BottomQ=-2;
            int id=a.Platforms.Count;
            a.Platforms.Add(p);
            if(parent>=0) a.Links.Add(new V13Link{From=parent,To=id});
        }
        Add(0,-h,-1,a.Role==RoomV13GameplayRole.Terminal ? V13PlatformKind.Terminal : V13PlatformKind.Center);
        foreach(int d in new[]{-1,1})
        {
            int mid=a.Platforms.Count;
            bool extend=trial!=0 && !targets.ContainsValue((d,1)) && !targets.ContainsValue((d,2)) &&
                rng.NextDouble()<.85-.6*a.Difficulty;
            int shift=trial==0 ? 0 : rng.Next(-1,2);
            int height=trial==0 ? 0 : rng.Next(-1,2);
            if(extend && rng.NextDouble()>.3+a.Difficulty) height=-h/2;
            Add(d*(inner+shift),height,0,V13PlatformKind.Growth);
            if(extend)
            {
                var p=a.Platforms[mid];
                int extra=Math.Min(body.Pad+1,pitch/2-(inner+shift)-body.Pad/2);
                if(extra<body.Pad) return false;
                int old=p.Width;
                if(d<0){p.X-=extra;p.Groups[0].Start=p.Groups[0].PadStart=extra;}
                Array.Resize(ref p.TopQ,old+extra);
                int start=d>0 ? old : 0;
                int offset=d<0 ? extra-body.Pad : 0;
                p.Groups.Insert(d>0 ? 1 : 0,new V13HeightGroup{Start=start,PadStart=start+offset,PadWidth=body.Pad,Width=extra});
            }
            else
            {
                slots[(d,1)]=a.Platforms.Count;
                bool fixedBank=targets.ContainsValue((d,1)) || targets.ContainsValue((d,2));
                int top=fixedBank || trial==0 ? h : h-rng.Next(0,4);
                int x=fixedBank || trial==0 ? outer : outer-rng.Next(0,3);
                if(x-inner-shift<body.Pad+1) return false;
                Add(d*x,top,mid,V13PlatformKind.Growth);
            }
            foreach(int level in new[]{-2,2})
            {
                bool required=targets.ContainsValue((d,level));
                if(!required)
                {
                    // Additional independent shelves only where the seam is free.
                    if(extend && level>0 || trial==0 || rng.NextDouble()>.65) continue;
                    var cell=plan.Cells[a.NodeId];
                    if(plan.Cells.Any(c=>c.y==cell.y+Math.Sign(level) && Math.Abs(c.x-cell.x)<=1)) continue;
                }
                slots[(d,level)]=a.Platforms.Count;
                Add(d*corner,level*h,level>0 ? mid+1 : 0,required ? V13PlatformKind.Port : V13PlatformKind.Growth);
            }
        }
        foreach(var kv in targets)
        {
            int id=slots[kv.Value];
            a.Ports.Add(new V13Port{Platform=id,Neighbor=kv.Key,Side=kv.Value.side,Surface=a.Platforms[id].Pad(0)});
        }
        for(int i=0;i<a.Platforms.Count;i++)
        {
            var p=a.Platforms[i];
            if(trial!=0 && (p.YQ>-h || i==0 && !targets.Values.Any(v=>v.level<0)) && !a.Ports.Exists(port=>port.Platform==i))
                RoomV13Platform.Surface(p,SeedUtility.Attempt(SeedUtility.Attempt(a.Seed,trial),i),
                    pitch/2,body,policy,a.Difficulty);
            int first=a.Solids.Count;
            p.AddSolids(a.Solids);
            for(int k=first;k<a.Solids.Count;k++)
            for(int j=0;j<first;j++)
            {
                var x=a.Solids[k];var y=a.Solids[j];
                if(x.Left<y.Right && x.Right>y.Left &&
                   Math.Max(x.Bottom-y.Top,y.Bottom-x.Top)<body.BodyHeight+body.Margin) return false;
            }
        }
        for(int i=0;i<a.Platforms.Count;i++)
        {
            var p=a.Platforms[i];
            for(int g=1;g<p.Groups.Count;g++)
            {
                var left=p.Pad(g-1);var right=p.Pad(g);
                if(left.Top==right.Top) continue;
                if(!solver.TryCross(left,right,a.Solids,out var f) ||
                   !solver.TryCross(right,left,a.Solids,out var r)) return false;
                a.Links.Add(new V13Link{From=i,To=i,Forward=f,Reverse=r});
            }
        }
        foreach(var link in a.Links)
        {
            if(link.From==link.To) continue;
            var child=a.Platforms[link.To];
            var s=a.Platforms[link.From].Pad(0);var t=child.Edge(child.X<0 ? 1 : -1);
            link.Forward=Flight(s,t,a.Solids);link.Reverse=Flight(t,s,a.Solids);
            if(link.Forward==null || link.Reverse==null)
                return false;
            if(a.Platforms[link.To].Kind==V13PlatformKind.Port) continue;
            solver.Measure(link.Forward,s,t,a.Solids);solver.Measure(link.Reverse,t,s,a.Solids);
            if(link.Forward.SecondAt>=0 && link.Forward.Window<.08 ||
               link.Reverse.SecondAt>=0 && link.Reverse.Window<.08) return false;
            link.SafeCost=link.Cost;
            link.MinimumCost=solver.Sample(s,t,t,a.Solids,false,out var raw) ?
                Math.Min(raw.Cost,link.Forward.Cost) : link.Forward.Cost;
            link.Debit=policy.Debit(a.Movement,Math.Max(link.Forward.Precision,link.Reverse.Precision));
            a.Spent+=link.Debit;
        }
        int width=a.Platforms.Where(p=>p.Kind!=V13PlatformKind.Port).Sum(p=>p.Width);
        foreach(var p in a.Platforms) if(p.Kind!=V13PlatformKind.Port)
        {a.Filled++;p.CombatShare=a.Combat*p.Width/width;}
        return a.Spent<=a.Movement;
    }
}

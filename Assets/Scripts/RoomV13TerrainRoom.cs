using System;
using System.Collections.Generic;

// Assemble the schema-2 routes as one physical room. Each hub owns one
// generated module even when several paths meet there. All placement is by
// translation, so no jump or surface profile needs scaling or rotation.
public sealed class RoomV13TerrainRoom
{
    readonly RoomV13CompositionResult room;
    readonly V13Motion body;
    readonly V13TerrainPolicy policy;
    RoomV13Junction junction;
    readonly RoomV13TerrainRoute result=new RoomV13TerrainRoute();
    RoomV12Graph Graph => room.Graph;

    RoomV13TerrainRoom(RoomV13CompositionResult room,V13Motion body,V13TerrainPolicy policy)
    {
        this.room=room; this.body=body; this.policy=policy;
    }

    public static RoomV13TerrainRoute Build(RoomV13CompositionResult room,V13Motion body,V13TerrainPolicy policy)
    {
        if(room==null || room.AuthoredBoss || room.Graph==null ||
           room.Graph.Version!=RoomV12Graph.RouteSchemaVersion)
            throw new ArgumentException("A generated route graph is required.");
        var graph=room.Graph;
        var layout=new RoomV13TerrainRoom(room,body,policy);
        if(layout.Direct()) return layout.Finish();
        if(graph.Topology==RoomTopologyType.Separate)
            return RoomV13TerrainRoute.Build(room,graph.Routes[0].NodeIds,body,policy);
        layout.result.Grid=null;
        layout.result.Packed=true;
        layout.junction=new RoomV13Junction(body,policy,graph.Topology==RoomTopologyType.Branching ||
            graph.Topology==RoomTopologyType.Convergence);
        if(graph.Topology==RoomTopologyType.Ring || graph.Topology==RoomTopologyType.ChordedRing)
            layout.Cycle();
        else layout.Branches();
        return layout.Finish();
    }

    // Solve one graph with a fixed set of completed cores. On failure discard
    // the entire tentative combination, including all port assignments/charges.
    bool Direct()
    {
        var growth=new RoomV13AreaGrowth(body,policy);
        var modules=new V13PlacedArea[Graph.Nodes.Count];
        foreach(var node in Graph.Nodes)
            modules[node.Id]=new V13PlacedArea{Area=growth.Generate(room,node.Id,-1,-1,true,0)};
        result.Grid=new RoomV13Grid(modules,policy);
        bool ring=Graph.Topology==RoomTopologyType.Ring || Graph.Topology==RoomTopologyType.ChordedRing;
        var search=new RoomV13PortSearch(result,body,policy,!ring);
        var placed=new HashSet<int>();
        void Commit(int id)
        {
            placed.Add(id);
            var p=modules[id];
            result.Areas.Add(p);
            result.Grid.Record(p);
            foreach(var b in p.Area.Solids) result.Solids.Add(p.World(b));
        }
        int attemptIndex=0;
        bool Add(int parent,int id,double dx,double dy)
        {
            var closing=new List<V13PlacedArea>();
            foreach(var e in Graph.Edges)
            {
                int other=e.A==id ? e.B : e.B==id ? e.A : -1;
                if(other!=parent && placed.Contains(other)) closing.Add(modules[other]);
            }
            if(!search.Place(modules[parent],modules[id],dx,dy,false,closing,attemptIndex>0)) return false;
            Commit(id);
            return true;
        }
        bool Tree(double offset)
        {
            Commit(Graph.GrowthRootId);
            var counts=new Dictionary<int,int>();
            foreach(var r in Graph.Routes)
            {
                int root=r.NodeIds[0];
                counts.TryGetValue(root,out int index);
                counts[root]=index+1;
                // Reserve a sector for the incoming trunk at the second hub.
                int degree=Graph.Nodes[root].Degree;
                double angle=offset+2*Math.PI*index/degree;
                if(root!=Graph.GrowthRootId) angle+=Math.PI+2*Math.PI/degree;
                for(int i=1;i<r.NodeIds.Count;i++)
                {
                    double turn=angle+.35*Math.Sin(i+offset);
                    if(!Add(r.NodeIds[i-1],r.NodeIds[i],Math.Cos(turn),Math.Sin(turn))) return false;
                }
            }
            return true;
        }
        bool Loop(int attempt)
        {
            var cycle=Graph.Routes[0].NodeIds;
            var chord=Graph.Topology==RoomTopologyType.ChordedRing ? Graph.Routes[1].NodeIds : null;
            int n=cycle.Count;
            int start=chord==null ? 0 : cycle.IndexOf(chord[0]);
            int last=chord==null ? n/2 : cycle.IndexOf(chord[chord.Count-1]);
            int source=cycle[start],target=cycle[last];
            Commit(source);
            int sign=attempt%2==0 ? 1 : -1;
            int side=attempt<2 ? 1 : -1;
            if(chord!=null)
            {
                // Solve the shortest path first. Its actual endpoints constrain
                // both outer arcs, even for a very short shortcut.
                for(int i=1;i<chord.Count;i++)
                    if(!Add(chord[i-1],chord[i],-modules[chord[i-1]].X/body.MaxDistance,side*2.5)) return false;
            }
            for(int arm=0;arm<2;arm++)
            {
                int dir=arm==0 ? sign : -sign;
                int steps=((last-start)*dir+n)%n;
                int parent=source;
                bool anchored=placed.Contains(target);
                double width=anchored ? modules[target].X : side*steps*body.MaxDistance*1.18;
                double height=anchored ? modules[target].YQ*.25 : 0;
                double rise=dir*body.Rise*Math.Max(1.4,steps*.42);
                for(int i=1;i<=steps-(anchored ? 1 : 0);i++)
                {
                    int id=cycle[(start+i*dir+n)%n];
                    double u=(double)i/steps;
                    double arch=rise*Math.Sin(Math.PI*u);
                    double dx=width*u+(chord==null ? 0 : arch*body.MaxDistance/body.Rise)-modules[parent].X;
                    double dy=height*u+(chord==null ? arch : 0)-modules[parent].YQ*.25;
                    if(!Add(parent,id,dx/body.MaxDistance,dy/body.Rise)) return false;
                    parent=id;
                }
            }
            return true;
        }
        double initial=new SeededRandom(Graph.Seed).NextDouble()*Math.PI*2;
        for(int attempt=0;attempt<3;attempt++)
        {
            attemptIndex=attempt;
            if(ring ? Loop(attempt) : Tree(initial+attempt*1.07))
            {
                // Finish rebuilds the combined solid list in node order.
                result.Solids.Clear();
                return true;
            }
            result.Grid.Reset();
            result.Areas.Clear();result.Solids.Clear();result.Crossings.Clear();placed.Clear();
            foreach(var p in modules)
            {
                if(p.Area.Platforms.Exists(z=>z.Kind==V13PlatformKind.Port))
                    p.Area=growth.Generate(room,p.Area.NodeId,-1,-1,true,0);
                p.X=p.YQ=0;
                p.Area.Ports.Clear();
                p.Area.Spent=0;
                foreach(var l in p.Area.Links) p.Area.Spent+=l.Debit;
            }
        }
        return false;
    }

    // A row excludes the shared endpoints. Its bounds include the actual
    // reserved airspace, so neighboring rows cannot put a ceiling on a jump.
    sealed class Row
    {
        public readonly RoomV13TerrainRoute Strip;
        public V13PlacedArea First => Strip.Areas[0];
        public V13PlacedArea Last => Strip.Areas[Strip.Areas.Count-1];
        public int Left=int.MaxValue,Right=int.MinValue,LowQ=int.MaxValue,HighQ=int.MinValue,YQ;
        public Row(RoomV13TerrainRoute strip,V13Motion body)
        {
            Strip=strip;
            foreach(var b in strip.Solids)
            {
                Left=Math.Min(Left,(int)b.Left);Right=Math.Max(Right,(int)b.Right);
                LowQ=Math.Min(LowQ,(int)(4*b.Bottom));
                HighQ=Math.Max(HighQ,(int)Math.Ceiling(4*(b.Top+body.BodyHeight+body.Margin)));
            }
            void Include(V13Flight flight,int offset)
            {
                if(flight==null) return;
                foreach(var box in flight.Sweep)
                    HighQ=Math.Max(HighQ,offset+(int)Math.Ceiling(box.Top*4));
            }
            foreach(var a in strip.Areas)
                foreach(var link in a.Area.Links)
                {Include(link.Forward,a.YQ);Include(link.Reverse,a.YQ);}
            foreach(var c in strip.Crossings){Include(c.Forward,0);Include(c.Reverse,0);}
        }

        public int Level(int side,int node)
        {
            var end=side>0 ? First : Last;
            return end.YQ+(int)(4*end.Area.PortTo(node).Surface.Top);
        }
    }

    Row Lane(List<int> ids,int left,int right)
        => new Row(RoomV13TerrainRoute.BuildStrip(room,ids,body,policy,left,right,null),body);

    RoomV13TerrainRoute Core(List<int> ids,Dictionary<int,double> costs)
        => RoomV13TerrainRoute.BuildStrip(room,ids,body,policy,-1,-1,costs);

    static V13Box Port(V13PlacedArea area,V13PlacedArea other)
        => area.World(area.Area.PortTo(other.Area.NodeId).Surface);

    // Use the same translation on the bridge and both world-space flight
    // witnesses. Internal witnesses stay local to their owner.
    void Insert(RoomV13TerrainRoute strip,int x,int yQ)
    {
        void Move(V13Flight f)
        {
            f.RunStartX+=x; f.StartX+=x; f.EndX+=x;
            f.StartY+=yQ*.25; f.EndY+=yQ*.25;
            for(int k=0;k<f.Sweep.Count;k++) f.Sweep[k]=f.Sweep[k].Offset(x,yQ*.25);
        }
        foreach(var p in strip.Areas){p.X+=x;p.YQ+=yQ;result.Areas.Add(p);}
        foreach(var c in strip.Crossings)
        {
            if(c.Bridge!=null){c.Bridge.X+=x;c.Bridge.YQ+=yQ;}
            else if(!c.Walk) {Move(c.Forward);Move(c.Reverse);}
            result.Crossings.Add(c);
        }
    }

    void Join(V13PlacedArea left,V13PlacedArea right)
    {
        var a=Port(left,right);var b=Port(right,left);
        int width=(int)(b.Left-a.Right);
        if(width<1 || a.Top!=b.Top) throw new InvalidOperationException("Misaligned room ports.");
        result.Crossings.Add(new V13Crossing{FromNode=left.Area.NodeId,ToNode=right.Area.NodeId,
            Bridge=V13Platform.Flat(V13PlatformKind.Bridge,width,(int)a.Right,(int)(4*a.Top))});
    }

    void Pack(List<Row> rows,int left,int right)
    {
        // Leave vertical space at both ends for the two-way fork jumps.
        int separation=(int)Math.Ceiling(4*(body.SingleRise*2+body.BodyHeight+6));
        for(int i=1;i<rows.Count;i++)
        {
            var a=rows[i-1];var b=rows[i];
            int step=a.HighQ+8-b.LowQ;
            if(left>=0) step=Math.Max(step,a.Level(1,left)-b.Level(1,left)+separation);
            if(right>=0) step=Math.Max(step,a.Level(-1,right)-b.Level(-1,right)+separation);
            b.YQ=a.YQ+step;
        }
    }

    // Solve the splits before local growth spends the hub's movement budget.
    // Aim at the first landing of the upper subtree in the packed row frame.
    RoomV13Junction.Fork[] PlanFan(int id,int side,List<Row> rows,int count,Dictionary<int,double> costs)
    {
        var forks=new RoomV13Junction.Fork[rows.Count];
        if(!costs.ContainsKey(id)) costs[id]=0;
        if(rows.Count<2) return forks;
        double cap=Math.Min(room.Plan.Budgets[id].MovementBudget/count,5/(policy.JumpFraction*count));
        for(int i=1;i<rows.Count;i++)
        {
            var lower=rows[i-1];var upper=rows[i];
            var end=side>0 ? upper.First : upper.Last;
            var pad=end.World(end.Area.Platforms[0].Pad(0));
            double x=side*((pad.Left+pad.Right)*.5-(side>0 ? upper.Left : upper.Right));
            double midQ=(upper.YQ+upper.Level(side,id)+lower.YQ+lower.Level(side,id))*.5;
            double y=upper.YQ*.25+pad.Top-midQ*.25;
            forks[i]=junction.Select(x+policy.BridgeMin+body.Pad,y,cap);
            costs[id]+=policy.Debit(room.Plan.Budgets[id].MovementBudget,forks[i].Cost);
        }
        return forks;
    }

    int Fan(V13PlacedArea owner,int side,List<Row> rows,RoomV13Junction.Fork[] forks)
    {
        var neighbors=new int[rows.Count];var levels=new int[rows.Count];
        for(int i=0;i<rows.Count;i++)
        {
            var r=rows[i];
            neighbors[i]=(side>0 ? r.First : r.Last).Area.NodeId;
            levels[i]=r.YQ+r.Level(side,owner.Area.NodeId);
        }
        int first=owner.Area.Links.Count;
        int offset=junction.Connect(owner,side,neighbors,levels,forks);
        for(int i=first;i<owner.Area.Links.Count;i++)
        {
            var link=owner.Area.Links[i];
            link.Debit=policy.Debit(owner.Area.Movement,link.Cost);
        }
        return offset;
    }

    void Arms(V13PlacedArea hub,int side,List<Row> rows,RoomV13Junction.Fork[] forks)
    {
        int dy=Fan(hub,side,rows,forks);
        int boundary=side>0 ? int.MinValue : int.MaxValue;
        foreach(var row in rows)
            boundary=side>0 ? Math.Max(boundary,(int)Port(hub,row.First).Right)
                            : Math.Min(boundary,(int)Port(hub,row.Last).Left);
        foreach(var row in rows)
        {
            int dx=side>0 ? boundary+policy.BridgeMin-row.Left : boundary-policy.BridgeMin-row.Right;
            Insert(row.Strip,dx,row.YQ+dy);
            if(side>0) Join(hub,row.First); else Join(row.Last,hub);
        }
    }

    void Branches()
    {
        int root=Graph.GrowthRootId;
        bool two=Graph.Topology==RoomTopologyType.Branching;
        var trunk=two ? Graph.Routes[0].NodeIds : new List<int>{root};
        int other=trunk[trunk.Count-1];
        var left=new List<Row>();var right=new List<Row>();
        foreach(var r in Graph.Routes)
        {
            if(r.Kind==RoomV12RouteKind.Connector) continue;
            int hub=r.NodeIds[0];
            var ids=r.NodeIds.GetRange(1,r.NodeIds.Count-1);
            if(two ? hub==root : left.Count<=right.Count)
            {
                ids.Reverse();
                left.Add(Lane(ids,-1,hub));
            }
            else right.Add(Lane(ids,hub,-1));
        }
        Pack(left,-1,root);Pack(right,other,-1);
        var costs=new Dictionary<int,double>();
        int total=left.Count+right.Count-2;
        var lf=PlanFan(root,-1,left,two ? left.Count-1 : total,costs);
        var rf=PlanFan(other,1,right,two ? right.Count-1 : total,costs);
        var center=Core(trunk,costs);
        Insert(center,0,0);
        Arms(center.Areas[0],-1,left,lf);
        Arms(center.Areas[center.Areas.Count-1],1,right,rf);
    }

    void Cycle()
    {
        var cycle=Graph.Routes[0].NodeIds;
        var chord=Graph.Topology==RoomTopologyType.ChordedRing ? Graph.Routes[1].NodeIds : null;
        var areas=cycle.FindAll(id=>Graph.Nodes[id].Type==RoomV12NodeType.Area);
        // Use the chord endpoints when present. On a plain ring choose two
        // non-adjacent Areas, reserving a real module on both arcs.
        int a=chord!=null ? chord[0] : areas[0];
        int b=chord!=null ? chord[chord.Count-1] : areas[areas.Count/2];
        int start=cycle.IndexOf(a),n=cycle.Count;
        if(chord==null)
        {
            int best=0;
            foreach(int id in areas)
            {
                int d=Math.Abs(cycle.IndexOf(id)-start);
                d=Math.Min(d,n-d);
                if(d>best){best=d;b=id;}
            }
        }
        List<int> Arc(int dir)
        {
            var ids=new List<int>();
            for(int k=1;k<n;k++)
            {
                int id=cycle[(start+dir*k+n)%n];
                if(id==b) break;
                ids.Add(id);
            }
            return ids;
        }
        var rows=new List<Row>{Lane(Arc(1),a,b)};
        if(chord!=null) rows.Add(Lane(chord.GetRange(1,chord.Count-2),a,b));
        rows.Add(Lane(Arc(-1),a,b));
        Pack(rows,a,b);
        var costs=new Dictionary<int,double>();
        var lf=PlanFan(a,1,rows,rows.Count-1,costs);
        var rf=PlanFan(b,-1,rows,rows.Count-1,costs);
        var source=Core(new List<int>{a},costs);
        var dest=Core(new List<int>{b},costs);
        var l=source.Areas[0];var r=dest.Areas[0];
        int dy=Fan(l,1,rows,lf),rightY=Fan(r,-1,rows,rf);
        int x0=int.MinValue,x1=int.MaxValue,span=0;
        foreach(var row in rows)
        {
            x0=Math.Max(x0,(int)Port(l,row.First).Right);
            x1=Math.Min(x1,(int)Port(r,row.Last).Left);
            span=Math.Max(span,row.Right-row.Left);
        }
        x0+=policy.BridgeMin;
        Insert(source,0,0);
        Insert(dest,x0+span+policy.BridgeMin-x1,dy-rightY);
        foreach(var row in rows)
        {
            Insert(row.Strip,x0+(span-(row.Right-row.Left))/2-row.Left,dy+row.YQ);
            Join(l,row.First);Join(row.Last,r);
        }
    }

    RoomV13TerrainRoute Finish()
    {
        result.Areas.Sort((a,b)=>a.Area.NodeId.CompareTo(b.Area.NodeId));
        if(result.Areas.Count!=Graph.Nodes.Count || result.Crossings.Count!=Graph.Edges.Count)
            throw new InvalidOperationException("Incomplete physical topology.");
        for(int i=0;i<result.Areas.Count;i++)
        {
            var p=result.Areas[i];
            if(p.Area.NodeId!=i || p.Area.Ports.Count!=Graph.Nodes[i].Degree)
                throw new InvalidOperationException("Shared area or port mismatch at node "+i);
            foreach(var box in p.Area.Solids) result.Solids.Add(p.World(box));
        }
        var missing=new HashSet<(int,int)>();
        foreach(var e in Graph.Edges) missing.Add((Math.Min(e.A,e.B),Math.Max(e.A,e.B)));
        foreach(var c in result.Crossings)
        {
            int a=c.FromNode,b=c.ToNode;
            if(!missing.Remove((Math.Min(a,b),Math.Max(a,b))))
                throw new InvalidOperationException("Duplicate or unexpected room edge.");
            var l=result.Areas[a];var r=result.Areas[b];
            var from=Port(l,r);var to=Port(r,l);
            if(c.Bridge!=null)
            {
                if(c.Bridge.X!=from.Right || c.Bridge.End!=to.Left ||
                   from.Top!=to.Top || from.Top!=c.Bridge.Top(0))
                    throw new InvalidOperationException("Broken room bridge.");
                c.Bridge.AddSolids(result.Solids);
            }
        }
        if(missing.Count!=0) throw new InvalidOperationException("Unconnected room edge.");
        // Sweep in X to reject solid intersections and tunnels too low to walk.
        result.Solids.Sort((a,b)=>a.Left.CompareTo(b.Left));
        for(int i=0;i<result.Solids.Count;i++)
        {
            var a=result.Solids[i];
            for(int j=i+1;j<result.Solids.Count && result.Solids[j].Left<a.Right;j++)
            {
                var b=result.Solids[j];
                if(Math.Max(b.Bottom-a.Top,a.Bottom-b.Top)<body.BodyHeight+body.Margin)
                    throw new InvalidOperationException("No walking clearance at X="+b.Left);
            }
        }
        // A packed seam can still be a jump. Test against the complete room
        // with only this bridge removed, so adjacent rows stay protected.
        if(result.Packed)
        {
            var solver=new RoomV13Jump(body,policy.HorizontalPower);
            foreach(var c in result.Crossings)
            {
                if(c.Bridge==null || c.Bridge.Width>solver.Reach(0)) continue;
                var src=result.Areas[c.FromNode];var dst=result.Areas[c.ToNode];
                var s=Port(src,dst);var t=Port(dst,src);
                var box=c.Bridge.Pad(0);
                if(!result.Solids.Remove(box)) throw new InvalidOperationException("Missing seam.");
                if(solver.Sample(s,t,t,result.Solids,true,out var f) &&
                   solver.Sample(t,s,s,result.Solids,true,out var r))
                {
                    var forward=solver.Materialize(f);var reverse=solver.Materialize(r);
                    double debit=policy.Debit(src.Area.Movement,Math.Max(f.Cost,r.Cost));
                    if(debit<=src.Area.Remaining && forward.Clear(result.Solids) && reverse.Clear(result.Solids))
                    {
                        c.Bridge=null;c.Forward=forward;c.Reverse=reverse;c.Debit=debit;
                        src.Area.Spent+=debit;
                        continue;
                    }
                }
                result.Solids.Add(box);
            }
        }
        result.EntryIndex=Graph.EntryId;
        result.GrowthRootIndex=Graph.GrowthRootId;
        if(!result.Clear()) throw new InvalidOperationException("Room geometry blocked a reserved jump.");
        return result;
    }
}

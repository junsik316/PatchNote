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
    readonly RoomV13Junction junction;
    readonly RoomV13TerrainRoute result=new RoomV13TerrainRoute();
    RoomV12Graph Graph => room.Graph;

    RoomV13TerrainRoom(RoomV13CompositionResult room,V13Motion body,V13TerrainPolicy policy)
    {
        this.room=room; this.body=body; this.policy=policy;
        junction=new RoomV13Junction(body,policy,Graph.Topology==RoomTopologyType.Branching ||
            Graph.Topology==RoomTopologyType.Convergence);
    }

    public static RoomV13TerrainRoute Build(RoomV13CompositionResult room,V13Motion body,V13TerrainPolicy policy)
    {
        if(room==null || room.AuthoredBoss || room.Graph==null ||
           room.Graph.Version!=RoomV12Graph.RouteSchemaVersion)
            throw new ArgumentException("A generated route graph is required.");
        var graph=room.Graph;
        if(graph.Topology==RoomTopologyType.Separate)
            return RoomV13TerrainRoute.Build(room,graph.Routes[0].NodeIds,body,policy);
        var layout=new RoomV13TerrainRoom(room,body,policy);
        if(graph.Topology==RoomTopologyType.Ring || graph.Topology==RoomTopologyType.ChordedRing)
            layout.Cycle();
        else layout.Branches();
        return layout.Finish();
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
            else {Move(c.Forward);Move(c.Reverse);}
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
        double cap=room.Plan.Budgets[id].MovementBudget/count;
        for(int i=1;i<rows.Count;i++)
        {
            var lower=rows[i-1];var upper=rows[i];
            var end=side>0 ? upper.First : upper.Last;
            var pad=end.World(end.Area.Platforms[0].Pad(0));
            double x=side*((pad.Left+pad.Right)*.5-(side>0 ? upper.Left : upper.Right));
            double midQ=(upper.YQ+upper.Level(side,id)+lower.YQ+lower.Level(side,id))*.5;
            double y=upper.YQ*.25+pad.Top-midQ*.25;
            forks[i]=junction.Select(x+policy.BridgeMin+body.Pad,y,cap);
            costs[id]+=forks[i].Cost;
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
        return junction.Connect(owner,side,neighbors,levels,forks);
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
        result.EntryIndex=Graph.EntryId;
        result.GrowthRootIndex=Graph.GrowthRootId;
        if(!result.Clear()) throw new InvalidOperationException("Room geometry blocked a reserved jump.");
        return result;
    }
}

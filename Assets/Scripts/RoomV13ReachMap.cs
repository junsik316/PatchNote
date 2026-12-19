using System;
using System.Collections.Generic;

// A key is the left column and top quarter of a protected landing interval.
// Keep separate approaches: a blocked cheap route must not erase a legal one.
public sealed class V13ReachOption
{
    public int Source;
    public V13Box Launch,Landing;
    public double MinimumCost,SafeCost;
    public bool Safe => !double.IsInfinity(SafeCost);
    internal V13Arc Out,Back;
    internal int ID;
}

// Compact parabola witness. Only committed paths need a full sweep.
internal struct V13Arc
{
    public double X,Y,EndX,EndY,Time,Second,Speed,Delay,Cost;
}

public sealed class RoomV13ReachMap
{
    readonly V13Motion body;
    readonly RoomV13Jump solver;
    readonly V13Area area;
    readonly int side;
    readonly List<V13ReachOption> options=new List<V13ReachOption>();
    readonly Dictionary<int,List<int>> columns=new Dictionary<int,List<int>>();
    readonly Dictionary<(int,int),List<V13ReachOption>> cells=new Dictionary<(int,int),List<V13ReachOption>>();
    public IReadOnlyDictionary<(int,int),List<V13ReachOption>> Cells => cells;
    public int Rechecked {get; private set;}

    public RoomV13ReachMap(V13Area area,V13Motion body,RoomV13Jump solver,int side)
    {
        this.area=area;this.body=body;this.solver=solver;this.side=side;
    }

    public bool Fits(V13Box b)
    {
        foreach(var a in area.Solids)
            if(a.Left<b.Right && b.Left<a.Right &&
               Math.Max(b.Bottom-a.Top,a.Bottom-b.Top)<body.BodyHeight+body.Margin) return false;
        foreach(var l in area.Links)
        {
            if(l.Forward==null) continue;
            foreach(var s in l.Forward.Sweep) if(s.Overlaps(b)) return false;
            foreach(var s in l.Reverse.Sweep) if(s.Overlaps(b)) return false;
        }
        return true;
    }

    bool Solve(V13ReachOption o)
    {
        o.MinimumCost=o.SafeCost=double.PositiveInfinity;
        var from=o.Launch;var to=o.Landing;
        if(!Fits(to)) return false;
        if(solver.Sample(from,to,to,area.Solids,false,out var raw)) o.MinimumCost=raw.Cost;
        if(solver.Sample(from,to,to,area.Solids,true,out o.Out))
        {
            o.MinimumCost=Math.Min(o.MinimumCost,o.Out.Cost);
            if(solver.Sample(to,from,to,area.Solids,true,out o.Back))
                o.SafeCost=Math.Max(o.Out.Cost,o.Back.Cost);
        }
        return !double.IsInfinity(o.MinimumCost);
    }

    void Offer(int source,V13Box from,int x,int q)
    {
        var o=new V13ReachOption{Source=source,Launch=from,Landing=new V13Box(x,q*.25-.5,x+body.Pad,q*.25)};
        if(!Solve(o)) return;
        if(!cells.TryGetValue((x,q),out var list)) cells[(x,q)]=list=new List<V13ReachOption>();
        list.Add(o);
        o.ID=options.Count;options.Add(o);
        // Both horizontal phases are monotone. Index their entire projection.
        for(int col=(int)Math.Min(from.Left,x);col<Math.Max(from.Right,x+body.Pad);col++)
        {
            if(!columns.TryGetValue(col,out var hits)) columns[col]=hits=new List<int>();
            hits.Add(o.ID);
        }
    }

    // Called after committing the platform and its protected flights.
    public void Publish(int index)
    {
        var p=area.Platforms[index];
        var dirty=new HashSet<int>();
        void Mark(int lo,int hi)
        {
            for(int x=lo;x<hi;x++)
                if(columns.TryGetValue(x,out var hits)) foreach(int id in hits) dirty.Add(id);
        }
        Mark(p.X,p.End);
        foreach(var link in area.Links)
            if(link.To==index && link.Forward!=null)
                Mark(Math.Min(p.X,area.Platforms[link.From].X),Math.Max(p.End,area.Platforms[link.From].End));
        foreach(int id in dirty)
        {
            var o=options[id];
            if(double.IsInfinity(o.MinimumCost)) continue;
            Rechecked++;
            if(!Solve(o))
            {
                var key=((int)o.Landing.Left,(int)(o.Landing.Top*4));
                var list=cells[key];list.Remove(o);
                if(list.Count==0) cells.Remove(key);
            }
        }
        int pad=body.Pad,limit=(int)(4*body.Rise);
        for(int g=0;g<p.Groups.Count;g++)
        {
            var surface=p.Pad(g);
            int end=(int)surface.Right-pad;
            for(int start=(int)surface.Left;;start=Math.Min(end,start+Math.Max(1,pad/2)))
            {
                var from=new V13Box(start,surface.Bottom,start+pad,surface.Top);
                for(int x=-side/2;x+pad<=side-side/2;x++)
                {
                    int gap=Math.Abs(start-x)-pad;
                    if(gap<0 || gap>solver.Reach(0) || (gap>4 && gap%3!=0)) continue;
                    for(int dq=-limit;dq<=limit;dq++)
                    {
                        int h=Math.Abs(dq);
                        if(h%4!=0 && h!=5 && h!=6 && h!=7 && h!=10 && h!=14 &&
                           h!=18 && h!=22 && h!=limit) continue;
                        int q=(int)(4*from.Top)+dq;
                        if(Math.Abs(q)>side*2) continue;
                        Offer(index,from,x,q);
                    }
                }
                if(start==end) break;
            }
        }
    }

    // Safety is checked again with the actual height groups in place.
    internal V13Link Confirm(V13ReachOption o,int index,List<V13Box> solids)
    {
        if(!solver.Sample(o.Launch,o.Landing,o.Landing,solids,true,out var f) ||
           !solver.Sample(o.Landing,o.Launch,o.Landing,solids,true,out var r)) return null;
        var link=new V13Link{From=o.Source,To=index,Forward=solver.Materialize(f),Reverse=solver.Materialize(r),
            MinimumCost=o.MinimumCost,SafeCost=Math.Max(f.Cost,r.Cost)};
        return link.Clear(solids) ? link : null;
    }
}

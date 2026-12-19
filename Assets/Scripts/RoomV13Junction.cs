using System;
using System.Collections.Generic;

// One side of a shared area. Each split offers a walk under a thin ledge
// and a reversible jump onto it. The two walks then diverge by quarter steps.
internal sealed class RoomV13Junction
{
    readonly RoomV13Jump solver;
    readonly int pad, riseQ;
    const int Gap=2;
    public readonly double Cost;

    public RoomV13Junction(V13Motion motion,V13TerrainPolicy policy)
    {
        solver=new RoomV13Jump(motion,policy.HorizontalPower);
        pad=motion.Pad;
        riseQ=(int)Math.Ceiling(4*(motion.BodyHeight+motion.Margin+.5));
        if(motion.MaxStep<.25)
            throw new InvalidOperationException("Stacked routes require quarter-step assistance.");
        // Solve once at the origin to know the debit before growing the hub.
        // Each actual split is solved again in its local collision context.
        var sample=new V13Area();
        Split(sample,0,0,1,-1,out _,out _);
        Cost=sample.Links[0].Cost;
    }

    static int Add(V13Area area,V13Platform p,int parent)
    {
        int index=area.Platforms.Count;
        area.Platforms.Add(p);
        p.AddSolids(area.Solids);
        if(parent>=0) area.Links.Add(new V13Link{From=parent,To=index});
        return index;
    }

    static V13Platform Flat(V13PlatformKind kind,int edge,int yQ,int side,int width)
    {
        var p=V13Platform.Flat(kind,width,side>0 ? edge : edge-width,yQ);
        p.BottomQ=-2;
        return p;
    }

    void Split(V13Area area,int edge,int yQ,int side,int parent,out int lower,out int upper)
    {
        var runway=Flat(V13PlatformKind.Junction,edge,yQ,side,2*pad+Gap);
        var shelf=Flat(V13PlatformKind.Junction,edge+side*(pad+Gap),yQ+riseQ,side,pad);
        lower=Add(area,runway,parent);
        upper=Add(area,shelf,-1);
        var launch=Flat(V13PlatformKind.Junction,edge,yQ,side,pad).Pad(0);
        var landing=shelf.Pad(0);
        if(!solver.TryCross(launch,landing,area.Solids,out var f) ||
           !solver.TryCross(landing,launch,area.Solids,out var r))
            throw new InvalidOperationException("Blocked junction jump at node "+area.NodeId);
        area.Links.Add(new V13Link{From=lower,To=upper,Forward=f,Reverse=r});
    }

    // Y targets are in the packed rows' frame. Return the translation that
    // makes every port meet its assigned row at exactly the same elevation.
    public int Connect(V13PlacedArea hub,int side,int[] neighbors,int[] levels)
    {
        var area=hub.Area;
        int root=0;
        for(int i=1;i<area.Platforms.Count;i++)
        {
            var a=area.Platforms[i];var b=area.Platforms[root];
            if(side>0 ? a.End>b.End : a.X<b.X) root=i;
        }
        var start=area.Platforms[root].Edge(side);
        int edge=(int)(side>0 ? start.Right : start.Left);
        int height=(int)(4*start.Top);
        int Level(int lo,int hi)
        {
            if(hi-lo==1) return levels[lo];
            int middle=(lo+hi)/2;
            return (levels[middle-1]+levels[middle]-riseQ)/2;
        }
        int offset=height-Level(0,levels.Length);
        void Grow(int lo,int hi,int x,int yQ,int parent)
        {
            int to=Level(lo,hi)+offset;
            int length=Math.Abs(to-yQ);
            if(length>0)
            {
                var ramp=Flat(V13PlatformKind.Ramp,x,yQ,side,length);
                ramp.Groups.Clear(); // transition only, never a landing pad
                for(int k=0;k<length;k++)
                    ramp.TopQ[side>0 ? k : length-1-k]=(k+1)*Math.Sign(to-yQ);
                parent=Add(area,ramp,parent);
                x+=side*length;
            }
            if(hi-lo==1)
            {
                var p=Flat(V13PlatformKind.Port,x,to,side,pad);
                int index=Add(area,p,parent);
                area.Ports.Add(new V13Port{Neighbor=neighbors[lo],Side=side,Platform=index,Surface=p.Pad(0)});
                return;
            }
            Split(area,x,to,side,parent,out int lower,out int upper);
            var jump=area.Links[area.Links.Count-1];
            if(Math.Abs(jump.Cost-Cost)>1e-7)
                throw new InvalidOperationException("Junction charge changed at node "+area.NodeId);
            int end=x+side*(2*pad+Gap),mid=(lo+hi)/2;
            Grow(lo,mid,end,to,lower);
            Grow(mid,hi,end,to+riseQ,upper);
        }
        Grow(0,levels.Length,edge,height,root);
        return hub.YQ+offset;
    }
}

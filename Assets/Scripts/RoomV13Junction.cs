using System;
using System.Linq;
using System.Collections.Generic;

// One side of a shared area. Each split offers a walk under a thin ledge
// and a reversible jump onto it. The two walks then diverge by quarter steps.
internal sealed class RoomV13Junction
{
    readonly RoomV13Jump solver;
    readonly V13Motion body;
    readonly int pad, minRiseQ;
    readonly double ux,uy;
    readonly bool asymmetric;

    public RoomV13Junction(V13Motion motion,V13TerrainPolicy policy,bool tree)
    {
        body=motion;
        solver=new RoomV13Jump(motion,policy.HorizontalPower);
        pad=motion.Pad;
        minRiseQ=(int)Math.Ceiling(4*(motion.BodyHeight+motion.Margin+.5));
        ux=Math.Max(1,solver.Reach(0));uy=motion.Rise;
        asymmetric=tree && motion.Jumps>=2;
        if(motion.MaxStep<.25)
            throw new InvalidOperationException("Stacked routes require quarter-step assistance.");
    }

    public sealed class Fork
    {
        public int Gap,RiseQ;
        public double X,Y,LogMovement,Score,Cost,GoalX,GoalY;
        public bool Preferred;
    }

    // V12 SurfacePairQuality, measured between usable landing intervals.
    // The motion model here supports fractional heights and timed second jumps.
    Fork Measure(int gap,int riseQ,double safe)
    {
        double dy=riseQ*.25, distance=gap+2*body.Half;
        double x=Math.Min(1,distance/safe),y=dy/uy;
        double share=y/(distance/ux+y),t=asymmetric ? share : 0;
        double u=Math.Sqrt(y*y+(1-y*y)*x*x);
        double low=Math.Max(0,.82+.11*t-u),high=Math.Max(0,u-.92-.05*t);
        double log=Math.Max(Math.Log(.015),-(5+11*t)*low*low-(12+8*t)*high*high);
        double fraction=body.Jumps>=2 ? 1 : .6;
        double s=Math.Clamp(2*share-1,0,1);
        double singleReach=Math.Min(body.MaxDistance,body.Speed*body.Safety*
            (body.Jump+Math.Sqrt(Math.Max(0,body.Jump*body.Jump-2*body.Gravity*dy)))/body.Gravity);
        bool preferred=(!asymmetric || y+.0001>=.85*s*s*(3-2*s)) &&
            (dy>=body.SingleRise*fraction || distance+.0001>=singleReach*fraction);
        return new Fork{Gap=gap,RiseQ=riseQ,X=(pad+gap)/ux,Y=y,Preferred=preferred,LogMovement=log};
    }

    // V12 LocalStepGoal -> MovementQuality + GrowthQuality in CandidateScore.
    // Coordinates are outward from the launch pad, mirrored on the left arm.
    public Fork Select(double targetX,double targetY,double budget)
    {
        double hx=targetX/ux,hy=targetY/uy,length=Math.Sqrt(hx*hx+hy*hy);
        if(!(length>0)) throw new ArgumentException("Missing fork heading.");
        var choices=new List<Fork>();
        for(int q=minRiseQ;q<=4*uy;q++)
        {
            double dy=q*.25,safe=Math.Min(solver.Reach(dy),solver.Reach(-dy));
            for(int gap=1;gap+2*body.Half<=safe;gap++)
            {
                if(solver.Cost(gap+2*body.Half,dy)>budget+1e-8) break;
                choices.Add(Measure(gap,q,safe));
            }
        }
        // Low budgets can exclude the entire V12 minimum-jump band. Relax
        // only that preference, never clearance, cost or bidirectional reach.
        foreach(bool preferred in new[]{true,false})
        {
            Fork goal=null;
            double best=double.NegativeInfinity;
            foreach(var c in choices)
            {
                if(c.Preferred!=preferred) continue;
                double dot=(c.X*hx+c.Y*hy)/(length*Math.Sqrt(c.X*c.X+c.Y*c.Y));
                double score=2.5*dot+c.LogMovement;
                if(score>best){best=score;goal=c;}
            }
            if(goal==null) continue;
            foreach(var c in choices)
            {
                double dx=c.X-goal.X,dy=c.Y-goal.Y;
                c.Score=.8*c.LogMovement+Math.Max(Math.Log(.015),-1.1*(dx*dx+dy*dy));
            }
            foreach(var c in choices.FindAll(p=>p.Preferred==preferred).OrderByDescending(p=>p.Score))
            {
                var sample=new V13Area();
                if(!Split(sample,0,0,1,-1,c,out _,out _)) continue;
                c.Cost=sample.Links[0].Cost;
                if(c.Cost>budget+1e-8) continue;
                c.GoalX=goal.X*ux;c.GoalY=goal.Y*uy;
                return c;
            }
        }
        throw new InvalidOperationException("No affordable two-way fork toward the target port.");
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

    bool Split(V13Area area,int edge,int yQ,int side,int parent,Fork choice,out int lower,out int upper)
    {
        int gap=choice.Gap,riseQ=choice.RiseQ;
        var runway=Flat(V13PlatformKind.Junction,edge,yQ,side,2*pad+gap);
        var shelf=Flat(V13PlatformKind.Junction,edge+side*(pad+gap),yQ+riseQ,side,pad);
        lower=Add(area,runway,parent);
        upper=Add(area,shelf,-1);
        var launch=Flat(V13PlatformKind.Junction,edge,yQ,side,pad).Pad(0);
        var landing=shelf.Pad(0);
        if(!solver.TryCross(launch,landing,area.Solids,out var f) ||
           !solver.TryCross(landing,launch,area.Solids,out var r))
            return false;
        area.Links.Add(new V13Link{From=lower,To=upper,Forward=f,Reverse=r,ForkGoalX=side*choice.GoalX,ForkGoalY=choice.GoalY,
            ForkScore=choice.Score,PreferredJump=choice.Preferred});
        return true;
    }

    // Y targets are in the packed rows' frame. Return the translation that
    // makes every port meet its assigned row at exactly the same elevation.
    public int Connect(V13PlacedArea hub,int side,int[] neighbors,int[] levels,Fork[] forks)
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
            return (levels[middle-1]+levels[middle]-forks[middle].RiseQ)/2;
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
            int mid=(lo+hi)/2;
            var choice=forks[mid];
            if(!Split(area,x,to,side,parent,choice,out int lower,out int upper))
                throw new InvalidOperationException("Blocked junction jump at node "+area.NodeId);
            var jump=area.Links[area.Links.Count-1];
            if(Math.Abs(jump.Cost-choice.Cost)>1e-7)
                throw new InvalidOperationException("Junction charge changed at node "+area.NodeId);
            int end=x+side*(2*pad+choice.Gap);
            Grow(lo,mid,end,to,lower);
            Grow(mid,hi,end,to+choice.RiseQ,upper);
        }
        Grow(0,levels.Length,edge,height,root);
        return hub.YQ+offset;
    }
}

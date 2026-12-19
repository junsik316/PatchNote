using System;
using System.Collections.Generic;

// V12 CandidateScore, restricted to one area's local frame. All factors
// are log qualities: adding them preserves the product without underflow.
internal sealed class RoomV13GrowthQuality
{
    readonly double ux,uy,sx,sy,insets;
    readonly List<V13Box> bounds=new List<V13Box>();
    readonly List<int> parent=new List<int>();
    readonly List<double> recovery=new List<double>();
    readonly bool tree;
    V13Box footprint;
    static V13Box Union(V13Box a,V13Box b)=>new V13Box(Math.Min(a.Left,b.Left),Math.Min(a.Bottom,b.Bottom),
        Math.Max(a.Right,b.Right),Math.Max(a.Top,b.Top));

    // V12 SeparateGrowthQuality limits *new* elongation. Measure the footprint
    // in world units, matching V12 instead of stretching the room by reach.
    double Shape(V13Box b)
    {
        double w=b.Right-b.Left,h=b.Top-b.Bottom;
        return -.45*Square(Math.Max(0,Math.Abs(Math.Log(w/h))-Math.Log(1.5)));
    }


    public RoomV13GrowthQuality(V13Motion body,RoomV13Jump jump,bool tree)
    {
        this.tree=tree && body.Jumps>=2;insets=2*body.Half;
        ux=Math.Max(1,jump.Reach(0));uy=body.Rise;
        double single=Math.Min(body.MaxDistance,2*body.Jump*body.Speed*body.Safety/body.Gravity);
        double fraction=body.Jumps>=2 ? 1 : .6;
        sx=Math.Max(1,single-2*body.Half)*fraction;
        sy=Math.Max(1,body.SingleRise-1)*fraction;
    }

    public void Record(V13Platform p,int from,double easy)
    {
        footprint=from<0 ? Bounds(p) : Union(footprint,Bounds(p));
        bounds.Add(Bounds(p));parent.Add(from);recovery.Add(easy);
    }

    // Prefer unfilled cells of a 3 x 3 target, not the infinite exterior.
    public double Fill(V13Box box,int side)
    {
        int Bin(double value)=>Math.Clamp((int)Math.Floor(3*(value/side+.5)),0,2);
        int x=Bin(X(box)),y=Bin(box.Top),count=0;
        foreach(var b in bounds) if(Bin(X(b))==x && Bin(b.Top)==y) count++;
        return 1.5/(1+count);
    }

    public int Coverage(int side)
    {
        int mask=0,count=0;
        int Bin(double v)=>Math.Clamp((int)Math.Floor(3*(v/side+.5)),0,2);
        foreach(var b in bounds)
        {
            int bit=1<<(3*Bin(b.Top)+Bin(X(b)));
            if((mask&bit)==0){count++;mask|=bit;}
        }
        return count;
    }

    public double Easy(int index)=>recovery[index];

    static V13Box Bounds(V13Platform p)
    {
        int top=p.TopQ[0];
        foreach(int h in p.TopQ) top=Math.Max(top,h);
        return new V13Box(p.X,(p.YQ+p.BottomQ)*.25,p.End,(p.YQ+top)*.25);
    }

    static double Square(double x)=>x*x;
    static double Norm(double x,double y)=>Math.Sqrt(x*x+y*y);
    static double Falloff(double d,double k)=>Math.Max(Math.Log(.015),-k*d*d);
    static double X(V13Box b)=>(b.Left+b.Right)*.5;
    static double Y(V13Box b)=>(b.Top+b.Bottom)*.5;

    double Spacing(V13Box a,V13Box b)
    {
        double dx=Math.Max(0,Math.Max(a.Left-b.Right,b.Left-a.Right))/sx;
        double dy=Math.Max(0,Math.Max(a.Bottom-b.Top,b.Bottom-a.Top))/sy;
        return Norm(dx,dy);
    }

    double PlatformQuality(V13Box b,List<V13Box> occupied,List<V13Box> fresh)
    {
        double nearest=2,pressure=0;
        foreach(var a in bounds)
        {
            double d=Spacing(a,b);
            nearest=Math.Min(nearest,d);
            pressure+=Square(Math.Max(0,1-d*.5));
        }
        // A bounding box can include empty space above a low height group.
        // Refine the minimum against the actual profile for overlapping boxes.
        if(nearest==0)
        {
            nearest=2;
            foreach(var a in occupied)
                foreach(var f in fresh) nearest=Math.Min(nearest,Spacing(a,f));
        }
        return Math.Log(Math.Clamp(nearest/1.45,.015,1))+Falloff(Math.Sqrt(pressure),.55);
    }

    static double Balance(double x,double y,int n)
        => Falloff(Math.Max(0,Math.Abs(x/Math.Max(.0001,x+y)-.5)-.15),8*Math.Min(1,n*.25));

    // Follow actual ancestry rather than the order in which siblings were generated.
    double History(int from,V13Box b,double dx,double dy)
    {
        double x=Math.Abs(dx),y=Math.Abs(dy),rx=x,ry=y,len=Norm(dx,dy);
        double reverse=0,returning=0;
        int n=0,run=0;
        var origin=bounds[from];
        for(int i=from;parent[i]>=0;i=parent[i])
        {
            var a=bounds[parent[i]];
            double vx=(X(bounds[i])-X(a))/ux,vy=(Y(bounds[i])-Y(a))/uy;
            x+=Math.Abs(vx);y+=Math.Abs(vy);
            if(n<4)
            {
                rx=x;ry=y;
                double dot=(dx*vx+dy*vy)/Math.Max(.0001,len*Norm(vx,vy));
                if(n==0) reverse=Math.Max(0,-dot-.15);
                if(run==n && dot>=.7) run++;
            }
            double before=Norm((X(origin)-X(a))/ux,(Y(origin)-Y(a))/uy);
            double after=Norm((X(b)-X(a))/ux,(Y(b)-Y(a))/uy);
            returning=Math.Max(returning,Math.Max(0,1.25-after)*Math.Clamp(before-after,0,1));
            n++;
        }
        return .65*Balance(x,y,n+1)+.85*Balance(rx,ry,Math.Min(n,4)+1)
            +Falloff(Math.Max(0,run-1)/3d,1.3)+Falloff(reverse,.9)+Falloff(returning,1.6);
    }

    // Probe straight ahead and +/-60 degrees for two more steps.
    double FutureSpace(V13Box b,double dx,double dy)
    {
        double best=double.PositiveInfinity;
        for(int turn=-1;turn<=1;turn++)
        {
            double c=turn==0 ? 1 : .5,s=turn*Math.Sqrt(.75),pressure=0;
            for(int k=1;k<=2;k++)
            {
                var probe=b.Offset((dx*c-dy*s)*ux*k,(dx*s+dy*c)*uy*k);
                double near=0;
                foreach(var a in bounds)
                {
                    double w=Math.Max(0,Math.Min(a.Right,probe.Right)-Math.Max(a.Left,probe.Left));
                    double h=Math.Max(0,Math.Min(a.Top,probe.Top)-Math.Max(a.Bottom,probe.Bottom));
                    double overlap=w*h/((b.Right-b.Left)*(b.Top-b.Bottom));
                    near=Math.Max(near,Square(Math.Max(0,.85-Spacing(a,probe)))+2*overlap);
                }
                pressure+=near/k;
            }
            best=Math.Min(best,pressure);
        }
        return Falloff(Math.Sqrt(best),1.2);
    }

    // LocalStepGoal uses the requested effort to set the step length.
    // A tight budget may require a shorter jump than V12's preferred band.
    public double Score(int from,V13Platform p,V13Box launch,V13Box land,double cost,
        double target,double heading,double safe,List<V13Box> occupied,List<V13Box> fresh)
    {
        var b=Bounds(p);var a=bounds[from];
        double dx=(X(b)-X(a))/ux,dy=(Y(b)-Y(a))/uy;
        double gap=Math.Max(launch.Left-land.Right,land.Left-launch.Right);
        double rise=(land.Top-launch.Top)/uy;
        double movement=Movement(gap+insets,safe,Math.Abs(rise),ux,tree);
        double distance=(gap+insets)/ux*Math.Sign(X(land)-X(launch));
        double r=Math.Sqrt(target/5);
        double goal=Falloff(Norm(distance-r*Math.Cos(heading),rise-r*Math.Sin(heading)),1.1);
        double shape=Shape(Union(footprint,b))-Shape(footprint);
        return 3*shape+.8*movement+1.6*PlatformQuality(b,occupied,fresh)+goal+1.5*History(from,b,dx,dy)
            +1.1*FutureSpace(b,dx,dy)+Falloff(target-cost,2);
    }

    // V12 SurfacePairQuality shared with the fork selector.
    public static double Movement(double distance,double safe,double y,double ux,bool asymmetric)
    {
        double x=Math.Min(1,distance/safe);
        double t=asymmetric ? y/(distance/ux+y) : 0;
        double u=Math.Sqrt(y*y+(1-y*y)*x*x);
        double low=Math.Max(0,.82+.11*t-u),high=Math.Max(0,u-.92-.05*t);
        return Math.Max(Math.Log(.015),-(5+11*t)*low*low-(12+8*t)*high*high);
    }
}

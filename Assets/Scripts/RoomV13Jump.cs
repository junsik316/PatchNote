using System;
using System.Collections.Generic;

// Local tile coordinates. Y is the top of the solid, not the index of its last tile.
public readonly struct V13Box
{
    public readonly double Left, Bottom, Right, Top;
    public V13Box(double left, double bottom, double right, double top)
    {
        Left=left; Bottom=bottom; Right=right; Top=top;
    }

    public bool Overlaps(V13Box b) =>
        Left < b.Right-1e-7 && Right > b.Left+1e-7 &&
        Bottom < b.Top-1e-7 && Top > b.Bottom+1e-7;

    public V13Box Offset(double dx, double dy) => new V13Box(Left+dx,Bottom+dy,Right+dx,Top+dy);
}

public sealed class V13Flight
{
    public double Window,Precision;
    public double RunStartX, TakeoffAfter, HorizontalDelay, StartX, EndX, StartY, EndY;
    // SecondAt is relative to takeoff. Negative means a single jump.
    public double SecondAt, Duration, LandingSpeed, Cost;
    public readonly List<V13Box> Sweep = new List<V13Box>();

    public bool Clear(IReadOnlyList<V13Box> solids)
    {
        foreach(var box in Sweep)
            for(int i=0;i<solids.Count;i++)
                if(box.Overlaps(solids[i])) return false;
        return true;
    }
}

[Serializable]
public sealed class V13Motion
{
    public double Speed=10, Jump=10, Gravity=9.81, Safety=.7, MaxDistance=15;
    public double BodyWidth=1, BodyHeight=1, Margin=.12, MaxStep=.35, SafeLandingSpeed=15;
    public int Jumps=2, MaxSingleRise=6, MaxDoubleRise=12;
    public double Half => BodyWidth*.5+Margin;
    public int Pad => Math.Max(4,(int)Math.Ceiling(2*Half)+2);
    // Full ballistic apex before the designer's safety margin or height cap.
    public double PhysicalSingleRise => Jump*Jump/(2*Gravity);
    public double SingleRise => Math.Min(MaxSingleRise, Jump*Jump/(2*Gravity)*Safety);
    public double Rise => Math.Floor(Math.Min(Jumps==1 ? MaxSingleRise :
        (MaxDoubleRise>0 ? MaxDoubleRise : double.MaxValue), Jump*Jump/(2*Gravity)*Safety*Jumps));

    public void Validate()
    {
        if(!(Speed>0 && Jump>0 && Gravity>0 && Safety>0 && Safety<=1 && MaxDistance>0 &&
            BodyWidth>0 && BodyHeight>0 && Margin>=0 && MaxStep>=0 && SafeLandingSpeed>0 &&
            MaxSingleRise>0 && Jumps>=1 && Jumps<=2 && Rise>=1 && Jump/Gravity<=10 &&
            Speed+Jump+Gravity+MaxDistance+BodyWidth+BodyHeight+Margin+MaxStep+SafeLandingSpeed<100000))
            throw new ArgumentException("Invalid V13 player motion.");
    }
}

// No scene casts. Generation, late blocker checks and the preview use the same solids.
public sealed class RoomV13Jump
{
    readonly V13Motion body;
    readonly double power;
    readonly double[] timings;
    readonly double apex;
    public RoomV13Jump(V13Motion motion, double horizontalPower=3)
    {
        body=motion ?? throw new ArgumentNullException(nameof(motion));
        body.Validate();
        if(!(horizontalPower>=1 && horizontalPower<=8)) throw new ArgumentOutOfRangeException(nameof(horizontalPower));
        power=horizontalPower;
        apex=body.Jump/body.Gravity;
        timings=body.Jumps==1 ? new[]{-1d} :
            new[]{-1d,apex*.55,apex*.78,apex*1.01,apex*1.24,apex*1.47,apex*1.7,apex*1.93};
    }

    double Arc(double t) => t*(body.Jump-.5*body.Gravity*t);

    // The second impulse resets vertical velocity exactly like Playercontroller.
    double Landing(double dy,double second,out double speed)
    {
        double h=second<0 ? 0 : Arc(second);
        double d=body.Jump*body.Jump+2*body.Gravity*(h-dy);
        speed=Math.Sqrt(Math.Max(0,d));
        return d<0 ? -1 : Math.Max(0,second)+(body.Jump+speed)/body.Gravity;
    }

    public double Reach(double dy)
    {
        double longest=0;
        foreach(double second in timings)
        {
            double time=Landing(dy,second,out double speed);
            if(speed<=body.SafeLandingSpeed) longest=Math.Max(longest,time);
        }
        return Math.Min(body.MaxDistance*body.Jumps,longest*body.Speed*body.Safety);
    }

    public double Cost(double distance,double dy)
    {
        double reach=Reach(dy);
        if(reach<=0 || dy>body.Rise || Math.Abs(distance)>reach+1e-8) return double.PositiveInfinity;
        double y=Math.Max(0,dy)/body.Rise;
        return 5*(y*y+(1-y*y)*Math.Pow(Math.Min(1,Math.Abs(distance)/reach),power));
    }

    // Invert the curve only to propose integer gaps. Both directions must
    // still pass TryCross, whose actual takeoff and landing insets determine cost.
    public int SuggestGap(double target,int dyQ,bool roundDown)
    {
        double rise=Math.Abs(dyQ)*.25;
        double reach=Math.Min(Reach(rise),Reach(-rise));
        if(reach<=0) return 0;
        double y=rise/body.Rise;
        double x=Math.Pow(Math.Max(0,(target/5-y*y)/Math.Max(1e-9,1-y*y)),1/power);
        double ideal=reach*x-2*body.Half-.5;
        return Math.Max(1,roundDown ? (int)Math.Floor(ideal) : (int)Math.Round(ideal));
    }

    public int MaxRiseQ(double target) => (int)Math.Floor(4*body.Rise*Math.Sqrt(target/5));

    // A player may start the run at any safe point on the launch surface.
    // The exact edge sample and run-up stay in the witness for replay.
    public bool TryCross(V13Box from,V13Box to,IReadOnlyList<V13Box> solids,out V13Flight result)
    {
        result=null;
        int dir=from.Right<=to.Left ? 1 : -1;
        double half=body.Half, dy=to.Top-from.Top;
        if(from.Right-from.Left<=2*half || to.Right-to.Left<=2*half || dy>body.Rise) return false;
        double runStart=(from.Left+from.Right)*.5;
        double target=(dir>0 ? to.Left+half : to.Right-half);
        double near=dir>0 ? from.Right-half : from.Left+half;
        double run=Math.Abs(near-runStart);
        double inset=Math.Min(.25,(to.Right-to.Left)*.5-half);
        foreach(double delay in new[]{Math.Max(0,run-.25)/body.Speed,run/body.Speed,0})
        {
            double x=runStart+dir*body.Speed*delay;
            foreach(double end in new[]{target+dir*inset,target,(to.Left+to.Right)*.5})
            {
                double cost=Cost(end-x,dy);
                if(double.IsInfinity(cost)) continue;
                foreach(double second in timings)
                {
                    double time=Landing(dy,second,out double landingSpeed);
                    if(time<=0 || landingSpeed>body.SafeLandingSpeed ||
                       Math.Abs(end-x)>body.Speed*time*body.Safety+1e-8) continue;
                    var flight=new V13Flight{RunStartX=runStart,TakeoffAfter=delay,StartX=x,EndX=end,
                        StartY=from.Top,EndY=to.Top,SecondAt=second,Duration=time,LandingSpeed=landingSpeed,Cost=cost};
                    if(delay>0) flight.Sweep.Add(new V13Box(Math.Min(runStart,x)-half,from.Top,
                        Math.Max(runStart,x)+half,from.Top+body.BodyHeight+body.Margin));
                    if(second>0) AddArc(flight,0,second,from.Top);
                    AddArc(flight,Math.Max(0,second),time,from.Top+(second>0 ? Arc(second) : 0));
                    if(!flight.Clear(solids)) continue;
                    result=flight;
                    return true;
                }
            }
        }
        return false;
    }

    // Intersect the horizontal slab first, then find the exact vertical
    // extrema over that interval, splitting at the second impulse.
    bool Blocked(V13Arc a,V13Box box,double extra)
    {
        double dx=a.EndX-a.X;
        double t0=(box.Left-body.Half-extra-a.X)/dx;
        double t1=(box.Right+body.Half+extra-a.X)/dx;
        if(t0>t1){double tmp=t0;t0=t1;t1=tmp;}
        if(t1<=0 || t0>=1) return false;
        double lo=t0<=0 ? 0 : a.Delay+t0*(a.Time-a.Delay);
        double hi=Math.Min(a.Time,a.Delay+t1*(a.Time-a.Delay));
        bool Hit(double start,double end,double y)
        {
            double low=y+Math.Min(Arc(start),Arc(end));
            double high=y+Arc(Math.Clamp(apex,start,end));
            return low<box.Top-1e-7 && high+body.BodyHeight+body.Margin>box.Bottom+1e-7;
        }
        if(a.Second<0 || hi<=a.Second) return Hit(lo,hi,a.Y);
        if(lo<a.Second && Hit(lo,a.Second,a.Y)) return true;
        return Hit(Math.Max(0,lo-a.Second),hi-a.Second,a.Y+Arc(a.Second));
    }

    public const double TimingSlack=.03,PositionSlack=.12;
    internal bool Sample(V13Box from,V13Box to,V13Box shelf,List<V13Box> solids,bool safe,out V13Arc result)
    {
        result=default;
        double sign=to.Left>=from.Right ? 1 : -1, inset=body.Half+(safe ? .25 : 0);
        double x=sign>0 ? from.Right-inset : from.Left+inset;
        double end=sign>0 ? to.Left+inset : to.Right-inset;
        double dy=to.Top-from.Top,cost=Cost(end-x,dy);
        if(double.IsInfinity(cost)) return false;
        foreach(double second in timings)
        for(int mode=0;mode<(dy>0 ? 2 : 4);mode++)
        {
            double delay=mode==0 ? 0 : apex*(mode==1 ? .55 : mode==2 ? 1.48 : 1.29);
            bool pass=true;
            int samples=safe && second>0 ? 3 : 1;
            for(int i=0;i<samples;i++)
            {
                double at=second+(i==0 ? 0 : i==1 ? -TimingSlack : TimingSlack);
                double time=Landing(dy,at,out double speed);
                if(time<=delay || speed>body.SafeLandingSpeed || (second>0 && (at<=0 || at>=time)) ||
                   Math.Abs(end-x)>body.Speed*(mode>=2 ? 1 : body.Safety)*(time-delay)+1e-8){pass=false;break;}
                var a=new V13Arc{X=x,Y=from.Top,EndX=end,EndY=to.Top,Second=at,
                    Time=time,Speed=speed,Delay=delay,Cost=cost};
                double slack=safe ? PositionSlack : 0;
                if(Blocked(a,shelf,slack)){pass=false;break;}
                foreach(var b in solids) if(Blocked(a,b,slack)){pass=false;break;}
                if(!pass) break;
                if(i==0) result=a;
            }
            if(pass) return true;
        }
        return false;
    }

    // Measure only contiguous successful runs. A gap between two valid
    // timings is not player tolerance. Position tests hold timing fixed.
    internal void Measure(V13Flight f,V13Box from,V13Box to,List<V13Box> solids)
    {
        bool Pass(double x,double end,double second)
        {
            double time=Landing(to.Top-from.Top,second,out double speed);
            if(time<=f.HorizontalDelay || speed>body.SafeLandingSpeed ||
                Math.Abs(end-x)>body.Speed*(time-f.HorizontalDelay)*(f.HorizontalDelay>apex ? 1 : body.Safety)) return false;
            var arc=new V13Arc{X=x,Y=from.Top,EndX=end,EndY=to.Top,Time=time,Second=second,Delay=f.HorizontalDelay};
            foreach(var box in solids) if(Blocked(arc,box,PositionSlack)) return false;
            return true;
        }
        double timing=0;
        if(f.SecondAt>0)
        {
            int run=0,longest=0;
            for(int i=1;i<50;i++)
            {
                run=Pass(f.StartX,f.EndX,i*.04*apex) ? run+1 : 0;
                longest=Math.Max(longest,run);
            }
            f.Window=Math.Max(0,longest-1)*.04*apex;
            timing=1-Math.Min(1,f.Window/(1.8*apex));
        }
        double Precision(V13Box pad,bool launch)
        {
            int run=0,longest=0;
            double half=body.Half+PositionSlack;
            for(double x=pad.Left+half;x<=pad.Right-half;x+=.2)
            {
                run=Pass(launch ? x : f.StartX,launch ? f.EndX : x,f.SecondAt) ? run+1 : 0;
                longest=Math.Max(longest,run);
            }
            return 1-Math.Min(1,longest*.2/body.Pad);
        }
        f.Precision=5*(.45*timing+.25*Precision(from,true)+.20*Precision(to,false)+.10*f.Cost/5);
    }

    internal V13Flight Materialize(V13Arc a)
    {
        var f=new V13Flight{RunStartX=a.X,StartX=a.X,StartY=a.Y,EndX=a.EndX,EndY=a.EndY,
            Duration=a.Time,LandingSpeed=a.Speed,SecondAt=a.Second,HorizontalDelay=a.Delay,Cost=a.Cost};
        if(a.Second>0) AddArc(f,0,a.Second,a.Y);
        AddArc(f,Math.Max(0,a.Second),a.Time,a.Y+(a.Second>0 ? Arc(a.Second) : 0));
        return f;
    }

    // Monotone X, exact min/max of the parabola on each time interval.
    // Include the apex even if it occurs between sample boundaries.
    void AddArc(V13Flight flight,double start,double end,double baseY)
    {
        double vx=(flight.EndX-flight.StartX)/(flight.Duration-flight.HorizontalDelay);
        int count=Math.Max(1,(int)Math.Ceiling((end-start)/.04));
        double t0=0;
        for(int i=1;i<=count;i++)
        {
            double t1=(end-start)*i/count;
            double x0=flight.StartX+vx*Math.Max(0,start+t0-flight.HorizontalDelay),x1=flight.StartX+vx*Math.Max(0,start+t1-flight.HorizontalDelay);
            double y0=baseY+Arc(t0),y1=baseY+Arc(t1);
            double high=t0<apex && apex<t1 ? baseY+Arc(apex) : Math.Max(y0,y1);
            flight.Sweep.Add(new V13Box(Math.Min(x0,x1)-body.Half,Math.Min(y0,y1),
                Math.Max(x0,x1)+body.Half,high+body.BodyHeight+body.Margin));
            t0=t1;
        }
    }
}

using System;
using System.Collections.Generic;

// Search translations, not new terrain. All geometry stays local until both
// directions of every incident edge to the placed set have a witness.
internal sealed class RoomV13PortSearch
{
    readonly V13Motion body;
    readonly RoomV13Jump jump;
    readonly V13TerrainPolicy policy;
    readonly RoomV13TerrainRoute route;
    readonly double ux,uy;
    readonly List<(int gap,int rise,double quality)> samples=new List<(int,int,double)>();

    public RoomV13PortSearch(RoomV13TerrainRoute route,V13Motion body,V13TerrainPolicy policy,bool tree)
    {
        this.body=body;this.policy=policy;this.route=route;
        jump=new RoomV13Jump(body,policy.HorizontalPower);
        ux=jump.Reach(0);uy=body.Rise;
        foreach(int q in new[]{0,5,-5,12,-12,18,-18,22,-22,26,-26})
        {
            double h=q*.25;
            if(Math.Abs(h)>uy) continue;
            double safe=Math.Min(jump.Reach(h),jump.Reach(-h));
            var seen=new HashSet<int>();
            foreach(double d in new[]{.87*safe,.72*safe,.45*safe,6d,3d})
            {
                int gap=Math.Max(1,(int)Math.Floor(d-2*body.Half));
                if(gap+2*body.Half>safe || !seen.Add(gap)) continue;
                samples.Add((gap,q,RoomV13GrowthQuality.Movement(gap+2*body.Half,safe,Math.Abs(h)/uy,ux,tree)));
            }
        }
    }

    static IEnumerable<V13Port> Pads(V13Area area,int neighbor)
    {
        for(int i=0;i<area.Platforms.Count;i++)
        for(int g=0;g<area.Platforms[i].Groups.Count;g++)
            yield return new V13Port{Platform=i,Neighbor=neighbor,Surface=area.Platforms[i].Pad(g)};
    }

    static double Norm(double x,double y)=>Math.Sqrt(x*x+y*y);
    static double Overlap(V13Box a,V13Box b)=>
        Math.Max(0,Math.Min(a.Right,b.Right)-Math.Max(a.Left,b.Left))*
        Math.Max(0,Math.Min(a.Top,b.Top)-Math.Max(a.Bottom,b.Bottom));

    struct Choice
    {
        public int X,Q,Order;
        public V13Port From,To;
        public double DX,DY,Score;
        public bool Walk;
    }

    // V12 LocalStepGoal and CandidateScore use movement-normalized coordinates.
    // A strip must stay X-monotone for the packed fallback's outer seams.
    public bool Place(V13PlacedArea from,V13PlacedArea dest,double hx,double hy,bool strip,
        List<V13PlacedArea> closures=null,bool repair=false)
    {
        var a=from.Area;var b=dest.Area;
        var bounds=b.CoreBounds();
        var points=b.Platforms.ConvertAll(p=>(x:(p.X+p.End)*.5,y:p.HighestQ*.25));
        var prior=new List<V13Box>();
        foreach(var p in route.Areas) prior.Add(p.Footprint());
        var choices=new List<Choice>();
        double best=double.NegativeInfinity,gx=0,gy=0;
        double length=Math.Max(.001,Norm(hx,hy));
        hx/=length;hy/=length;
        var ends=new List<V13Port>(Pads(b,a.NodeId));
        foreach(var start in Pads(a,b.NodeId))
        foreach(var end in ends)
        {
            var s=from.World(start.Surface);var t=end.Surface;
            for(int side=strip ? 1 : -1;side<=1;side+=2)
            {
                int edge=(int)(side>0 ? s.Right-t.Left : s.Left-t.Right);
                int level=(int)(4*(s.Top-t.Top));
                for(int k=-1;k<samples.Count;k++)
                {
                    bool walk=k<0;
                    int gap=walk ? 0 : samples[k].gap;
                    int x=edge+side*gap,q=level+(walk ? 0 : samples[k].rise);
                    var box=bounds.Offset(x,q*.25);
                    if(strip && box.Left<prior[prior.Count-1].Right) continue;
                    double dx=(x-from.X)/ux,dy=(q-from.YQ)*.25/uy;
                    double n=Norm(dx,dy);
                    if(n<.1) continue;
                    double dot=(dx*hx+dy*hy)/n;
                    double movement=walk ? -3 : samples[k].quality;
                    double pressure=0,future=0;
                    double size=(box.Right-box.Left)*(box.Top-box.Bottom);
                    var probe=box.Offset(hx*ux,hy*uy);
                    foreach(var p in prior)
                    {
                        pressure+=Overlap(box,p)/size;
                        future+=Overlap(probe,p)/size;
                    }
                    if(pressure>.65) continue;
                    double joint=0;
                    foreach(var c in route.Crossings)
                    {
                        int neighbor=c.FromNode==a.NodeId ? c.ToNode : c.ToNode==a.NodeId ? c.FromNode : -1;
                        if(neighbor<0) continue;
                        var used=a.PortTo(neighbor);
                        if(used.Platform==start.Platform && used.Side==side) joint+=1;
                        if(a.HighQ!=0 && (used.Surface.Top*4>=a.HighQ)==(start.Surface.Top*4>=a.HighQ))
                            joint+=1.6;
                    }
                    double crowd=0;
                    if(route.Grid!=null)
                    {
                        foreach(var point in points)
                            crowd+=route.Grid.Pressure(x+point.x,q*.25+point.y);
                        crowd/=points.Count;
                        crowd+=.35*route.Grid.Pressure(x+(t.Left+t.Right)*.5,q*.25+t.Top);
                    }
                    double goal=2.5*dot+movement-1.6*pressure-joint-crowd;
                    if(goal>best){best=goal;gx=dx;gy=dy;}
                    double score=.8*movement+2.5*dot-1.6*pressure-1.1*future-1.25*joint-1.6*crowd;
                    if(closures!=null) foreach(var other in closures)
                    {
                        double d=Norm((x-other.X)/ux,(q-other.YQ)*.25/uy);
                        score-=2*Math.Abs(d-1);
                    }
                    choices.Add(new Choice{X=x,Q=q,From=start,To=end,DX=dx,DY=dy,
                        Score=score,Order=choices.Count,Walk=walk});
                }
            }
        }
        for(int i=0;i<choices.Count;i++)
        {
            var c=choices[i];
            c.Score-=1.1*((gx-c.DX)*(gx-c.DX)+(gy-c.DY)*(gy-c.DY));
            choices[i]=c;
        }
        choices.Sort((u,v)=>u.Walk!=v.Walk ? u.Walk.CompareTo(v.Walk) :
            u.Score==v.Score ? u.Order.CompareTo(v.Order) : v.Score.CompareTo(u.Score));
        int repairs=0;
        var solids=new List<V13Box>(route.Solids);
        for(int pass=0;pass<=(repair && closures?.Count==1 ? 1 : 0);pass++)
        {
            int tries=0;
            foreach(var c in choices)
            {
                if(!c.Walk && ++tries>policy.Candidates*(closures!=null && closures.Count>0 ? 32 : 10)) continue;
                dest.X=c.X;dest.YQ=c.Q;
                solids.RemoveRange(route.Solids.Count,solids.Count-route.Solids.Count);
                if(!Fits(dest,solids)) continue;
                var edge=Connect(from,dest,c.From,c.To,solids);
                if(edge==null) continue;
                edge.GoalX=gx*ux;edge.GoalY=gy*uy;edge.Score=c.Score;
                var links=new List<V13Crossing>{edge};
                if(closures!=null)
                foreach(var other in closures)
                {
                    var closing=Close(other,dest,solids);
                    if(closing==null && pass==1 && repairs++<8)
                        closing=Support(other,dest,edge,solids);
                    if(closing==null) break;
                    links.Add(closing);
                }
                if(closures!=null && links.Count!=closures.Count+1) continue;
                foreach(var link in links)
                {
                    var owner=link==edge ? a : closures.Find(p=>p.Area.NodeId==link.FromNode).Area;
                    Bind(owner,link.Start);Bind(b,link.End);
                    owner.Spent+=link.Debit;
                    route.Crossings.Add(link);
                }
                return true;
            }
        }
        return false;
    }

    // Last resort before packed rows. Grow a single protected shelf toward
    // the missing endpoint, checking the two new edges and the incoming one.
    V13Crossing Support(V13PlacedArea other,V13PlacedArea dest,V13Crossing incoming,List<V13Box> solids)
    {
        var a=dest.Area;
        foreach(var s in Pads(other.Area,a.NodeId))
        foreach(var t in Pads(a,other.Area.NodeId))
        {
            var u=other.World(s.Surface);var v=dest.World(t.Surface);
            double dy=u.Top-v.Top;
            if(Math.Abs(dy)>2*uy) continue;
            int mid=(int)Math.Round((u.Left+u.Right+v.Left+v.Right)*.25-body.Pad*.5);
            int height=(int)Math.Round((u.Top+v.Top)*2);
            var sites=new List<(int x,int q,double penalty)>();
            foreach(int offset in new[]{0,4,-4,9,-9,15,-15})
            foreach(int lift in new[]{0,6,-6})
            {
                double penalty=route.Grid.Pressure(mid+offset+body.Pad*.5,(height+lift)*.25);
                sites.Add((mid+offset,height+lift,penalty+.02*Math.Abs(offset)+.005*Math.Abs(lift)));
            }
            sites.Sort((left,right)=>left.penalty!=right.penalty ? left.penalty.CompareTo(right.penalty) :
                left.x==right.x ? left.q.CompareTo(right.q) : left.x.CompareTo(right.x));
            foreach(var site in sites)
            {
                int x=site.x,q=site.q;
                if(x<u.Right && x+body.Pad>u.Left || x<v.Right && x+body.Pad>v.Left) continue;
                var p=V13Platform.Flat(V13PlatformKind.Port,body.Pad,x-dest.X,q-dest.YQ);
                p.BottomQ=-2;
                var local=p.Pad(0);var w=dest.World(local);
                if(Math.Abs(w.Top-v.Top)>uy || Math.Abs(w.Top-u.Top)>uy) continue;
                bool blocked=false;
                foreach(var box in solids)
                    if(w.Left<box.Right && box.Left<w.Right &&
                       Math.Max(w.Bottom-box.Top,box.Bottom-w.Top)<body.BodyHeight+body.Margin)
                    {blocked=true;break;}
                if(blocked) continue;
                var fresh=new[]{w};
                if(!incoming.Walk && (!incoming.Forward.Clear(fresh)||!incoming.Reverse.Clear(fresh))) continue;
                if(!PreservesFlights(w)) continue;
                var pad=new V13Port{Surface=local,Neighbor=other.Area.NodeId,Platform=a.Platforms.Count};
                var crossing=Connect(other,dest,s,pad,solids);
                if(crossing==null || crossing.Walk || !crossing.Forward.Clear(fresh) || !crossing.Reverse.Clear(fresh)) continue;
                if(!jump.Sample(v,w,w,solids,true,out var f)||!jump.Sample(w,v,w,solids,true,out var r)) continue;
                V13Flight Local(V13Arc arc)
                {
                    arc.X-=dest.X;arc.EndX-=dest.X;
                    arc.Y-=dest.YQ*.25;arc.EndY-=dest.YQ*.25;
                    return jump.Materialize(arc);
                }
                var link=new V13Link{From=t.Platform,To=a.Platforms.Count,Forward=Local(f),Reverse=Local(r)};
                link.Debit=policy.Debit(a.Movement,link.Cost);
                if(link.Debit>a.Remaining) continue;
                var localSolids=solids.ConvertAll(box=>box.Offset(-dest.X,-dest.YQ*.25));
                localSolids.Add(local);
                if(!link.Clear(localSolids)||a.Links.Exists(l=>!l.Clear(localSolids))) continue;
                a.Platforms.Add(p);a.Solids.Add(local);a.Links.Add(link);a.Spent+=link.Debit;
                crossing.Support=true;
                return crossing;
            }
        }
        return null;
    }

    static void Bind(V13Area area,V13Port port)
    {
        area.Ports.RemoveAll(p=>p.Neighbor==port.Neighbor);
        area.Ports.Add(port);
    }

    bool PreservesFlights(V13Box solid)
    {
        bool Hit(V13Flight f,V13PlacedArea owner)
        {
            if(f==null) return false;
            foreach(var b in f.Sweep) if((owner==null ? b : owner.World(b)).Overlaps(solid)) return true;
            return false;
        }
        foreach(var p in route.Areas)
            foreach(var l in p.Area.Links) if(Hit(l.Forward,p)||Hit(l.Reverse,p)) return false;
        foreach(var c in route.Crossings) if(Hit(c.Forward,null)||Hit(c.Reverse,null)) return false;
        return true;
    }

    bool Fits(V13PlacedArea dest,List<V13Box> solids)
    {
        foreach(var local in dest.Area.Solids)
        {
            var w=dest.World(local);
            foreach(var old in route.Solids)
                if(w.Left<old.Right && old.Left<w.Right &&
                   Math.Max(w.Bottom-old.Top,old.Bottom-w.Top)<body.BodyHeight+body.Margin) return false;
            if(!PreservesFlights(w)) return false;
            solids.Add(w);
        }
        return route.ClearLocal(dest);
    }

    V13Crossing Close(V13PlacedArea other,V13PlacedArea dest,List<V13Box> solids)
    {
        V13Crossing walk=null;
        foreach(var s in Pads(other.Area,dest.Area.NodeId))
        foreach(var t in Pads(dest.Area,other.Area.NodeId))
        {
            var link=Connect(other,dest,s,t,solids);
            if(link==null) continue;
            if(!link.Walk) return link;
            walk=link;
        }
        return walk;
    }

    V13Crossing Connect(V13PlacedArea from,V13PlacedArea dest,V13Port start,V13Port end,List<V13Box> solids)
    {
        var s=from.World(start.Surface);var t=dest.World(end.Surface);
        int side=s.Right<=t.Left ? 1 : -1;
        double gap=side>0 ? t.Left-s.Right : s.Left-t.Right;
        if(gap<0 || gap>ux || Math.Abs(s.Top-t.Top)>uy) return null;
        var c=new V13Crossing{FromNode=from.Area.NodeId,ToNode=dest.Area.NodeId,Start=start,End=end};
        if(gap==0 && s.Top==t.Top) c.Walk=true;
        else
        {
            if(!jump.Sample(s,t,t,solids,true,out var f) || !jump.Sample(t,s,s,solids,true,out var r)) return null;
            c.Forward=jump.Materialize(f);c.Reverse=jump.Materialize(r);
            if(!c.Forward.Clear(solids)||!c.Reverse.Clear(solids)) return null;
            c.Debit=policy.Debit(from.Area.Movement,c.Cost);
            if(c.Debit>from.Area.Remaining) return null;
        }
        start.Side=side;end.Side=-side;
        return c;
    }
}

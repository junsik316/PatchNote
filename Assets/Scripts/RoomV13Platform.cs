using System;
using System.Collections.Generic;

// Quarter units are only used for Y. Columns and protected landing widths stay integral.
public sealed class V13HeightGroup
{
    public int Start, Width, BaseQ, PadStart, PadWidth;
}

public enum V13PlatformKind { Center, Growth, Terminal, Port, Bridge, Junction, Ramp, Field }

public sealed class V13Platform
{
    public int X, YQ, BottomQ;
    // Thin ramps follow the walking surface; a solid wedge would seal the lower arm.
    public int FloorQ(int column) => Kind==V13PlatformKind.Ramp ? TopQ[column]-2 : BottomQ;
    public int[] TopQ;
    public V13PlatformKind Kind;
    public double CombatShare;
    public readonly List<V13HeightGroup> Groups=new List<V13HeightGroup>();
    public int Width => TopQ.Length;
    public int HighestQ => YQ+Extreme(true);
    public int LowestQ => YQ+Extreme(false);
    int Extreme(bool high)
    {
        int result=TopQ[0];
        foreach(int q in TopQ) result=high ? Math.Max(result,q) : Math.Min(result,q);
        return result;
    }
    public int End => X+Width;
    public double Top(int column) => (YQ+TopQ[column])*.25;
    public V13Box Pad(int group)
    {
        var g=Groups[group];
        double y=(YQ+g.BaseQ)*.25;
        return new V13Box(X+g.PadStart,(YQ+BottomQ)*.25,X+g.PadStart+g.PadWidth,y);
    }

    public V13Box Edge(int side) => Pad(side<0 ? 0 : Groups.Count-1);

    // Full solid columns, coalesced across equal heights. Every consumer,
    // including the Unity collider builder, sees the same quarter-height outline.
    public void AddSolids(List<V13Box> output)
    {
        int start=0;
        for(int i=1;i<=Width;i++)
        {
            if(i<Width && TopQ[start]==TopQ[i]) continue;
            output.Add(new V13Box(X+start,(YQ+FloorQ(start))*.25,X+i,Top(start)));
            start=i;
        }
    }

    public static V13Platform Flat(V13PlatformKind kind,int width,int x=0,int yQ=0)
    {
        var p=new V13Platform{Kind=kind,X=x,YQ=yQ,TopQ=new int[width],BottomQ=kind==V13PlatformKind.Bridge ? -4 : -8};
        p.Groups.Add(new V13HeightGroup{Width=width,PadWidth=width});
        return p;
    }
}

[Serializable]
public sealed class V13TerrainPolicy
{
    public int CenterMin=8, CenterMax=12, MaxGroups=4, MaxGrowth=32, Candidates=16;
    public double EasyChance=.40, BoostPerPoint=.15, DecayPerBudget=.01, HorizontalPower=3;
    public double MinJumpCost=.15, MicroChance=.4, Roughness=.5, VerticalBias=0;
    public int BridgeMin=3, BridgeMax=7;
    public double FieldDensity=.45;
    public int SpaceUnits=6;
    public double RouteOccupancy=.64;
    public double PlatformsPerCell=.75,RoomAspect=1.3;
    public int AreaSide=21, FillCells=5;
    public double JumpFraction=.05, DifficultyReference=8;
    public double Difficulty(double movement) => movement/(movement+DifficultyReference);
    public double RecoveryFloor(double movement) => Math.Clamp(EasyChance+.35-.70*Difficulty(movement),.05,.95);
    public double Debit(double movement,double effort) => movement*JumpFraction*(effort/5);

    public void Validate()
    {
        if(CenterMin<1 || CenterMax<CenterMin || CenterMax>512 || MaxGroups<1 || MaxGroups>16 ||
           MaxGrowth<1 || MaxGrowth>256 || Candidates<1 || Candidates>128 ||
           BridgeMin<1 || BridgeMax<BridgeMin || BridgeMax>128 ||
           !(FieldDensity>=0 && FieldDensity<=1 && SpaceUnits>=5 && SpaceUnits<=7 && RouteOccupancy>=.1 && RouteOccupancy<=1 && PlatformsPerCell>=.1 && PlatformsPerCell<=10 && RoomAspect>=.5 && RoomAspect<=3 &&
             AreaSide>=12 && AreaSide<=64 && FillCells>=2 && FillCells<=9 && JumpFraction>0 && JumpFraction<=1 && DifficultyReference>0 && DifficultyReference<100000 &&
             EasyChance>=0 && EasyChance<=1 && BoostPerPoint>=0 && BoostPerPoint<=1 &&
             DecayPerBudget>=0 && DecayPerBudget<=1 && HorizontalPower>=1 && HorizontalPower<=8 &&
             MinJumpCost>0 && MinJumpCost<=2 && MicroChance>=0 && MicroChance<=1 &&
             Roughness>=0 && Roughness<=1 && Math.Abs(VerticalBias)<=1))
            throw new ArgumentException("Invalid V13 terrain policy.");
    }

    // A free connector never consumes a recovery step. Probability belongs to a path.
    public double NextChance(double current,double actual,double initial,double baseline=-1)
    {
        if(actual<=0) return current;
        double floor=(baseline<0 ? EasyChance : baseline)+BoostPerPoint*Math.Max(0,actual-2);
        return Math.Min(1,Math.Max(floor,current-initial*DecayPerBudget));
    }

    // Two continuous uniform bands. Truncate and renormalize their mass at the remaining cap.
    public double SampleCost(SeededRandom random,double easy,double remaining)
    {
        double end=Math.Min(5,remaining);
        if(end<=MinJumpCost) return Math.Max(0,end);
        double low=easy*(Math.Min(2,end)-MinJumpCost)/(2-MinJumpCost);
        double high=(1-easy)*Math.Max(0,end-2)/3;
        bool lower=end<=2 || random.NextDouble()*(low+high)<low;
        double a=lower ? MinJumpCost : 2;
        return a+random.NextDouble()*((lower ? Math.Min(2,end) : end)-a);
    }
}

public static class RoomV13Platform
{
    // Bands apply to the player's safe SINGLE jump, independent of the inter-platform budget.
    static int StepQ(SeededRandom random,double rise,double roughness)
    {
        double r=random.NextDouble();
        double lo=r<.6-.45*roughness ? .20 : r<.95-.45*roughness ? .50 : .80;
        int cap=(int)Math.Floor(4*rise);
        int min=(int)Math.Ceiling(4*rise*lo);
        int max=Math.Min(cap,(int)Math.Floor(4*rise*(lo+.1)+1e-8));
        return min<=max ? random.Next(min,max+1) : Math.Min(cap,(int)Math.Round(4*rise*(lo+.05)));
    }

    // Shape the unprotected part of each shelf without moving a landing pad.
    // Width, height bands and relief use a stream independent of room layout.
    internal static void Surface(V13Platform p,int seed,int halfWidth,V13Motion body,
        V13TerrainPolicy policy,double difficulty)
    {
        if(p.Kind!=V13PlatformKind.Growth && p.Kind!=V13PlatformKind.Center) return;
        var rng=new SeededRandom(seed);
        if(p.Groups.Count==1 && body.MaxStep>=.25 && policy.MicroChance>0)
        {
            int left=Math.Min(halfWidth+p.X,rng.Next(0,3));
            int right=Math.Min(halfWidth-p.End,rng.Next(0,3));
            var group=p.Groups[0];
            p.X-=left;
            group.PadStart+=left;
            group.Width+=left+right;
            p.TopQ=new int[group.Width];
        }
        if(p.Groups.Count>1)
        {
            var outer=p.Groups[p.X<0 ? 0 : p.Groups.Count-1];
            double rough=Math.Clamp(policy.Roughness*(.6+.6*difficulty),0,1);
            int step=StepQ(rng,body.SingleRise,rough);
            outer.BaseQ=p.YQ<0 || rng.NextDouble()<.5+.25*policy.VerticalBias ? step : -step;
            p.BottomQ=Math.Min(0,outer.BaseQ)-2;
        }
        foreach(var g in p.Groups)
        for(int x=g.Start;x<g.Start+g.Width;x++)
        {
            p.TopQ[x]=g.BaseQ;
            if(body.MaxStep<.25 || x>=g.PadStart && x<g.PadStart+g.PadWidth) continue;
            if(rng.NextDouble()>=policy.MicroChance) continue;
            int delta=rng.NextDouble()<.5 ? 1 : -1;
            if(x>g.Start && Math.Abs(p.TopQ[x-1]-g.BaseQ-delta)>1) delta=0;
            p.TopQ[x]+=delta;
        }
    }

    public static V13Platform Make(int seed,bool center,V13Motion body,V13TerrainPolicy policy,double roughness,bool thin=false,int side=512)
    {
        var rng=new SeededRandom(seed);
        int pad=body.Pad;
        int cap=Math.Max(pad,Math.Min(side*2/3,policy.CenterMax));
        int width=center ? rng.Next(Math.Min(cap,Math.Max(pad,policy.CenterMin)),cap+1) : 0;
        if(center && width<pad) throw new ArgumentException("Center cannot fit the landing pad.");
        int count=center ? Math.Min(width/pad,rng.Next(5,9)) : rng.Next(1,policy.MaxGroups+1);
        var sizes=new int[count];
        for(int i=0;i<count;i++)
        {
            sizes[i]=center ? pad : rng.Next(pad,pad*2+1);
            if(!center) width+=sizes[i];
        }
        if(center)
            for(int i=count*pad;i<width;i++) sizes[rng.Next(count)]++;
        var p=new V13Platform{Kind=center ? V13PlatformKind.Center : V13PlatformKind.Growth,TopQ=new int[width]};
        int start=0,y=0,minY=0,maxY=0;
        int envelope=(int)Math.Ceiling(6*body.SingleRise);
        var surfaceRng=new SeededRandom(SeedUtility.Derive(seed,SeedDomain.NodeTerrainType));
        for(int i=0;i<count;i++)
        {
            if(i!=0)
            {
                int step=StepQ(rng,body.SingleRise,roughness);
                if(rng.NextDouble()>.5+.25*policy.VerticalBias) step=-step;
                if(Math.Max(maxY,y+step)-Math.Min(minY,y+step)>envelope) step=-step;
                y+=step;
                minY=Math.Min(minY,y); maxY=Math.Max(maxY,y);
            }
            int n=sizes[i];
            // The outside pads must reach their respective edges. A one-group
            // platform can serve both directions on the same flat surface.
            int protectedWidth=count==1 ? n : pad;
            int offset=i==0 ? 0 : i==count-1 ? n-pad : rng.Next(n-pad+1);
            var group=new V13HeightGroup{Width=n,Start=start,BaseQ=y,PadStart=start+offset,PadWidth=protectedWidth};
            p.Groups.Add(group);
            for(int k=0;k<n;k++) p.TopQ[start+k]=y;
            if(body.MaxStep>=.25 && policy.MicroChance>0)
            {
                int delta=0;
                for(int k=1;k<n-1;k++)
                {
                    if(k>=offset && k<offset+protectedWidth){delta=0;continue;}
                    if(surfaceRng.NextDouble()<policy.MicroChance)
                        delta=Math.Max(-1,Math.Min(1,delta+(surfaceRng.Next(2)==0 ? -1 : 1)));
                    p.TopQ[start+k]+=delta;
                }
            }
            start+=n;
        }
        // Keep headroom below a vertical branch, as at junction shelves.
        p.BottomQ=minY-(thin ? 2 : 9);
        return p;
    }
}

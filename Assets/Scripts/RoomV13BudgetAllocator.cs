using System;
using System.Collections.Generic;

// Independent V13 gameplay budget stage. Does not modify the logical graph,
// physical geometry, legacy terrain budget, or MainBudget/FieldBudget.
[Serializable]
public sealed class RoomV13BudgetProfile
{
    public double CombatConcentration, MovementSuppression;
    public int HubDegreeThreshold;
    public double CombatReference, MovementReference;
    public double HubMovementLimit, RestCombatLimit, RestMovementLimit;
    public double CombinedDifficultyLimit;
}

[Serializable]
public sealed class RoomV13BudgetException
{
    public double CombinedDifficultyLimit, HubMovementLimit;
}

[Serializable]
public sealed class RoomV13BudgetProfiles
{
    // No production tuning defaults: the caller owns room policy.
    public RoomV13BudgetProfile Start, Common, Hard, Elite, Reward, Boss;

    public RoomV13BudgetProfile Select(MapTree.NodeType type, bool isStart)
    {
        RoomV13BudgetProfile profile;
        if(isStart) profile=Start;
        else switch(type)
        {
            case MapTree.NodeType.common: profile=Common; break;
            case MapTree.NodeType.hard: profile=Hard; break;
            case MapTree.NodeType.elite: profile=Elite; break;
            case MapTree.NodeType.reward: profile=Reward; break;
            case MapTree.NodeType.boss: profile=Boss; break;
            default: throw new ArgumentOutOfRangeException(nameof(type));
        }
        if(profile==null) throw new InvalidOperationException("Room budget profile not configured.");
        return profile;
    }
}

[Serializable]
public sealed class RoomV13NodeBudget
{
    public int NodeId;
    public double CombatBudget, MovementBudget;
}

public enum RoomV13BudgetStatus
{
    Success,
    CombatCapacityExceeded,
    MovementReallocationRequired,
    NumericalFailure
}

public sealed class RoomV13BudgetResult
{
    public RoomV13BudgetStatus Status { get; internal set; }
    // Empty on failure: no partial allocation is presented as a valid plan.
    public RoomV13NodeBudget[] Budgets { get; internal set; } = new RoomV13NodeBudget[0];
    public double CombatCapacity { get; internal set; }
    // Conditional on the selected combat allocation, not global capacity.
    public double MovementCapacity { get; internal set; }
    public int AdjacentHighEdges { get; internal set; }
    public int HighNodesWithoutRest { get; internal set; }
}

public static class RoomV13BudgetAllocator
{
    static bool Finite(double x)=>!double.IsNaN(x)&&!double.IsInfinity(x);
    static bool Nonnegative(double x)=>Finite(x)&&x>=0;
    static bool Positive(double x)=>Finite(x)&&x>0;
    static bool Close(double a,double b)=>Math.Abs(a-b)<=1e-9*Math.Max(Math.Abs(a),Math.Abs(b));

    internal static void ValidateProfile(RoomV13BudgetProfile p)
    {
        if(p==null) throw new ArgumentNullException(nameof(p));
        if(!Positive(p.CombatConcentration)||!Positive(p.MovementSuppression)||
            p.HubDegreeThreshold<1||!Positive(p.CombatReference)||!Positive(p.MovementReference)||
            !Positive(p.CombinedDifficultyLimit)||!Nonnegative(p.HubMovementLimit)||
            !Nonnegative(p.RestCombatLimit)||!Nonnegative(p.RestMovementLimit))
            throw new ArgumentException("Invalid budget profile.",nameof(p));
    }

    // Graph validity (dense node IDs, edges, degrees) is the upstream contract.
    // Only Area owns gameplay budget; terminals have an explicit zero record.
    // Exceptions are caller-selected Area IDs, never inferred or randomly chosen.
    public static RoomV13BudgetResult Allocate(RoomV12Graph graph,double totalCombat,
        double totalMovement,RoomV13BudgetProfile profile,
        ISet<int> exceptionNodes=null,RoomV13BudgetException exceptionPolicy=null)
    {
        if(graph==null) throw new ArgumentNullException(nameof(graph));
        if(!Nonnegative(totalCombat)||!Nonnegative(totalMovement))
            throw new ArgumentException("Budgets must be finite and nonnegative.");
        ValidateProfile(profile);
        int n=graph.Nodes.Count;
        var special=new bool[n];
        if(exceptionNodes!=null&&exceptionNodes.Count>0)
        {
            if(exceptionPolicy==null||!Positive(exceptionPolicy.CombinedDifficultyLimit)||
                !Nonnegative(exceptionPolicy.HubMovementLimit)||
                exceptionPolicy.CombinedDifficultyLimit<profile.CombinedDifficultyLimit||
                exceptionPolicy.HubMovementLimit<profile.HubMovementLimit)
                throw new ArgumentException("Explicit exception policy must relax, not tighten, normal limits.");
            foreach(int id in exceptionNodes)
            {
                if(id<0||id>=n||graph.Nodes[id].Type!=RoomV12NodeType.Area)
                    throw new ArgumentException("Exception must reference an Area.",nameof(exceptionNodes));
                special[id]=true;
            }
        }

        var result=new RoomV13BudgetResult();
        var high=new bool[n]; var rest=new bool[n]; var hasRest=new bool[n];
        int maxDegree=1;
        for(int i=0;i<n;i++)
        {
            var node=graph.Nodes[i];
            if(node.Type!=RoomV12NodeType.Area)continue;
            high[i]=special[i]||node.Degree>=profile.HubDegreeThreshold;
            maxDegree=Math.Max(maxDegree,node.Degree);
        }
        foreach(var e in graph.Edges)
        {
            if(high[e.A]&&high[e.B])result.AdjacentHighEdges++;
            if(high[e.A]&&!high[e.B]&&graph.Nodes[e.B].Type==RoomV12NodeType.Area)rest[e.B]=true;
            if(high[e.B]&&!high[e.A]&&graph.Nodes[e.A].Type==RoomV12NodeType.Area)rest[e.A]=true;
        }
        foreach(var e in graph.Edges)
        {
            if(high[e.A]&&rest[e.B])hasRest[e.A]=true;
            if(high[e.B]&&rest[e.A])hasRest[e.B]=true;
        }
        for(int i=0;i<n;i++)if(high[i]&&!hasRest[i])result.HighNodesWithoutRest++;

        var cw=new double[n]; var cc=new double[n]; var limit=new double[n];
        for(int i=0;i<n;i++)
        {
            var node=graph.Nodes[i];
            if(node.Type!=RoomV12NodeType.Area)continue;
            limit[i]=special[i]?exceptionPolicy.CombinedDifficultyLimit:profile.CombinedDifficultyLimit;
            // Scaling all weights by maxDegree^alpha leaves the ratios unchanged.
            cw[i]=Math.Pow((double)Math.Max(1,node.Degree)/maxDegree,profile.CombatConcentration);
            cc[i]=profile.CombatReference*Math.Min(1,limit[i]);
            if(rest[i])cc[i]=Math.Min(cc[i],profile.RestCombatLimit);
        }
        var status=Distribute(totalCombat,cw,cc,out var combat,out double combatCapacity);
        result.CombatCapacity=combatCapacity;
        if(status!=DistributionStatus.Success)
        {
            result.Status=status==DistributionStatus.CapacityExceeded?
                RoomV13BudgetStatus.CombatCapacityExceeded:RoomV13BudgetStatus.NumericalFailure;
            return result;
        }

        var mw=new double[n]; var mc=new double[n];
        for(int i=0;i<n;i++)
        {
            if(graph.Nodes[i].Type!=RoomV12NodeType.Area)continue;
            double headroom=Math.Max(0,limit[i]-combat[i]/profile.CombatReference);
            mc[i]=profile.MovementReference*Math.Min(1,headroom);
            if(high[i])mc[i]=Math.Min(mc[i],special[i]?exceptionPolicy.HubMovementLimit:profile.HubMovementLimit);
            if(rest[i])mc[i]=Math.Min(mc[i],profile.RestMovementLimit);
            mw[i]=Math.Pow(headroom/limit[i],profile.MovementSuppression);
        }
        status=Distribute(totalMovement,mw,mc,out var movement,out double movementCapacity);
        result.MovementCapacity=movementCapacity;
        if(status!=DistributionStatus.Success)
        {
            // A different combat allocation may admit this movement total.
            // Joint reallocation is deliberately not specified in this version.
            result.Status=status==DistributionStatus.CapacityExceeded?
                RoomV13BudgetStatus.MovementReallocationRequired:RoomV13BudgetStatus.NumericalFailure;
            return result;
        }

        var budgets=new RoomV13NodeBudget[n];
        for(int i=0;i<n;i++)
            budgets[i]=new RoomV13NodeBudget{NodeId=i,CombatBudget=combat[i],MovementBudget=movement[i]};
        result.Budgets=budgets;
        result.Status=RoomV13BudgetStatus.Success;
        return result;
    }

    internal enum DistributionStatus { Success, CapacityExceeded, NumericalFailure }

    // Weighted water filling: b_i=min(cap_i,lambda*w_i).
    // Sort breakpoints once, then use a suffix sum of active weights.
    // Deterministic ties use NodeId. O(n log n) time, O(n) space.
    internal static DistributionStatus Distribute(double total,double[] weight,double[] cap,
        out double[] values,out double capacity)
    {
        int n=cap.Length;
        values=new double[n]; capacity=0;
        var order=new List<int>();
        for(int i=0;i<n;i++)
        {
            if(!Nonnegative(cap[i])||!Nonnegative(weight[i]))
                return DistributionStatus.NumericalFailure;
            capacity+=cap[i];
            if(cap[i]>0)order.Add(i);
        }
        if(total==0)return DistributionStatus.Success;
        if(capacity==0||(total>capacity&&!Close(total,capacity)))
            return DistributionStatus.CapacityExceeded;
        foreach(int i in order)
            if(weight[i]==0)return DistributionStatus.NumericalFailure;
        order.Sort((a,b)=>{
            int cmp=(cap[a]/weight[a]).CompareTo(cap[b]/weight[b]);
            return cmp!=0?cmp:a.CompareTo(b);
        });
        var suffix=new double[order.Count+1];
        for(int j=order.Count-1;j>=0;j--)
            suffix[j]=suffix[j+1]+weight[order[j]];
        double remaining=Math.Min(total,capacity);
        for(int j=0;j<order.Count;j++)
        {
            int id=order[j];
            if(remaining<=0)break;
            double lambda=remaining/suffix[j];
            if(lambda>=cap[id]/weight[id])
            {
                values[id]=cap[id];
                remaining-=cap[id];
                continue;
            }
            if(!Finite(lambda))return DistributionStatus.NumericalFailure;
            for(int k=j;k<order.Count;k++)
            {
                int i=order[k];
                values[i]=Math.Min(cap[i],lambda*weight[i]);
            }
            break;
        }
        double sum=0;
        for(int i=0;i<n;i++)
        {
            if(!Nonnegative(values[i])||values[i]>cap[i])
                return DistributionStatus.NumericalFailure;
            sum+=values[i];
        }
        return Close(sum,total)?DistributionStatus.Success:DistributionStatus.NumericalFailure;
    }
}

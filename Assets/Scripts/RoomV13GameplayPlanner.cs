using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;

// V13.8: room policy -> roles -> bounded numerical allocation.
// Graph is read-only. Legacy terrain budgets and physical generation are not touched.
[Serializable]
public sealed class RoomV13RoomBudgetPolicy
{
    public RoomV13BudgetProfile Distribution;
    // B = PerArea * ReferenceAreaCount * (N / ReferenceAreaCount)^Exponent.
    public double CombatPerArea, MovementPerArea, CombatExponent, MovementExponent;
    public int ReferenceAreaCount;
    public double CenterDensity;
    // First-pass maximum reservation = average room combat budget * role factor.
    // Rest is additionally capped in both passes by this amount and RestCombatLimit.
    public double NormalCombatMaxFactor, CenterCombatMaxFactor, RestCombatMaxFactor, SpecialCombatMaxFactor;
    // Minimum movement = room movement allowance / Area count * role factor.
    public double NormalMovementFactor, CenterMovementFactor, RestMovementFactor, SpecialMovementFactor;
    public double CenterWeight, StructuralWeight;
    public int CenterCountTolerance, MaxAttempts;
    public bool PreferRest, RequireRest, RequireSeparatedCenters;
    public RoomV13RouteGameplayPolicy RouteGameplay=new RoomV13RouteGameplayPolicy();
}

// Dimensionless desired intensities relative to CombatPerArea.
// These are provisional tuning defaults, not enemy counts or physical sizes.
[Serializable]
public sealed class RoomV13RouteGameplayPolicy
{
    public double Diffuse=.9, Normal=.6, ConcentratedNormal=.25, Rest=.08;
    public double Center=3.2, ConcentratedCenter=4, MixedPrimary=4, MixedSecondary=2.2, Special=5;
    public double Envelope=1.15, BackgroundToCenter=.5, SecondaryToPrimary=.75;
    public double NearCombatFactor=.75, NearMovementFactor=.8;
    public int TransitionDistance=3, SelectionVariants=4;
}

[Serializable]
public sealed class RoomV13RoomBudgetPolicies
{
    public RoomV13RoomBudgetPolicy Start, Common, Hard, Elite, Reward, Boss;
    public RoomV13RoomBudgetPolicy Select(MapTree.NodeType type,bool isStart)
    {
        RoomV13RoomBudgetPolicy p;
        if(isStart)p=Start;
        else switch(type)
        {
            case MapTree.NodeType.common:p=Common;break;
            case MapTree.NodeType.hard:p=Hard;break;
            case MapTree.NodeType.elite:p=Elite;break;
            case MapTree.NodeType.reward:p=Reward;break;
            case MapTree.NodeType.boss:p=Boss;break;
            default:throw new ArgumentOutOfRangeException(nameof(type));
        }
        if(p==null)throw new ArgumentException("Room policy not configured.");
        return p;
    }
}

// Legacy supports the old density-only entry point; None means authored boss.
public enum RoomV13CombatLayout { Legacy, None, Diffuse, Concentrated, Separated, Mixed, Specialized }
public enum RoomV13CenterSelection { Exact, Reduced, Infeasible }

[Serializable]
public sealed class RoomV13CompositionPolicy
{
    public int MinBonus, MaxBonus, MaxBaseExtra, MaxAreas;
    // Multipliers on size-band weights. Caller owns all tuning.
    public double DiffuseWeight=1, ConcentratedWeight=1, SeparatedWeight=1, MixedWeight=1;
    public RoomV13BudgetException EliteException;
    // V13.7 structural policy; legacy count/bonus fields remain for old tests only.
    public RoomV12RouteLengthPolicy Routes;
}

public sealed class RoomV13CompositionResult
{
    public bool AuthoredBoss;
    public int StructuralMinimum, RequestedBaseExtra, AppliedBaseExtra, RequestedBonus, AppliedBonus, AreaCount;
    public RoomV12Graph Graph;
    public RoomV13GameplayPlan Plan;
    public double GraphMs, TotalMs;
    public RoomV13CombatLayout Layout=>AuthoredBoss?RoomV13CombatLayout.None:Plan.Layout;
}

// Independent upper-stage entry point. Caller supplies base extra size, topology,
// and room-specific policies. Never changes existing geometry/runtime entry points.
public static class RoomV13CompositionPlanner
{
    static bool ValidWeight(double x)=>!double.IsNaN(x)&&!double.IsInfinity(x)&&x>=0&&x<=1e6;
    static void Validate(RoomV13CompositionPolicy p)
    {
        if(p==null)throw new ArgumentNullException(nameof(p));
        if(p.MinBonus<0||p.MaxBonus<p.MinBonus||p.MaxBonus>4096||
            p.MaxBaseExtra<0||p.MaxBaseExtra>4096||p.MaxAreas<0||p.MaxAreas>4096||
            !ValidWeight(p.DiffuseWeight)||!ValidWeight(p.ConcentratedWeight)||
            !ValidWeight(p.SeparatedWeight)||!ValidWeight(p.MixedWeight))
            throw new ArgumentException("Invalid composition policy.");
    }

    // Pure seeded sample, independent of the graph generator's random stream.
    static double Unit(int seed,int domain)
        =>RoomV13GameplayPlanner.Rank(seed,domain,101)/4294967296.0;

    public static RoomV13CombatLayout ChooseLayout(RoomV12Graph g,MapTree.NodeType type,bool isStart,RoomV13CompositionPolicy p)
    {
        if(!isStart&&type==MapTree.NodeType.boss)return RoomV13CombatLayout.None;
        if(g==null)throw new ArgumentNullException(nameof(g));
        Validate(p);
        int n=g.AreaCount;
        if(n==0||(!isStart&&type==MapTree.NodeType.reward))return RoomV13CombatLayout.Diffuse;
        if(!isStart&&type==MapTree.NodeType.elite)return RoomV13CombatLayout.Specialized;
        // [diffuse, separated, concentrated, mixed]; eligibility is size-based.
        double[] w=n<=2?new[]{100d,0,0,0}:n<=5?new[]{40d,60,0,0}:
            n<=9?new[]{15d,40,45,0}:n<=14?new[]{5d,25,50,20}:new[]{5d,15,35,45};
        w[0]*=p.DiffuseWeight;w[1]*=p.SeparatedWeight;
        w[2]*=p.ConcentratedWeight;w[3]*=p.MixedWeight;
        // A hub makes concentrated/mixed more plausible, not compulsory.
        bool hub=false;
        foreach(var node in g.Nodes)if(node.Type==RoomV12NodeType.Area&&node.Degree>=3){hub=true;break;}
        if(g.Version==RoomV12Graph.RouteSchemaVersion)
        {
            // Route structure changes selection probability, not budget or
            // hard role requirements. Count distinct route interior Areas.
            int maxPath=0,longRoutes=0,hubs=0,maxSurround=0;
            foreach(var r in g.Routes)
            {
                int count=0;foreach(int id in r.NodeIds)
                    if(g.Nodes[id].Type==RoomV12NodeType.Area&&!g.Nodes[id].IsHub)count++;
                maxPath=Math.Max(maxPath,count);if(count>=2)longRoutes++;
            }
            foreach(var node in g.Nodes)if(node.IsHub){hubs++;maxSurround=Math.Max(maxSurround,node.RouteIds.Count);}
            w[1]*=maxPath>=4||longRoutes>=2?1.5:0.75;
            w[2]*=maxSurround>=3&&n>=6?1.75:hub?1.25:1;
            w[3]*=hubs>=2&&longRoutes>=2?1.75:hub?1.15:.75;
            // A small graph with no nonadjacent Area pair cannot express separation.
            // Exact cheap pair test: the minimum Area-induced degree is < N-1.
            if(n>=2)
            {
                var areaDegree=new int[g.Nodes.Count];
                foreach(var e in g.Edges)
                    if(g.Nodes[e.A].Type==RoomV12NodeType.Area&&g.Nodes[e.B].Type==RoomV12NodeType.Area)
                    {areaDegree[e.A]++;areaDegree[e.B]++;}
                bool pair=false;
                foreach(var node in g.Nodes)if(node.Type==RoomV12NodeType.Area&&areaDegree[node.Id]<n-1){pair=true;break;}
                if(!pair){w[1]=0;w[3]=0;}
            }
        }
        else if(hub){w[2]*=1.5;w[3]*=1.25;}
        double total=0;foreach(double v in w)total+=v;
        if(total==0)return RoomV13CombatLayout.Diffuse;
        double roll=Unit(g.Seed,17)*total;
        var types=new[]{RoomV13CombatLayout.Diffuse,RoomV13CombatLayout.Separated,
            RoomV13CombatLayout.Concentrated,RoomV13CombatLayout.Mixed};
        for(int i=0;i<w.Length;i++){if(roll<w[i])return types[i];roll-=w[i];}
        for(int i=w.Length-1;i>=0;i--)if(w[i]>0)return types[i];
        return RoomV13CombatLayout.Diffuse;
    }

    public static RoomV13CompositionResult Generate(RoomTopologyType topology,int doors,int baseExtra,int seed,
        MapTree.NodeType type,bool isStart,RoomV13RoomBudgetPolicies budgets,RoomV13CompositionPolicy p,int hubDegree=3)
    {
        var watch=Stopwatch.StartNew();
        // Boss is an authored map; no graph, policy lookup or budget allocation.
        if(!isStart&&type==MapTree.NodeType.boss)return new RoomV13CompositionResult{AuthoredBoss=true,TotalMs=watch.Elapsed.TotalMilliseconds};
        if(budgets==null)throw new ArgumentNullException(nameof(budgets));
        if(baseExtra<0)throw new ArgumentOutOfRangeException(nameof(baseExtra));
        Validate(p);
        int minimum=RoomV12GraphGenerator.MinimumAreas(topology,doors);
        if(p.MaxAreas<minimum)throw new ArgumentException("Area limit is below the structural minimum.");
        int bonus=p.MinBonus+(int)(Unit(seed,11)*(p.MaxBonus-p.MinBonus+1));
        int appliedExtra=Math.Min(Math.Min(baseExtra,p.MaxBaseExtra),p.MaxAreas-minimum);
        int appliedBonus=Math.Min(bonus,p.MaxAreas-minimum-appliedExtra);
        int n=minimum+appliedExtra+appliedBonus;
        if(!isStart&&type==MapTree.NodeType.elite&&n==0)
            throw new ArgumentException("Elite composition requires at least one Area.");
        var result=new RoomV13CompositionResult{StructuralMinimum=minimum,RequestedBaseExtra=baseExtra,
            AppliedBaseExtra=appliedExtra,RequestedBonus=bonus,AppliedBonus=appliedBonus,AreaCount=n};
        var graphWatch=Stopwatch.StartNew();
        result.Graph=RoomV12GraphGenerator.Generate(topology,doors,n,seed,hubDegree);
        result.GraphMs=graphWatch.Elapsed.TotalMilliseconds;
        Complete(result,budgets,type,isStart,p);
        result.TotalMs=watch.Elapsed.TotalMilliseconds;
        return result;
    }

    // New route-based production-facing planning contract. No baseExtra or
    // difficulty bonus is consulted; caller supplies route-length policy.
    public static RoomV13CompositionResult GenerateRoutes(RoomTopologyType topology,int doors,int seed,
        MapTree.NodeType type,bool isStart,RoomV13RoomBudgetPolicies budgets,RoomV13CompositionPolicy p,int hubDegree=3,
        bool routeGameplay=true)
    {
        var watch=Stopwatch.StartNew();
        if(!isStart&&type==MapTree.NodeType.boss)return new RoomV13CompositionResult{AuthoredBoss=true,TotalMs=watch.Elapsed.TotalMilliseconds};
        if(budgets==null)throw new ArgumentNullException(nameof(budgets));
        Validate(p);
        if(p.Routes==null)throw new ArgumentException("Route length policy required.");
        // Elite must have a special Area, without adding any bonus after generation.
        var rp=p.Routes;
        if(!isStart&&type==MapTree.NodeType.elite&&!rp.RequireArea)
            rp=new RoomV12RouteLengthPolicy{Main=rp.Main,Radial=rp.Radial,Branch=rp.Branch,
                Connector=rp.Connector,Cycle=rp.Cycle,ChordProduct=rp.ChordProduct,MaxAreas=rp.MaxAreas,RequireArea=true};
        var graphWatch=Stopwatch.StartNew();
        var graph=RoomV12GraphGenerator.GenerateRoutes(topology,doors,seed,rp,hubDegree);
        var result=new RoomV13CompositionResult{Graph=graph,AreaCount=graph.AreaCount,
            StructuralMinimum=RoomV12GraphGenerator.MinimumAreas(topology,doors),GraphMs=graphWatch.Elapsed.TotalMilliseconds};
        Complete(result,budgets,type,isStart,p,routeGameplay);
        result.TotalMs=watch.Elapsed.TotalMilliseconds;
        return result;
    }

    static void Complete(RoomV13CompositionResult result,RoomV13RoomBudgetPolicies budgets,MapTree.NodeType type,bool isStart,RoomV13CompositionPolicy p,bool routeGameplay=false)
    {
        var budget=budgets.Select(type,isStart);
        int seed=result.Graph.Seed;
        var layout=ChooseLayout(result.Graph,type,isStart,p);
        HashSet<int> special=null;
        if(layout==RoomV13CombatLayout.Specialized)
        {
            if(p.EliteException==null)throw new ArgumentException("Elite exception policy required.");
            int id=-1;
            foreach(var node in result.Graph.Nodes)
                if(node.Type==RoomV12NodeType.Area&&(id<0||node.Degree>result.Graph.Nodes[id].Degree||
                    (node.Degree==result.Graph.Nodes[id].Degree&&RoomV13GameplayPlanner.Rank(seed,node.Id,31)<RoomV13GameplayPlanner.Rank(seed,id,31))))id=node.Id;
            special=new HashSet<int>{id};
        }
        result.Plan=routeGameplay?
            RoomV13GameplayPlanner.PlanRoutes(result.Graph,budget,special,special==null?null:p.EliteException,isStart,layout):
            RoomV13GameplayPlanner.Plan(result.Graph,budget,special,special==null?null:p.EliteException,isStart,layout);
    }
}

public enum RoomV13GameplayRole { Terminal, Normal, Combat, Rest, Special }
public enum RoomV13PlanStatus { Success, GlobalBudgetInfeasible, SearchLimitExceeded, CandidateExhausted, NumericalFailure, NotApplicable }
public enum RoomV13FailureStage
{
    None, CombatRole, RestRole, DuplicateCandidate, CombatCapacity, MovementCapacity,
    JointCapacity, CombatDistribution, MovementDistribution, Validation
}

public sealed class RoomV13PlanAttempt
{
    public int Attempt, RecoveryLevel, RequestedCenters, ActualCenters, RestCount, DistributionPasses;
    public int AdjacentCenters, CentersWithoutRest, TargetRest, RestCapacityPruned, PrimaryCenterId=-1;
    public RoomV13FailureStage InitialFailure, FinalFailure;
    public bool JointRetried, Success; // JointRetried retained for legacy CSV comparison; always false since V13.4.
    public double RequiredMovementBudget, AllocatedMovementBudget, UnusedMovementBudget;
    public double PrimaryCombatBudget, RedistributedCombatBudget, MaxPreferredCapExcess, RestCombatOverflow;
    public int PreferredCapExceededNodes;
    public double CombatCapacity, MovementCapacity, JointMovementCapacity;
    public double ElapsedMs;
}

public sealed class RoomV13GameplayPlan
{
    public RoomV13PlanStatus Status;
    // TotalCombat is the pre-postprocessing target; final + removed = total on success.
    public double TotalCombat, TotalMovement, ElapsedMs;
    public double FinalCombatBudget, RemovedCombatBudget;
    // Route planner: requested intensity before envelopes, actual feasible
    // room total, and explicitly unassigned demand (never leaked to background).
    public bool RouteBased;
    public double RequestedCombat, UnassignedCombat, RouteCombatScale;
    public int SelectionCandidates;
    public double[] RouteCombatTargets=new double[0], RouteCombatCaps=new double[0], RouteMovementTargets=new double[0];
    public int[] DistanceToCenter=new int[0], RouteDistanceToCenter=new int[0];
    public bool IsStart;
    public RoomV13CombatLayout Layout;
    public int ActualCenters, TargetRest, ActualRest, PrimaryCenterId=-1, RestCapacityPruned;
    public int OmittedCenters=>Math.Max(0,TargetCenters-ActualCenters);
    public RoomV13CenterSelection CenterSelection=>Status!=RoomV13PlanStatus.Success?RoomV13CenterSelection.Infeasible:
        OmittedCenters>0?RoomV13CenterSelection.Reduced:RoomV13CenterSelection.Exact;
    public int AreaCount, TargetCenters, Attempts, DistributionPasses;
    // -1 = no success; 0=normal, 1=preferred-cap overflow redistribution, 2=rest reselection,
    // 3=combat reselection, 4=count adjustment.
    public int SuccessLevel=-1;
    public int SkippedRecoverySlots;
    public double RequiredMovementBudget, AllocatedMovementBudget, UnusedMovementBudget;
    public double PrimaryCombatBudget, RedistributedCombatBudget, MaxPreferredCapExcess, RestCombatOverflow;
    public int PreferredCapExceededNodes;
    public double MovementUtilization=>TotalMovement>0?AllocatedMovementBudget/TotalMovement:0;
    public double CombatOverflowRatio=>TotalCombat>0?RedistributedCombatBudget/TotalCombat:0;
    public int FailureLevel=>Status==RoomV13PlanStatus.Success?-1:5;
    public double GlobalCombatCapacity, GlobalMovementCapacity, GlobalJointMovementCapacity;
    public RoomV13FailureStage LastFailure;
    public bool HitAttemptLimit;
    public RoomV13GameplayRole[] Roles=new RoomV13GameplayRole[0];
    public RoomV13NodeBudget[] Budgets=new RoomV13NodeBudget[0];
    public readonly List<RoomV13PlanAttempt> Trace=new List<RoomV13PlanAttempt>();
}

public static class RoomV13GameplayPlanner
{
    static bool Finite(double x)=>!double.IsNaN(x)&&!double.IsInfinity(x);
    static bool Nonnegative(double x)=>Finite(x)&&x>=0;
    static bool Positive(double x)=>Finite(x)&&x>0;
    static bool Close(double a,double b)=>Math.Abs(a-b)<=1e-9*Math.Max(Math.Abs(a),Math.Abs(b));
    static bool Exceeds(double a,double b)=>a>b&&!Close(a,b);
    static double Sum(double[] a){double s=0;foreach(double x in a)s+=x;return s;}
    static double Total(double per,int n,int reference,double exponent)
        =>n==0||per==0?0:per*reference*Math.Pow((double)n/reference,exponent);

    static void Validate(RoomV13RoomBudgetPolicy p)
    {
        if(p==null)throw new ArgumentNullException(nameof(p));
        RoomV13BudgetAllocator.ValidateProfile(p.Distribution);
        if(!Nonnegative(p.CombatPerArea)||!Nonnegative(p.MovementPerArea)||
            !Positive(p.CombatExponent)||!Positive(p.MovementExponent)||p.ReferenceAreaCount<1||
            !Nonnegative(p.CenterDensity)||p.CenterDensity>1||
            !Nonnegative(p.NormalCombatMaxFactor)||!Nonnegative(p.CenterCombatMaxFactor)||
            !Nonnegative(p.RestCombatMaxFactor)||!Nonnegative(p.SpecialCombatMaxFactor)||
            !Nonnegative(p.NormalMovementFactor)||!Nonnegative(p.CenterMovementFactor)||
            !Nonnegative(p.RestMovementFactor)||!Nonnegative(p.SpecialMovementFactor)||
            !Positive(p.CenterWeight)||p.CenterWeight<1||p.CenterWeight>1e6||
            !Nonnegative(p.StructuralWeight)||p.CenterCountTolerance<0||
            p.MaxAttempts<1||p.MaxAttempts>64||p.RequireRest&&!p.PreferRest)
            throw new ArgumentException("Invalid gameplay planning policy.",nameof(p));
    }

    // Stable tie breaker, independent of global Unity/System random state.
    internal static uint Rank(int seed,int id,int variant)
    {
        unchecked
        {
            uint x=(uint)seed^((uint)id*0x9e3779b9u)^((uint)variant*0x85ebca6bu);
            x^=x>>16;x*=0x7feb352du;x^=x>>15;x*=0x846ca68bu;return x^(x>>16);
        }
    }

    // Typed room entry point ensures start postprocessing is explicit and
    // uses the same policy selection as other room types.
    public static RoomV13GameplayPlan Plan(RoomV12Graph graph,RoomV13RoomBudgetPolicies policies,
        MapTree.NodeType type,bool isStart,ISet<int> exceptionNodes=null,RoomV13BudgetException exceptionPolicy=null)
    {
        if(!isStart&&type==MapTree.NodeType.boss)
            return new RoomV13GameplayPlan{Status=RoomV13PlanStatus.NotApplicable,Layout=RoomV13CombatLayout.None};
        if(policies==null)throw new ArgumentNullException(nameof(policies));
        return Plan(graph,policies.Select(type,isStart),exceptionNodes,exceptionPolicy,isStart);
    }

    public static RoomV13GameplayPlan Plan(RoomV12Graph graph,RoomV13RoomBudgetPolicy policy,
        ISet<int> exceptionNodes=null,RoomV13BudgetException exceptionPolicy=null,bool isStart=false,
        RoomV13CombatLayout layout=RoomV13CombatLayout.Legacy)
    {
        if(layout==RoomV13CombatLayout.None)return new RoomV13GameplayPlan{Status=RoomV13PlanStatus.NotApplicable,Layout=layout};
        if(!Enum.IsDefined(typeof(RoomV13CombatLayout),layout))throw new ArgumentOutOfRangeException(nameof(layout));
        if(graph==null)throw new ArgumentNullException(nameof(graph));
        Validate(policy);
        var timer=Stopwatch.StartNew();
        var p=policy.Distribution;
        int n=graph.Nodes.Count;
        var area=new List<int>();
        var adjacent=new List<int>[n];
        var special=new bool[n];
        for(int i=0;i<n;i++)
        {
            adjacent[i]=new List<int>();
            if(graph.Nodes[i].Type==RoomV12NodeType.Area)area.Add(i);
        }
        foreach(var e in graph.Edges){adjacent[e.A].Add(e.B);adjacent[e.B].Add(e.A);}
        int forced=0;
        if(exceptionNodes!=null&&exceptionNodes.Count>0)
        {
            if(exceptionPolicy==null||!Positive(exceptionPolicy.CombinedDifficultyLimit)||
                !Nonnegative(exceptionPolicy.HubMovementLimit)||
                exceptionPolicy.CombinedDifficultyLimit<p.CombinedDifficultyLimit||
                exceptionPolicy.HubMovementLimit<p.HubMovementLimit)
                throw new ArgumentException("Invalid explicit exception policy.");
            foreach(int id in exceptionNodes)
            {
                if(id<0||id>=n||graph.Nodes[id].Type!=RoomV12NodeType.Area)
                    throw new ArgumentException("Exception must be an Area.");
                special[id]=true;forced++;
            }
        }
        var result=new RoomV13GameplayPlan{AreaCount=area.Count,IsStart=isStart,Layout=layout};
        result.TotalCombat=Total(policy.CombatPerArea,area.Count,policy.ReferenceAreaCount,policy.CombatExponent);
        result.TotalMovement=Total(policy.MovementPerArea,area.Count,policy.ReferenceAreaCount,policy.MovementExponent);
        if(!Nonnegative(result.TotalCombat)||!Nonnegative(result.TotalMovement))
            throw new ArgumentException("Computed room budget is not finite.");
        // Explicit exceptional centers take precedence over target density.
        if(layout==RoomV13CombatLayout.Specialized&&forced==0&&area.Count>0)
            throw new ArgumentException("Specialized layout requires an explicit special Area.");
        if(layout==RoomV13CombatLayout.Diffuse&&forced>0)
            throw new ArgumentException("Diffuse layout cannot contain forced centers.");
        if(layout==RoomV13CombatLayout.Concentrated&&forced>1)
            throw new ArgumentException("Concentrated layout permits at most one forced center.");
        int target=result.TotalCombat==0?0:CenterTarget(area.Count,forced,policy,layout);
        target=Math.Min(area.Count,Math.Max(forced,target));
        result.TargetCenters=target;
        int min=(int)Math.Max(forced,(long)target-policy.CenterCountTolerance);
        // Never add centers above a layout's preferred maximum.
        int max=target;
        if(area.Count==0)
        {
            result.Status=RoomV13PlanStatus.Success;
            result.Roles=new RoomV13GameplayRole[n];result.Budgets=new RoomV13NodeBudget[n];
            for(int i=0;i<n;i++)result.Budgets[i]=new RoomV13NodeBudget{NodeId=i};
            result.SuccessLevel=0;result.ElapsedMs=timer.Elapsed.TotalMilliseconds;return result;
        }

        // Relax all role-specific caps/minima. If even this superset cannot
        // fit the totals, no role candidate can succeed. Zero search attempts.
        double x=result.TotalCombat/p.CombatReference,y=result.TotalMovement/p.MovementReference;
        if(!Finite(x)||!Finite(y))
        {
            result.Status=RoomV13PlanStatus.NumericalFailure;
            result.LastFailure=RoomV13FailureStage.Validation;
            result.ElapsedMs=timer.Elapsed.TotalMilliseconds;return result;
        }
        double globalC=0,globalM=0,globalFree=0;
        foreach(int i in area)
        {
            double T=special[i]?exceptionPolicy.CombinedDifficultyLimit:p.CombinedDifficultyLimit;
            double cap=Math.Min(1,T);
            globalC+=cap;globalM+=cap;globalFree+=Math.Min(cap,Math.Max(0,T-cap));
        }
        double globalJoint=Math.Max(0,globalM-Math.Max(0,x-globalFree));
        result.GlobalCombatCapacity=globalC*p.CombatReference;
        result.GlobalMovementCapacity=globalM*p.MovementReference;
        result.GlobalJointMovementCapacity=globalJoint*p.MovementReference;
        // Movement allowance is not a required consumption target.
        if(Exceeds(x,globalC))
        {
            result.Status=RoomV13PlanStatus.GlobalBudgetInfeasible;
            result.LastFailure=RoomV13FailureStage.CombatCapacity;
            result.ElapsedMs=timer.Elapsed.TotalMilliseconds;return result;
        }

        // Fixed, finite candidate schedule. Count every generated candidate,
        // even if rejected before numerical allocation or duplicate.
        var seen=new HashSet<string>();
        int countOffset=1, countSign=-1;
        for(int attempt=0;result.Attempts<policy.MaxAttempts;attempt++)
        {
            int k=target,level=0,hubVariant=0,restVariant=0;
            bool dropOptionalRest=false;
            if(attempt==1){level=2;restVariant=1;}
            else if(attempt==2){level=2;restVariant=2;dropOptionalRest=!policy.RequireRest;}
            else if(attempt==3||attempt==4){level=3;hubVariant=attempt-2;restVariant=hubVariant;}
            else if(attempt>=5)
            {
                level=4;
                bool found=false;
                while(countOffset<=Math.Max(target-min,max-target))
                {
                    long next=(long)target+countSign*countOffset;
                    if(countSign==1){countSign=-1;countOffset++;}else countSign=1;
                    if(next>=min&&next<=max){k=(int)next;found=true;break;}
                }
                if(!found)break;
            }
            // No rest role exists yet if combat selection failed. Skip irrelevant
            // variants; only actual candidate generation consumes the attempt cap.
            if(level==2&&(result.LastFailure==RoomV13FailureStage.CombatRole||!policy.PreferRest))
            {result.SkippedRecoverySlots++;continue;}
            var local=Stopwatch.StartNew();
            var trace=new RoomV13PlanAttempt{Attempt=result.Attempts+1,RecoveryLevel=level,RequestedCenters=k};
            result.Trace.Add(trace);result.Attempts++;
            var roles=SelectRoles(graph,area,adjacent,special,policy,k,hubVariant,restVariant,dropOptionalRest,trace,layout,
                exceptionPolicy,result.TotalCombat,result.TotalMovement);
            if(trace.FinalFailure==RoomV13FailureStage.None)
            {
                var key=new StringBuilder(n);
                foreach(var role in roles)key.Append((char)('0'+(int)role));
                if(!seen.Add(key.ToString()))trace.FinalFailure=RoomV13FailureStage.DuplicateCandidate;
                else
                {
                    var budgets=Allocate(roles,graph,policy,exceptionPolicy,result.AreaCount,result.TotalCombat,result.TotalMovement,trace);
                    if(budgets!=null)
                    {
                        result.Roles=roles;result.Budgets=budgets;trace.Success=true;
                        result.ActualCenters=trace.ActualCenters;result.TargetRest=trace.TargetRest;
                        result.ActualRest=trace.RestCount;result.PrimaryCenterId=trace.PrimaryCenterId;
                        result.RestCapacityPruned=trace.RestCapacityPruned;
                        result.Status=RoomV13PlanStatus.Success;
                        result.SuccessLevel=Math.Max(level,trace.RedistributedCombatBudget>0?1:0);
                        result.RequiredMovementBudget=trace.RequiredMovementBudget;
                        result.AllocatedMovementBudget=trace.AllocatedMovementBudget;
                        result.UnusedMovementBudget=trace.UnusedMovementBudget;
                        result.PrimaryCombatBudget=trace.PrimaryCombatBudget;
                        result.RedistributedCombatBudget=trace.RedistributedCombatBudget;
                        result.PreferredCapExceededNodes=trace.PreferredCapExceededNodes;
                        result.MaxPreferredCapExcess=trace.MaxPreferredCapExcess;
                        result.RestCombatOverflow=trace.RestCombatOverflow;
                        // The candidate has already passed conservation and all
                        // constraints. Start suppresses combat only; roles and movement
                        // remain the validated plan. Allocation trace stays pre-removal.
                        result.FinalCombatBudget=result.TotalCombat;
                        if(isStart)
                        {
                            double removed=0;
                            foreach(var b in budgets){removed+=b.CombatBudget;b.CombatBudget=0;}
                            result.RemovedCombatBudget=removed;
                            result.FinalCombatBudget=0;
                        }
                    }
                }
            }
            if(trace.InitialFailure==RoomV13FailureStage.None)trace.InitialFailure=trace.FinalFailure;
            trace.ElapsedMs=local.Elapsed.TotalMilliseconds;
            result.DistributionPasses+=trace.DistributionPasses;
            if(trace.Success){result.ElapsedMs=timer.Elapsed.TotalMilliseconds;return result;}
            if(trace.FinalFailure!=RoomV13FailureStage.DuplicateCandidate||result.LastFailure==RoomV13FailureStage.None)
                result.LastFailure=trace.FinalFailure;
            // Numerical failure is not a topology search problem.
            if(trace.FinalFailure==RoomV13FailureStage.Validation||
                trace.FinalFailure==RoomV13FailureStage.CombatDistribution||
                trace.FinalFailure==RoomV13FailureStage.MovementDistribution)
            {
                result.Status=RoomV13PlanStatus.NumericalFailure;
                result.ElapsedMs=timer.Elapsed.TotalMilliseconds;return result;
            }
            // All Areas are explicitly forced centers: no alternative role assignment.
            if(forced==area.Count)break;
        }
        result.HitAttemptLimit=result.Attempts>=policy.MaxAttempts;
        result.Status=result.HitAttemptLimit?RoomV13PlanStatus.SearchLimitExceeded:RoomV13PlanStatus.CandidateExhausted;
        result.ElapsedMs=timer.Elapsed.TotalMilliseconds;return result;
    }

    // V13.8: graph -> complete placement -> desired intensity profile ->
    // one room-wide bounded allocation. No per-route budget ownership.
    // Legacy Plan remains unchanged for regression comparisons.
    public static RoomV13GameplayPlan PlanRoutes(RoomV12Graph g,RoomV13RoomBudgetPolicy policy,
        ISet<int> exceptionNodes=null,RoomV13BudgetException ex=null,bool isStart=false,
        RoomV13CombatLayout layout=RoomV13CombatLayout.Diffuse)
    {
        if(layout==RoomV13CombatLayout.None)return new RoomV13GameplayPlan{Status=RoomV13PlanStatus.NotApplicable,Layout=layout,RouteBased=true};
        if(g==null||g.Version!=RoomV12Graph.RouteSchemaVersion)throw new ArgumentException("Route schema required.");
        if(!Enum.IsDefined(typeof(RoomV13CombatLayout),layout)||layout==RoomV13CombatLayout.Legacy)
            throw new ArgumentException("Explicit route layout required.");
        Validate(policy);
        var q=policy.RouteGameplay;
        if(q==null)throw new ArgumentNullException(nameof(policy.RouteGameplay));
        foreach(double v in new[]{q.Diffuse,q.Normal,q.ConcentratedNormal,q.Rest,q.Center,q.ConcentratedCenter,
            q.MixedPrimary,q.MixedSecondary,q.Special})
            if(!Nonnegative(v)||v>1e6)throw new ArgumentException("Invalid route intensity.");
        if(!Finite(q.Envelope)||q.Envelope<1||q.Envelope>10||
            !Nonnegative(q.BackgroundToCenter)||q.BackgroundToCenter>=1||
            !Nonnegative(q.SecondaryToPrimary)||q.SecondaryToPrimary>=1||
            !Nonnegative(q.NearCombatFactor)||q.NearCombatFactor>1||
            !Nonnegative(q.NearMovementFactor)||q.NearMovementFactor>1||
            q.TransitionDistance<1||q.SelectionVariants<1||q.SelectionVariants>8)
            throw new ArgumentException("Invalid route profile.");
        var watch=Stopwatch.StartNew();var d=policy.Distribution;
        int n=g.Nodes.Count;
        var area=new List<int>();var adj=new List<int>[n];var forced=new bool[n];
        for(int i=0;i<n;i++)
        {
            adj[i]=new List<int>();if(g.Nodes[i].Type==RoomV12NodeType.Area)area.Add(i);
        }
        foreach(var e in g.Edges){adj[e.A].Add(e.B);adj[e.B].Add(e.A);}
        int f=0;
        if(exceptionNodes!=null&&exceptionNodes.Count>0)
        {
            if(ex==null||!Positive(ex.CombinedDifficultyLimit)||!Nonnegative(ex.HubMovementLimit)||
                ex.CombinedDifficultyLimit<d.CombinedDifficultyLimit||ex.HubMovementLimit<d.HubMovementLimit)
                throw new ArgumentException("Invalid explicit exception policy.");
            foreach(int id in exceptionNodes)
            {
                if(id<0||id>=n||g.Nodes[id].Type!=RoomV12NodeType.Area)throw new ArgumentException("Exception must be an Area.");
                forced[id]=true;f++;
            }
        }
        if((layout==RoomV13CombatLayout.Specialized&&f==0&&area.Count>0)||
            (layout==RoomV13CombatLayout.Diffuse&&f>0)||(layout==RoomV13CombatLayout.Concentrated&&f>1))
            throw new ArgumentException("Forced centers incompatible with route layout.");
        var r=new RoomV13GameplayPlan{RouteBased=true,AreaCount=area.Count,IsStart=isStart,Layout=layout};
        r.TotalMovement=Total(policy.MovementPerArea,area.Count,policy.ReferenceAreaCount,policy.MovementExponent);
        if(!Nonnegative(r.TotalMovement))throw new ArgumentException("Invalid movement allowance.");
        r.TargetCenters=Math.Min(area.Count,Math.Max(f,policy.CombatPerArea==0?0:CenterTarget(area.Count,f,policy,layout)));
        if(area.Count==0)
        {
            r.Status=RoomV13PlanStatus.Success;r.SuccessLevel=0;
            r.Roles=new RoomV13GameplayRole[n];r.Budgets=new RoomV13NodeBudget[n];
            r.RouteCombatTargets=new double[n];r.RouteCombatCaps=new double[n];r.RouteMovementTargets=new double[n];
            r.DistanceToCenter=Distances(adj,new List<int>());r.RouteDistanceToCenter=(int[])r.DistanceToCenter.Clone();
            for(int i=0;i<n;i++)r.Budgets[i]=new RoomV13NodeBudget{NodeId=i};
            r.ElapsedMs=watch.Elapsed.TotalMilliseconds;return r;
        }
        var trace=new RoomV13PlanAttempt{Attempt=1,RequestedCenters=r.TargetCenters};
        r.Trace.Add(trace);r.Attempts=1;
        // Distinct placement candidates are bounded independently of numerical
        // distribution. Choose maximum count first, then route/spread quality.
        var centers=ChooseRouteCenters(g,area,adj,forced,r.TargetCenters,layout,q.SelectionVariants,r);
        var roles=new RoomV13GameplayRole[n];
        foreach(int i in area)roles[i]=forced[i]?RoomV13GameplayRole.Special:RoomV13GameplayRole.Normal;
        foreach(int i in centers)if(!forced[i])roles[i]=RoomV13GameplayRole.Combat;
        trace.PrimaryCenterId=centers.Count==0?-1:centers[0];
        trace.ActualCenters=centers.Count;
        foreach(var e in g.Edges)if(Center(roles[e.A])&&Center(roles[e.B]))trace.AdjacentCenters++;
        if(trace.AdjacentCenters>0)return RouteFailure(r,trace,RoomV13FailureStage.CombatRole,watch);
        int[] dist=Distances(adj,centers),routeDist=RouteDistances(g,roles,dist);
        trace.TargetRest=policy.PreferRest?RestTarget(area.Count,centers.Count,layout):0;
        if(policy.PreferRest)
        {
            // First guarantee one directly adjacent rest candidate per center
            // wherever possible; shared rest is still a single Area.
            foreach(int c in centers)
            {
                bool covered=false;int best=-1,bestCoverage=-1;
                foreach(int i in adj[c])
                {
                    if(roles[i]==RoomV13GameplayRole.Rest){covered=true;break;}
                    if(roles[i]!=RoomV13GameplayRole.Normal)continue;
                    int coverage=0;foreach(int j in adj[i])if(Center(roles[j]))coverage++;
                    if(best<0||coverage>bestCoverage||
                        (coverage==bestCoverage&&Rank(g.Seed,i,83)<Rank(g.Seed,best,83)))
                    {best=i;bestCoverage=coverage;}
                }
                if(!covered&&best>=0){roles[best]=RoomV13GameplayRole.Rest;trace.RestCount++;}
            }
            // Prioritize a rest on each route/direction leaving a center.
            // No separate quota or double counting for a shared node.
            var frontier=new HashSet<int>();
            foreach(var route in g.Routes)
            {
                int count=route.NodeIds.Count;
                for(int j=0;j<count;j++)if(Center(roles[route.NodeIds[j]]))
                    for(int dir=-1;dir<=1;dir+=2)
                    {
                        for(int k=1;k<count;k++)
                        {
                            int pos=j+dir*k;
                            if(route.Closed)pos=(pos+count)%count;
                            else if(pos<0||pos>=count)break;
                            int id=route.NodeIds[pos];
                            if(Center(roles[id])||roles[id]==RoomV13GameplayRole.Rest)break;
                            if(roles[id]==RoomV13GameplayRole.Normal){frontier.Add(id);break;}
                        }
                    }
            }
            var order=new List<int>(area);
            order.Sort((a,b)=>{
                int cmp=frontier.Contains(b).CompareTo(frontier.Contains(a));
                if(cmp==0)cmp=routeDist[a].CompareTo(routeDist[b]);
                if(cmp==0)cmp=dist[a].CompareTo(dist[b]);
                if(cmp==0)cmp=Rank(g.Seed,a,87).CompareTo(Rank(g.Seed,b,87));
                return cmp!=0?cmp:a.CompareTo(b);
            });
            foreach(int i in order)
            {
                if(trace.RestCount>=trace.TargetRest)break;
                if(roles[i]==RoomV13GameplayRole.Normal){roles[i]=RoomV13GameplayRole.Rest;trace.RestCount++;}
            }
        }
        foreach(int c in centers)
        {
            bool covered=false;foreach(int i in adj[c])if(roles[i]==RoomV13GameplayRole.Rest){covered=true;break;}
            if(!covered)trace.CentersWithoutRest++;
        }
        if(policy.RequireRest&&trace.CentersWithoutRest>0)return RouteFailure(r,trace,RoomV13FailureStage.RestRole,watch);
        // The combat scale depends on effective intensity mass, not geometric
        // Area count. At exponent 1, extending a rest adds only Rest*PerArea.
        var weight=new double[n];var move=new double[n];var absolute=new double[n];
        double avgM=r.TotalMovement/area.Count/d.MovementReference,moveCap=0;
        foreach(int i in area)
        {
            var role=roles[i];
            double transition=routeDist[i]==int.MaxValue?1:Math.Min(1d,(double)routeDist[i]/q.TransitionDistance);
            double v=role==RoomV13GameplayRole.Rest?q.Rest:role==RoomV13GameplayRole.Special?q.Special:
                role==RoomV13GameplayRole.Combat?
                    (layout==RoomV13CombatLayout.Concentrated?q.ConcentratedCenter:
                    layout==RoomV13CombatLayout.Mixed?(i==trace.PrimaryCenterId?q.MixedPrimary:q.MixedSecondary):q.Center):
                layout==RoomV13CombatLayout.Diffuse?q.Diffuse:
                    (layout==RoomV13CombatLayout.Concentrated?q.ConcentratedNormal:q.Normal)*
                    (q.NearCombatFactor+(1-q.NearCombatFactor)*transition);
            weight[i]=v;
            double limit=role==RoomV13GameplayRole.Special?ex.CombinedDifficultyLimit:d.CombinedDifficultyLimit;
            double capM=Math.Min(1,limit);
            if(role==RoomV13GameplayRole.Rest)capM=Math.Min(capM,d.RestMovementLimit/d.MovementReference);
            else if(Center(role))capM=Math.Min(capM,(role==RoomV13GameplayRole.Special?ex.HubMovementLimit:d.HubMovementLimit)/d.MovementReference);
            move[i]=RoleMovement(role,policy,avgM);
            if(role==RoomV13GameplayRole.Normal)move[i]*=q.NearMovementFactor+(1-q.NearMovementFactor)*transition;
            if(!Nonnegative(move[i])||Exceeds(move[i],capM))return RouteFailure(r,trace,RoomV13FailureStage.MovementCapacity,watch);
            moveCap+=capM;
            absolute[i]=Math.Min(1,Math.Max(0,limit-move[i]));
            if(role==RoomV13GameplayRole.Rest)absolute[i]=Math.Min(absolute[i],d.RestCombatLimit/d.CombatReference);
        }
        double mass=Sum(weight),scale=mass==0||policy.CombatPerArea==0?0:
            policy.CombatPerArea*Math.Pow(mass/policy.ReferenceAreaCount,policy.CombatExponent-1);
        if(!Nonnegative(scale))return RouteFailure(r,trace,RoomV13FailureStage.Validation,watch);
        var desired=new double[n];var caps=new double[n];
        foreach(int i in area)
        {
            desired[i]=weight[i]*scale/d.CombatReference;
            // Role-specific absolute intensity envelope: not based on the
            // room mean, which would reintroduce a circular size dependency.
            caps[i]=Math.Min(absolute[i],Math.Min(desired[i]*q.Envelope,
                scale*CombatMaxFactor(roles[i],policy)/d.CombatReference));
            if(!Nonnegative(desired[i])||!Nonnegative(caps[i]))return RouteFailure(r,trace,RoomV13FailureStage.Validation,watch);
        }
        // A mixed secondary cannot become stronger than the achievable primary.
        // Noncenter ceilings follow the weakest achievable center. Never relax
        // these limits when demand is larger than the intended profile.
        if(centers.Count>0)
        {
            int primary=trace.PrimaryCenterId;
            double primaryFloor=Math.Min(desired[primary],caps[primary]);
            if(layout==RoomV13CombatLayout.Mixed)
                foreach(int i in centers)if(i!=primary&&!forced[i])caps[i]=Math.Min(caps[i],primaryFloor*q.SecondaryToPrimary);
            double centerFloor=double.PositiveInfinity;
            foreach(int i in centers)centerFloor=Math.Min(centerFloor,Math.Min(desired[i],caps[i]));
            foreach(int i in area)if(!Center(roles[i]))caps[i]=Math.Min(caps[i],centerFloor*q.BackgroundToCenter);
        }
        double requested=Sum(desired),capacity=Sum(caps),target=Math.Min(requested,capacity),required=Sum(move);
        if(!Nonnegative(requested)||!Nonnegative(capacity)||Exceeds(required,r.TotalMovement/d.MovementReference))
            return RouteFailure(r,trace,RoomV13FailureStage.Validation,watch);
        r.RouteCombatScale=scale;
        r.RequestedCombat=requested*d.CombatReference;
        r.TotalCombat=target*d.CombatReference;
        r.UnassignedCombat=Math.Max(0,r.RequestedCombat-r.TotalCombat);
        trace.CombatCapacity=capacity*d.CombatReference;trace.MovementCapacity=moveCap*d.MovementReference;
        trace.RequiredMovementBudget=required*d.MovementReference;
        var cValues=new double[n];
        if(target>0&&!Fill(target,desired,caps,trace,out cValues))
            return RouteFailure(r,trace,RoomV13FailureStage.CombatDistribution,watch);
        var budgets=new RoomV13NodeBudget[n];double sc=0,sm=0;
        for(int i=0;i<n;i++)
        {
            if(!Nonnegative(cValues[i])||Exceeds(cValues[i],caps[i]))
                return RouteFailure(r,trace,RoomV13FailureStage.Validation,watch);
            double cb=cValues[i]*d.CombatReference,mb=move[i]*d.MovementReference;
            budgets[i]=new RoomV13NodeBudget{NodeId=i,CombatBudget=cb,MovementBudget=mb};
            sc+=cb;sm+=mb;
        }
        if(!Close(sc,r.TotalCombat)||!Close(sm,trace.RequiredMovementBudget)||Exceeds(sm,r.TotalMovement))
            return RouteFailure(r,trace,RoomV13FailureStage.Validation,watch);
        // Publish only a fully valid plan. The common/start pair shares the
        // same pre-removal targets, roles, and movement.
        r.Roles=roles;r.Budgets=budgets;r.ActualCenters=centers.Count;r.PrimaryCenterId=trace.PrimaryCenterId;
        r.TargetRest=trace.TargetRest;r.ActualRest=trace.RestCount;r.DistanceToCenter=dist;r.RouteDistanceToCenter=routeDist;
        r.RouteCombatTargets=new double[n];r.RouteCombatCaps=new double[n];r.RouteMovementTargets=new double[n];
        for(int i=0;i<n;i++)
        {
            r.RouteCombatTargets[i]=desired[i]*d.CombatReference;r.RouteCombatCaps[i]=caps[i]*d.CombatReference;
            r.RouteMovementTargets[i]=move[i]*d.MovementReference;
        }
        r.RequiredMovementBudget=trace.RequiredMovementBudget;r.AllocatedMovementBudget=trace.AllocatedMovementBudget=sm;
        r.UnusedMovementBudget=trace.UnusedMovementBudget=Math.Max(0,r.TotalMovement-sm);
        r.PrimaryCombatBudget=trace.PrimaryCombatBudget=r.TotalCombat;
        r.GlobalCombatCapacity=trace.CombatCapacity;r.GlobalMovementCapacity=trace.MovementCapacity;
        r.FinalCombatBudget=r.TotalCombat;
        if(isStart){foreach(var b in budgets)b.CombatBudget=0;r.RemovedCombatBudget=r.TotalCombat;r.FinalCombatBudget=0;}
        r.Status=RoomV13PlanStatus.Success;r.SuccessLevel=0;r.DistributionPasses=trace.DistributionPasses;
        trace.Success=true;trace.ElapsedMs=r.ElapsedMs=watch.Elapsed.TotalMilliseconds;return r;
    }

    static RoomV13GameplayPlan RouteFailure(RoomV13GameplayPlan r,RoomV13PlanAttempt trace,RoomV13FailureStage stage,Stopwatch watch)
    {
        trace.InitialFailure=trace.FinalFailure=r.LastFailure=stage;
        r.Status=stage==RoomV13FailureStage.Validation||stage==RoomV13FailureStage.CombatDistribution?
            RoomV13PlanStatus.NumericalFailure:RoomV13PlanStatus.CandidateExhausted;
        r.DistributionPasses=trace.DistributionPasses;
        trace.ElapsedMs=r.ElapsedMs=watch.Elapsed.TotalMilliseconds;return r;
    }

    static int[] Distances(List<int>[] adj,List<int> sources)
    {
        var dist=new int[adj.Length];for(int i=0;i<dist.Length;i++)dist[i]=int.MaxValue;
        var queue=new Queue<int>();
        foreach(int i in sources){dist[i]=0;queue.Enqueue(i);}
        while(queue.Count>0)
        {
            int i=queue.Dequeue();
            foreach(int j in adj[i])if(dist[j]==int.MaxValue){dist[j]=dist[i]+1;queue.Enqueue(j);}
        }
        return dist;
    }

    // Distance along an ordered route, including wraparound for cycles.
    // Merge shared-node requests by minimum distance; routes without a center
    // fall back to graph distance. No all-pairs matrix.
    static int[] RouteDistances(RoomV12Graph g,RoomV13GameplayRole[] roles,int[] fallback)
    {
        var dist=new int[roles.Length];for(int i=0;i<dist.Length;i++)dist[i]=int.MaxValue;
        foreach(var route in g.Routes)
        {
            int n=route.NodeIds.Count,steps=route.Closed?2*n:n;
            for(int dir=-1;dir<=1;dir+=2)
            {
                int last=int.MaxValue;
                for(int k=0;k<steps;k++)
                {
                    int pos=dir==1?k%n:n-1-k%n,id=route.NodeIds[pos];
                    if(Center(roles[id]))last=0;else if(last!=int.MaxValue)last++;
                    dist[id]=Math.Min(dist[id],last);
                }
            }
        }
        for(int i=0;i<dist.Length;i++)if(dist[i]==int.MaxValue)dist[i]=fallback[i];
        return dist;
    }

    static List<int> ChooseRouteCenters(RoomV12Graph g,List<int> area,List<int>[] adj,bool[] forced,int target,
        RoomV13CombatLayout layout,int variants,RoomV13GameplayPlan result)
    {
        var best=new List<int>();int bestPrimary=-1,bestRoutes=-1,bestGap=-1;
        if(target==0)return best;
        // Single-center layouts only need one deterministic pass.
        int passes=target==1?1:variants;
        for(int v=0;v<passes;v++)
        {
            result.SelectionCandidates++;
            var selected=new List<int>();var blocked=new bool[g.Nodes.Count];var used=new HashSet<int>();
            Action<int> add=i=>{
                selected.Add(i);blocked[i]=true;foreach(int j in adj[i])blocked[j]=true;
                foreach(int id in g.Nodes[i].RouteIds)used.Add(id);
            };
            foreach(int i in area)if(forced[i])add(i);
            int gap=int.MaxValue;
            while(selected.Count<target)
            {
                var distance=Distances(adj,selected);
                int pick=-1,firstScore=-1,secondScore=-1,thirdScore=-1,fourthScore=-1;
                foreach(int i in area)
                {
                    if(blocked[i])continue;
                    int fresh=0,conflict=0,routeLen=0;
                    foreach(int j in adj[i])if(!blocked[j]&&g.Nodes[j].Type==RoomV12NodeType.Area)conflict++;
                    foreach(int id in g.Nodes[i].RouteIds)
                    {
                        if(!used.Contains(id))fresh++;
                        routeLen=Math.Max(routeLen,g.Routes[id].NodeIds.Count);
                    }
                    int hub=g.Nodes[i].IsHub?g.Nodes[i].RouteIds.Count:0;
                    int spacing=selected.Count==0?0:distance[i];
                    // Candidate zero starts with least conflict in separated
                    // layouts; P3 therefore chooses an endpoint, not the middle.
                    // Alternative variants trade route diversity vs. spacing.
                    bool primary=selected.Count==0&&(layout==RoomV13CombatLayout.Concentrated||layout==RoomV13CombatLayout.Mixed);
                    int a=primary&&v!=3?hub:selected.Count==0||v==2?-conflict:v==1?spacing:fresh;
                    int b=primary&&v!=3?g.Nodes[i].Degree:selected.Count==0?routeLen:v==1?fresh:spacing;
                    int c=-conflict,dd=layout==RoomV13CombatLayout.Separated?-hub:hub;
                    if(pick<0||a>firstScore||a==firstScore&&(b>secondScore||b==secondScore&&
                        (c>thirdScore||c==thirdScore&&(dd>fourthScore||dd==fourthScore&&
                         Rank(g.Seed,i,111+v)<Rank(g.Seed,pick,111+v)))))
                    {pick=i;firstScore=a;secondScore=b;thirdScore=c;fourthScore=dd;}
                }
                if(pick<0)break;
                if(selected.Count>0)gap=Math.Min(gap,distance[pick]);
                add(pick);
            }
            int primaryScore=selected.Count>0&&g.Nodes[selected[0]].IsHub?g.Nodes[selected[0]].RouteIds.Count:0;
            if(layout==RoomV13CombatLayout.Separated)primaryScore=0;
            if(selected.Count>best.Count||selected.Count==best.Count&&
                (primaryScore>bestPrimary||primaryScore==bestPrimary&&
                 (used.Count>bestRoutes||used.Count==bestRoutes&&gap>bestGap)))
            {best=selected;bestPrimary=primaryScore;bestRoutes=used.Count;bestGap=gap;}
        }
        return best;
    }

    static int CenterTarget(int n,int forced,RoomV13RoomBudgetPolicy p,RoomV13CombatLayout layout)
    {
        switch(layout)
        {
            case RoomV13CombatLayout.Diffuse:return 0;
            case RoomV13CombatLayout.Concentrated:return n>0?1:0;
            case RoomV13CombatLayout.Separated:return Math.Max(2,(int)Math.Round(n*.3,MidpointRounding.AwayFromZero));
            case RoomV13CombatLayout.Mixed:return Math.Max(2,(int)Math.Round(n*.2,MidpointRounding.AwayFromZero));
            case RoomV13CombatLayout.Specialized:return forced+n/8;
            default:return (int)Math.Round(n*p.CenterDensity,MidpointRounding.AwayFromZero);
        }
    }

    static int RestTarget(int n,int selected,RoomV13CombatLayout layout)
    {
        if(selected==0)return 0;
        double ratio=layout==RoomV13CombatLayout.Concentrated ? .6:
            layout==RoomV13CombatLayout.Separated ? .3:
            layout==RoomV13CombatLayout.Mixed ? .4:
            layout==RoomV13CombatLayout.Specialized ? .5:0;
        return Math.Min(n-selected,Math.Max(selected,(int)Math.Ceiling(n*ratio)));
    }

    static bool Center(RoomV13GameplayRole r)=>r==RoomV13GameplayRole.Combat||r==RoomV13GameplayRole.Special;

    // O(V log V+E) per candidate. No all-pairs distance matrix or unbounded search.
    // First pass prefers hubs and forbids adjacent centers; if allowed, second
    // pass admits adjacent centers only when the requested count needs them.
    static RoomV13GameplayRole[] SelectRoles(RoomV12Graph g,List<int> area,List<int>[] adj,bool[] special,
        RoomV13RoomBudgetPolicy p,int k,int hv,int rv,bool dropRest,RoomV13PlanAttempt t,
        RoomV13CombatLayout layout,RoomV13BudgetException ex,double totalC,double totalM)
    {
        var roles=new RoomV13GameplayRole[g.Nodes.Count];
        var near=new bool[roles.Length];
        int selected=0;
        foreach(int i in area)
        {
            roles[i]=special[i]?RoomV13GameplayRole.Special:RoomV13GameplayRole.Normal;
            if(special[i]){selected++;if(t.PrimaryCenterId<0)t.PrimaryCenterId=i;foreach(int j in adj[i])near[j]=true;}
        }
        var order=new List<int>(area);
        order.Sort((a,b)=>{
            int da=g.Nodes[a].Degree,db=g.Nodes[b].Degree;
            // Alternate candidates vary priority inside the same hub class,
            // not the graph or the prescribed number of centers.
            bool separated=layout==RoomV13CombatLayout.Separated;
            int cmp=separated?(da>=p.Distribution.HubDegreeThreshold).CompareTo(db>=p.Distribution.HubDegreeThreshold):
                (db>=p.Distribution.HubDegreeThreshold).CompareTo(da>=p.Distribution.HubDegreeThreshold);
            if(cmp==0&&g.Version==RoomV12Graph.RouteSchemaVersion)
            {
                int ra=g.Nodes[a].RouteIds.Count,rb=g.Nodes[b].RouteIds.Count;
                cmp=separated?ra.CompareTo(rb):rb.CompareTo(ra);
                if(cmp==0&&separated)
                {
                    int la=0,lb=0;
                    foreach(int id in g.Nodes[a].RouteIds)la=Math.Max(la,g.Routes[id].NodeIds.Count);
                    foreach(int id in g.Nodes[b].RouteIds)lb=Math.Max(lb,g.Routes[id].NodeIds.Count);
                    cmp=lb.CompareTo(la);
                }
            }
            if(cmp==0&&hv==0&&!separated)cmp=db.CompareTo(da);
            if(cmp==0)cmp=Rank(g.Seed,a,hv).CompareTo(Rank(g.Seed,b,hv));
            return cmp!=0?cmp:a.CompareTo(b);
        });
        bool separate=p.RequireSeparatedCenters||layout!=RoomV13CombatLayout.Legacy;
        // In separated layouts, prefer one center on each independent route
        // before filling additional nonadjacent positions on long routes.
        if(g.Version==RoomV12Graph.RouteSchemaVersion&&layout==RoomV13CombatLayout.Separated)
        {
            var usedRoutes=new HashSet<int>();
            foreach(int i in area)if(Center(roles[i]))foreach(int id in g.Nodes[i].RouteIds)usedRoutes.Add(id);
            foreach(int i in order)
            {
                if(selected>=k)break;
                if(Center(roles[i])||near[i])continue;
                bool fresh=false;foreach(int id in g.Nodes[i].RouteIds)if(!usedRoutes.Contains(id)){fresh=true;break;}
                if(!fresh)continue;
                roles[i]=RoomV13GameplayRole.Combat;selected++;
                if(t.PrimaryCenterId<0)t.PrimaryCenterId=i;
                foreach(int id in g.Nodes[i].RouteIds)usedRoutes.Add(id);
                foreach(int j in adj[i])near[j]=true;
            }
        }
        for(int pass=0;pass<(separate?1:2)&&selected<k;pass++)
            foreach(int i in order)
            {
                if(selected>=k)break;
                if(Center(roles[i])||(pass==0&&near[i]))continue;
                roles[i]=RoomV13GameplayRole.Combat;selected++;
                if(t.PrimaryCenterId<0)t.PrimaryCenterId=i;
                foreach(int j in adj[i])near[j]=true;
            }
        t.ActualCenters=selected;
        foreach(var e in g.Edges)if(Center(roles[e.A])&&Center(roles[e.B]))t.AdjacentCenters++;
        // Missing optional centers are omitted, not merged or treated as failure.
        // Forced centers were already assigned; only hard separation can fail here.
        if(separate&&t.AdjacentCenters>0)
        {t.FinalFailure=RoomV13FailureStage.CombatRole;return roles;}

        t.TargetRest=p.PreferRest?RestTarget(area.Count,selected,layout):0;
        if(p.PreferRest&&!dropRest)
        {
            // Optional rest conversion must not destroy actual budget capacity.
            // The legacy entry point keeps its original candidate behavior.
            bool guard=layout!=RoomV13CombatLayout.Legacy&&!p.RequireRest;
            double avgC=totalC/area.Count/p.Distribution.CombatReference;
            double avgM=totalM/area.Count/p.Distribution.MovementReference;
            double targetC=totalC/p.Distribution.CombatReference,targetM=totalM/p.Distribution.MovementReference;
            double cap=0,used=0;
            var rejected=new bool[roles.Length];
            if(guard)foreach(int i in area)
            {
                cap+=RoleCombatCapacity(roles[i],p,ex,avgC,avgM);
                used+=RoleMovement(roles[i],p,avgM);
            }
            Func<int,bool> addRest=i=>{
                if(roles[i]!=RoomV13GameplayRole.Normal||rejected[i])return false;
                if(guard)
                {
                    double restM=RoleMovement(RoomV13GameplayRole.Rest,p,avgM);
                    double nextC=cap-RoleCombatCapacity(RoomV13GameplayRole.Normal,p,ex,avgC,avgM)+
                        RoleCombatCapacity(RoomV13GameplayRole.Rest,p,ex,avgC,avgM);
                    double nextM=used-RoleMovement(RoomV13GameplayRole.Normal,p,avgM)+restM;
                    double restCapM=Math.Min(1,Math.Min(p.Distribution.CombinedDifficultyLimit,
                        p.Distribution.RestMovementLimit/p.Distribution.MovementReference));
                    if(Exceeds(restM,restCapM)||Exceeds(Math.Min(targetC,cap),nextC)||
                        Exceeds(nextM,Math.Max(targetM,used)))
                    {rejected[i]=true;t.RestCapacityPruned++;return false;}
                    cap=nextC;used=nextM;
                }
                roles[i]=RoomV13GameplayRole.Rest;t.RestCount++;return true;
            };
            // First cover directly adjacent centers, sharing a rest where possible.
            var coverage=new int[roles.Length];
            foreach(int i in area)if(roles[i]==RoomV13GameplayRole.Normal)
                foreach(int j in adj[i])if(Center(roles[j]))coverage[i]++;
            foreach(int i in order)
            {
                if(!Center(roles[i]))continue;
                bool covered=false;
                var options=new List<int>();
                foreach(int j in adj[i])
                {
                    if(roles[j]==RoomV13GameplayRole.Rest){covered=true;break;}
                    if(roles[j]==RoomV13GameplayRole.Normal&&!rejected[j])options.Add(j);
                }
                if(covered)continue;
                options.Sort((a,b)=>{
                    int cmp=coverage[b].CompareTo(coverage[a]);
                    if(cmp==0)cmp=Rank(g.Seed,a,rv).CompareTo(Rank(g.Seed,b,rv));
                    return cmp!=0?cmp:a.CompareTo(b);
                });
                foreach(int j in options)if(addRest(j))break;
            }
            // Expand from centers by shortest graph distance, using a single
            // multi-source BFS. Terminal nodes may be traversed, not assigned.
            if(layout!=RoomV13CombatLayout.Legacy&&t.RestCount<t.TargetRest&&selected>0)
            {
                var distance=new int[roles.Length];for(int i=0;i<distance.Length;i++)distance[i]=int.MaxValue;
                var queue=new Queue<int>();
                foreach(int i in area)if(Center(roles[i])){distance[i]=0;queue.Enqueue(i);}
                while(queue.Count>0)
                {
                    int i=queue.Dequeue();
                    foreach(int j in adj[i])if(distance[j]==int.MaxValue){distance[j]=distance[i]+1;queue.Enqueue(j);}
                }
                var restOrder=new List<int>(area);
                restOrder.Sort((a,b)=>{
                    int cmp=distance[a].CompareTo(distance[b]);
                    if(cmp==0)cmp=coverage[b].CompareTo(coverage[a]);
                    if(cmp==0)cmp=Rank(g.Seed,a,rv).CompareTo(Rank(g.Seed,b,rv));
                    return cmp!=0?cmp:a.CompareTo(b);
                });
                foreach(int i in restOrder)
                {if(t.RestCount>=t.TargetRest)break;if(distance[i]!=int.MaxValue)addRest(i);}
            }
        }
        foreach(int i in area)if(Center(roles[i]))
        {
            bool covered=false;foreach(int j in adj[i])if(roles[j]==RoomV13GameplayRole.Rest){covered=true;break;}
            if(!covered)t.CentersWithoutRest++;
        }
        if(p.RequireRest&&t.CentersWithoutRest>0)t.FinalFailure=RoomV13FailureStage.RestRole;
        return roles;
    }

    static double RoleMovement(RoomV13GameplayRole r,RoomV13RoomBudgetPolicy p,double avgM)
        =>avgM*(r==RoomV13GameplayRole.Rest?p.RestMovementFactor:r==RoomV13GameplayRole.Combat?p.CenterMovementFactor:
            r==RoomV13GameplayRole.Special?p.SpecialMovementFactor:p.NormalMovementFactor);

    static double RoleCombatCapacity(RoomV13GameplayRole r,RoomV13RoomBudgetPolicy p,RoomV13BudgetException ex,double avgC,double avgM)
    {
        double limit=r==RoomV13GameplayRole.Special?ex.CombinedDifficultyLimit:p.Distribution.CombinedDifficultyLimit;
        double c=Math.Min(1,Math.Max(0,limit-RoleMovement(r,p,avgM)));
        return r==RoomV13GameplayRole.Rest?Math.Min(c,Math.Min(avgC*p.RestCombatMaxFactor,
            p.Distribution.RestCombatLimit/p.Distribution.CombatReference)):c;
    }

    // No combat minimum reservation: all combat is allocated from the room pool.
    // Rest keeps its relative and absolute combat cap in both passes.
    public static double CombatMaxFactor(RoomV13GameplayRole role,RoomV13RoomBudgetPolicy policy)
    {
        switch(role)
        {
            case RoomV13GameplayRole.Normal:return policy.NormalCombatMaxFactor;
            case RoomV13GameplayRole.Combat:return policy.CenterCombatMaxFactor;
            case RoomV13GameplayRole.Rest:return policy.RestCombatMaxFactor;
            case RoomV13GameplayRole.Special:return policy.SpecialCombatMaxFactor;
            default:return 0;
        }
    }

    static RoomV13NodeBudget[] Allocate(RoomV13GameplayRole[] roles,RoomV12Graph g,
        RoomV13RoomBudgetPolicy policy,RoomV13BudgetException ex,int areaCount,
        double totalC,double totalM,RoomV13PlanAttempt t)
    {
        var p=policy.Distribution;int n=roles.Length,maxDegree=1;
        foreach(var node in g.Nodes)if(node.Type==RoomV12NodeType.Area)maxDegree=Math.Max(maxDegree,node.Degree);
        double avgC=totalC/areaCount/p.CombatReference;
        double avgM=totalM/areaCount/p.MovementReference;
        double x=totalC/p.CombatReference,y=totalM/p.MovementReference;
        var hard=new double[n];var preferred=new double[n];
        var movement=new double[n];var cw=new double[n];
        bool minimumMovementInvalid=false;
        double moveCapacity=0;
        for(int i=0;i<n;i++)
        {
            var role=roles[i];if(role==RoomV13GameplayRole.Terminal)continue;
            double limit=role==RoomV13GameplayRole.Special?ex.CombinedDifficultyLimit:p.CombinedDifficultyLimit;
            double capM=Math.Min(1,limit),factor=policy.NormalMovementFactor;
            double soft=avgC*CombatMaxFactor(role,policy);
            int roleScore=0;
            if(role==RoomV13GameplayRole.Rest)
            {
                factor=policy.RestMovementFactor;roleScore=-1;
                soft=Math.Min(soft,p.RestCombatLimit/p.CombatReference);
                capM=Math.Min(capM,p.RestMovementLimit/p.MovementReference);
            }
            else if(Center(role))
            {
                bool special=role==RoomV13GameplayRole.Special;
                factor=special?policy.SpecialMovementFactor:policy.CenterMovementFactor;
                roleScore=special?2:1;
                capM=Math.Min(capM,(special?ex.HubMovementLimit:p.HubMovementLimit)/p.MovementReference);
            }
            movement[i]=avgM*factor;
            moveCapacity+=capM;
            if(!Nonnegative(movement[i])||!Nonnegative(soft))
            {t.FinalFailure=RoomV13FailureStage.Validation;return null;}
            if(Exceeds(movement[i],capM))minimumMovementInvalid=true;
            double capC=Math.Min(1,Math.Max(0,limit-movement[i]));
            // Rest maximum is a genuine difficulty constraint, not a
            // preferred cap that can be exceeded by leftover allocation.
            hard[i]=role==RoomV13GameplayRole.Rest?Math.Min(capC,soft):capC;
            preferred[i]=Math.Min(hard[i],soft);
            cw[i]=Math.Pow(policy.CenterWeight,roleScore)*
                (1+policy.StructuralWeight*Math.Pow((double)Math.Max(1,g.Nodes[i].Degree)/maxDegree,p.CombatConcentration));
            if(!Positive(cw[i])){t.FinalFailure=RoomV13FailureStage.Validation;return null;}
        }
        double required=Sum(movement),hardCap=Sum(hard),softCap=Sum(preferred);
        t.RequiredMovementBudget=required*p.MovementReference;
        t.MovementCapacity=moveCapacity*p.MovementReference;
        t.CombatCapacity=hardCap*p.CombatReference;
        if(!Finite(required)||!Finite(hardCap)||!Finite(softCap))
        {t.FinalFailure=RoomV13FailureStage.Validation;return null;}
        if(minimumMovementInvalid||Exceeds(required,y))
        {t.FinalFailure=RoomV13FailureStage.MovementCapacity;return null;}
        if(Exceeds(x,hardCap))
        {t.FinalFailure=RoomV13FailureStage.CombatCapacity;return null;}
        double first=Math.Min(x,softCap);
        var c=new double[n];
        if(first>0&&!Fill(first,cw,preferred,t,out c))
        {t.FinalFailure=RoomV13FailureStage.CombatDistribution;return null;}
        double overflow=Math.Max(0,x-first);
        if(overflow>0)
        {
            var extraCap=new double[n];
            for(int i=0;i<n;i++)extraCap[i]=Math.Max(0,hard[i]-c[i]);
            // At most one extra pass, with the original weights. Rest nodes
            // already at their cap have no remaining capacity.
            if(!Fill(overflow,cw,extraCap,t,out var extra))
            {t.FinalFailure=RoomV13FailureStage.CombatDistribution;return null;}
            for(int i=0;i<n;i++)c[i]+=extra[i];
        }
        var budgets=new RoomV13NodeBudget[n];double sc=0,sm=0;
        for(int i=0;i<n;i++)
        {
            var role=roles[i];
            if(!Nonnegative(c[i])||Exceeds(c[i],hard[i]))
            {t.FinalFailure=RoomV13FailureStage.Validation;return null;}
            double cb=c[i]*p.CombatReference,mb=movement[i]*p.MovementReference;
            if(!Nonnegative(cb)||!Nonnegative(mb))
            {t.FinalFailure=RoomV13FailureStage.Validation;return null;}
            if(role!=RoomV13GameplayRole.Terminal)
            {
                double limit=role==RoomV13GameplayRole.Special?ex.CombinedDifficultyLimit:p.CombinedDifficultyLimit;
                if(Exceeds(c[i],1)||Exceeds(c[i]+movement[i],limit))
                {t.FinalFailure=RoomV13FailureStage.Validation;return null;}
                double soft=avgC*CombatMaxFactor(role,policy);
                if(role==RoomV13GameplayRole.Rest)soft=Math.Min(soft,p.RestCombatLimit/p.CombatReference);
                if(Exceeds(c[i],soft))
                {
                    if(role==RoomV13GameplayRole.Rest)
                    {t.FinalFailure=RoomV13FailureStage.Validation;return null;}
                    double excess=(c[i]-soft)*p.CombatReference;
                    t.PreferredCapExceededNodes++;
                    t.MaxPreferredCapExcess=Math.Max(t.MaxPreferredCapExcess,excess);
                }
            }
            budgets[i]=new RoomV13NodeBudget{NodeId=i,CombatBudget=cb,MovementBudget=mb};sc+=cb;sm+=mb;
        }
        if(!Close(sc,totalC)||!Close(sm,t.RequiredMovementBudget)||Exceeds(sm,totalM))
        {t.FinalFailure=RoomV13FailureStage.Validation;return null;}
        t.PrimaryCombatBudget=first*p.CombatReference;
        t.RedistributedCombatBudget=overflow*p.CombatReference;
        t.AllocatedMovementBudget=sm;t.UnusedMovementBudget=Math.Max(0,totalM-sm);
        return budgets;
    }

    static bool Fill(double total,double[] w,double[] cap,RoomV13PlanAttempt t,out double[] values)
    {
        t.DistributionPasses++;
        return RoomV13BudgetAllocator.Distribute(total,w,cap,out values,out _)==
            RoomV13BudgetAllocator.DistributionStatus.Success;
    }
}

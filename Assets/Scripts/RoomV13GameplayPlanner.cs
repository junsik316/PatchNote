using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;

// V13.5: room policy -> roles -> bounded numerical allocation.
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

public enum RoomV13GameplayRole { Terminal, Normal, Combat, Rest, Special }
public enum RoomV13PlanStatus { Success, GlobalBudgetInfeasible, SearchLimitExceeded, CandidateExhausted, NumericalFailure }
public enum RoomV13FailureStage
{
    None, CombatRole, RestRole, DuplicateCandidate, CombatCapacity, MovementCapacity,
    JointCapacity, CombatDistribution, MovementDistribution, Validation
}

public sealed class RoomV13PlanAttempt
{
    public int Attempt, RecoveryLevel, RequestedCenters, ActualCenters, RestCount, DistributionPasses;
    public int AdjacentCenters, CentersWithoutRest;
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
    public bool IsStart;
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
    static uint Rank(int seed,int id,int variant)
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
        if(policies==null)throw new ArgumentNullException(nameof(policies));
        return Plan(graph,policies.Select(type,isStart),exceptionNodes,exceptionPolicy,isStart);
    }

    public static RoomV13GameplayPlan Plan(RoomV12Graph graph,RoomV13RoomBudgetPolicy policy,
        ISet<int> exceptionNodes=null,RoomV13BudgetException exceptionPolicy=null,bool isStart=false)
    {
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
        var result=new RoomV13GameplayPlan{AreaCount=area.Count,IsStart=isStart};
        result.TotalCombat=Total(policy.CombatPerArea,area.Count,policy.ReferenceAreaCount,policy.CombatExponent);
        result.TotalMovement=Total(policy.MovementPerArea,area.Count,policy.ReferenceAreaCount,policy.MovementExponent);
        if(!Nonnegative(result.TotalCombat)||!Nonnegative(result.TotalMovement))
            throw new ArgumentException("Computed room budget is not finite.");
        // Explicit exceptional centers take precedence over target density.
        int target=result.TotalCombat==0?0:(int)Math.Round(area.Count*policy.CenterDensity,MidpointRounding.AwayFromZero);
        target=Math.Max(forced,target);
        result.TargetCenters=target;
        int min=(int)Math.Max(forced,(long)target-policy.CenterCountTolerance);
        int max=(int)Math.Min(area.Count,(long)target+policy.CenterCountTolerance);
        if(result.TotalCombat==0)max=target;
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
            var roles=SelectRoles(graph,area,adjacent,special,policy,k,hubVariant,restVariant,dropOptionalRest,trace);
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

    static bool Center(RoomV13GameplayRole r)=>r==RoomV13GameplayRole.Combat||r==RoomV13GameplayRole.Special;

    // O(V log V+E) per candidate. No all-pairs distance matrix or unbounded search.
    // First pass prefers hubs and forbids adjacent centers; if allowed, second
    // pass admits adjacent centers only when the requested count needs them.
    static RoomV13GameplayRole[] SelectRoles(RoomV12Graph g,List<int> area,List<int>[] adj,bool[] special,
        RoomV13RoomBudgetPolicy p,int k,int hv,int rv,bool dropRest,RoomV13PlanAttempt t)
    {
        var roles=new RoomV13GameplayRole[g.Nodes.Count];
        var near=new bool[roles.Length];
        int selected=0;
        foreach(int i in area)
        {
            roles[i]=special[i]?RoomV13GameplayRole.Special:RoomV13GameplayRole.Normal;
            if(special[i]){selected++;foreach(int j in adj[i])near[j]=true;}
        }
        var order=new List<int>(area);
        order.Sort((a,b)=>{
            int da=g.Nodes[a].Degree,db=g.Nodes[b].Degree;
            // Alternate candidates vary priority inside the same hub class,
            // not the graph or the prescribed number of centers.
            int cmp=(db>=p.Distribution.HubDegreeThreshold).CompareTo(da>=p.Distribution.HubDegreeThreshold);
            if(cmp==0&&hv==0)cmp=db.CompareTo(da);
            if(cmp==0)cmp=Rank(g.Seed,a,hv).CompareTo(Rank(g.Seed,b,hv));
            return cmp!=0?cmp:a.CompareTo(b);
        });
        for(int pass=0;pass<(p.RequireSeparatedCenters?1:2)&&selected<k;pass++)
            foreach(int i in order)
            {
                if(selected>=k)break;
                if(Center(roles[i])||(pass==0&&near[i]))continue;
                roles[i]=RoomV13GameplayRole.Combat;selected++;
                foreach(int j in adj[i])near[j]=true;
            }
        t.ActualCenters=selected;
        foreach(var e in g.Edges)if(Center(roles[e.A])&&Center(roles[e.B]))t.AdjacentCenters++;
        if(selected!=k||(p.RequireSeparatedCenters&&t.AdjacentCenters>0))
        {t.FinalFailure=RoomV13FailureStage.CombatRole;return roles;}

        if(p.PreferRest&&!dropRest)
        {
            // One adjacent rest per uncovered center; share a rest when possible.
            // Coverage priority is computed once, then scanned over adjacency.
            var coverage=new int[roles.Length];
            foreach(int i in area)if(roles[i]==RoomV13GameplayRole.Normal)
                foreach(int j in adj[i])if(Center(roles[j]))coverage[i]++;
            foreach(int i in order)
            {
                if(!Center(roles[i]))continue;
                int best=-1;bool covered=false;
                foreach(int j in adj[i])
                {
                    if(roles[j]==RoomV13GameplayRole.Rest){covered=true;break;}
                    if(roles[j]!=RoomV13GameplayRole.Normal)continue;
                    if(best<0||coverage[j]>coverage[best]||
                        (coverage[j]==coverage[best]&&(Rank(g.Seed,j,rv)<Rank(g.Seed,best,rv)||
                        (Rank(g.Seed,j,rv)==Rank(g.Seed,best,rv)&&j<best))))best=j;
                }
                if(!covered&&best>=0){roles[best]=RoomV13GameplayRole.Rest;t.RestCount++;}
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

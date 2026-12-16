using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEngine;

public static class RoomV13GameplayPlanChecks
{
    // Diagnostic fixtures only. Not production defaults.
    static RoomV13RoomBudgetPolicy Policy(double c,double m,double density)=>new RoomV13RoomBudgetPolicy{
        Distribution=new RoomV13BudgetProfile{
            CombatConcentration=2,MovementSuppression=2,HubDegreeThreshold=3,
            CombatReference=100,MovementReference=100,HubMovementLimit=5,
            RestCombatLimit=5,RestMovementLimit=5,CombinedDifficultyLimit=1},
        CombatPerArea=c,MovementPerArea=m,CombatExponent=1,MovementExponent=1,ReferenceAreaCount=10,
        CenterDensity=density,CenterWeight=4,StructuralWeight=1,
        NormalCombatMaxFactor=1.5,CenterCombatMaxFactor=4,RestCombatMaxFactor=.3,SpecialCombatMaxFactor=8,
        NormalMovementFactor=1,CenterMovementFactor=.2,RestMovementFactor=.1,SpecialMovementFactor=.5,
        CenterCountTolerance=1,MaxAttempts=8,PreferRest=true,RequireRest=false,RequireSeparatedCenters=true};

    [MenuItem("PatchNote/Diagnostics/Run v13 gameplay plan batch")]
    public static void Run()
    {
        Boundaries();
        var csv=new StringBuilder("fixture,topology,doors,areas,seed,combat,movement,status,successLevel,failureLevel,attempts,distributionPasses,lastFailure,hitLimit,globalCombatCapacity,globalMovementCapacity,globalJointMovementCapacity,ms,requiredMovement,allocatedMovement,unusedMovement,movementUtilization,primaryCombat,redistributedCombat,combatOverflowRatio,preferredCapExceededNodes,maxPreferredCapExcess,restCombatOverflow,skippedRecoverySlots,isStart,finalCombat,removedCombat\n");
        var trace=new StringBuilder("fixture,topology,doors,areas,seed,attempt,level,requestedCenters,actualCenters,restCount,adjacentCenters,centersWithoutRest,initialFailure,finalFailure,jointRetried,success,combatCapacity,movementCapacity,jointMovementCapacity,distributionPasses,ms,requiredMovement,allocatedMovement,unusedMovement,primaryCombat,redistributedCombat,preferredCapExceededNodes,maxPreferredCapExcess,restCombatOverflow\n");
        var nodes=new StringBuilder("fixture,topology,doors,areas,seed,nodeId,nodeType,degree,role,combat,movement,adjacentNodeIds\n");
        int overflowCases=0,discardCases=0,skipped=0,startCases=0;double discarded=0,redistributed=0,removed=0;
        var counts=new Dictionary<RoomV13PlanStatus,int>();
        var failureCounts=new Dictionary<RoomV13FailureStage,int>();
        var hist=new int[9];var timings=new List<double>();int total=0,slow=0;
        var fixtures=new[]{Policy(10,8,.2),Policy(10,8,.2),Policy(16,10,.25),Policy(24,12,.3),Policy(2,6,0)};
        string[] names={"StartFixture","CommonFixture","HardFixture","EliteFixture","RewardFixture"};
        foreach(RoomTopologyType topology in Enum.GetValues(typeof(RoomTopologyType)))
        for(int doors=0;doors<=6;doors++)
        {
            if(!RoomV12GraphGenerator.Supports(topology,doors))continue;
            foreach(int extra in new[]{0,2,5,12})
            for(int seed=0;seed<16;seed++)
            {
                int area=RoomV12GraphGenerator.MinimumAreas(topology,doors)+extra;
                var g=RoomV12GraphGenerator.Generate(topology,doors,area,seed);
                string before=JsonUtility.ToJson(g);
                for(int f=0;f<fixtures.Length;f++)
                {
                    var p=fixtures[f];
                    // Elite fixture explicitly designates one special Area; production
                    // selection remains caller-owned.
                    var special=f==3?Special(g):null;
                    var ex=special==null?null:new RoomV13BudgetException{CombinedDifficultyLimit=1.5,HubMovementLimit=50};
                    var r=RoomV13GameplayPlanner.Plan(g,p,special,ex,isStart:f==0);
                    Check(g,p,r,ex);
                    Require(r.Attempts<=p.MaxAttempts&&r.Trace.Count==r.Attempts,"Attempt bound");
                    Require(r.DistributionPasses<=2*r.Attempts,"Distribution bound");
                    if(r.Status==RoomV13PlanStatus.Success)
                    {
                        var repeat=RoomV13GameplayPlanner.Plan(g,p,special,ex,isStart:f==0);
                        Require(repeat.Status==r.Status&&repeat.Attempts==r.Attempts&&repeat.SuccessLevel==r.SuccessLevel,"Determinism");
                        for(int i=0;i<r.Budgets.Length;i++)
                            Require(r.Roles[i]==repeat.Roles[i]&&r.Budgets[i].CombatBudget==repeat.Budgets[i].CombatBudget&&r.Budgets[i].MovementBudget==repeat.Budgets[i].MovementBudget,"Allocation determinism");
                    }
                    Require(before==JsonUtility.ToJson(g),"Graph mutation");
                    string prefix=names[f]+","+topology+","+doors+","+area+","+seed+",";
                    csv.Append(prefix).Append(F(r.TotalCombat)).Append(',').Append(F(r.TotalMovement)).Append(',')
                        .Append(r.Status).Append(',').Append(r.SuccessLevel).Append(',').Append(r.FailureLevel).Append(',').Append(r.Attempts).Append(',')
                        .Append(r.DistributionPasses).Append(',').Append(r.LastFailure).Append(',').Append(r.HitAttemptLimit)
                        .Append(',').Append(F(r.GlobalCombatCapacity)).Append(',').Append(F(r.GlobalMovementCapacity)).Append(',')
                        .Append(F(r.GlobalJointMovementCapacity)).Append(',').Append(F(r.ElapsedMs)).Append(',')
                        .Append(F(r.RequiredMovementBudget)).Append(',').Append(F(r.AllocatedMovementBudget)).Append(',')
                        .Append(F(r.UnusedMovementBudget)).Append(',').Append(F(r.MovementUtilization)).Append(',')
                        .Append(F(r.PrimaryCombatBudget)).Append(',').Append(F(r.RedistributedCombatBudget)).Append(',')
                        .Append(F(r.CombatOverflowRatio)).Append(',').Append(r.PreferredCapExceededNodes).Append(',')
                        .Append(F(r.MaxPreferredCapExcess)).Append(',').Append(F(r.RestCombatOverflow)).Append(',')
                        .Append(r.SkippedRecoverySlots).Append(',').Append(r.IsStart).Append(',')
                        .Append(F(r.FinalCombatBudget)).Append(',').Append(F(r.RemovedCombatBudget)).AppendLine();
                    if(r.Status==RoomV13PlanStatus.Success)
                    {
                        if(r.RedistributedCombatBudget>0)overflowCases++;
                        if(r.UnusedMovementBudget>0)discardCases++;
                        discarded+=r.UnusedMovementBudget;redistributed+=r.RedistributedCombatBudget;
                        if(r.IsStart){startCases++;removed+=r.RemovedCombatBudget;}
                        var adjacency=new List<int>[g.Nodes.Count];
                        for(int i=0;i<adjacency.Length;i++)adjacency[i]=new List<int>();
                        foreach(var edge in g.Edges){adjacency[edge.A].Add(edge.B);adjacency[edge.B].Add(edge.A);}
                        foreach(var node in g.Nodes)
                        {
                            var budget=r.Budgets[node.Id];
                            nodes.Append(prefix).Append(node.Id).Append(',').Append(node.Type).Append(',').Append(node.Degree)
                                .Append(',').Append(r.Roles[node.Id]).Append(',').Append(F(budget.CombatBudget)).Append(',')
                                .Append(F(budget.MovementBudget)).Append(',').Append(string.Join(";",adjacency[node.Id])).AppendLine();
                        }
                    }
                    skipped+=r.SkippedRecoverySlots;
                    foreach(var a in r.Trace)
                    {
                        trace.Append(prefix).Append(a.Attempt).Append(',').Append(a.RecoveryLevel).Append(',')
                            .Append(a.RequestedCenters).Append(',').Append(a.ActualCenters).Append(',').Append(a.RestCount).Append(',')
                            .Append(a.AdjacentCenters).Append(',').Append(a.CentersWithoutRest).Append(',')
                            .Append(a.InitialFailure).Append(',').Append(a.FinalFailure).Append(',').Append(a.JointRetried).Append(',')
                            .Append(a.Success).Append(',').Append(F(a.CombatCapacity)).Append(',').Append(F(a.MovementCapacity)).Append(',')
                            .Append(F(a.JointMovementCapacity)).Append(',').Append(a.DistributionPasses).Append(',').Append(F(a.ElapsedMs)).Append(',')
                            .Append(F(a.RequiredMovementBudget)).Append(',').Append(F(a.AllocatedMovementBudget)).Append(',')
                            .Append(F(a.UnusedMovementBudget)).Append(',').Append(F(a.PrimaryCombatBudget)).Append(',')
                            .Append(F(a.RedistributedCombatBudget)).Append(',').Append(a.PreferredCapExceededNodes).Append(',')
                            .Append(F(a.MaxPreferredCapExcess)).Append(',').Append(F(a.RestCombatOverflow)).AppendLine();
                        if(a.InitialFailure!=RoomV13FailureStage.None)
                            failureCounts[a.InitialFailure]=failureCounts.TryGetValue(a.InitialFailure,out int old)?old+1:1;
                    }
                    counts[r.Status]=counts.TryGetValue(r.Status,out int prior)?prior+1:1;
                    hist[r.Attempts]++;timings.Add(r.ElapsedMs);total++;
                    if(r.Attempts>3)slow++;
                }
            }
        }
        timings.Sort();double sum=0;foreach(double ms in timings)sum+=ms;
        string dir=Path.Combine("Library","PatchNote");Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir,"v13-gameplay-plan-cases.csv"),csv.ToString());
        File.WriteAllText(Path.Combine(dir,"v13-gameplay-plan-attempts.csv"),trace.ToString());
        File.WriteAllText(Path.Combine(dir,"v13-gameplay-plan-nodes.csv"),nodes.ToString());
        var report=new StringBuilder("[V13GameplayPlan V13.5] cases="+total+" avgMs="+F(sum/total)+
            " p95Ms="+F(timings[(int)Math.Ceiling(.95*total)-1])+" maxMs="+F(timings[total-1])+
            " attempts>3="+slow+" (diagnostic threshold only)");
        foreach(var pair in counts)report.Append("\n").Append(pair.Key).Append('=').Append(pair.Value);
        report.Append("\nAttempt histogram: ");for(int i=0;i<hist.Length;i++)report.Append(i).Append(':').Append(hist[i]).Append(' ');
        foreach(var pair in failureCounts)report.Append("\nInitial failure ").Append(pair.Key).Append('=').Append(pair.Value);
        report.Append("\nOverflow cases=").Append(overflowCases).Append(" redistributed=").Append(F(redistributed))
            .Append(" movementDiscardCases=").Append(discardCases).Append(" discarded=").Append(F(discarded))
            .Append(" skippedRecoverySlots=").Append(skipped)
            .Append(" startCases=").Append(startCases).Append(" removedCombat=").Append(F(removed));
        report.Append("\nCSV: ").Append(Path.GetFullPath(dir));
        Debug.Log(report.ToString());
    }

    static void Boundaries()
    {
        var line=RoomV12GraphGenerator.Generate(RoomTopologyType.Separate,2,5,123);
        var p=Policy(12,8,.2);
        var r=RoomV13GameplayPlanner.Plan(line,p);Check(line,p,r);
        Require(r.Status==RoomV13PlanStatus.Success&&r.TargetCenters==1,"Linear graph must support a center");
        int centers=0;foreach(var role in r.Roles)if(role==RoomV13GameplayRole.Combat)centers++;
        Require(centers==1,"Center count");

        // Previous two-node Hard case: keep the rest and discard unused movement.
        var two=RoomV12GraphGenerator.Generate(RoomTopologyType.Separate,2,2,123);
        p=Policy(16,10,.5);p.RequireRest=true;
        r=RoomV13GameplayPlanner.Plan(two,p);Check(two,p,r);
        Require(r.Status==RoomV13PlanStatus.Success&&r.Attempts==1,"Keep rest on two-area room");
        Require(r.Trace[0].RestCount==1&&Math.Abs(r.AllocatedMovementBudget-3)<1e-8&&
            Math.Abs(r.UnusedMovementBudget-17)<1e-8,"Movement minimum and discard");

        // Rest cap remains hard even on overflow; the center takes the remainder.
        p=Policy(25,0,.5);p.RequireRest=true;p.CenterCombatMaxFactor=1;p.StructuralWeight=0;
        r=RoomV13GameplayPlanner.Plan(two,p);Check(two,p,r);
        Require(r.Status==RoomV13PlanStatus.Success&&r.Attempts==1&&r.SuccessLevel==1,"Overflow success");
        Require(Math.Abs(r.PrimaryCombatBudget-30)<1e-8&&Math.Abs(r.RedistributedCombatBudget-20)<1e-8&&
            r.PreferredCapExceededNodes==1&&r.RestCombatOverflow==0,"Rest cap during overflow");
        foreach(var node in two.Nodes)
            if(r.Roles[node.Id]==RoomV13GameplayRole.Rest)Require(Math.Abs(r.Budgets[node.Id].CombatBudget-5)<1e-8,"Rest at hard cap");

        // Non-rest nodes share overflow using the original weights when no hard cap binds.
        p=Policy(25,0,.5);p.PreferRest=false;p.CenterCombatMaxFactor=.2;p.NormalCombatMaxFactor=.2;p.StructuralWeight=0;
        r=RoomV13GameplayPlanner.Plan(two,p);Check(two,p,r);
        Require(r.Status==RoomV13PlanStatus.Success&&r.SuccessLevel==1,"Weighted overflow");
        double center=0,normal=0;
        for(int i=0;i<r.Roles.Length;i++)
        {if(r.Roles[i]==RoomV13GameplayRole.Combat)center=r.Budgets[i].CombatBudget;
         if(r.Roles[i]==RoomV13GameplayRole.Normal)normal=r.Budgets[i].CombatBudget;}
        Require(Math.Abs((center-5)/(normal-5)-4)<1e-7,"Same weight ratio");

        // When all hard caps cannot hold the total, never silently discard combat.
        p=Policy(60,0,.5);p.RequireRest=true;p.MaxAttempts=1;
        r=RoomV13GameplayPlanner.Plan(two,p);
        Require(r.Status==RoomV13PlanStatus.SearchLimitExceeded&&r.LastFailure==RoomV13FailureStage.CombatCapacity&&
            r.Budgets.Length==0,"Hard rest capacity failure");

        // Start uses the exact same distribution and only clears combat afterward.
        p=Policy(16,10,.5);p.RequireRest=true;
        var ordinary=RoomV13GameplayPlanner.Plan(two,p);
        var policies=new RoomV13RoomBudgetPolicies{Start=p,Common=p};
        var start=RoomV13GameplayPlanner.Plan(two,policies,MapTree.NodeType.common,true);
        Check(two,p,ordinary);Check(two,p,start);
        Require(ordinary.Status==RoomV13PlanStatus.Success&&start.Status==RoomV13PlanStatus.Success&&
            start.IsStart&&start.RemovedCombatBudget>0&&start.FinalCombatBudget==0&&
            Math.Abs(start.RemovedCombatBudget-ordinary.TotalCombat)<1e-8&&
            ordinary.Attempts==start.Attempts&&ordinary.DistributionPasses==start.DistributionPasses,"Start postprocess");
        for(int i=0;i<ordinary.Budgets.Length;i++)
            Require(start.Roles[i]==ordinary.Roles[i]&&start.Budgets[i].CombatBudget==0&&
                start.Budgets[i].MovementBudget==ordinary.Budgets[i].MovementBudget,"Start preserves movement and roles");

        p=Policy(1000,1000,.5);p.MaxAttempts=1;
        r=RoomV13GameplayPlanner.Plan(two,p);
        Require(r.Status==RoomV13PlanStatus.GlobalBudgetInfeasible&&r.Attempts==0&&r.LastFailure==RoomV13FailureStage.CombatCapacity,"Global prune");

        // Movement allowance can exceed all capacity if minima are zero.
        p=Policy(20,1000,.5);p.NormalMovementFactor=0;p.CenterMovementFactor=0;p.RestMovementFactor=0;
        r=RoomV13GameplayPlanner.Plan(two,p);Check(two,p,r);
        Require(r.Status==RoomV13PlanStatus.Success&&r.AllocatedMovementBudget==0&&r.UnusedMovementBudget==2000,"Large unused allowance");

        // Actual minima, unlike unused allowance, remain hard.
        p=Policy(30,70,.5);p.MaxAttempts=1;p.CenterMovementFactor=1;
        r=RoomV13GameplayPlanner.Plan(two,p);
        Require(r.Status==RoomV13PlanStatus.SearchLimitExceeded&&r.Attempts==1&&r.HitAttemptLimit&&r.Budgets.Length==0,"Hard cutoff");
        Require(r.Trace[0].FinalFailure==RoomV13FailureStage.MovementCapacity,"Failure stage");

        var one=RoomV12GraphGenerator.Generate(RoomTopologyType.Convergence,3,1,123);
        p=Policy(24,12,.3);
        var forced=Special(one);
        var elite=new RoomV13BudgetException{CombinedDifficultyLimit=1.5,HubMovementLimit=50};
        r=RoomV13GameplayPlanner.Plan(one,p,forced,elite);Check(one,p,r,elite);
        Require(r.Status==RoomV13PlanStatus.Success&&r.Attempts==1&&r.Trace[0].ActualCenters==1&&
            Math.Abs(r.FinalCombatBudget-24)<1e-8&&Math.Abs(r.AllocatedMovementBudget-6)<1e-8,"Single special Area regression");
        foreach(int id in forced)Require(Math.Abs(r.Budgets[id].CombatBudget-24)<1e-8,"Single special receives whole pool");

        p=Policy(50,0,1);p.RequireRest=true;p.MaxAttempts=1;
        r=RoomV13GameplayPlanner.Plan(one,p);
        Require(r.Status==RoomV13PlanStatus.SearchLimitExceeded&&r.LastFailure==RoomV13FailureStage.RestRole,"Required rest failure");

        var empty=RoomV12GraphGenerator.Generate(RoomTopologyType.Separate,0,0,123);
        p=Policy(10,10,.2);r=RoomV13GameplayPlanner.Plan(empty,p);Check(empty,p,r);
        Require(r.Status==RoomV13PlanStatus.Success&&r.Attempts==0&&r.TotalCombat==0&&r.TotalMovement==0,"Empty plan");
    }

    static HashSet<int> Special(RoomV12Graph g)
    {
        int id=-1;
        foreach(var n in g.Nodes)if(n.Type==RoomV12NodeType.Area&&(id<0||n.Degree>g.Nodes[id].Degree))id=n.Id;
        return id<0?null:new HashSet<int>{id};
    }

    static void Check(RoomV12Graph g,RoomV13RoomBudgetPolicy p,RoomV13GameplayPlan r,RoomV13BudgetException ex=null)
    {
        if(r.Status!=RoomV13PlanStatus.Success)
        {Require(r.Budgets.Length==0&&r.Roles.Length==0,"Partial result leaked");return;}
        Require(r.Budgets.Length==g.Nodes.Count&&r.Roles.Length==g.Nodes.Count,"Plan length");
        double c=0,m=0;var d=p.Distribution;
        for(int i=0;i<r.Budgets.Length;i++)
        {
            var b=r.Budgets[i];var role=r.Roles[i];
            Require(b.NodeId==i&&b.CombatBudget>=0&&b.MovementBudget>=0,"Invalid node budget");
            double limit=role==RoomV13GameplayRole.Special?ex.CombinedDifficultyLimit:d.CombinedDifficultyLimit;
            Require(b.CombatBudget/d.CombatReference+b.MovementBudget/d.MovementReference<=limit+1e-8,"Combined cap");
            Require(b.CombatBudget<=d.CombatReference+1e-8&&b.MovementBudget<=d.MovementReference+1e-8,"Reference cap");
            if(g.Nodes[i].Type!=RoomV12NodeType.Area)
                Require(role==RoomV13GameplayRole.Terminal&&b.CombatBudget==0&&b.MovementBudget==0,"Terminal");
            else Require(role!=RoomV13GameplayRole.Terminal,"Area role");
            if(role==RoomV13GameplayRole.Combat)
                Require(b.MovementBudget<=d.HubMovementLimit+1e-8,"Center movement cap");
            if(role==RoomV13GameplayRole.Special)
                Require(b.MovementBudget<=ex.HubMovementLimit+1e-8,"Special movement cap");
            if(role==RoomV13GameplayRole.Rest)
                Require(b.MovementBudget<=d.RestMovementLimit+1e-8&&
                    b.CombatBudget<=Math.Min(d.RestCombatLimit,r.TotalCombat/r.AreaCount*p.RestCombatMaxFactor)+1e-8,"Rest hard caps");
            if(role!=RoomV13GameplayRole.Terminal)
            {
                double factor=role==RoomV13GameplayRole.Rest?p.RestMovementFactor:
                    role==RoomV13GameplayRole.Combat?p.CenterMovementFactor:
                    role==RoomV13GameplayRole.Special?p.SpecialMovementFactor:p.NormalMovementFactor;
                Require(Math.Abs(b.MovementBudget-r.TotalMovement/r.AreaCount*factor)<1e-7,"Movement minimum");
            }
            c+=b.CombatBudget;m+=b.MovementBudget;
        }
        Require(Math.Abs(c-r.FinalCombatBudget)<1e-7&&Math.Abs(c+r.RemovedCombatBudget-r.TotalCombat)<1e-7&&
            m<=r.TotalMovement+1e-7,"Combat conservation with explicit start removal and movement ceiling");
        Require(r.IsStart?c==0:r.RemovedCombatBudget==0,"Only start removes combat");
        Require(r.RestCombatOverflow==0,"Rest overflow forbidden");
        Require(Math.Abs(m-r.RequiredMovementBudget)<1e-7&&Math.Abs(m-r.AllocatedMovementBudget)<1e-7&&
            Math.Abs(m+r.UnusedMovementBudget-r.TotalMovement)<1e-7,"Movement accounting");
        Require(Math.Abs(r.PrimaryCombatBudget+r.RedistributedCombatBudget-r.TotalCombat)<1e-7,"Combat accounting");
    }

    static string F(double x)=>x.ToString("G17",CultureInfo.InvariantCulture);
    static void Require(bool ok,string reason){if(!ok)throw new InvalidOperationException(reason);}
}

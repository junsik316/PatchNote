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
        CenterDensity=density,CenterCombatMinimum=20,NormalCombatLimit=45,CenterWeight=4,StructuralWeight=1,
        CenterCountTolerance=1,MaxAttempts=8,PreferRest=true,RequireRest=false,RequireSeparatedCenters=true};

    [MenuItem("PatchNote/Diagnostics/Run v13 gameplay plan batch")]
    public static void Run()
    {
        Boundaries();
        var csv=new StringBuilder("fixture,topology,doors,areas,seed,combat,movement,status,successLevel,failureLevel,attempts,distributionPasses,lastFailure,hitLimit,globalCombatCapacity,globalMovementCapacity,globalJointMovementCapacity,ms\n");
        var trace=new StringBuilder("fixture,topology,doors,areas,seed,attempt,level,requestedCenters,actualCenters,restCount,adjacentCenters,centersWithoutRest,initialFailure,finalFailure,jointRetried,success,combatCapacity,movementCapacity,jointMovementCapacity,distributionPasses,ms\n");
        var counts=new Dictionary<RoomV13PlanStatus,int>();
        var failureCounts=new Dictionary<RoomV13FailureStage,int>();
        var hist=new int[9];var timings=new List<double>();int total=0,slow=0;
        var fixtures=new[]{Policy(0,0,0),Policy(10,8,.2),Policy(16,10,.25),Policy(24,12,.3),Policy(2,6,0)};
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
                    var r=RoomV13GameplayPlanner.Plan(g,p,special,ex);
                    Check(g,p,r,ex);
                    Require(r.Attempts<=p.MaxAttempts&&r.Trace.Count==r.Attempts,"Attempt bound");
                    Require(r.DistributionPasses<=4*r.Attempts,"Distribution bound");
                    if(r.Status==RoomV13PlanStatus.Success)
                    {
                        var repeat=RoomV13GameplayPlanner.Plan(g,p,special,ex);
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
                        .Append(F(r.GlobalJointMovementCapacity)).Append(',').Append(F(r.ElapsedMs)).AppendLine();
                    foreach(var a in r.Trace)
                    {
                        trace.Append(prefix).Append(a.Attempt).Append(',').Append(a.RecoveryLevel).Append(',')
                            .Append(a.RequestedCenters).Append(',').Append(a.ActualCenters).Append(',').Append(a.RestCount).Append(',')
                            .Append(a.AdjacentCenters).Append(',').Append(a.CentersWithoutRest).Append(',')
                            .Append(a.InitialFailure).Append(',').Append(a.FinalFailure).Append(',').Append(a.JointRetried).Append(',')
                            .Append(a.Success).Append(',').Append(F(a.CombatCapacity)).Append(',').Append(F(a.MovementCapacity)).Append(',')
                            .Append(F(a.JointMovementCapacity)).Append(',').Append(a.DistributionPasses).Append(',').Append(F(a.ElapsedMs)).AppendLine();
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
        var report=new StringBuilder("[V13GameplayPlan] cases="+total+" avgMs="+F(sum/total)+
            " p95Ms="+F(timings[(int)Math.Ceiling(.95*total)-1])+" maxMs="+F(timings[total-1])+
            " attempts>3="+slow+" (diagnostic threshold only)");
        foreach(var pair in counts)report.Append("\n").Append(pair.Key).Append('=').Append(pair.Value);
        report.Append("\nAttempt histogram: ");for(int i=0;i<hist.Length;i++)report.Append(i).Append(':').Append(hist[i]).Append(' ');
        foreach(var pair in failureCounts)report.Append("\nInitial failure ").Append(pair.Key).Append('=').Append(pair.Value);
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

        // Two adjacent Areas, one center, no rest. Initial equal combat
        // distribution cannot fit movement, but joint redistribution can.
        var two=RoomV12GraphGenerator.Generate(RoomTopologyType.Separate,2,2,123);
        p=Policy(50,50,.5);p.PreferRest=false;p.CenterCombatMinimum=0;p.NormalCombatLimit=100;
        p.CenterWeight=1;p.StructuralWeight=0;p.Distribution.HubMovementLimit=0;
        r=RoomV13GameplayPlanner.Plan(two,p);Check(two,p,r);
        Require(r.Status==RoomV13PlanStatus.Success&&r.SuccessLevel==1&&r.Trace[0].JointRetried,"Joint repair");

        p=Policy(1000,1000,.5);p.MaxAttempts=1;
        r=RoomV13GameplayPlanner.Plan(two,p);
        Require(r.Status==RoomV13PlanStatus.GlobalBudgetInfeasible&&r.Attempts==0&&r.LastFailure==RoomV13FailureStage.CombatCapacity,"Global prune");

        // Globally possible but the selected center/rest caps are too tight.
        p=Policy(30,70,.5);p.MaxAttempts=1;
        r=RoomV13GameplayPlanner.Plan(two,p);
        Require(r.Status==RoomV13PlanStatus.SearchLimitExceeded&&r.Attempts==1&&r.HitAttemptLimit&&r.Budgets.Length==0,"Hard cutoff");
        Require(r.Trace[0].FinalFailure==RoomV13FailureStage.MovementCapacity,"Failure stage");

        var one=RoomV12GraphGenerator.Generate(RoomTopologyType.Convergence,3,1,123);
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
                Require(b.CombatBudget+1e-8>=p.CenterCombatMinimum&&b.MovementBudget<=d.HubMovementLimit+1e-8,"Center caps");
            if(role==RoomV13GameplayRole.Special)
                Require(b.CombatBudget+1e-8>=p.CenterCombatMinimum&&b.MovementBudget<=ex.HubMovementLimit+1e-8,"Special caps");
            if(role==RoomV13GameplayRole.Rest)
                Require(b.CombatBudget<=d.RestCombatLimit+1e-8&&b.MovementBudget<=d.RestMovementLimit+1e-8,"Rest caps");
            if(role==RoomV13GameplayRole.Normal)Require(b.CombatBudget<=p.NormalCombatLimit+1e-8,"Normal cap");
            c+=b.CombatBudget;m+=b.MovementBudget;
        }
        Require(Math.Abs(c-r.TotalCombat)<1e-7&&Math.Abs(m-r.TotalMovement)<1e-7,"Budget conservation");
    }

    static string F(double x)=>x.ToString("G17",CultureInfo.InvariantCulture);
    static void Require(bool ok,string reason){if(!ok)throw new InvalidOperationException(reason);}
}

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
    internal static RoomV13RoomBudgetPolicy Policy(double c,double m,double density)=>new RoomV13RoomBudgetPolicy{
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
        var report=new StringBuilder("[V13GameplayPlan V13.6 legacy] cases="+total+" avgMs="+F(sum/total)+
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

    // Experimental policies only; production balance is caller-owned.
    internal static RoomV13CompositionPolicy CompositionPolicy(int fixture)
    {
        return new RoomV13CompositionPolicy{
            MinBonus=fixture==2?2:fixture==3?1:0,
            MaxBonus=fixture==2?4:fixture==3?2:0,
            MaxBaseExtra=fixture==4?2:12,MaxAreas=24,
            DiffuseWeight=fixture==2 ? .4:1,
            SeparatedWeight=fixture==2?1.5:1,
            MixedWeight=fixture==2?1.5:1,
            EliteException=new RoomV13BudgetException{CombinedDifficultyLimit=1.5,HubMovementLimit=50}};
    }

    [MenuItem("PatchNote/Diagnostics/Run v13 room composition batch")]
    public static void RunComposition()
    {
        Boundaries();CompositionBoundaries();
        var policies=new RoomV13RoomBudgetPolicies{Start=Policy(10,8,.2),Common=Policy(10,8,.2),
            Hard=Policy(16,10,.25),Elite=Policy(24,12,.3),Reward=Policy(2,6,0)};
        var budgets=new[]{policies.Start,policies.Common,policies.Hard,policies.Elite,policies.Reward};
        var types=new[]{MapTree.NodeType.common,MapTree.NodeType.common,MapTree.NodeType.hard,
            MapTree.NodeType.elite,MapTree.NodeType.reward};
        string[] names={"Start","Common","Hard","Elite","Reward"};
        var configs=new[]{CompositionPolicy(0),CompositionPolicy(1),CompositionPolicy(2),CompositionPolicy(3),CompositionPolicy(4)};
        var csv=new StringBuilder("fixture,topology,doors,baseExtra,seed,minimum,appliedBaseExtra,requestedBonus,appliedBonus,areas,layout,status,targetCenters,actualCenters,omittedCenters,centerSelection,primaryCenterId,targetRest,actualRest,restCapacityPruned,attempts,distributionPasses,lastFailure,combat,finalCombat,removedCombat,movement,allocatedMovement,unusedMovement,redistributedCombat,graphMs,planMs,totalMs\n");
        var trace=new StringBuilder("fixture,topology,doors,baseExtra,seed,areas,layout,attempt,requestedCenters,actualCenters,targetRest,actualRest,restCapacityPruned,primaryCenterId,adjacentCenters,centersWithoutRest,initialFailure,finalFailure,success,combatCapacity,requiredMovement,distributionPasses,ms\n");
        var nodes=new StringBuilder("fixture,topology,doors,baseExtra,seed,areas,layout,nodeId,nodeType,degree,role,combat,movement,adjacentNodeIds\n");
        var counts=new Dictionary<RoomV13PlanStatus,int>();
        var layouts=new Dictionary<string,int>();
        var times=new List<double>();int total=0,reduced=0,omitted=0,pruned=0,slow=0;
        int[] hist=new int[9];
        foreach(RoomTopologyType topology in Enum.GetValues(typeof(RoomTopologyType)))
        for(int doors=0;doors<=6;doors++)
        {
            if(!RoomV12GraphGenerator.Supports(topology,doors))continue;
            foreach(int extra in new[]{0,2,5,12})
            for(int seed=0;seed<16;seed++)
            for(int f=0;f<types.Length;f++)
            {
                var cfg=configs[f];var p=budgets[f];
                var r=RoomV13CompositionPlanner.Generate(topology,doors,extra,seed,types[f],f==0,policies,cfg);
                var g=r.Graph;var plan=r.Plan;
                Require(RoomV12GraphGenerator.Validate(g,out _),"Composition graph validation");
                Require(r.AreaCount==g.AreaCount&&r.AreaCount==r.StructuralMinimum+r.AppliedBaseExtra+r.AppliedBonus&&
                    r.AreaCount<=cfg.MaxAreas&&r.AppliedBonus<=r.RequestedBonus&&r.RequestedBonus>=cfg.MinBonus&&
                    r.RequestedBonus<=cfg.MaxBonus,"Size accounting");
                Require(r.Layout==RoomV13CombatLayout.Diffuse||r.Layout==RoomV13CombatLayout.Specialized||
                    (r.Layout==RoomV13CombatLayout.Separated&&g.AreaCount>=3)||
                    (r.Layout==RoomV13CombatLayout.Concentrated&&g.AreaCount>=6)||
                    (r.Layout==RoomV13CombatLayout.Mixed&&g.AreaCount>=10),"Layout eligibility");
                if(f==4)Require(r.Layout==RoomV13CombatLayout.Diffuse,"Reward layout");
                if(f==3)Require(r.Layout==RoomV13CombatLayout.Specialized,"Elite layout");
                Check(g,p,plan,f==3?cfg.EliteException:null);
                Require(plan.Attempts<=p.MaxAttempts&&plan.DistributionPasses<=2*plan.Attempts&&plan.Trace.Count==plan.Attempts,"Bounded composition");
                if(plan.Status==RoomV13PlanStatus.Success)
                {
                    int center=0,rest=0,special=0;
                    for(int i=0;i<plan.Roles.Length;i++)
                    {
                        if(plan.Roles[i]==RoomV13GameplayRole.Special){special++;center++;}
                        else if(plan.Roles[i]==RoomV13GameplayRole.Combat)center++;
                        else if(plan.Roles[i]==RoomV13GameplayRole.Rest)rest++;
                    }
                    Require(center==plan.ActualCenters&&center<=plan.TargetCenters&&rest==plan.ActualRest,"Role count");
                    Require(r.Layout!=RoomV13CombatLayout.Diffuse||center==0,"Diffuse centers");
                    Require(r.Layout!=RoomV13CombatLayout.Concentrated||center<=1,"Concentrated centers");
                    Require(f!=3||special==1,"Elite forced center");
                    if(plan.CenterSelection==RoomV13CenterSelection.Reduced){reduced++;omitted+=plan.OmittedCenters;}
                    foreach(var edge in g.Edges)
                    {
                        bool a=plan.Roles[edge.A]==RoomV13GameplayRole.Combat||plan.Roles[edge.A]==RoomV13GameplayRole.Special;
                        bool b=plan.Roles[edge.B]==RoomV13GameplayRole.Combat||plan.Roles[edge.B]==RoomV13GameplayRole.Special;
                        Require(!a||!b,"Adjacent composition centers");
                    }
                    var adjacency=new List<int>[g.Nodes.Count];for(int i=0;i<adjacency.Length;i++)adjacency[i]=new List<int>();
                    foreach(var edge in g.Edges){adjacency[edge.A].Add(edge.B);adjacency[edge.B].Add(edge.A);}
                    string prefix=names[f]+","+topology+","+doors+","+extra+","+seed+","+g.AreaCount+","+r.Layout+",";
                    foreach(var node in g.Nodes)
                    {
                        var b=plan.Budgets[node.Id];
                        nodes.Append(prefix).Append(node.Id).Append(',').Append(node.Type).Append(',').Append(node.Degree)
                            .Append(',').Append(plan.Roles[node.Id]).Append(',').Append(F(b.CombatBudget)).Append(',')
                            .Append(F(b.MovementBudget)).Append(',').Append(string.Join(";",adjacency[node.Id])).AppendLine();
                    }
                }
                // Repeat every case including failures; timing excludes the repeat.
                var repeat=RoomV13CompositionPlanner.Generate(topology,doors,extra,seed,types[f],f==0,policies,cfg);
                Require(repeat.AreaCount==r.AreaCount&&repeat.Layout==r.Layout&&repeat.Plan.Status==plan.Status&&
                    repeat.Plan.Attempts==plan.Attempts&&JsonUtility.ToJson(repeat.Graph)==JsonUtility.ToJson(g),"Composition determinism");
                for(int i=0;i<plan.Budgets.Length;i++)Require(plan.Roles[i]==repeat.Plan.Roles[i]&&
                    plan.Budgets[i].CombatBudget==repeat.Plan.Budgets[i].CombatBudget&&
                    plan.Budgets[i].MovementBudget==repeat.Plan.Budgets[i].MovementBudget,"Composition budget determinism");
                string key=names[f]+","+topology+","+doors+","+extra+","+seed+",";
                csv.Append(key).Append(r.StructuralMinimum).Append(',').Append(r.AppliedBaseExtra).Append(',')
                    .Append(r.RequestedBonus).Append(',').Append(r.AppliedBonus).Append(',').Append(g.AreaCount).Append(',')
                    .Append(r.Layout).Append(',').Append(plan.Status).Append(',').Append(plan.TargetCenters).Append(',')
                    .Append(plan.ActualCenters).Append(',').Append(plan.OmittedCenters).Append(',').Append(plan.CenterSelection).Append(',')
                    .Append(plan.PrimaryCenterId).Append(',').Append(plan.TargetRest).Append(',').Append(plan.ActualRest).Append(',')
                    .Append(plan.RestCapacityPruned).Append(',').Append(plan.Attempts).Append(',').Append(plan.DistributionPasses).Append(',')
                    .Append(plan.LastFailure).Append(',').Append(F(plan.TotalCombat)).Append(',').Append(F(plan.FinalCombatBudget)).Append(',')
                    .Append(F(plan.RemovedCombatBudget)).Append(',').Append(F(plan.TotalMovement)).Append(',')
                    .Append(F(plan.AllocatedMovementBudget)).Append(',').Append(F(plan.UnusedMovementBudget)).Append(',')
                    .Append(F(plan.RedistributedCombatBudget)).Append(',').Append(F(r.GraphMs)).Append(',')
                    .Append(F(plan.ElapsedMs)).Append(',').Append(F(r.TotalMs)).AppendLine();
                foreach(var a in plan.Trace)
                    trace.Append(key).Append(g.AreaCount).Append(',').Append(r.Layout).Append(',').Append(a.Attempt).Append(',')
                        .Append(a.RequestedCenters).Append(',').Append(a.ActualCenters).Append(',').Append(a.TargetRest).Append(',')
                        .Append(a.RestCount).Append(',').Append(a.RestCapacityPruned).Append(',').Append(a.PrimaryCenterId).Append(',')
                        .Append(a.AdjacentCenters).Append(',').Append(a.CentersWithoutRest).Append(',').Append(a.InitialFailure).Append(',')
                        .Append(a.FinalFailure).Append(',').Append(a.Success).Append(',').Append(F(a.CombatCapacity)).Append(',')
                        .Append(F(a.RequiredMovementBudget)).Append(',').Append(a.DistributionPasses).Append(',').Append(F(a.ElapsedMs)).AppendLine();
                counts[plan.Status]=counts.TryGetValue(plan.Status,out int old)?old+1:1;
                string lk=names[f]+"/"+r.Layout;layouts[lk]=layouts.TryGetValue(lk,out int prior)?prior+1:1;
                total++;times.Add(r.TotalMs);hist[plan.Attempts]++;pruned+=plan.RestCapacityPruned;if(plan.Attempts>3)slow++;
            }
        }
        times.Sort();double sum=0;foreach(double ms in times)sum+=ms;
        string dir=Path.Combine("Library","PatchNote");Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir,"v13-room-composition-cases.csv"),csv.ToString());
        File.WriteAllText(Path.Combine(dir,"v13-room-composition-attempts.csv"),trace.ToString());
        File.WriteAllText(Path.Combine(dir,"v13-room-composition-nodes.csv"),nodes.ToString());
        var report=new StringBuilder("[V13RoomComposition V13.6] cases="+total+" avgMs="+F(sum/total)+
            " p95Ms="+F(times[(int)Math.Ceiling(.95*total)-1])+" maxMs="+F(times[total-1])+" attempts>3="+slow);
        foreach(var item in counts)report.Append("\n").Append(item.Key).Append('=').Append(item.Value);
        report.Append("\nReduced cases=").Append(reduced).Append(" omittedCenters=").Append(omitted).Append(" restCapacityPruned=").Append(pruned);
        report.Append("\nAttempt histogram: ");for(int i=0;i<hist.Length;i++)report.Append(i).Append(':').Append(hist[i]).Append(' ');
        foreach(var item in layouts)report.Append("\n").Append(item.Key).Append('=').Append(item.Value);
        report.Append("\nCSV: ").Append(Path.GetFullPath(dir));Debug.Log(report.ToString());
    }

    // V13.7 experimental route lengths (Area counts, not meters).
    internal static RoomV12RouteLengthPolicy RoutePolicy(int fixture)
    {
        double[] main={2,2,2.8,2,1},radial={1.6,2,2.6,2.4,1},
            branch={1.6,2,2.6,2.4,1},connector={2,2,3,2,1},cycle={2,2,2.8,2,1};
        // Start matches Common so start suppression can be compared directly.
        if(fixture==0)fixture=1;
        return new RoomV12RouteLengthPolicy{Main=main[fixture],Radial=radial[fixture],Branch=branch[fixture],
            Connector=connector[fixture],Cycle=cycle[fixture],ChordProduct=12,MaxAreas=24,RequireArea=fixture==3};
    }

    [MenuItem("PatchNote/Diagnostics/Run v13 route composition batch")]
    public static void RunRoutes()=>RunRouteBatch(false);

    [MenuItem("PatchNote/Diagnostics/Run v13 route gameplay batch")]
    public static void RunRouteGameplay()=>RunRouteBatch(true);

    static void RunRouteBatch(bool routeGameplay)
    {
        Boundaries();CompositionBoundaries();RouteBoundaries();
        if(routeGameplay)RouteGameplayBoundaries();
        var policies=new RoomV13RoomBudgetPolicies{Start=Policy(10,8,.2),Common=Policy(10,8,.2),
            Hard=Policy(16,10,.25),Elite=Policy(24,12,.3),Reward=Policy(2,6,0)};
        var budgets=new[]{policies.Start,policies.Common,policies.Hard,policies.Elite,policies.Reward};
        var types=new[]{MapTree.NodeType.common,MapTree.NodeType.common,MapTree.NodeType.hard,MapTree.NodeType.elite,MapTree.NodeType.reward};
        var names=new[]{"Start","Common","Hard","Elite","Reward"};
        var configs=new RoomV13CompositionPolicy[5];
        for(int f=0;f<5;f++)
        {
            configs[f]=CompositionPolicy(f);configs[f].Routes=RoutePolicy(f);
            configs[f].MinBonus=configs[f].MaxBonus=configs[f].MaxBaseExtra=0;configs[f].MaxAreas=24;
        }
        var cases=new StringBuilder("fixture,topology,doors,seed,areas,minimum,routeCount,growthRoot,entry,outerShortestEdges,shortcutEdges,layout,status,targetCenters,actualCenters,omittedCenters,targetRest,actualRest,restCapacityPruned,attempts,distributionPasses,combat,finalCombat,removedCombat,movement,allocatedMovement,unusedMovement,redistributedCombat,graphMs,planMs,totalMs,lastFailure\n");
        var routes=new StringBuilder("fixture,topology,doors,seed,routeId,routeKind,closed,segment,preferred,sampled,minimum,actual,routeNodes,segmentNodes,addedAreas\n");
        var nodes=new StringBuilder("fixture,topology,doors,seed,nodeId,nodeType,degree,routeIds,isHub,isIntersection,isGrowthRoot,role,combat,movement,adjacentNodeIds\n");
        var attempts=new StringBuilder("fixture,topology,doors,seed,attempt,requestedCenters,actualCenters,targetRest,restCount,restCapacityPruned,primaryCenterId,initialFailure,finalFailure,success,distributionPasses,ms\n");
        var counts=new Dictionary<RoomV13PlanStatus,int>();var layouts=new Dictionary<string,int>();
        var profileCases=new StringBuilder("fixture,topology,doors,seed,layout,areas,oldCombat,requestedCombat,allocatedCombat,unassignedCombat,oldCenters,newCenters,oldPrimaryShare,newPrimaryShare,selectionCandidates,primaryId,scale\n");
        var profileNodes=new StringBuilder("fixture,topology,doors,seed,nodeId,role,isPrimary,graphDistance,routeDistance,oldCombat,targetCombat,capCombat,combat,movement\n");
        int improved=0,worse=0,clipped=0;double unassigned=0;
        var times=new List<double>();int reduced=0,omitted=0,pruned=0,slow=0,shortcuts=0,shared=0;
        var hist=new int[9];
        foreach(RoomTopologyType topology in Enum.GetValues(typeof(RoomTopologyType)))
        for(int doors=0;doors<=6;doors++)
        {
            if(!RoomV12GraphGenerator.Supports(topology,doors))continue;
            for(int seed=0;seed<64;seed++)
            {
                RoomV13CompositionResult start=null;
                for(int f=0;f<5;f++)
                {
                    var cfg=configs[f];var budget=budgets[f];
                    var r=RoomV13CompositionPlanner.GenerateRoutes(topology,doors,seed,types[f],f==0,policies,cfg,routeGameplay:routeGameplay);
                    var g=r.Graph;var plan=r.Plan;
                    Require(RoomV12GraphGenerator.Validate(g,out string reason),"Route graph: "+reason);
                    Require(g.Version==RoomV12Graph.RouteSchemaVersion&&g.AreaCount==r.AreaCount&&g.AreaCount<=cfg.Routes.MaxAreas&&
                        r.AppliedBonus==0&&r.AppliedBaseExtra==0,"Route size accounting");
                    if(topology==RoomTopologyType.ChordedRing){Require(g.ShortcutEdges<g.OuterShortestEdges,"Strict chord");shortcuts++;}
                    if(topology==RoomTopologyType.Convergence||topology==RoomTopologyType.Branching)
                        Require(g.Growth[0].NodeIds[0]==g.GrowthRootId&&g.GrowthRootId!=g.EntryId&&g.Nodes[g.GrowthRootId].IsHub,"Hub-first");
                    Check(g,budget,plan,f==3?cfg.EliteException:null);
                    Require(plan.Attempts<=budget.MaxAttempts&&plan.Trace.Count==plan.Attempts&&plan.DistributionPasses<=2*plan.Attempts,"Route plan bound");
                    if(f==0)start=r;
                    if(f==1)
                    {
                        Require(JsonUtility.ToJson(start.Graph)==JsonUtility.ToJson(g)&&start.Layout==r.Layout&&start.Plan.Status==plan.Status,"Start/Common graph");
                        for(int i=0;i<plan.Budgets.Length;i++)Require(start.Plan.Roles[i]==plan.Roles[i]&&
                            start.Plan.Budgets[i].MovementBudget==plan.Budgets[i].MovementBudget&&start.Plan.Budgets[i].CombatBudget==0,"Start route roles");
                    }
                    var repeat=RoomV13CompositionPlanner.GenerateRoutes(topology,doors,seed,types[f],f==0,policies,cfg,routeGameplay:routeGameplay);
                    Require(JsonUtility.ToJson(g)==JsonUtility.ToJson(repeat.Graph)&&r.Layout==repeat.Layout&&
                        plan.Status==repeat.Plan.Status&&plan.Attempts==repeat.Plan.Attempts,"Route determinism");
                    string key=names[f]+","+topology+","+doors+","+seed+",";
                    if(routeGameplay)
                    {
                        var olld=RoomV13CompositionPlanner.GenerateRoutes(topology,doors,seed,types[f],f==0,policies,cfg,routeGameplay:false);
                        Require(JsonUtility.ToJson(olld.Graph)==JsonUtility.ToJson(g)&&olld.Layout==r.Layout,"Paired V13.7 graph/layout");
                        if(plan.ActualCenters>olld.Plan.ActualCenters)improved++;
                        if(plan.ActualCenters<olld.Plan.ActualCenters)worse++;
                        if(plan.UnassignedCombat>1e-7){clipped++;unassigned+=plan.UnassignedCombat;}
                        double oldShare=PrimaryShare(olld.Plan),newShare=PrimaryShare(plan);
                        profileCases.Append(key).Append(r.Layout).Append(',').Append(g.AreaCount).Append(',')
                            .Append(F(olld.Plan.TotalCombat)).Append(',').Append(F(plan.RequestedCombat)).Append(',')
                            .Append(F(plan.TotalCombat)).Append(',').Append(F(plan.UnassignedCombat)).Append(',')
                            .Append(olld.Plan.ActualCenters).Append(',').Append(plan.ActualCenters).Append(',')
                            .Append(F(oldShare)).Append(',').Append(F(newShare)).Append(',').Append(plan.SelectionCandidates)
                            .Append(',').Append(plan.PrimaryCenterId).Append(',').Append(F(plan.RouteCombatScale)).AppendLine();
                        if(plan.Status==RoomV13PlanStatus.Success)
                            foreach(var node in g.Nodes)
                            {
                                int i=node.Id;
                                profileNodes.Append(key).Append(i).Append(',').Append(plan.Roles[i]).Append(',')
                                    .Append(i==plan.PrimaryCenterId).Append(',').Append(plan.DistanceToCenter[i]).Append(',')
                                    .Append(plan.RouteDistanceToCenter[i]).Append(',')
                                    .Append(F(olld.Plan.Status==RoomV13PlanStatus.Success?olld.Plan.Budgets[i].CombatBudget:0)).Append(',')
                                    .Append(F(plan.RouteCombatTargets[i])).Append(',').Append(F(plan.RouteCombatCaps[i])).Append(',')
                                    .Append(F(plan.Budgets[i].CombatBudget)).Append(',').Append(F(plan.Budgets[i].MovementBudget)).AppendLine();
                            }
                    }
                    foreach(var route in g.Routes)
                        for(int j=0;j<route.Segments.Count;j++)
                        {
                            var s=route.Segments[j];
                            routes.Append(key).Append(route.Id).Append(',').Append(route.Kind).Append(',').Append(route.Closed).Append(',')
                                .Append(j).Append(',').Append(F(s.PreferredAreas)).Append(',').Append(s.SampledAreas).Append(',')
                                .Append(s.MinimumAreas).Append(',').Append(s.ActualAreas).Append(',').Append(string.Join(";",route.NodeIds))
                                .Append(',').Append(string.Join(";",s.NodeIds)).Append(',').Append(string.Join(";",s.AddedAreaIds)).AppendLine();
                        }
                    var adjacency=new List<int>[g.Nodes.Count];for(int i=0;i<adjacency.Length;i++)adjacency[i]=new List<int>();
                    foreach(var e in g.Edges){adjacency[e.A].Add(e.B);adjacency[e.B].Add(e.A);}
                    int special=0;
                    foreach(var node in g.Nodes)
                    {
                        int i=node.Id;if(node.IsIntersection)shared++;
                        nodes.Append(key).Append(i).Append(',').Append(node.Type).Append(',').Append(node.Degree).Append(',')
                            .Append(string.Join(";",node.RouteIds)).Append(',').Append(node.IsHub).Append(',').Append(node.IsIntersection)
                            .Append(',').Append(i==g.GrowthRootId).Append(',');
                        if(plan.Status==RoomV13PlanStatus.Success)
                        {
                            var b=plan.Budgets[i];var rb=repeat.Plan.Budgets[i];
                            Require(plan.Roles[i]==repeat.Plan.Roles[i]&&b.CombatBudget==rb.CombatBudget&&b.MovementBudget==rb.MovementBudget,"Route allocation determinism");
                            if(plan.Roles[i]==RoomV13GameplayRole.Special)special++;
                            nodes.Append(plan.Roles[i]).Append(',').Append(F(b.CombatBudget)).Append(',').Append(F(b.MovementBudget));
                        }
                        else nodes.Append(",,");
                        nodes.Append(',').Append(string.Join(";",adjacency[i])).AppendLine();
                    }
                    if(plan.Status==RoomV13PlanStatus.Success)
                    {
                        Require(f!=3||special==1,"Elite forced route center");
                        Require(plan.ActualCenters<=plan.TargetCenters,"Route center upper bound");
                        foreach(var edge in g.Edges)
                        {
                            var a=plan.Roles[edge.A];var b=plan.Roles[edge.B];
                            Require(!((a==RoomV13GameplayRole.Combat||a==RoomV13GameplayRole.Special)&&
                                (b==RoomV13GameplayRole.Combat||b==RoomV13GameplayRole.Special)),"Adjacent route centers");
                        }
                        if(plan.OmittedCenters>0){reduced++;omitted+=plan.OmittedCenters;}
                    }
                    foreach(var a in plan.Trace)
                        attempts.Append(key).Append(a.Attempt).Append(',').Append(a.RequestedCenters).Append(',').Append(a.ActualCenters)
                            .Append(',').Append(a.TargetRest).Append(',').Append(a.RestCount).Append(',').Append(a.RestCapacityPruned)
                            .Append(',').Append(a.PrimaryCenterId).Append(',').Append(a.InitialFailure).Append(',').Append(a.FinalFailure)
                            .Append(',').Append(a.Success).Append(',').Append(a.DistributionPasses).Append(',').Append(F(a.ElapsedMs)).AppendLine();
                    cases.Append(key).Append(g.AreaCount).Append(',').Append(r.StructuralMinimum).Append(',').Append(g.Routes.Count)
                        .Append(',').Append(g.GrowthRootId).Append(',').Append(g.EntryId).Append(',').Append(g.OuterShortestEdges)
                        .Append(',').Append(g.ShortcutEdges).Append(',').Append(r.Layout).Append(',').Append(plan.Status)
                        .Append(',').Append(plan.TargetCenters).Append(',').Append(plan.ActualCenters).Append(',').Append(plan.OmittedCenters)
                        .Append(',').Append(plan.TargetRest).Append(',').Append(plan.ActualRest).Append(',').Append(plan.RestCapacityPruned)
                        .Append(',').Append(plan.Attempts).Append(',').Append(plan.DistributionPasses).Append(',').Append(F(plan.TotalCombat))
                        .Append(',').Append(F(plan.FinalCombatBudget)).Append(',').Append(F(plan.RemovedCombatBudget)).Append(',').Append(F(plan.TotalMovement))
                        .Append(',').Append(F(plan.AllocatedMovementBudget)).Append(',').Append(F(plan.UnusedMovementBudget)).Append(',')
                        .Append(F(plan.RedistributedCombatBudget)).Append(',').Append(F(r.GraphMs)).Append(',').Append(F(plan.ElapsedMs))
                        .Append(',').Append(F(r.TotalMs)).Append(',').Append(plan.LastFailure).AppendLine();
                    counts[plan.Status]=counts.TryGetValue(plan.Status,out int old)?old+1:1;
                    string lk=names[f]+"/"+r.Layout;layouts[lk]=layouts.TryGetValue(lk,out int prior)?prior+1:1;
                    hist[plan.Attempts]++;times.Add(r.TotalMs);pruned+=plan.RestCapacityPruned;if(plan.Attempts>3)slow++;
                }
            }
        }
        times.Sort();double sum=0;foreach(double ms in times)sum+=ms;
        string dir=Path.Combine("Library","PatchNote");Directory.CreateDirectory(dir);
        string prefix=routeGameplay?"v13-route-gameplay":"v13-route-composition";
        File.WriteAllText(Path.Combine(dir,prefix+"-cases.csv"),cases.ToString());
        File.WriteAllText(Path.Combine(dir,prefix+"-routes.csv"),routes.ToString());
        File.WriteAllText(Path.Combine(dir,prefix+"-nodes.csv"),nodes.ToString());
        File.WriteAllText(Path.Combine(dir,prefix+"-attempts.csv"),attempts.ToString());
        if(routeGameplay)
        {
            File.WriteAllText(Path.Combine(dir,prefix+"-comparison.csv"),profileCases.ToString());
            File.WriteAllText(Path.Combine(dir,prefix+"-profiles.csv"),profileNodes.ToString());
        }
        var report=new StringBuilder((routeGameplay?"[V13RouteGameplay V13.8]":"[V13RouteComposition V13.7]")+" cases="+times.Count+" avgMs="+F(sum/times.Count)+
            " p95Ms="+F(times[(int)Math.Ceiling(.95*times.Count)-1])+" maxMs="+F(times[times.Count-1])+" attempts>3="+slow);
        foreach(var item in counts)report.Append("\n").Append(item.Key).Append('=').Append(item.Value);
        report.Append("\nReduced=").Append(reduced).Append(" omitted=").Append(omitted).Append(" pruned=").Append(pruned)
            .Append(" strictShortcuts=").Append(shortcuts).Append(" sharedNodes=").Append(shared);
        report.Append("\nAttempt histogram: ");for(int i=0;i<hist.Length;i++)report.Append(i).Append(':').Append(hist[i]).Append(' ');
        foreach(var item in layouts)report.Append("\n").Append(item.Key).Append('=').Append(item.Value);
        if(routeGameplay)report.Append("\nCenter count improved=").Append(improved).Append(" worse=").Append(worse)
            .Append(" clipped=").Append(clipped).Append(" unassignedCombat=").Append(F(unassigned));
        report.Append("\nCSV: ").Append(Path.GetFullPath(dir));Debug.Log(report.ToString());
    }

    static double PrimaryShare(RoomV13GameplayPlan r)
        =>r.Status==RoomV13PlanStatus.Success&&r.FinalCombatBudget>0&&r.PrimaryCenterId>=0?
            r.Budgets[r.PrimaryCenterId].CombatBudget/r.FinalCombatBudget:0;

    static void RouteGameplayBoundaries()
    {
        var p=Policy(10,8,.2);
        var line=RoomV12GraphGenerator.GenerateRoutes(RoomTopologyType.Separate,0,1,
            new RoomV12RouteLengthPolicy{Main=10,MaxAreas=3});
        var separated=RoomV13GameplayPlanner.PlanRoutes(line,p,layout:RoomV13CombatLayout.Separated);
        Check(line,p,separated);
        Require(separated.Status==RoomV13PlanStatus.Success&&separated.ActualCenters==2&&
            separated.OmittedCenters==0&&separated.ActualRest==1,"P3 endpoint selection");
        var small=RoomV12GraphGenerator.GenerateRoutes(RoomTopologyType.Convergence,4,7,
            new RoomV12RouteLengthPolicy{Radial=10,MaxAreas=5});
        var large=RoomV12GraphGenerator.GenerateRoutes(RoomTopologyType.Convergence,4,7,
            new RoomV12RouteLengthPolicy{Radial=10,MaxAreas=21});
        var a=RoomV13GameplayPlanner.PlanRoutes(small,p,layout:RoomV13CombatLayout.Concentrated);
        var b=RoomV13GameplayPlanner.PlanRoutes(large,p,layout:RoomV13CombatLayout.Concentrated);
        Check(small,p,a);Check(large,p,b);
        Require(a.Status==RoomV13PlanStatus.Success&&b.Status==RoomV13PlanStatus.Success&&
            a.PrimaryCenterId==small.GrowthRootId&&b.PrimaryCenterId==large.GrowthRootId&&
            b.TotalCombat<large.AreaCount*p.CombatPerArea,"Concentrated route scale");
        Require(Math.Abs(a.RouteCombatTargets[a.PrimaryCenterId]-b.RouteCombatTargets[b.PrimaryCenterId])<1e-7,
            "Concentrated center independent of rest length at exponent one");
        var mixed=RoomV13GameplayPlanner.PlanRoutes(large,p,layout:RoomV13CombatLayout.Mixed);
        Check(large,p,mixed);
        Require(mixed.Status==RoomV13PlanStatus.Success&&mixed.ActualCenters>=2,"Mixed placement");
        var start=RoomV13GameplayPlanner.PlanRoutes(large,p,isStart:true,layout:RoomV13CombatLayout.Mixed);
        Check(large,p,start);
        Require(start.Status==RoomV13PlanStatus.Success&&start.TotalCombat==mixed.TotalCombat&&start.FinalCombatBudget==0,"Start suppression");
        var high=Policy(1000,8,.2);
        var clipped=RoomV13GameplayPlanner.PlanRoutes(large,high,layout:RoomV13CombatLayout.Concentrated);
        Check(large,high,clipped);
        Require(clipped.Status==RoomV13PlanStatus.Success&&clipped.UnassignedCombat>0&&
            clipped.RedistributedCombatBudget==0,"Explicit saturation, no background overflow");
        var zero=Policy(0,0,0);
        var emptyCombat=RoomV13GameplayPlanner.PlanRoutes(line,zero,layout:RoomV13CombatLayout.Diffuse);
        Check(line,zero,emptyCombat);
        Require(emptyCombat.Status==RoomV13PlanStatus.Success&&emptyCombat.TotalCombat==0&&emptyCombat.DistributionPasses==0,"Zero combat");
    }

    static void RouteBoundaries()
    {
        var zero=new RoomV12RouteLengthPolicy{Main=0,Radial=0,Branch=0,Connector=0,Cycle=0,MaxAreas=0};
        var empty=RoomV12GraphGenerator.GenerateRoutes(RoomTopologyType.Separate,0,1,zero);
        Require(empty.AreaCount==0&&empty.Routes[0].NodeIds.Count==1,"Empty route");
        var capped=new RoomV12RouteLengthPolicy{Main=10,Radial=10,Branch=10,Connector=10,Cycle=10,MaxAreas=5};
        var ring=RoomV12GraphGenerator.GenerateRoutes(RoomTopologyType.ChordedRing,3,1,capped);
        Require(ring.AreaCount==5&&ring.ShortcutEdges<ring.OuterShortestEdges&&ring.Routes.Count==2,"Minimal strict chord");
        int intersection=0;foreach(var n in ring.Nodes)if(n.IsIntersection)intersection++;
        Require(intersection==2,"Chord shared endpoints");
        var bad=ring.Nodes[ring.Routes[1].NodeIds[0]];bad.RouteIds.RemoveAt(bad.RouteIds.Count-1);
        Require(!RoomV12GraphGenerator.Validate(ring,out _),"Reject inconsistent membership");
        capped.MaxAreas=4;
        var star=RoomV12GraphGenerator.GenerateRoutes(RoomTopologyType.Convergence,3,7,capped,3);
        Require(star.AreaCount==4&&star.Nodes[star.GrowthRootId].RouteIds.Count==3&&star.GrowthRootId!=star.EntryId,"Capped center-first star");
        var branch=RoomV12GraphGenerator.GenerateRoutes(RoomTopologyType.Branching,4,7,capped);
        Require(branch.Routes[0].Kind==RoomV12RouteKind.Connector&&branch.Routes[0].Segments[0].ActualAreas<=2,"Connector cap");
        var p=new RoomV13CompositionPolicy();
        var boss=RoomV13CompositionPlanner.GenerateRoutes(RoomTopologyType.Separate,1,1,MapTree.NodeType.boss,false,null,p);
        Require(boss.AuthoredBoss&&boss.Graph==null&&boss.Plan==null,"Route boss bypass");
        bool rejected=false;
        try{RoomV12GraphGenerator.GenerateRoutes(RoomTopologyType.ChordedRing,3,1,capped);}
        catch(ArgumentException){rejected=true;}
        Require(rejected,"Reject cap too small for strict chord");
    }

    static void CompositionBoundaries()
    {
        var p=Policy(10,8,.2);
        var policies=new RoomV13RoomBudgetPolicies{Start=p,Common=p,Hard=p,Elite=p,Reward=p};
        var boss=RoomV13CompositionPlanner.Generate(RoomTopologyType.Separate,1,0,1,MapTree.NodeType.boss,false,null,null);
        Require(boss.AuthoredBoss&&boss.Graph==null&&boss.Plan==null&&boss.Layout==RoomV13CombatLayout.None,"Boss bypass");
        Require(RoomV13GameplayPlanner.Plan(null,policies,MapTree.NodeType.boss,false).Status==RoomV13PlanStatus.NotApplicable,"Typed boss bypass");

        var cfg=CompositionPolicy(2);cfg.MaxAreas=5;
        var size=RoomV13CompositionPlanner.Generate(RoomTopologyType.Separate,2,12,1,MapTree.NodeType.hard,false,policies,cfg);
        Require(size.AreaCount==5&&size.AppliedBaseExtra==4&&size.AppliedBonus==0&&size.RequestedBonus>=2,"Area cap");
        cfg=CompositionPolicy(2);
        var bonus=RoomV13CompositionPlanner.Generate(RoomTopologyType.Separate,2,2,1,MapTree.NodeType.hard,false,policies,cfg);
        Require(bonus.AppliedBonus>=2&&bonus.AppliedBonus<=4&&bonus.AreaCount==3+bonus.AppliedBonus,"Area bonus");

        // Force one layout through its caller-provided weight on a valid size band.
        cfg=CompositionPolicy(1);cfg.DiffuseWeight=0;cfg.SeparatedWeight=0;cfg.MixedWeight=0;
        var concentration=RoomV13CompositionPlanner.Generate(RoomTopologyType.Separate,2,9,1,MapTree.NodeType.common,false,policies,cfg);
        Require(concentration.Layout==RoomV13CombatLayout.Concentrated&&concentration.Plan.Status==RoomV13PlanStatus.Success&&
            concentration.Plan.ActualCenters==1&&concentration.Plan.ActualRest==6,"Concentrated rest expansion");
        var start=RoomV13CompositionPlanner.Generate(RoomTopologyType.Separate,2,9,1,MapTree.NodeType.common,true,policies,cfg);
        Require(start.Layout==concentration.Layout&&start.Plan.FinalCombatBudget==0&&
            Math.Abs(start.Plan.RemovedCombatBudget-concentration.Plan.TotalCombat)<1e-8,"Start composition");
        for(int i=0;i<start.Plan.Budgets.Length;i++)Require(start.Plan.Roles[i]==concentration.Plan.Roles[i]&&
            start.Plan.Budgets[i].MovementBudget==concentration.Plan.Budgets[i].MovementBudget,"Start preserves composition");

        cfg=CompositionPolicy(1);cfg.ConcentratedWeight=0;cfg.SeparatedWeight=0;cfg.MixedWeight=0;
        var diffuse=RoomV13CompositionPlanner.Generate(RoomTopologyType.Separate,2,9,1,MapTree.NodeType.common,false,policies,cfg);
        Check(diffuse.Graph,p,diffuse.Plan);
        Require(diffuse.Plan.Status==RoomV13PlanStatus.Success&&diffuse.Layout==RoomV13CombatLayout.Diffuse&&
            diffuse.Plan.ActualCenters==0&&diffuse.Plan.FinalCombatBudget>0,"Diffuse with combat budget");

        // A deliberately constructed star: forced hub, no other center eligible.
        var star=new RoomV12Graph{AreaCount=6,Seed=8};
        for(int i=0;i<6;i++)star.Nodes.Add(new RoomV12Node{Id=i,Type=RoomV12NodeType.Area,Degree=i==0?5:1});
        for(int i=1;i<6;i++)star.Edges.Add(new RoomV12Edge{A=0,B=i});
        var forced=new HashSet<int>{0};var ex=CompositionPolicy(3).EliteException;
        var reduced=RoomV13GameplayPlanner.Plan(star,p,forced,ex,false,RoomV13CombatLayout.Mixed);
        Require(reduced.Status==RoomV13PlanStatus.Success&&reduced.Attempts==1&&reduced.TargetCenters==2&&
            reduced.ActualCenters==1&&reduced.OmittedCenters==1&&reduced.CenterSelection==RoomV13CenterSelection.Reduced,"Omit blocked centers");
        Check(star,p,reduced,ex);

        // Rest protection may limit the requested ratio without discarding combat.
        p=Policy(45,0,.2);
        var line=RoomV12GraphGenerator.Generate(RoomTopologyType.Separate,2,10,1);
        var guarded=RoomV13GameplayPlanner.Plan(line,p,layout:RoomV13CombatLayout.Concentrated);
        Check(line,p,guarded);
        Require(guarded.Status==RoomV13PlanStatus.Success&&guarded.ActualRest<guarded.TargetRest&&
            guarded.RestCapacityPruned>0&&guarded.Attempts==1,"Rest capacity pruning");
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
                    b.CombatBudget<=Math.Min(d.RestCombatLimit,(r.RouteBased?r.RouteCombatScale:r.TotalCombat/r.AreaCount)*p.RestCombatMaxFactor)+1e-8,"Rest hard caps");
            if(role!=RoomV13GameplayRole.Terminal)
            {
                double factor=role==RoomV13GameplayRole.Rest?p.RestMovementFactor:
                    role==RoomV13GameplayRole.Combat?p.CenterMovementFactor:
                    role==RoomV13GameplayRole.Special?p.SpecialMovementFactor:p.NormalMovementFactor;
                Require(Math.Abs(b.MovementBudget-(r.RouteBased?r.RouteMovementTargets[i]:r.TotalMovement/r.AreaCount*factor))<1e-7,"Movement target");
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
        if(r.RouteBased)
        {
            Require(r.RouteCombatTargets.Length==g.Nodes.Count&&r.RouteCombatCaps.Length==g.Nodes.Count&&
                r.RouteMovementTargets.Length==g.Nodes.Count&&r.DistanceToCenter.Length==g.Nodes.Count&&
                r.RouteDistanceToCenter.Length==g.Nodes.Count,"Route profile length");
            Require(r.SelectionCandidates<=p.RouteGameplay.SelectionVariants&&r.DistributionPasses<=1&&r.RedistributedCombatBudget==0,"Route planning bound");
            double raw=0,cap=0,weakest=double.PositiveInfinity;
            for(int i=0;i<g.Nodes.Count;i++)
            {
                raw+=r.RouteCombatTargets[i];cap+=r.RouteCombatCaps[i];
                Require(r.Budgets[i].CombatBudget<=r.RouteCombatCaps[i]+1e-7,"Hard route envelope");
                if(r.Roles[i]==RoomV13GameplayRole.Combat||r.Roles[i]==RoomV13GameplayRole.Special)
                    weakest=Math.Min(weakest,r.Budgets[i].CombatBudget);
            }
            Require(Math.Abs(raw-r.RequestedCombat)<1e-7&&
                Math.Abs(Math.Min(raw,cap)-r.TotalCombat)<1e-7&&
                Math.Abs(r.RequestedCombat-r.UnassignedCombat-r.TotalCombat)<1e-7,"Requested/feasible combat accounting");
            if(!r.IsStart&&r.ActualCenters>0)
                for(int i=0;i<g.Nodes.Count;i++)
                {
                    var role=r.Roles[i];
                    if(role==RoomV13GameplayRole.Normal||role==RoomV13GameplayRole.Rest)
                        Require(r.Budgets[i].CombatBudget<=weakest*p.RouteGameplay.BackgroundToCenter+1e-7,"Background hierarchy");
                    if(r.Layout==RoomV13CombatLayout.Mixed&&role==RoomV13GameplayRole.Combat&&i!=r.PrimaryCenterId)
                        Require(r.Budgets[i].CombatBudget<=r.Budgets[r.PrimaryCenterId].CombatBudget*p.RouteGameplay.SecondaryToPrimary+1e-7,"Mixed hierarchy");
                }
        }
    }

    static string F(double x)=>x.ToString("G17",CultureInfo.InvariantCulture);
    static void Require(bool ok,string reason){if(!ok)throw new InvalidOperationException(reason);}
}

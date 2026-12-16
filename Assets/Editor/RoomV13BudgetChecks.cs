using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

public static class RoomV13BudgetChecks
{
    // Test fixture only, not room tuning defaults.
    static RoomV13BudgetProfile Profile()=>new RoomV13BudgetProfile{
        CombatConcentration=2,MovementSuppression=2,HubDegreeThreshold=3,
        CombatReference=100,MovementReference=40,HubMovementLimit=4,
        RestCombatLimit=4,RestMovementLimit=4,CombinedDifficultyLimit=1};

    [MenuItem("PatchNote/Diagnostics/Run v13 gameplay budget checks")]
    public static void Run()
    {
        var p=Profile();
        var one=RoomV12GraphGenerator.Generate(RoomTopologyType.Convergence,3,1,123);
        int hub=-1;
        foreach(var node in one.Nodes)if(node.Type==RoomV12NodeType.Area)hub=node.Id;
        Require(hub>=0,"Missing test hub");
        var a=RoomV13BudgetAllocator.Allocate(one,60,4,p);
        Check(one,a,60,4,p);
        Near(a.Budgets[hub].CombatBudget,60);
        Near(a.Budgets[hub].MovementBudget,4);
        Require(a.HighNodesWithoutRest==1,"Missing rest diagnostic");

        var fail=RoomV13BudgetAllocator.Allocate(one,60,5,p);
        Require(fail.Status==RoomV13BudgetStatus.MovementReallocationRequired&&fail.Budgets.Length==0,"Movement failure");
        fail=RoomV13BudgetAllocator.Allocate(one,101,0,p);
        Require(fail.Status==RoomV13BudgetStatus.CombatCapacityExceeded&&fail.Budgets.Length==0,"Combat failure");

        var special=new HashSet<int>{hub};
        var ex=new RoomV13BudgetException{CombinedDifficultyLimit=1.5,HubMovementLimit=40};
        a=RoomV13BudgetAllocator.Allocate(one,90,24,p,special,ex);
        Require(a.Status==RoomV13BudgetStatus.Success,"Explicit exception");
        Near(a.Budgets[hub].CombatBudget,90);
        Near(a.Budgets[hub].MovementBudget,24);

        var empty=RoomV12GraphGenerator.Generate(RoomTopologyType.Separate,0,0,123);
        Check(empty,RoomV13BudgetAllocator.Allocate(empty,0,0,p),0,0,p);
        fail=RoomV13BudgetAllocator.Allocate(empty,1,0,p);
        Require(fail.Status==RoomV13BudgetStatus.CombatCapacityExceeded,"Empty allocation");
        fail=RoomV13BudgetAllocator.Allocate(empty,0,1,p);
        Require(fail.Status==RoomV13BudgetStatus.MovementReallocationRequired,"Empty movement");

        int count=0;
        foreach(RoomTopologyType topology in Enum.GetValues(typeof(RoomTopologyType)))
        for(int doors=0;doors<=6;doors++)
        {
            if(!RoomV12GraphGenerator.Supports(topology,doors))continue;
            for(int seed=-5;seed<5;seed++)
            {
                var graph=RoomV12GraphGenerator.Generate(topology,doors,
                    RoomV12GraphGenerator.MinimumAreas(topology,doors)+8,seed);
                string before=JsonUtility.ToJson(graph);
                var x=RoomV13BudgetAllocator.Allocate(graph,12,3,p);
                var y=RoomV13BudgetAllocator.Allocate(graph,12,3,p);
                Check(graph,x,12,3,p);
                Check(graph,y,12,3,p);
                for(int i=0;i<x.Budgets.Length;i++)
                {
                    Near(x.Budgets[i].CombatBudget,y.Budgets[i].CombatBudget);
                    Near(x.Budgets[i].MovementBudget,y.Budgets[i].MovementBudget);
                }
                Require(before==JsonUtility.ToJson(graph),"Graph mutation");
                count++;
            }
        }
        var set=new RoomV13BudgetProfiles{Start=p,Common=p,Hard=Profile(),Elite=Profile(),Reward=Profile(),Boss=Profile()};
        Require(ReferenceEquals(set.Select(MapTree.NodeType.common,true),p),"Start selection");
        Require(ReferenceEquals(set.Select(MapTree.NodeType.elite,false),set.Elite),"Elite selection");
        Debug.Log("[V13BudgetChecks] Passed "+count+" generated cases and boundary/profile checks.");
    }

    static void Check(RoomV12Graph g,RoomV13BudgetResult r,double combat,double movement,RoomV13BudgetProfile p)
    {
        Require(r.Status==RoomV13BudgetStatus.Success,"Expected allocation success: "+r.Status);
        Require(r.Budgets.Length==g.Nodes.Count,"Node count");
        double c=0,m=0;
        var rest=new bool[g.Nodes.Count];
        foreach(var e in g.Edges)
        {
            var a=g.Nodes[e.A];var b=g.Nodes[e.B];
            if(a.Type!=RoomV12NodeType.Area||b.Type!=RoomV12NodeType.Area)continue;
            if(a.Degree>=p.HubDegreeThreshold&&b.Degree<p.HubDegreeThreshold)rest[b.Id]=true;
            if(b.Degree>=p.HubDegreeThreshold&&a.Degree<p.HubDegreeThreshold)rest[a.Id]=true;
        }
        for(int i=0;i<r.Budgets.Length;i++)
        {
            var b=r.Budgets[i];var node=g.Nodes[i];
            Require(b.NodeId==i&&b.CombatBudget>=0&&b.MovementBudget>=0,"Invalid budget");
            Require(b.CombatBudget/p.CombatReference+b.MovementBudget/p.MovementReference<=p.CombinedDifficultyLimit+1e-8,"Combined limit");
            if(node.Type!=RoomV12NodeType.Area){Near(b.CombatBudget,0);Near(b.MovementBudget,0);}
            else if(node.Degree>=p.HubDegreeThreshold)
                Require(b.MovementBudget<=p.HubMovementLimit+1e-8,"Hub movement limit");
            if(rest[i])Require(b.CombatBudget<=p.RestCombatLimit+1e-8&&b.MovementBudget<=p.RestMovementLimit+1e-8,"Rest limit");
            c+=b.CombatBudget;m+=b.MovementBudget;
        }
        Near(c,combat);Near(m,movement);
    }

    static void Near(double a,double b)=>Require(Math.Abs(a-b)<=1e-8,"Expected "+b+", got "+a);
    static void Require(bool ok,string reason){if(!ok)throw new InvalidOperationException(reason);}
}

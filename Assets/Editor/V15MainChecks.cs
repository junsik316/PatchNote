using System;
using System.Linq;
using UnityEditor;
using UnityEngine;

public static class V15MainChecks
{
    [MenuItem("PatchNote/V15 Main Integration Checks")]
    public static void Run()
    {
        var assets=Resources.Load<V15RuntimeAssets>("V15RuntimeAssets");
        Require(assets && assets.Ready,"V15 runtime references not ready");
        int passed=0,rejected=0,gravityPassed=0;
        for(int i=0;i<32;i++)
        {
            var type=(MapTree.NodeType)(i%4);
            var node=new MapTree.Node
            {
                type=type, roomSeed=GenerationSeed.Derive(419,GenerationSeed.Stream.Room,i),
                combatBudget=type==MapTree.NodeType.hard?150:type==MapTree.NodeType.reward?35:type==MapTree.NodeType.elite?100:75,
                combatGrade=3
            };
            node.plannedLargePlatformCount=RoomPlatformPlanner.CalculateCount(node,new RoomPlatformPlanner.Settings());
            for(int j=0;j<1+i%6;j++) node.connections.Add(new MapTree.Node());
            var s=new V14Island.Settings{enhancedRelief=true};
            V15RoomLayout a;
            try{a=V15RoomLayout.Generate(node,s,.7f);}
            catch(InvalidOperationException ex){rejected++;Debug.LogWarning($"[V15 Main Checks] fallback seed={node.roomSeed}: {ex.Message}");continue;}
            var b=V15RoomLayout.Generate(node,s,.7f);
            Require(a.doorPads.Count==node.connections.Count && a.doorPads.Distinct().Count()==a.doorPads.Count &&
                !a.doorPads.Contains(a.entryPad),"Door pad count/identity");
            Require(a.islands.Count==node.plannedLargePlatformCount,"Island count");
            Require(a.cells.SequenceEqual(b.cells) && a.doorPads.SequenceEqual(b.doorPads),"Seed replay");
            Require(a.cells.Distinct().Count()==a.cells.Count,"Duplicate terrain cells");
            Require(Content(a)==Content(b),"Content replay");
            passed++;
            s.gravity=12;
            V15RoomLayout c;
            try{c=V15RoomLayout.Generate(node,s,.7f);}
            catch(InvalidOperationException ex){Debug.LogWarning($"[V15 Main Checks] gravity fallback seed={node.roomSeed}: {ex.Message}");continue;}
            Require(Content(a)==Content(c) && c.doorPads.Count==node.connections.Count,"Gravity changed fixed content/doors");
            gravityPassed++;
        }
        Require(passed>0,"No accepted V15 rooms");
        Debug.Log($"[V15 Main Checks] accepted={passed}/32 fallback={rejected} gravityReplay={gravityPassed}");
    }
    static string Content(V15RoomLayout a)=>string.Join("|",a.islands.Select(p=>
        p.slot.id+":"+p.slot.building+":"+string.Join(",",p.island.groups.SelectMany(g=>g.enemies))));
    static void Require(bool condition,string message)
    {
        if(!condition) throw new Exception("[V15 Main Checks] "+message);
    }
}

using System;
using System.Text;
using UnityEditor;
using UnityEngine;

public static class RoomV12GraphChecks
{
    [MenuItem("PatchNote/Diagnostics/Run v12 logical graph checks")]
    public static void Run()
    {
        int count=0;
        foreach(RoomTopologyType topology in Enum.GetValues(typeof(RoomTopologyType)))
        for(int doors=0;doors<=9;doors++)
        {
            if(!RoomTerrainGraphGenerator.Supports(topology,doors))continue;
            int minimum=RoomV12GraphGenerator.MinimumAreas(topology,doors);
            foreach(int extra in new[]{0,1,4,12})
            for(int seed=-10;seed<10;seed++)
            {
                var a=RoomV12GraphGenerator.Generate(topology,doors,minimum+extra,seed);
                var b=RoomV12GraphGenerator.Generate(topology,doors,minimum+extra,seed);
                if(!RoomV12GraphGenerator.Validate(a,out string reason))
                    throw new InvalidOperationException(reason);
                if(Signature(a)!=Signature(b))throw new InvalidOperationException("Non deterministic graph");
                if(a.AreaCount!=minimum+extra)throw new InvalidOperationException("Area count");
                count++;
            }
        }
        var sample=RoomV12GraphGenerator.Generate(RoomTopologyType.ChordedRing,3,7,123);
        sample.Growth[sample.Growth.Count-1].DependencyStepIds.Clear();
        if(RoomV12GraphGenerator.Validate(sample,out _))throw new InvalidOperationException("Accepted missing dependencies");
        sample=RoomV12GraphGenerator.Generate(RoomTopologyType.Branching,3,5,123);
        sample.Nodes[0].Degree++;
        if(RoomV12GraphGenerator.Validate(sample,out _))throw new InvalidOperationException("Accepted wrong degree");
        sample=RoomV12GraphGenerator.Generate(RoomTopologyType.Ring,2,2,123);
        sample.Growth.RemoveAt(sample.Growth.Count-1);
        if(RoomV12GraphGenerator.Validate(sample,out _))throw new InvalidOperationException("Accepted incomplete growth");
        Debug.Log("[V12GraphChecks] Passed "+count+" deterministic graph cases and 3 rejection checks.");
    }
    static string Signature(RoomV12Graph g)
    {
        var s=new StringBuilder();
        foreach(var n in g.Nodes)s.Append(n.Id).Append(':').Append(n.Type).Append(':').Append(n.Degree).Append(':').Append(n.DoorIndex).Append(':').Append(n.Seed).Append(';');
        foreach(var e in g.Edges)s.Append(e.A).Append('-').Append(e.B).Append(':').Append(e.Seed).Append(';');
        foreach(var step in g.Growth)
        {
            s.Append(step.Kind).Append(':');
            foreach(int id in step.NodeIds)s.Append(id).Append(',');
            s.Append('/');
            foreach(int id in step.DependencyStepIds)s.Append(id).Append(',');
        }
        return s.ToString();
    }
}

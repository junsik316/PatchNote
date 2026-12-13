using System;
using System.Collections.Generic;
using UnityEngine;

// Region budgets are authoritative. Physical subdivision never creates
// new encounters. Validate existing ownership before committing records.
public static class RoomRegionEncounterPlanner
{
    public static bool TryAllocate(RoomSpatialHierarchy hierarchy,
        List<RoomMaker.Platform> terrain,int ruleCount,out string failure)
    {
        failure=null;
        if(hierarchy==null||terrain==null)throw new ArgumentNullException();
        if(ruleCount<0||terrain.Count!=hierarchy.PhysicalNodes.Count)
        {failure="invalid encounter input";return false;}
        var regions=new Dictionary<int,RoomSpatialHierarchy.SpatialRegion>();
        foreach(var r in hierarchy.Regions)
        {
            if(r.Id<0||r.DifficultyBudget<0||regions.ContainsKey(r.Id))
            {failure="invalid region budget";return false;}
            regions.Add(r.Id,r);
            foreach(int slot in r.EncounterSlots)
                if(slot<0||slot>=ruleCount)
                {failure="invalid encounter rule in region "+r.Id;return false;}
        }
        var owners=new Dictionary<int,int>();
        for(int i=0;i<terrain.Count;i++)
        {
            var node=hierarchy.PhysicalNodes[i];var p=terrain[i];
            if(p==null||node.Id!=i||node.SavedPlatformIndex!=i)
            {failure="invalid encounter platform mapping";return false;}
            var memberships=new HashSet<int>(node.RegionIds);
            if(memberships.Count!=node.RegionIds.Count||
                !memberships.SetEquals(p.terrainRegionIds)||
                p.terrainRegionIds.Count!=memberships.Count)
            {failure="inconsistent encounter membership";return false;}
            foreach(int id in memberships)
                if(!regions.TryGetValue(id,out var member)||!member.PhysicalNodeIds.Contains(i))
                {failure="missing reciprocal region membership";return false;}
            int owner=node.CombatOwnerRegionId;
            if(owner<0)
            {
                if(p.enemyRuleSlots.Count!=0||p.elements.Contains(RoomMaker.Platform.PlatformElement.Enemy))
                {failure="unowned encounter on platform "+i;return false;}
                continue;
            }
            if(node.TransitionConnectionId>=0||!memberships.Contains(owner)||
                !regions.TryGetValue(owner,out var r)||!r.IsCombat||owners.ContainsKey(owner)||
                r.Role==TerrainNodeRole.Start||r.Role==TerrainNodeRole.Door||
                p.type!=RoomMaker.Platform.PlatformType.Normal)
            {failure="invalid or duplicate encounter owner "+owner;return false;}
            if(p.enemyRuleSlots.Count!=r.EncounterSlots.Count)
            {failure="encounter slot count mismatch "+owner;return false;}
            for(int j=0;j<p.enemyRuleSlots.Count;j++)
                if(p.enemyRuleSlots[j]!=r.EncounterSlots[j])
                {failure="encounter slot mismatch "+owner;return false;}
            int markers=0;
            foreach(var element in p.elements)
                if(element==RoomMaker.Platform.PlatformElement.Enemy)markers++;
            if(markers!=1){failure="invalid encounter marker "+owner;return false;}
            owners.Add(owner,i);
        }
        var records=new List<RoomSpatialHierarchy.RegionEncounterAllocation>();
        var ordered=new List<RoomSpatialHierarchy.SpatialRegion>(hierarchy.Regions);
        ordered.Sort((a,b)=>a.Id.CompareTo(b.Id));
        foreach(var r in ordered)
        {
            var members=new HashSet<int>();
            foreach(int id in r.PhysicalNodeIds)
                if(id<0||id>=terrain.Count||!members.Add(id)||
                    !hierarchy.PhysicalNodes[id].RegionIds.Contains(r.Id))
                {failure="invalid region physical membership "+r.Id;return false;}
            if(members.Count==0){failure="empty encounter region "+r.Id;return false;}
            var record=new RoomSpatialHierarchy.RegionEncounterAllocation
                {RegionId=r.Id,DifficultyBudget=r.DifficultyBudget};
            if(r.IsCombat)
            {
                if(!owners.TryGetValue(r.Id,out int id)||r.Demand==null)
                {failure="missing combat owner "+r.Id;return false;}
                var surface=RoomTerrainGeometry.EncounterSurface(terrain[id]);
                int required=Mathf.Max(r.EncounterSlots.Count*4+4,
                    Mathf.Max(r.Demand.CombatSurfaceWidth,r.Demand.ContinuousCombatWidth));
                // The existing spawner uses the highest contiguous plateau.
                // Record only its intersection with the owner's region.
                RectInt best=default(RectInt);
                foreach(var cell in r.Cells)
                {
                    if(surface.TopY<cell.yMin||surface.TopY>=cell.yMax)continue;
                    int lo=Mathf.Max(surface.MinX,cell.xMin);
                    int hi=Mathf.Min(surface.MaxX,cell.xMax);
                    if(hi-lo>best.width)best=new RectInt(lo,surface.TopY,hi-lo,1);
                }
                if(best.width<required)
                {failure="insufficient combat surface "+r.Id;return false;}
                record.PhysicalNodeId=id;record.CombatSurface=best;
                record.EncounterSlots.AddRange(r.EncounterSlots);
            }
            records.Add(record);
        }
        // Atomic replacement also makes replay idempotent.
        hierarchy.EncounterAllocations.Clear();
        hierarchy.EncounterAllocations.AddRange(records);
        return true;
    }
}

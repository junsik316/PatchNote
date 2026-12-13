using System;
using UnityEngine;

// Spatial alternatives only. Never contracts the logical graph or creates
// a physical platform. Adjacent pairs are evaluated independently so that
// a later selector can resolve competing alternatives.
public static class RoomSharedTerrainPlanner
{
    public static void Analyze(RoomSpatialHierarchy hierarchy,int headClearance)
    {
        if(hierarchy==null)throw new ArgumentNullException(nameof(hierarchy));
        if(hierarchy.PhysicalNodes.Count!=0||hierarchy.Links.Count!=0)
            throw new InvalidOperationException("Analyze before physical realization.");
        hierarchy.SharedTerrainCandidates.Clear();
        int height=Mathf.Max(2,headClearance+1);
        foreach(var a in hierarchy.Regions)
        {
            if(Terminal(a)||!a.SharedWindowFeasible||a.Cells.Count!=1)continue;
            foreach(var pa in a.Ports)
            {
                if(pa.TargetRegionId<=a.Id||pa.Kind==RoomSpatialHierarchy.PortKind.Unresolved||
                    pa.ConnectionId<0)continue;
                var b=hierarchy.Regions.Find(r=>r.Id==pa.TargetRegionId);
                if(b==null||Terminal(b)||!b.SharedWindowFeasible||b.Cells.Count!=1)continue;
                var pb=b.Ports.Find(p=>p.TargetRegionId==a.Id);
                if(pb==null||pb.ConnectionId!=pa.ConnectionId||pb.Kind!=pa.Kind)continue;
                // Current physical data contract has one combat owner.
                // Two independent encounters cannot yet share one surface.
                if(a.IsCombat&&b.IsCombat)continue;
                RectInt ac=a.Cells[0],bc=b.Cells[0];
                RectInt common=RoomRegionOverlapPlanner.Intersect(ac,bc);
                if(common.width<=0||common.height<=0)continue;
                int wa=RequiredWidth(a),wb=RequiredWidth(b);
                int combat=Mathf.Max(a.Demand.ContinuousCombatWidth,b.Demand.ContinuousCombatWidth);
                int owner=a.IsCombat?a.Id:b.IsCombat?b.Id:-1;
                float ratio=common.width*(float)common.height/
                    Mathf.Max(1f,Mathf.Min(ac.width*(float)ac.height,bc.width*(float)bc.height));
                RectInt surface=default(RectInt);
                var kind=RoomSpatialHierarchy.SharedTerrainKind.Compound;
                // A flat continuous surface must have a common vertical
                // band and satisfy BOTH local horizontal capacities.
                if(common.height>=height&&common.width>=Mathf.Max(wa,wb))
                {
                    surface=common;
                    kind=RoomSpatialHierarchy.SharedTerrainKind.CommonSurface;
                }
                else if(common.height>=height&&ac.width>=wa&&bc.width>=wb)
                {
                    int x=Mathf.Min(ac.xMin,bc.xMin);
                    surface=new RectInt(x,common.yMin,
                        Mathf.Max(ac.xMax,bc.xMax)-x,common.height);
                    kind=RoomSpatialHierarchy.SharedTerrainKind.SpanningSurface;
                }
                // A compound candidate reserves each member's own window.
                // It still needs bridge/jump generation and full validation.
                if(kind==RoomSpatialHierarchy.SharedTerrainKind.Compound)
                {
                    if(ac.width<wa||bc.width<wb||ac.height<height||bc.height<height)continue;
                }
                else
                {
                    // Never reserve a continuous strip through a third
                    // region that has no required connection to either member.
                    bool conflict=false;
                    foreach(var other in hierarchy.Regions)
                    {
                        if(other.Id==a.Id||other.Id==b.Id)continue;
                        if(a.Ports.Exists(p=>p.TargetRegionId==other.Id)&&
                           b.Ports.Exists(p=>p.TargetRegionId==other.Id))continue;
                        foreach(var c in other.Cells)if(surface.Overlaps(c)){conflict=true;break;}
                        if(conflict)break;
                    }
                    if(conflict)continue;
                }
                hierarchy.SharedTerrainCandidates.Add(new RoomSpatialHierarchy.SharedTerrainCandidate
                {
                    ConnectionId=pa.ConnectionId,RegionA=a.Id,RegionB=b.Id,Kind=kind,
                    SurfaceWindow=surface,RegionAWindow=ac,RegionBWindow=bc,
                    RequiredCombatWidth=combat,CombatOwnerRegionId=owner,OverlapRatio=ratio,
                    CoversAllPorts=kind!=RoomSpatialHierarchy.SharedTerrainKind.Compound&&
                        CoversPorts(a,surface)&&CoversPorts(b,surface)
                });
            }
        }
        hierarchy.SharedTerrainCandidates.Sort((a,b)=>a.ConnectionId.CompareTo(b.ConnectionId));
    }

    static int RequiredWidth(RoomSpatialHierarchy.SpatialRegion r)
        =>Mathf.Max(r.Demand.MinimumLandingWidth,
            Mathf.Max(r.Demand.PortLandingWidth,r.Demand.ContinuousCombatWidth));

    static bool Terminal(RoomSpatialHierarchy.SpatialRegion r)
        =>r.Role==TerrainNodeRole.Door||r.Role==TerrainNodeRole.Start;

    static bool CoversPorts(RoomSpatialHierarchy.SpatialRegion region,RectInt surface)
    {
        foreach(var p in region.Ports)
            if(p.Kind==RoomSpatialHierarchy.PortKind.Unresolved||
                !RoomRegionOverlapPlanner.Intersect(surface,p.LandingArea).Equals(p.LandingArea))
                return false;
        return true;
    }
}

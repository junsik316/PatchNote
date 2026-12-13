using System;
using System.Collections.Generic;
using UnityEngine;

// Resolves route windows into region space, not into platforms.
// Overlap never creates an unrequested logical connection.
public static class RoomRegionOverlapPlanner
{
    public static void Resolve(RoomSpatialHierarchy hierarchy)
    {
        if(hierarchy==null)throw new ArgumentNullException(nameof(hierarchy));
        RoomRegionPortPlanner.Reset(hierarchy);
        hierarchy.Overlaps.Clear();
        hierarchy.MissingSharedRegions=0;
        hierarchy.UnrelatedOverlapArea=0;
        var windows=new Dictionary<int,List<RectInt>>();
        foreach(var region in hierarchy.Regions)
        {
            if(region.Demand==null)throw new InvalidOperationException("Region demand missing.");
            windows.Add(region.Id,new List<RectInt>());
        }
        foreach(var route in hierarchy.Routes)
        {
            if(route.SpaceSamples.Count!=route.RegionIds.Count)
                throw new InvalidOperationException("Plan route space first.");
            foreach(var sample in route.SpaceSamples)windows[sample.RegionId].Add(sample.Window);
        }
        foreach(var region in hierarchy.Regions)
        {
            var samples=windows[region.Id];
            if(samples.Count==0)
            {
                if(region.RouteIds.Count!=0||region.Cells.Count!=1)
                    throw new InvalidOperationException("Missing isolated region space.");
                region.SharedWindowFeasible=Fits(region.Cells[0],region.Demand);
                if(!region.SharedWindowFeasible)hierarchy.MissingSharedRegions++;
                continue;
            }
            RectInt common=samples[0];
            for(int i=1;i<samples.Count;i++)common=Intersect(common,samples[i]);
            region.Cells.Clear();
            region.SharedWindowFeasible=Fits(common,region.Demand);
            if(region.SharedWindowFeasible)
            {
                // One spatial region is owned once, even if many routes
                // converge here. Use their common capacity, not their sum.
                region.Cells.Add(common);
                if(samples.Count>1)hierarchy.Overlaps.Add(new RoomSpatialHierarchy.SpatialOverlap
                {RegionA=region.Id,RegionB=region.Id,Kind=RoomSpatialHierarchy.OverlapKind.SharedRegion,Cells=common});
            }
            else
            {
                // Keep the unresolved windows for diagnostics, but do not
                // manufacture a feasible common rectangle from their union.
                hierarchy.MissingSharedRegions++;
                foreach(var window in samples)if(!region.Cells.Contains(window))region.Cells.Add(window);
            }
        }
        for(int i=0;i<hierarchy.Regions.Count;i++)
        for(int j=i+1;j<hierarchy.Regions.Count;j++)
        {
            var a=hierarchy.Regions[i];var b=hierarchy.Regions[j];
            bool adjacent=a.Ports.Exists(p=>p.TargetRegionId==b.Id);
            var intersections=new HashSet<RectInt>();
            foreach(var ac in a.Cells)foreach(var bc in b.Cells)
            {
                var overlap=Intersect(ac,bc);
                if(overlap.width<=0||overlap.height<=0||!intersections.Add(overlap))continue;
                hierarchy.Overlaps.Add(new RoomSpatialHierarchy.SpatialOverlap
                {RegionA=a.Id,RegionB=b.Id,Cells=overlap,
                    Kind=adjacent?RoomSpatialHierarchy.OverlapKind.AdjacentRegions:
                        RoomSpatialHierarchy.OverlapKind.UnrelatedRegions});
                if(!adjacent)hierarchy.UnrelatedOverlapArea+=overlap.width*overlap.height;
            }
        }
    }

    // Bounded deterministic selection among independent route seeds.
    // Unresolved shared windows dominate overlap cost. Adjacent overlaps
    // are permitted candidates, not proof of physical connectivity.
    public static void PlanBest(RoomTerrainGraph graph,RoomSpatialHierarchy hierarchy,
        float safeReach,int safeRise,int variants=6)
    {
        int best=0,bestMissing=int.MaxValue,bestOverlap=int.MaxValue;
        for(int variant=0;variant<Mathf.Clamp(variants,1,12);variant++)
        {
            RoomRouteSpacePlanner.Plan(graph,hierarchy,safeReach,safeRise,variant);
            Resolve(hierarchy);
            int missing=hierarchy.MissingSharedRegions,overlap=hierarchy.UnrelatedOverlapArea;
            if(missing<bestMissing||(missing==bestMissing&&overlap<bestOverlap))
            {best=variant;bestMissing=missing;bestOverlap=overlap;}
        }
        RoomRouteSpacePlanner.Plan(graph,hierarchy,safeReach,safeRise,best);
        Resolve(hierarchy);
        hierarchy.SelectedLayoutVariant=best;
    }

    static bool Fits(RectInt r,RoomRegionDemand d)
        =>r.width>=d.MinimumWidth&&r.height>=d.MinimumHeight;

    public static RectInt Intersect(RectInt a,RectInt b)
    {
        int x=Mathf.Max(a.xMin,b.xMin),y=Mathf.Max(a.yMin,b.yMin);
        return new RectInt(x,y,Mathf.Max(0,Mathf.Min(a.xMax,b.xMax)-x),
            Mathf.Max(0,Mathf.Min(a.yMax,b.yMax)-y));
    }
}

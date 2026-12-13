using System;
using System.Collections.Generic;
using UnityEngine;

// Pure spatial route planning. Centers are samples of a route corridor,
// not physical landing sites. Shared samples remain independent until the
// overlap/junction stage; no Platform or collision state is created.
public static class RoomRouteSpacePlanner
{
    public static void Plan(RoomTerrainGraph graph, RoomSpatialHierarchy hierarchy,
        float safeReach, int safeRise, int variant = 0)
    {
        if(graph==null||hierarchy==null)throw new ArgumentNullException();
        var regions=new Dictionary<int,RoomSpatialHierarchy.SpatialRegion>();
        foreach(var r in hierarchy.Regions)
        {
            if(r.Demand==null)throw new InvalidOperationException("Calculate region demands first.");
            regions.Add(r.Id,r);
        }
        RoomRegionPortPlanner.Reset(hierarchy);
        hierarchy.Overlaps.Clear();
        hierarchy.MissingSharedRegions=0;
        hierarchy.UnrelatedOverlapArea=0;
        hierarchy.SelectedLayoutVariant=-1;
        float gap=Mathf.Max(2f,safeReach*.35f);
        float rise=Mathf.Max(1,safeRise);
        var positions=new Dictionary<int,Vector2>();
        var rng=new SeededRandom(SeedUtility.Attempt(graph.LayoutSeed,variant));
        float rotation=(float)rng.NextDouble()*Mathf.PI*2f;
        float aspect=variant%3==1?1.25f:variant%3==2?.85f:1f;
        int doors=graph.Context.DoorCount;
        float total=0,maxLength=0;int count=0;
        foreach(var route in hierarchy.Routes)
        {
            route.SpaceSamples.Clear();route.CorridorCells.Clear();
            route.PreferredLength=Length(route,regions,gap);
            if(route.Kind==TerrainRouteKind.Chord)continue;
            total+=route.PreferredLength;maxLength=Mathf.Max(maxLength,route.PreferredLength);count++;
        }
        // Seed route endpoints from spatial demand rather than physical
        // geometry. Layout variants are deterministic and independently reproducible.
        if(doors==0)positions[graph.EntryNodeId]=Vector2.zero;
        else if(doors==1)
        {
            positions[graph.EntryNodeId]=Vector2.zero;
            positions[0]=new Vector2(maxLength,0);
        }
        else if(graph.Topology==RoomTopologyType.Separate&&graph.CenterNodeId<0)
        {
            float x=0;positions[0]=Vector2.zero;
            foreach(var route in hierarchy.Routes)
            {
                x+=route.PreferredLength;
                positions[route.RegionIds[route.RegionIds.Count-1]]=new Vector2(x,0);
            }
        }
        else
        {
            bool ring=graph.Topology==RoomTopologyType.Ring||graph.Topology==RoomTopologyType.ChordedRing;
            float radius=ring?Mathf.Max(maxLength*.5f,total/(2*Mathf.PI)):
                Mathf.Max(maxLength,total/Mathf.Max(1,count));
            int spokes=graph.CenterNodeId>=0&&graph.CenterNodeId<doors?doors-1:doors;
            int index=0;
            for(int i=0;i<doors;i++)
            {
                if(i==graph.CenterNodeId)continue;
                float angle=rotation+2*Mathf.PI*index++/Mathf.Max(1,spokes);
                positions[i]=new Vector2(Mathf.Cos(angle)*radius*aspect,Mathf.Sin(angle)*radius/aspect);
            }
            if(graph.CenterNodeId>=0)positions[graph.CenterNodeId]=Vector2.zero;
        }
        // Non-chord corridors establish the reference position of interior
        // attachment regions before the chord is planned.
        for(int pass=0;pass<2;pass++)
        foreach(var route in hierarchy.Routes)
        {
            if((route.Kind==TerrainRouteKind.Chord)!=(pass==1))continue;
            var ids=route.RegionIds;
            if(ids.Count==0)continue;
            if(!positions.TryGetValue(ids[0],out var a)||
                !positions.TryGetValue(ids[ids.Count-1],out var b))
                throw new InvalidOperationException("Route endpoint not planned.");
            float distance=0;
            Vector2 delta=b-a;
            Vector2 normal=delta.sqrMagnitude>.001f?new Vector2(-delta.y,delta.x).normalized:Vector2.up;
            float bend=0;
            if(route.Kind==TerrainRouteKind.Ring)
            {
                // Opposite two-door arcs must use opposite world-space sides.
                float sign=doors==2?1f:Vector2.Dot((a+b)*.5f,normal)>=0?1f:-1f;
                bend=sign*Mathf.Max(rise,delta.magnitude*.22f);
            }
            for(int k=0;k<ids.Count;k++)
            {
                var d=regions[ids[k]].Demand;
                if(k>0)distance+=Spacing(regions[ids[k-1]].Demand,d,gap);
                float t=route.PreferredLength>0?distance/route.PreferredLength:0;
                Vector2 center=Vector2.Lerp(a,b,t)+normal*bend*Mathf.Sin(Mathf.PI*t);
                if(k==0)center=a;else if(k==ids.Count-1)center=b;
                var window=Centered(center,d.PreferredWidth,d.PreferredHeight);
                route.SpaceSamples.Add(new RoomSpatialHierarchy.RouteSpaceSample
                {RegionId=ids[k],Center=center,Window=window});
                if(!positions.ContainsKey(ids[k]))positions.Add(ids[k],center);
                route.CorridorCells.Add(window);
                if(k>0)
                {
                    var prev=route.SpaceSamples[k-1];
                    // Rectangular swept corridor bound, to be refined by
                    // the later overlap stage. It is not a solid rectangle.
                    route.CorridorCells.Add(Union(prev.Window,window));
                }
            }
        }
        // A zero-door room has no route but still needs a spatial seed.
        foreach(var region in hierarchy.Regions)
        {
            region.Cells.Clear();
            region.SharedWindowFeasible=false;
            if(region.RouteIds.Count==0)
                region.Cells.Add(Centered(positions.TryGetValue(region.Id,out var p)?p:Vector2.zero,
                    region.Demand.PreferredWidth,region.Demand.PreferredHeight));
        }
    }

    static float Spacing(RoomRegionDemand a,RoomRegionDemand b,float gap)
        =>(a.PreferredWidth+b.PreferredWidth)*.5f+gap;

    static float Length(RoomSpatialHierarchy.SpatialRoute route,
        Dictionary<int,RoomSpatialHierarchy.SpatialRegion> regions,float gap)
    {
        float length=0;
        for(int i=1;i<route.RegionIds.Count;i++)
            length+=Spacing(regions[route.RegionIds[i-1]].Demand,regions[route.RegionIds[i]].Demand,gap);
        return length;
    }

    static RectInt Centered(Vector2 center,int width,int height)
        =>new RectInt(Mathf.RoundToInt(center.x-width*.5f),
            Mathf.RoundToInt(center.y-height*.5f),width,height);

    static RectInt Union(RectInt a,RectInt b)
    {
        int x=Mathf.Min(a.xMin,b.xMin),y=Mathf.Min(a.yMin,b.yMin);
        return new RectInt(x,y,Mathf.Max(a.xMax,b.xMax)-x,Mathf.Max(a.yMax,b.yMax)-y);
    }
}

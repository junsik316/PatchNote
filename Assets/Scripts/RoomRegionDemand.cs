using System;
using System.Collections.Generic;
using UnityEngine;

// Planning quantities in tiles, independent of physical platform count.
// These are conservative sizing priors, not a proof of movement feasibility.
[Serializable]
public sealed class RoomRegionDemand
{
    public int MinimumWidth, MinimumHeight;
    public int PreferredWidth, PreferredHeight;
    public int MinimumLandingWidth;
    public int PortCount, PortLandingWidth;
    public int CombatSurfaceWidth, ContinuousCombatWidth;
    public int PreferredRelief;
    public int MinimumArea => MinimumWidth * MinimumHeight;
    public int PreferredArea => PreferredWidth * PreferredHeight;
}

public static class RoomRegionDemandPlanner
{
    // encounterWidths already include archetype-specific movement space,
    // formation spacing and body occupancy from the existing encounter rules.
    // Port capacity is spread over two sides and optional levels, not summed
    // into the width of one mandatory platform.
    public static void Calculate(RoomSpatialHierarchy hierarchy, int[] encounterWidths,
        int landingWidth, int safeRise, float safeReach, int headClearance,
        int doorWidth, int startWidth, int entryWidth, int edgeMargin)
    {
        if(hierarchy==null)throw new ArgumentNullException(nameof(hierarchy));
        if(encounterWidths==null)throw new ArgumentNullException(nameof(encounterWidths));
        int landing=Mathf.Max(3,landingWidth);
        int rise=Mathf.Max(1,safeRise);
        int head=Mathf.Max(1,headClearance);
        int portWidth=Mathf.Max(landing,entryWidth);
        int margin=Mathf.Max(0,edgeMargin);
        int travelGap=Mathf.Max(1,Mathf.FloorToInt(Mathf.Max(0f,safeReach)*.35f));
        foreach(var region in hierarchy.Regions)
        {
            int degree=region.Ports.Count;
            int combat=0;
            foreach(int id in region.LogicalNodeIds)
            {
                if(id<0||id>=encounterWidths.Length)
                    throw new ArgumentException("Missing logical encounter width.");
                combat+=Mathf.Max(0,encounterWidths[id]);
            }
            if(region.IsCombat)combat=Mathf.Max(combat,region.EncounterSlots.Count*4+4);
            else combat=0;
            bool terminal=region.Role==TerrainNodeRole.Door||region.Role==TerrainNodeRole.Start;
            int terminalWidth=region.Role==TerrainNodeRole.Door?doorWidth:
                region.Role==TerrainNodeRole.Start?startWidth:0;
            int relief=0;
            if(!terminal)
            {
                int unit=Mathf.Clamp(1+region.DifficultyBudget/2,1,rise);
                switch(region.TerrainType)
                {
                    case PlannedTerrainType.Hill:
                    case PlannedTerrainType.Valley: relief=unit;break;
                    case PlannedTerrainType.Terrace:
                    case PlannedTerrainType.Uneven: relief=2*unit;break;
                }
            }
            int levels=terminal?1:Mathf.Clamp((degree+1)/2,1,3);
            int portSpan=degree==0?0:Mathf.CeilToInt(degree/(float)(2*levels))*portWidth+margin;
            int width=Mathf.Max(landing,Mathf.Max(terminalWidth,Mathf.Max(combat,portSpan)));
            int height=head+2;
            if(!terminal)height+=relief+Mathf.Max(0,levels-1)*(head+1);
            region.Demand=new RoomRegionDemand
            {
                MinimumWidth=width,
                MinimumHeight=height,
                PreferredWidth=width+2*margin+(terminal?0:travelGap),
                PreferredHeight=height+(terminal?0:Mathf.Max(1,rise/2)),
                MinimumLandingWidth=landing,
                PortCount=degree,
                PortLandingWidth=portWidth,
                CombatSurfaceWidth=combat,
                // Until encounters can be distributed by archetype, retain
                // the legacy contiguous combat surface as a safe requirement.
                ContinuousCombatWidth=combat,
                PreferredRelief=relief
            };
        }
    }
}

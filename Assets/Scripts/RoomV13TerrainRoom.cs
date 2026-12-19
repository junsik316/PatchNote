using System;

public static class RoomV13TerrainRoom
{
    public static RoomV13TerrainRoute Build(RoomV13CompositionResult room,V13Motion body,V13TerrainPolicy policy)
    {
        if(room==null || room.AuthoredBoss || room.Graph==null ||
           room.Graph.Version!=RoomV12Graph.RouteSchemaVersion)
            throw new ArgumentException("A generated route graph is required.");
        return RoomV13ReservedTerrain.Build(room,body,policy);
    }

}

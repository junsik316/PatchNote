using System.Collections.Generic;
using UnityEngine;

[System.Serializable]
public class RoomData
{
    public MapTree.Node node;
    public int roomId = -1;
    public int roomSeed;
    public RoomGraphGenerationContext graphContext;
    public RoomTerrainGraph terrainGraph; // logical plan; layoutType tells whether realized
    // Optional v11 hierarchy. Null for older layouts and failed attempts.
    public RoomSpatialHierarchy spatialHierarchy;
    public int graphPlacementAttempt = -1;
    public int graphPlacementVersion;
    public string graphPlacementFailure;

    // 방 생성 여부
    public bool isGenerated = false;
    public bool isCleared = false;

    // 재방문 시 방 크기와 패턴을 다시 추첨하지 않는다.
    public Vector2Int roomSize;

    // Solid floor row after room compaction. Defaults to 0 for old rooms.
    public int floorTileY;
    public RoomMaker.RoomLayoutType layoutType;

    // Stable platform indices in the saved room layout; collected once per run.
    public List<int> collectedRewardPlatforms = new List<int>();

    // 방의 플랫폼 정보
    public List<RoomMaker.Platform> platforms =
        new List<RoomMaker.Platform>();
}
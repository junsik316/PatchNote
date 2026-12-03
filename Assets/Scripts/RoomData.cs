using System.Collections.Generic;
using UnityEngine;

[System.Serializable]
public class RoomData
{
    public MapTree.Node node;

    // 방 생성 여부
    public bool isGenerated = false;
    public bool isCleared = false;

    // 재방문 시 방 크기와 패턴을 다시 추첨하지 않는다.
    public Vector2Int roomSize;

    // Solid floor row after room compaction. Defaults to 0 for old rooms.
    public int floorTileY;
    public RoomMaker.RoomLayoutType layoutType;

    // 방의 플랫폼 정보
    public List<RoomMaker.Platform> platforms =
        new List<RoomMaker.Platform>();
}
using System.Collections.Generic;
using UnityEngine;

[System.Serializable]
public class RoomData
{
    public MapTree.Node node;

    // Immutable identity for this room during a run; layouts may be rebuilt.
    public int roomSeed;

    // 방 생성 여부
    public bool isGenerated = false;
    public bool isCleared = false;

    // Cached layout for fast re-entry. The seed permits deterministic rebuilding.
    public Vector2Int roomSize;
    public float generatedGravity;
    public bool v15Requested;
    public V15RoomLayout v15Layout;

    // Solid floor row after room compaction. Defaults to 0 for old rooms.
    public int floorTileY;
    public RoomMaker.RoomLayoutType layoutType;

    // Logical large islands, fixed before content assignment / realization.
    // These are not indices into platforms (which includes legacy geometry).
    public bool largePlatformPlanCreated;
    public List<RoomPlatformPlanner.LargePlatformSlot> largePlatformSlots =
        new List<RoomPlatformPlanner.LargePlatformSlot>();

    // Content manifest, independent of the movement profile.
    public bool contentPlanned;
    public List<int> enemyContentRules = new List<int>();
    public List<string> structureContentKinds = new List<string>();
    public List<int> collectedRewardIds = new List<int>();

    // Stable platform indices in the saved room layout; collected once per run.
    public List<int> collectedRewardPlatforms = new List<int>();

    // 방의 플랫폼 정보
    public List<RoomMaker.Platform> platforms =
        new List<RoomMaker.Platform>();
}
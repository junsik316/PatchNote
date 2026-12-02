using UnityEngine;

// A door is an interaction point, NOT an automatic room-transition trigger.
// The destination and source are passed by RoomMaker on each room render.
[RequireComponent(typeof(Collider2D))]
public class Door : MonoBehaviour
{
    public bool isOpen = false;
    public MapTree.Node targetRoom;

    private MapTree.Node sourceRoom;
    private MapManager mapManager;
    private Collider2D doorCollider;
    private SpriteRenderer doorSprite;
    private Playercontroller nearbyPlayer;

    public MapTree.Node SourceRoom => sourceRoom;

    private void Awake()
    {
        doorCollider = GetComponent<Collider2D>();
        doorSprite = GetComponent<SpriteRenderer>();
        UpdateDoor();
    }

    public void Initialize(MapTree.Node source, MapTree.Node target, MapManager manager)
    {
        sourceRoom = source;
        targetRoom = target;
        mapManager = manager;
        UpdateDoor();
    }

    public void OpenDoor()
    {
        isOpen = true;
        UpdateDoor();
    }

    public void CloseDoor()
    {
        isOpen = false;
        UpdateDoor();
    }

    private void UpdateDoor()
    {
        if (doorCollider != null)
        {
            doorCollider.enabled = true;
            doorCollider.isTrigger = true;
        }

        if (doorSprite != null)
        {
            Color color = doorSprite.color;
            color.a = isOpen ? 0.4f : 1f;
            doorSprite.color = color;
        }
    }

    public bool IsPlayerInRange(Playercontroller player)
    {
        return player != null && nearbyPlayer == player &&
            mapManager != null && mapManager.currentNode == sourceRoom;
    }

    // Return true when Space belongs to this door, even when a brief
    // transition cooldown is active, so Space cannot accidentally jump.
    public bool TryInteract(Playercontroller player)
    {
        if (!IsPlayerInRange(player) || !isOpen || targetRoom == null)
            return false;

        mapManager.TryTravelThroughDoor(this, player);
        return true;
    }

    private void OnTriggerEnter2D(Collider2D other)
    {
        RegisterNearbyPlayer(other);
    }

    private void OnTriggerStay2D(Collider2D other)
    {
        // Also registers players teleported directly onto a doorway platform.
        RegisterNearbyPlayer(other);
    }

    private void RegisterNearbyPlayer(Collider2D other)
    {
        Playercontroller player = other.GetComponentInParent<Playercontroller>();
        if (player == null || mapManager == null || sourceRoom != mapManager.currentNode)
            return;

        nearbyPlayer = player;
        player.SetNearbyDoor(this);
    }

    private void OnTriggerExit2D(Collider2D other)
    {
        Playercontroller player = other.GetComponentInParent<Playercontroller>();
        if (player == null || nearbyPlayer != player)
            return;

        player.ClearNearbyDoor(this);
        nearbyPlayer = null;
    }

    private void OnDisable()
    {
        if (nearbyPlayer != null)
            nearbyPlayer.ClearNearbyDoor(this);
        nearbyPlayer = null;
    }

    private void OnDestroy()
    {
        if (nearbyPlayer != null)
            nearbyPlayer.ClearNearbyDoor(this);
    }

    private static string GetDestinationLabel(MapTree.NodeType type)
    {
        switch (type)
        {
            case MapTree.NodeType.hard: return "어려운 방";
            case MapTree.NodeType.elite: return "엘리트 방";
            case MapTree.NodeType.reward: return "보상 방";
            case MapTree.NodeType.boss: return "보스 방";
            default: return "일반 방";
        }
    }

    // Immediate-mode HUD avoids requiring a new Canvas or prefab reference.
    private void OnGUI()
    {
        if (nearbyPlayer == null || !nearbyPlayer.IsNearbyDoor(this) ||
            mapManager == null || mapManager.currentNode != sourceRoom ||
            targetRoom == null)
            return;

        string message = isOpen
            ? "[Space] " + GetDestinationLabel(targetRoom.type) + "으로 이동"
            : "잠긴 문 - 방의 적을 모두 처치하세요";

        float boxWidth = 310f;
        Rect box = new Rect((Screen.width - boxWidth) * 0.5f,
            Screen.height * 0.74f, boxWidth, 42f);
        GUI.Box(box, message);
    }
}

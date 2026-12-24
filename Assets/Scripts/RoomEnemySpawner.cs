
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Tilemaps;

public enum EnemyRoomType
{
    Common,
    Hard,
    Elite,
    Reward,
    Boss
}

[Serializable]
public class EnemySpawnEntry
{
    public EnemyRoomType roomType;
    public EnemyController enemyPrefab;
    public EnemyArchetype archetype = EnemyArchetype.Chaser;

    [Min(0)]
    public int count = 1;
}

public class RoomEnemySpawner : MonoBehaviour
{
    [Header("노드별 적 생성 설정")]
    public List<EnemySpawnEntry> spawnRules =
        new List<EnemySpawnEntry>();

    [Header("보스 방 크기 참조")]
    public RoomMaker roomMaker;

    [Header("생성 위치")]
    public float spawnYOffset = 1f;

    [Min(0)]
    public int edgePadding = 1;

    [Header("Platform formation prototype")]
    [Min(0.1f)] public float formationGap = 0.35f;
    [Min(0.01f)] public float formationCloseSpeed = 0.5f;
    [Min(0f)] public float formationGrace = 0.65f;
    private readonly Dictionary<RoomMaker.Platform, EnemyFormation> formations =
        new Dictionary<RoomMaker.Platform, EnemyFormation>();
    private int nextFormationId;
    private GameObject v15BattleRoot;

    [Header("생성된 적의 부모")]
    public Transform enemyContainer;
    public bool useAnimatedEnemyArt = true;

    private List<EnemyController> spawnedEnemies =
        new List<EnemyController>();
    // 현재 방의 모든 적이 죽으면 발생
    public event Action AllEnemiesDefeated;

    // 현재 방에 적 생성
    public int StageNumber { get; private set; } = 1;

    public void SpawnEnemies(
        MapTree.Node node,
        List<RoomMaker.Platform> platforms,
        Tilemap tilemap,
        Transform player,
        int stageNumber = 1)
    {
        StageNumber = Mathf.Max(1, stageNumber);
        if (node == null)
        {
            ClearEnemies();
            Debug.LogWarning("적 생성에 필요한 정보가 없습니다.");
            return;
        }

        using (new GenerationSeed.Scope(
            GenerationSeed.Derive(node.roomSeed, GenerationSeed.Stream.EnemySpawn)))
        {
            SpawnEnemiesCore(node, platforms, tilemap, player);
        }
    }

    private void SpawnEnemiesCore(
        MapTree.Node node,
        List<RoomMaker.Platform> platforms,
        Tilemap tilemap,
        Transform player)
    {
        // 이전 방의 적 제거
        ClearEnemies();

        if (node == null || platforms == null ||
            tilemap == null || player == null)
        {
            Debug.LogWarning("적 생성에 필요한 정보가 없습니다.");
            return;
        }

        if (roomMaker != null && roomMaker.ActiveV15 != null)
        {
            SpawnV15Enemies(player);
            return;
        }

        // 노드 종류 확인
        if (!Enum.TryParse(
            node.type.ToString(),
            true,
            out EnemyRoomType roomType))
        {
            Debug.Log("적 생성 규칙이 없는 노드입니다.");
            return;
        }

        // 보스 전투장은 플랫폼이 없다. 일반 플랫폼 스폰과 분리한다.
        if (roomType == EnemyRoomType.Boss)
        {
            SpawnBossOnFloor(node, tilemap, player);
            return;
        }

        // New room snapshots carry the actual planned rule slots.
        bool hasPlan = platforms.Exists(p => p.enemyRuleSlots != null &&
            p.enemyRuleSlots.Count > 0);
        if (hasPlan)
        {
            foreach (RoomMaker.Platform p in platforms)
            {
                if (p.enemyRuleSlots == null) continue;
                int n = p.enemyRuleSlots.Count;
                for (int i = 0; i < n; i++)
                {
                    int index = p.enemyRuleSlots[i];
                    if (index < 0 || index >= spawnRules.Count ||
                        spawnRules[index].enemyPrefab == null ||
                        spawnRules[index].roomType != roomType)
                    {
                        Debug.LogError("Invalid saved encounter rule slot.", this);
                        continue;
                    }
                    EnemySpawnEntry rule = spawnRules[index];
                    int min = p.Bounds.xMin + edgePadding;
                    int max = Mathf.Max(min, p.Bounds.xMax - 1 - edgePadding);
                    int x = Mathf.RoundToInt(Mathf.Lerp(min, max,
                        (i + 0.5f) / n));
                    SpawnEnemy(rule.enemyPrefab, rule.archetype, p, tilemap, player, x);
                }
            }
            return;
        }

        // 적을 생성할 수 있는 플랫폼 찾기
        List<RoomMaker.Platform> enemyPlatforms =
            new List<RoomMaker.Platform>();

        foreach (RoomMaker.Platform platform in platforms)
        {
            // 시작 플랫폼 제외
            if (platform == platforms[0])
                continue;

            // 문 플랫폼 제외
            if (platform.type !=
                RoomMaker.Platform.PlatformType.Normal)
                continue;

            // Enemy 요소가 있는 플랫폼만 사용
            if (!platform.elements.Contains(
                RoomMaker.Platform.PlatformElement.Enemy))
                continue;

            enemyPlatforms.Add(platform);
        }

        if (enemyPlatforms.Count == 0)
        {
            Debug.Log("적을 배치할 플랫폼이 없습니다.");
            return;
        }

        // 노드 종류에 해당하는 생성 규칙 적용
        foreach (EnemySpawnEntry rule in spawnRules)
        {
            if (rule.roomType != roomType)
                continue;

            if (rule.enemyPrefab == null)
                continue;

            for (int i = 0; i < rule.count; i++)
            {
                RoomMaker.Platform platform =
                    enemyPlatforms[
                        UnityEngine.Random.Range(
                            0,
                            enemyPlatforms.Count
                        )
                    ];

                SpawnEnemy(
                    rule.enemyPrefab,
                    rule.archetype,
                    platform,
                    tilemap,
                    player
                );
            }
        }
    }

    private void SpawnBossOnFloor(
        MapTree.Node node, Tilemap tilemap, Transform player)
    {
        bool hasRule = false;

        foreach (EnemySpawnEntry rule in spawnRules)
        {
            if (rule.roomType != EnemyRoomType.Boss ||
                rule.enemyPrefab == null || rule.count <= 0)
                continue;

            hasRule = true;

            // Current boss room has a flat floor and no floating platforms.
            // Use the room's actual width through the RoomMaker reference.
            int width = roomMaker != null ? roomMaker.Mapsize.x : 100;
            int spawnX = Mathf.RoundToInt(width * 0.68f);

            for (int i = 0; i < rule.count; i++)
            {
                Vector3 spawnPosition = tilemap.GetCellCenterWorld(
                    new Vector3Int(spawnX + i * 3, 1, 0));
                spawnPosition.y += spawnYOffset + 0.5f;

                Transform parent = enemyContainer != null
                    ? enemyContainer : transform;
                EnemyController enemy = Instantiate(rule.enemyPrefab,
                    spawnPosition, Quaternion.identity, parent);
                if (!enemy.UsesPrefabProfile) enemy.ConfigureArchetype(rule.archetype);
                enemy.Initialize(player);

                EnemyLife life = enemy.GetComponent<EnemyLife>();
                if (life == null)
                    life = enemy.gameObject.AddComponent<EnemyLife>();
                life.Initialize(this, enemy, enemy.HealthMultiplier);
                RegisterSpawnedEnemy(enemy);
            }
        }

        if (!hasRule)
            Debug.LogError(
                "Boss room has no assigned boss spawn rule; stage will not advance.",
                this);
    }

    private void SpawnEnemy(
        EnemyController prefab,
        EnemyArchetype archetype,
        RoomMaker.Platform platform,
        Tilemap tilemap,
        Transform player, int? plannedX = null)
    {
        // 플랫폼이 차지하는 타일 범위
        int startX =
            platform.position.x - platform.width / 2;

        int endX = startX + platform.width - 1;

        // 양쪽 끝에서 일정 거리 떨어진 곳에 배치
        int minX = startX + edgePadding;
        int maxX = endX - edgePadding;

        int spawnX;

        if (plannedX.HasValue)
            spawnX = plannedX.Value;
        else if (minX <= maxX)
            spawnX = UnityEngine.Random.Range(minX, maxX + 1);
        else
            spawnX = platform.position.x;

        Vector3 spawnPosition =
            tilemap.GetCellCenterWorld(
                new Vector3Int(
                    spawnX,
                    platform.position.y,
                    0
                )
            );

        spawnPosition.y += spawnYOffset;

        Transform parent = enemyContainer != null
            ? enemyContainer
            : transform;

        EnemyController enemy = Instantiate(
     prefab,
     spawnPosition,
     Quaternion.identity,
     parent
 );

        if (!enemy.UsesPrefabProfile) enemy.ConfigureArchetype(archetype);
        enemy.Initialize(player);

        // 적 사망 컴포넌트 초기화
        EnemyLife life = enemy.GetComponent<EnemyLife>();

        if (life == null)
            life = enemy.gameObject.AddComponent<EnemyLife>();

        life.Initialize(this, enemy, enemy.HealthMultiplier);

        RegisterSpawnedEnemy(enemy);
        if (!formations.TryGetValue(platform, out EnemyFormation group))
        {
            RectInt b = platform.Bounds;
            Vector3 a = tilemap.CellToWorld(new Vector3Int(b.xMin, b.yMax, 0));
            Vector3 z = tilemap.CellToWorld(new Vector3Int(b.xMax, b.yMax, 0));
            group = new EnemyFormation(++nextFormationId, a.x, z.x, a.y,
                formationGap, formationCloseSpeed, formationGrace);
            formations.Add(platform, group);
        }
        enemy.JoinFormation(group);
    }

    // Ignores collision only between spawned enemies. Player and Ground
    // physics contacts remain intact, so sword hits and fall damage work.
    internal void TrackV15Enemy(EnemyController newcomer) => RegisterSpawnedEnemy(newcomer);

    private void SpawnV15Enemies(Transform player)
    {
        var layout=roomMaker.ActiveV15;
        var assets=roomMaker.V15Assets;
        v15BattleRoot=new GameObject("V15 Island Encounters");
        v15BattleRoot.transform.SetParent(enemyContainer!=null?enemyContainer:transform,true);
        foreach(var piece in layout.islands)
        {
            var root=new GameObject("Island "+piece.slot.id+" Formation");
            root.transform.SetParent(v15BattleRoot.transform,true);
            root.transform.position=roomMaker.V15IslandOrigin(piece);
            var battle=root.AddComponent<V141Battle>();
            battle.player=player;
            battle.island=piece.island;
            battle.seed=piece.slot.seed;
            battle.roster=assets.roster;
            battle.pressurePrefab=assets.pressurePrefab;
            battle.safeRise=Mathf.Min(3.5f,layout.jumpHeight*.75f);
            for(int home=0;home<piece.island.groups.Count;home++)
            {
                var g=piece.island.groups[home];
                for(int i=0;i<g.enemies.Length;i++)
                {
                    string role=g.enemies[i];
                    if(string.IsNullOrEmpty(role)) continue;
                    int index=Array.IndexOf(V141Battle.Types,role);
                    if(index<0) throw new InvalidOperationException("Unknown V15 enemy "+role);
                    float x=g.x+g.centers[i];
                    Vector3 feet=root.transform.position+new Vector3(x,g.yQ*.25f,0);
                    var obj=Instantiate(assets.roster[index],feet,Quaternion.identity,root.transform);
                    var unit=V141Battle.Attach(obj,role);
                    var collider=obj.GetComponentInChildren<Collider2D>();
                    Physics2D.SyncTransforms();
                    obj.transform.position+=Vector3.up*(feet.y-collider.bounds.min.y+.025f);
                    battle.agents.Add(new V141Battle.Agent{unit=unit,home=home,role=role});
                }
            }
            Physics2D.SyncTransforms();
            // Register synchronously: MapManager checks the count in this
            // same frame and must not incorrectly clear a populated room.
            battle.InitializeRuntime(this);
        }
    }

    private void RegisterSpawnedEnemy(EnemyController newcomer)
    {
        if (newcomer == null)
            return;

        if (useAnimatedEnemyArt) PatchnoteEnemyVisual.TryAttach(newcomer);

        Collider2D[] newcomerColliders =
            newcomer.GetComponentsInChildren<Collider2D>(true);

        foreach (EnemyController existing in spawnedEnemies)
        {
            if (existing == null)
                continue;

            Collider2D[] existingColliders =
                existing.GetComponentsInChildren<Collider2D>(true);
            foreach (Collider2D a in newcomerColliders)
            {
                if (a == null)
                    continue;

                foreach (Collider2D b in existingColliders)
                {
                    if (b != null && b != a)
                        Physics2D.IgnoreCollision(a, b, true);
                }
            }
        }

        spawnedEnemies.Add(newcomer);
    }

    // 이전 방의 적 제거
    public void ClearEnemies()
    {
        PatchnoteDeathArt.ClearAll();
        foreach (EnemyController enemy in spawnedEnemies)
        {
            if (enemy != null)
            {
                enemy.StopFormation(false);
                enemy.enabled = false;
                Destroy(enemy.gameObject);
            }
        }

        spawnedEnemies.Clear();
        formations.Clear();
        if(v15BattleRoot)
        {
            v15BattleRoot.SetActive(false);
            Destroy(v15BattleRoot);
            v15BattleRoot=null;
        }
    }

    // 살아 있는 적 수
    public int GetAliveEnemyCount()
    {
        int count = 0;

        foreach (EnemyController enemy in spawnedEnemies)
        {
            if (enemy != null)
                count++;
        }

        return count;
    }

    // 적이 사망할 때 호출
    public void NotifyEnemyDied(EnemyController enemy)
    {
        // 현재 방에서 관리하는 적만 처리
        if (!spawnedEnemies.Remove(enemy))
            return;

        if (enemy != null) enemy.StopFormation(true);

        Debug.Log(
            $"적 사망! 남은 적: {spawnedEnemies.Count}"
        );

        if (spawnedEnemies.Count == 0)
        {
            Debug.Log("현재 방의 모든 적 처치!");
            AllEnemiesDefeated?.Invoke();
        }
    }

    // 테스트용: 현재 방의 모든 적 즉시 처치
    public void KillAllEnemies()
    {
        // 사망 과정에서 리스트가 바뀌므로 복사본 사용
        EnemyController[] enemies =
            spawnedEnemies.ToArray();

        foreach (EnemyController enemy in enemies)
        {
            if (enemy == null)
                continue;

            EnemyLife life =
                enemy.GetComponent<EnemyLife>();

            if (life != null)
                life.Die();
        }
    }
}

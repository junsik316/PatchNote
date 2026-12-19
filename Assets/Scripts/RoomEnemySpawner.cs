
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

    [Header("생성된 적의 부모")]
    public Transform enemyContainer;

    private List<EnemyController> spawnedEnemies =
        new List<EnemyController>();
    // 현재 방의 모든 적이 죽으면 발생
    public event Action AllEnemiesDefeated;

    // 현재 방에 적 생성
    public void SpawnEnemies(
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
                    var surface = RoomTerrainGeometry.EncounterSurface(p);
                    int min = surface.MinX + edgePadding;
                    int max = surface.MaxX - 1 - edgePadding;
                    if (min > max) min = max = (surface.MinX + surface.MaxX - 1) / 2;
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

        if (minX <= maxX)
        {
            spawnX = UnityEngine.Random.Range(
                minX,
                maxX + 1
            );
        }
        else
        {
            spawnX = platform.position.x;
        }

        if (plannedX.HasValue) spawnX = plannedX.Value;

        Vector3 spawnPosition =
            tilemap.GetCellCenterWorld(
                new Vector3Int(
                    spawnX,
                    RoomTerrainGeometry.TopAt(platform, spawnX),
                    0
                )
            );

        spawnPosition.y += spawnYOffset;

        var enemy = SpawnFighter(prefab, archetype, player, spawnPosition);
        if (!formations.TryGetValue(platform, out EnemyFormation group))
        {
            var surface = RoomTerrainGeometry.EncounterSurface(platform);
            Vector3 a = tilemap.CellToWorld(new Vector3Int(surface.MinX, surface.TopY + 1, 0));
            Vector3 z = tilemap.CellToWorld(new Vector3Int(surface.MaxX, surface.TopY + 1, 0));
            group = new EnemyFormation(++nextFormationId, a.x, z.x, a.y,
                formationGap, formationCloseSpeed, formationGrace);
            formations.Add(platform, group);
        }
        enemy.JoinFormation(group);
    }

    private EnemyController SpawnFighter(EnemyController prefab, EnemyArchetype archetype,
        Transform player, Vector3 position)
    {
        var enemy = Instantiate(prefab, position, Quaternion.identity,
            enemyContainer != null ? enemyContainer : transform);
        if (!enemy.UsesPrefabProfile) enemy.ConfigureArchetype(archetype);
        enemy.Initialize(player);
        var life = enemy.GetComponent<EnemyLife>();
        if (life == null) life = enemy.gameObject.AddComponent<EnemyLife>();
        life.Initialize(this, enemy, enemy.HealthMultiplier);
        RegisterSpawnedEnemy(enemy);
        return enemy;
    }

    public void SpawnV13Enemies(MapTree.Node node, RoomV13PlayPlan plan, Vector3 origin, Transform player)
    {
        ClearEnemies();
        if (!Enum.TryParse(node.type.ToString(), true, out EnemyRoomType roomType)) return;

        int next = 0;
        foreach (var rule in spawnRules)
        {
            if (rule == null || rule.roomType != roomType || rule.enemyPrefab == null) continue;
            for (int i = 0; i < rule.count; i++)
            {
                if (next >= plan.Enemies.Count) return;
                var pad = plan.Enemies[next++];
                float left = origin.x + (float)pad.Left;
                float right = origin.x + (float)pad.Right;
                float top = origin.y + (float)pad.Top;
                var position = new Vector3((left + right) * .5f, top + Mathf.Max(.65f, spawnYOffset - .5f), origin.z);
                var enemy = SpawnFighter(rule.enemyPrefab, rule.archetype, player, position);
                enemy.JoinFormation(new EnemyFormation(++nextFormationId, left, right, top,
                    formationGap, formationCloseSpeed, formationGrace));
            }
        }
    }

    // Ignores collision only between spawned enemies. Player and Ground
    // physics contacts remain intact, so sword hits and fall damage work.
    private void RegisterSpawnedEnemy(EnemyController newcomer)
    {
        if (newcomer == null)
            return;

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

    public void RemoveFallenEnemies(float floorLimit)
    {
        // Die removes its owner from spawnedEnemies synchronously.
        for (int i = spawnedEnemies.Count - 1; i >= 0; i--)
        {
            var enemy = spawnedEnemies[i];
            if (enemy != null && enemy.transform.position.y < floorLimit)
                enemy.GetComponent<EnemyLife>().Die();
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

using System.Collections.Generic;
using UnityEngine;

// Runtime-only group: one instance per generated platform, never a global broadcast.
public enum FormationRole { Unassigned, Attacker, Surrounder }
public enum FormationEventType
{
    PlayerDetected, PlayerLost, Staggered, Airborne, Recovered,
    EnemyDied, MemberLeft, RoleChanged
}

public struct FormationSignal
{
    public long EventId;
    public int EncounterId, OriginId, SenderId, HopCount;
    public FormationEventType Type;
    public Vector2 Position;
    public float Timestamp;
    public FormationRole Role;
}

public sealed class EnemyFormation
{
    public struct Order
    {
        public FormationRole Role;
        public bool Active, CanAttack, HasSlot;
        public float X, Speed;
    }

    private sealed class Member
    {
        public EnemyController Enemy;
        public FormationRole Role;
        public bool Alerted, HasSlot;
        public float Pressure, HoldUntil, X;
        public int Side;
        public long LastEventId;
    }

    private readonly List<Member> members = new List<Member>();
    private readonly List<Member> sideMembers = new List<Member>();
    private readonly int id;
    private readonly float left, right, top, gap, closeSpeed, grace;
    private long nextEvent;
    private bool active;
    private float lastPresent, lastTick = float.NegativeInfinity, promoteAfter;
    public const int MaxAttackers = 2;
    private const float InitialExtra = 2.5f;
    private const float MinExtra = 0.2f;
    private const float PlayerHalf = 0.45f;
    private const float EdgeMargin = 0.15f;

    public EnemyFormation(int id, float left, float right, float top,
        float gap, float closeSpeed, float grace)
    {
        this.id = id;
        this.left = Mathf.Min(left, right);
        this.right = Mathf.Max(left, right);
        this.top = top;
        this.gap = Mathf.Max(0.1f, gap);
        this.closeSpeed = Mathf.Max(0.01f, closeSpeed);
        this.grace = Mathf.Max(0f, grace);
    }

    public void Register(EnemyController enemy)
    {
        if (Find(enemy) != null) return;
        members.Add(new Member { Enemy = enemy, X = enemy.transform.position.x });
    }

    private Member Find(EnemyController enemy)
    {
        foreach (Member m in members)
            if (m.Enemy == enemy) return m;
        return null;
    }

    // A received event is forwarded to the next registered neighbors. The queue
    // avoids recursive calls; LastEventId ensures each member processes it once.
    // The fixed chain is local to this platform and is rebuilt from live members
    // on each dispatch. There is no simulated network latency in this prototype.
    private void Publish(Member origin, FormationEventType type, Vector2 position)
    {
        if (origin == null || origin.Enemy == null) return;
        Member[] chain = members.ToArray();
        int start = System.Array.IndexOf(chain, origin);
        if (start < 0) return;
        long sequence = ++nextEvent;
        var queue = new Queue<FormationSignal>();
        var recipients = new Queue<int>();
        recipients.Enqueue(start);
        queue.Enqueue(new FormationSignal
        {
            EventId = sequence, EncounterId = id,
            OriginId = origin.Enemy.GetInstanceID(),
            SenderId = origin.Enemy.GetInstanceID(), HopCount = 0,
            Type = type, Position = position, Timestamp = Time.time,
            Role = origin.Role
        });
        while (recipients.Count > 0)
        {
            int index = recipients.Dequeue();
            FormationSignal signal = queue.Dequeue();
            Member m = chain[index];
            if (m.Enemy == null || m.LastEventId >= sequence) continue;
            m.LastEventId = sequence;
            if (type == FormationEventType.PlayerDetected)
            {
                m.Alerted = true;
                m.Pressure = 0f;
            }
            else if (type == FormationEventType.PlayerLost)
            {
                m.Alerted = false;
                m.Pressure = 0f;
                m.HoldUntil = 0f;
            }
            else if (type == FormationEventType.Staggered ||
                     type == FormationEventType.Airborne ||
                     type == FormationEventType.Recovered ||
                     type == FormationEventType.EnemyDied ||
                     type == FormationEventType.MemberLeft)
            {
                // Do not instantly erase the opening created by the player.
                m.HoldUntil = Mathf.Max(m.HoldUntil, Time.time + grace);
                if (m == origin) m.Pressure *= 0.5f;
            }
            m.Enemy.ReceiveFormationSignal(signal);
            signal.SenderId = m.Enemy.GetInstanceID();
            signal.HopCount++;
            if (index > 0 && chain[index - 1].LastEventId < sequence)
            { recipients.Enqueue(index - 1); queue.Enqueue(signal); }
            if (index + 1 < chain.Length && chain[index + 1].LastEventId < sequence)
            { recipients.Enqueue(index + 1); queue.Enqueue(signal); }
        }
    }

    public void Notify(EnemyController enemy, FormationEventType type)
    {
        Member m = Find(enemy);
        if (m == null) return;
        if (type == FormationEventType.Staggered ||
            type == FormationEventType.Airborne ||
            type == FormationEventType.Recovered)
        {
            Publish(m, type, enemy.transform.position);
        }
    }

    public void Remove(EnemyController enemy, bool died, bool silent = false)
    {
        Member m = Find(enemy);
        if (m == null) return;
        if (!silent)
            Publish(m, died ? FormationEventType.EnemyDied : FormationEventType.MemberLeft,
                enemy.transform.position);
        if (m.Role == FormationRole.Attacker)
        {
            promoteAfter = Time.time + grace;
        }
        members.Remove(m);
        lastTick = float.NegativeInfinity;
    }

    public bool OnHomePlatform(EnemyController enemy)
    {
        Bounds body = enemy.FormationBody;
        return body.center.x >= left - 0.1f && body.center.x <= right + 0.1f &&
            Mathf.Abs(body.min.y - top) <= 0.55f;
    }

    private bool PlayerNearPlatform(Transform player)
    {
        // A jump above the same shelf is still a local encounter.
        Vector3 p = player.position;
        return p.x >= left - 0.5f && p.x <= right + 0.5f &&
            p.y >= top - 0.6f && p.y <= top + 3f;
    }

    private static bool Interrupted(Member m)
    {
        var s = m.Enemy.CurrentState;
        return s == EnemyController.EnemyState.Stunned ||
            s == EnemyController.EnemyState.Stagger ||
            s == EnemyController.EnemyState.Airborne ||
            s == EnemyController.EnemyState.Recover;
    }

    private void SetRole(Member m, FormationRole role)
    {
        if (m.Role == role) return;
        m.Role = role;
        Publish(m, FormationEventType.RoleChanged, m.Enemy.transform.position);
    }

    private void UpdateGroup(Member caller, Transform player)
    {
        if (lastTick == Time.fixedTime) return;
        float dt = Time.fixedDeltaTime;
        lastTick = Time.fixedTime;
        // Destroyed or disabled objects cannot retain ownership forever.
        for (int i = members.Count - 1; i >= 0; i--)
        {
            Member m = members[i];
            if (m.Enemy != null && m.Enemy.isActiveAndEnabled) continue;
            if (m.Role == FormationRole.Attacker)
            {
                promoteAfter = Time.time + grace;
            }
            members.RemoveAt(i);
        }
        // Awareness is independent of the home platform's movement bounds.
        bool present = false;
        foreach (Member m in members)
        {
            if (m.Enemy == null || !OnHomePlatform(m.Enemy)) continue;
            float range = active ? m.Enemy.loseRange : m.Enemy.detectionRange;
            if (Vector2.Distance(m.Enemy.transform.position, player.position) <= range)
            { present = true; break; }
        }
        if (present)
        {
            if (!active)
            {
                Member detector = null;
                float nearest = float.PositiveInfinity;
                foreach (Member m in members)
                {
                    if (m.Enemy == null || !OnHomePlatform(m.Enemy)) continue;
                    float d = Vector2.Distance(m.Enemy.transform.position, player.position);
                    if (d <= m.Enemy.detectionRange && d < nearest)
                    { nearest = d; detector = m; }
                }
                if (detector == null) return;
                active = true;
                Publish(detector, FormationEventType.PlayerDetected, player.position);
                foreach (Member m in members) SetRole(m, FormationRole.Surrounder);
                promoteAfter = Time.time;
            }
            lastPresent = Time.time;
        }
        else
        {
            if (active && Time.time - lastPresent > 1.25f)
            {
                Publish(caller, FormationEventType.PlayerLost, player.position);
                active = false;
                foreach (Member m in members)
                { m.Role = FormationRole.Unassigned; m.HasSlot = false; m.Side = 0; }
            }
            return;
        }

        // Keep both reservations through windup, voluntary flight and recovery.
        // Losing a member opens a vacancy only after the existing grace period.
        int taken = 0;
        bool hasArmor = false, hasSkirmisher = false;
        foreach (Member m in members)
        {
            if (m.Role != FormationRole.Attacker) continue;
            taken++;
            hasArmor |= m.Enemy.Archetype == EnemyArchetype.Armored;
            hasSkirmisher |= m.Enemy.Archetype == EnemyArchetype.Skirmisher;
        }
        while (taken < MaxAttackers && Time.time >= promoteAfter)
        {
            Member best = null;
            int bestRank = int.MaxValue;
            float bestDistance = float.PositiveInfinity;
            foreach (Member m in members)
            {
                if (m.Role == FormationRole.Attacker || !m.Alerted || Interrupted(m) ||
                    !OnHomePlatform(m.Enemy) || Time.time < m.HoldUntil) continue;
                var type = m.Enemy.Archetype;
                int rank = !hasArmor && type == EnemyArchetype.Armored ? 0 :
                    !hasSkirmisher && type == EnemyArchetype.Skirmisher ? 1 : 2;
                float d = Vector2.Distance(m.Enemy.transform.position, player.position);
                if (rank > bestRank || (rank == bestRank && d >= bestDistance)) continue;
                best = m;
                bestRank = rank;
                bestDistance = d;
            }
            if (best == null) break;
            SetRole(best, FormationRole.Attacker);
            taken++;
            hasArmor |= best.Enemy.Archetype == EnemyArchetype.Armored;
            hasSkirmisher |= best.Enemy.Archetype == EnemyArchetype.Skirmisher;
        }

        float px = player.position.x;
        foreach (Member m in members)
        {
            if (m.Enemy == null) continue;
            float dx = m.Enemy.transform.position.x - px;
            if (m.Side == 0 || Mathf.Abs(dx) > 0.35f)
                m.Side = dx < 0f ? -1 : 1;
            if (m.Role == FormationRole.Surrounder && !Interrupted(m) &&
                Time.time >= m.HoldUntil)
                m.Pressure = Mathf.Min(InitialExtra - MinExtra,
                    m.Pressure + closeSpeed * TypeFactor(m.Enemy.Archetype) * dt);
            m.HasSlot = false;
        }
        AssignSide(-1, px);
        AssignSide(1, px);
    }

    private static float TypeFactor(EnemyArchetype type)
    {
        switch (type)
        {
            case EnemyArchetype.Skirmisher: return 1.2f;
            case EnemyArchetype.Armored: return 0.55f;
            case EnemyArchetype.Guardian: return 0.35f;
            case EnemyArchetype.Charger: return 0.8f;
            default: return 1f;
        }
    }

    private static int SlotRank(Member m)
    {
        if (m.Role != FormationRole.Attacker) return 3;
        if (m.Enemy.Archetype == EnemyArchetype.Armored) return 0;
        if (m.Enemy.Archetype == EnemyArchetype.Skirmisher) return 2;
        return 1;
    }

    private void AssignSide(int side, float px)
    {
        sideMembers.Clear();
        foreach (Member m in members)
            if (m.Enemy != null && m.Alerted && m.Side == side)
                sideMembers.Add(m);
        // Reserve the innermost position for armor on either side.
        sideMembers.Sort((a, b) =>
        {
            int rank = SlotRank(a).CompareTo(SlotRank(b));
            if (rank != 0) return rank;
            int cmp = Mathf.Abs(a.Enemy.transform.position.x - px)
                .CompareTo(Mathf.Abs(b.Enemy.transform.position.x - px));
            return cmp != 0 ? cmp : a.Enemy.GetInstanceID().CompareTo(b.Enemy.GetInstanceID());
        });

        // Fit as many bodies as possible before spending spare room on spacing.
        // Keep physical order so surrounders never need to walk through each other.
        float available = (side < 0 ? px - left : right - px) - EdgeMargin;
        float occupied = PlayerHalf + gap;
        float required = occupied;
        int count = 0;
        foreach (Member m in sideMembers)
        {
            float width = 2f * m.Enemy.FormationBody.extents.x;
            if (required + width > available) break;
            required += width + gap;
            count++;
        }
        float spare = available - (required - gap);
        for (int i = 0; i < count; i++)
        {
            Member m = sideMembers[i];
            float half = m.Enemy.FormationBody.extents.x;
            float min = occupied + half;
            float preferred = m.Role == FormationRole.Attacker
                ? m.Enemy.attackRange * 0.8f
                : PlayerHalf + half + gap + Mathf.Max(1.1f, m.Enemy.attackRange)
                    + InitialExtra - m.Pressure;
            float extra = Mathf.Clamp(preferred - min, 0f, Mathf.Max(0f, spare));
            float distance = min + extra;
            m.HasSlot = true;
            m.X = px + side * distance;
            occupied = distance + half + gap;
            spare -= extra;
        }
    }

    public Order GetOrder(EnemyController enemy, Transform player)
    {
        Member m = Find(enemy);
        if (m == null || player == null) return default(Order);
        UpdateGroup(m, player);
        bool present = active && m.Alerted;
        bool allowed = present && m.Role == FormationRole.Attacker && Time.time >= m.HoldUntil;
        return new Order
        {
            Active = present, Role = m.Role,
            CanAttack = allowed,
            HasSlot = present && m.HasSlot && Time.time >= m.HoldUntil,
            X = m.X, Speed = m.Role == FormationRole.Attacker ? 1f : 0.55f * TypeFactor(enemy.Archetype)
        };
    }

    // Prevent ordinary surround movement from pushing into a neighbor's current
    // footprint. Physics/knockback is not altered and temporary overlap is allowed.
    public float LimitSurroundStep(EnemyController enemy, float step)
    {
        Bounds body = enemy.FormationBody;
        float sign = Mathf.Sign(step), distance = Mathf.Abs(step);
        foreach (Member other in members)
        {
            if (other.Enemy == null || other.Enemy == enemy) continue;
            Bounds b = other.Enemy.FormationBody;
            if (b.max.y <= body.min.y || b.min.y >= body.max.y) continue;
            float separation = (b.center.x - body.center.x) * sign;
            if (separation <= 0f) continue;
            distance = Mathf.Min(distance, Mathf.Max(0f,
                separation - body.extents.x - b.extents.x - gap));
        }
        return sign * distance;
    }
}

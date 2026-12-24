using UnityEngine;

// Elite actions run through EnemyController's grounded / stagger gates.
public sealed class V142Elite : EnemyController
{
    [Header("V14.2.1 provisional settings")]
    public float healInterval=12,guardInterval=18,guardDuration=6,shieldDuration=8,shieldHP=12,slowDuration=3;
    [Range(0,1)] public float healFraction=.3f;
    [Range(0,1)] public float rareChance=.005f;
    public float supportAttackInterval=3;
    public int beamDamage=12;
    [Tooltip("-1 random, 0 Hybrid, 1 Healer, 2 Barrier, 3 Summoner, 4 Commander. This caster only.")]
    [Range(-1,4)] public int forceFirstElite=-1;
    public override bool UsesPrefabProfile=>true;
    public override bool IsAttackWindup=>phase==Phase.Aim || phase==Phase.Lock || phase==Phase.Swing;
    public override bool V141Busy=>phase!=Phase.Idle;
    enum Phase { Idle,Aim,Lock,Beam,Swing }
    Phase phase;
    float end,specialAt;
    int last=-1,step;
    bool rareUsed;
    float angle,damage;
    readonly int[] order={0,1,2};
    System.Random rng;
    Vector2 direction,center,size;
    LineRenderer line;
    Material ink;
    string Role=>v141.role;
    V141Battle Battle=>v141.owner;
    public float SpecialRemaining=>Mathf.Max(0,specialAt-Time.time);
    public float AttackRemaining=>Mathf.Max(0,nextAttackTime-Time.time);
    public void Seed(int seed,int id)=>rng=new System.Random(unchecked(seed*397 ^ id));
    static readonly int[,] weights={
        {20,35,10,10,15,10},{40,10,5,10,10,25},{45,10,0,15,10,20},
        {30,20,10,10,10,20},{30,25,10,10,5,20},{35,30,10,10,10,5}};

    public static int Pick(int previous,int draw)
    {
        if(previous<0) return 0;
        for(int i=0;i<6;i++) if((draw-=weights[previous,i])<0) return i;
        throw new System.ArgumentOutOfRangeException(nameof(draw));
    }

    void Summon()
    {
        int count=Mathf.Min(3,15-Battle.DirectCount(this));
        if(count<=0) return;
        if(!rareUsed && (forceFirstElite>=0 || rng.NextDouble()<rareChance))
        {
            int index=forceFirstElite>=0?forceFirstElite:rng.Next(5);
            rareUsed=Battle.Reinforce(this,6+index,rng);
            return;
        }
        for(int i=0;i<count;i++)
        {
            int type=Pick(last,rng.Next(100));
            if(!Battle.Reinforce(this,type,rng)) break;
            last=type;
        }
    }

    void Special()
    {
        float now=Time.time;
        v141.state="Special";
        if (Role=="Summoner") PatchVfx.Play("Summon", new Vector2(Origin.x,FormationBody.min.y), transform, scale:2.0f, target: transform);
        if(Role=="Summoner"){specialAt=now+20;Summon();return;}
        bool command=Role=="Commander";
        specialAt=now+(command?40:Role=="Healer"?healInterval:guardInterval);
        foreach(var ally in Battle.ModuleMembers(v141.HomeModule,true))
        {
            if(ally==v141) continue;
            var bounds=ally.unit.FormationBody;
            PatchVfx.Play(command?"Command":Role=="Healer"?"Heal":"Guard",
                new Vector2(bounds.center.x,bounds.min.y),ally.unit.transform, target: ally.unit.transform);
            if(command) ally.boostEnd=now+20;
            else if(Role=="Healer") ally.hp.HealFraction(healFraction);
            else ally.guardEnd=Mathf.Max(ally.guardEnd,now+guardDuration);
        }
    }

    void Shield()
    {
        V141Battle.Agent best=null;
        foreach(var a in Battle.ModuleMembers(v141.HomeModule,true))
        {
            if(a==v141 || a.shield>0 && a.shieldEnd>Time.time) continue;
            if(best==null || a.hp.CurrentHealth/a.hp.MaxHealth<best.hp.CurrentHealth/best.hp.MaxHealth) best=a;
        }
        if(best!=null)
        {
            var bounds=best.unit.FormationBody;
            PatchVfx.Play("Shield",new Vector2(bounds.center.x,bounds.min.y),best.unit.transform, target: best.unit.transform);
            best.shield=shieldHP;best.shieldEnd=Time.time+shieldDuration;}
        nextAttackTime=Time.time+supportAttackInterval;
    }

    public void TickElite()
    {
        if(!v141.alert || !player){CancelAttack();StopMoving();return;}
        StopMoving();
        if(V141Busy){Advance();return;}
        if(Time.time>=specialAt){Special();return;}
        if(Role=="Barrier")
        {
            v141.state="Support";
            if(Time.time>=nextAttackTime) Shield();
            return;
        }
        if(v141.Distance>attackRange*(Role=="Commander"?AttackStartFraction:1f))
        {
            v141.state="Chase";
            v141.Aim(player.position.x-Battle.transform.position.x);
            v141.Walk();
            return;
        }
        v141.state="Ready";
        if(Time.time<nextAttackTime) return;
        BeginWindupPoise();
        if(Role=="Commander")
        {
            for(int i=2;i>0;i--)
            {
                int j=rng.Next(i+1);
                int tmp=order[i];order[i]=order[j];order[j]=tmp;
            }
            step=0;
            Swing();
        }
        else
        {
            phase=Phase.Aim;
            end=Time.time+.8f;
            Advance();
        }
    }

    Vector2 Origin=>FormationBody.center;
    Vector2 Target
    {
        get
        {
            var c=player.GetComponent<Collider2D>();
            return c?(Vector2)c.bounds.center:(Vector2)player.position;
        }
    }

    void Draw(Vector2 from,Vector2 to,float width,Color color)
    {
        if(!line)
        {
            line=new GameObject("Elite warning").AddComponent<LineRenderer>();
            line.transform.SetParent(transform,false);
            ink=new Material(Shader.Find("Sprites/Default"));
            line.sharedMaterial=ink;
            line.sortingOrder=50;
            line.positionCount=2;
            line.useWorldSpace=true;
        }
        line.enabled=true;
        line.startWidth=line.endWidth=width;
        line.startColor=line.endColor=color;
        line.SetPosition(0,from);
        line.SetPosition(1,to);
    }

    // Same reach and rectangular coverage as the three ground profiles.
    void Swing()
    {
        phase=Phase.Swing;
        int type=order[step];
        var profile=Battle.roster[type].GetComponent<EnemyController>();
        var chase=profile as TelegraphedMeleeController;
        var area=profile as AreaWindupEnemyController;
        var body=FormationBody;
        Rect shape=chase?chase.ComboShape(body):area.ComboShape(body);
        size=shape.size;
        damage=profile.attackDamage;
        direction=(Target-Origin).normalized;
        if(direction.sqrMagnitude<.5f) direction=Vector2.right;
        angle=Mathf.Atan2(direction.y,direction.x)*Mathf.Rad2Deg;
        float offset=chase?Mathf.Min(body.extents.x,body.extents.y)+size.x*.5f-.12f:
            shape.center.x-body.center.x;
        center=Origin+direction*offset;
        end=StartParryWarning((chase?chase.ComboWindup:area.ComboWindup));
        v141.state=V141Battle.Types[type]+" "+(step+1)+"/3";
        Draw(center-direction*size.x*.5f,center+direction*size.x*.5f,size.y,WarningColor);
        line.enabled=WarningVisible;
    }

    void Advance()
    {
        if(phase==Phase.Swing)
        {
            if(Time.time<end) return;
            PatchVfx.Play("EnemySlash",center,null,angle,false,.16f, target: transform);
            foreach(var hit in Physics2D.OverlapBoxAll(center,size,angle))
            {
                if(hit.isTrigger || (hit.transform!=player && !hit.transform.IsChildOf(player))) continue;
                bool blocked=false;
                foreach(var wall in Physics2D.LinecastAll(Origin,hit.bounds.center))
                    if(IsGround(wall.collider)){blocked=true;break;}
                if(blocked) continue;
                bool shove=order[step]==1;
                DealParryableDamage(player.GetComponentInChildren<IDamagable>(), damage*v141.DamageScale,
                    Origin,shove?2.5f:1,shove?1.3f:1);
                break;
            }
            CloseParryWarning();
            if(phase==Phase.Idle) return;
            if(++step<3) Swing(); else CancelAttack();
            return;
        }
        if(phase==Phase.Beam){if(Time.time>=end) CancelAttack();return;}
        if(phase==Phase.Aim)
        {
            direction=(Target-Origin).normalized;
            if(direction.sqrMagnitude<.5f) direction=Vector2.right;
            if(Time.time>=end){phase=Phase.Lock;end+=.4f;}
        }
        bool fire=phase==Phase.Lock && Time.time>=end;
        v141.state=fire?"Beam":phase.ToString();
        float length=attackRange;
        float playerAt=float.PositiveInfinity;
        foreach(var hit in Physics2D.CircleCastAll(Origin,.15f,direction,attackRange))
        {
            if(IsGround(hit.collider)) length=Mathf.Min(length,hit.distance);
            else if(!hit.collider.isTrigger && hit.transform.IsChildOf(player)) playerAt=Mathf.Min(playerAt,hit.distance);
        }
        Draw(Origin,Origin+direction*length,fire?.3f:phase==Phase.Lock?.08f:.035f,fire?Color.yellow:Color.red);
        if(!fire) return;
        PatchVfx.Play("Charge",Origin, target: transform);
        phase=Phase.Beam;
        end=Time.time+.2f;
        var hp=player.GetComponentInChildren<IDamagable>();
        if(playerAt<length && hp && hp.TryTakeDamage(beamDamage*v141.DamageScale,Origin) && Role=="Healer")
            player.GetComponent<Playercontroller>()?.ApplyEliteSlow(slowDuration);
    }

    void Update()
    {
        if(phase!=Phase.Swing || !line) return;
        line.enabled=WarningVisible;
        line.startColor=line.endColor=WarningColor;
    }

    protected override void CancelAttack()
    {
        CloseParryWarning();
        if(V141Busy) nextAttackTime=Time.time+(Role=="Commander"?2:3);
        phase=Phase.Idle;
        if(line) line.enabled=false;
        ResetWindupPoise();
    }
    void OnDestroy(){if(ink) Destroy(ink);}
}

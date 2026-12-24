using System.Collections.Generic;
using UnityEngine;
using G=V14Island.Group;

[DefaultExecutionOrder(-50)]
public partial class V141Battle : MonoBehaviour
{
    public Transform player;
    public V14Island.Island island;
    public float safeRise=3.5f, relay=8, lostDelay=3, refresh=.5f, spacing=1.65f;
    public float patrolPause=5, climbSpeed=7, retreatTime=3, reservationTime=3;
    [Min(1f)] public float gatherMultiplier=1.5f, retreatMultiplier=1.3f;
    [Min(.05f)] public float arrivalTolerance=.4f;
    public float lowHealth=.3f, lowPoise=.2f, heavyWeight=1.5f, chaserWeight=.75f;
    [Header("V14.4 pressure and token relay")]
    [Min(1f)] public float pressureSpacing=3.5f;
    [Min(.1f)] public float pressureRefresh=1f, exchangeRefresh=.2f;
    [Min(.1f)] public float pressureRange=6f, pressureSpeed=8f, pressureDiameter=.25f;
    [Min(.4f)] public float pressureWindup=.4f;
    [Min(1)] public int reservesPerTemporary=4;
    [Min(.1f)] public float exchangeLock=1.5f;
    [Header("V14.4.1 spacing and engagement")]
    [Min(0f)] public float temporaryDwell=.5f;
    [Min(0f)] public float playerBodyGap=.2f, allyBodyGap=.2f, distanceDeadband=.2f;
    [Range(0f,1f)] public float chaserMin=.5f,chaserGoal=.7f,guardianMin=.6f,guardianGoal=.75f,
        armoredMin=.5f,armoredGoal=.7f,skirmisherMin=.6f,skirmisherGoal=.9f,
        chargerMin=.8f,chargerGoal=1f,rangedMin=.7f,rangedGoal=.9f;
    [Header("V14.4.2 formation approach and opportunity")]
    [Range(0f,1f)] public float formationMinFraction=.15f, formationGoalFraction=.60f;
    [Min(.1f)] public float opportunitySeconds=1f, fallPredictionSeconds=1f;
    [Min(0f)] public float opportunityRearmDelay=.15f;
    [Header("Melee approach")]
    [Min(1f)] public float chaserRush=2.2f, guardianRush=1.6f, armoredRush=2f;
    [Min(.1f)] public float approachTimeout=1.25f;
    [Min(0f)] public float meleeStartGap=.25f;
    float nextMeleeStart;
    public bool showFormationDebugText;
    public V144Rock pressurePrefab;
    Collider2D playerBody;
    Rigidbody2D playerRb;
    Vector2 forecastFeet;
    Vector3 respawnPosition;
    // Formation math stays island-local, while physics and projectiles
    // remain in world space. The single-island preview uses the same path.
    Vector2 Offset=>transform.position;
    Bounds LocalBounds(Bounds body){body.center-=transform.position;return body;}
    Bounds WorldPlayerBounds=>playerBody?playerBody.bounds:new Bounds(player.position,Vector3.one);
    Bounds PlayerBounds=>LocalBounds(WorldPlayerBounds);
    Vector2 LocalPlayer=>(Vector2)player.position-Offset;
    RoomEnemySpawner runtimeSpawner;
    bool initialized;
    public void InitializeRuntime(RoomEnemySpawner spawner)
    {
        runtimeSpawner=spawner;
        InitializeBattle();
    }
    public static float NextDwell(float elapsed,bool inside,float dt,float required)
        =>inside?Mathf.Min(Mathf.Max(0,required),elapsed+Mathf.Max(0,dt)):0f;
    public static Vector2 EngagementDistances(float range,float startFraction,float minFraction,float goalFraction,
        float bodyDistance,float deadband,bool extendedMelee)
    {
        // Melee hit shapes extend beyond the center by body geometry.
        // Other roles must not wait outside their actual start envelope.
        float limit=Mathf.Max(bodyDistance,range*startFraction+(extendedMelee?bodyDistance*.5f:0));
        float min=Mathf.Clamp(range*minFraction,bodyDistance,Mathf.Max(bodyDistance,limit-deadband));
        float goal=Mathf.Clamp(range*goalFraction,Mathf.Min(limit,min+deadband),limit);
        return new Vector2(min,goal);
    }
    public float PressureRange=>Mathf.Max(.1f,pressureRange);
    public static int TemporaryCapacity(int reserves,int ratio=4)=>
        Mathf.CeilToInt(Mathf.Max(0,reserves)/(float)Mathf.Max(1,ratio));
    float nextExchange;
    public List<Agent> agents=new List<Agent>();
    float next,deathY;
    void OnDrawGizmosSelected()
    {
        if(island==null || island.groups==null) return;
        foreach(var g in island.groups)
        {
            Gizmos.color=g.upper?Color.cyan:Color.yellow;
            foreach(var x in g.centers) Gizmos.DrawWireSphere(transform.position+new Vector3(g.x+x,g.yQ*.25f,0),.12f);
        }
        if(!Application.isPlaying) return;
        foreach(var a in agents) if(a.unit)
        {
            Gizmos.color=a.selected?Color.green:Color.gray;
            Gizmos.DrawLine(a.unit.transform.position,transform.position+new Vector3(a.target,a.Y,0));
        }
    }
    public static int Capacity(int participants)=>(participants+1)/2;
    public static bool OpportunityMayRearm(bool inside,float outside,float delay,bool active)
        =>!inside && !active && outside>=Mathf.Max(0,delay);
    public static bool CanFillFormationVacancy(bool selected,float lockUntil,float now)
        =>selected || lockUntil<=now;

    [System.Serializable]
    public class Agent
    {
        public EnemyController unit;
        public int home;
        public string role;
        public bool alert,selected;
        public string state;
        [System.NonSerialized] public bool permit;
        internal V141Battle owner;
        internal EnemyLife hp;
        internal G origin,anchor;
        internal TextMesh label;
        internal PatchVfx emote;
        internal string emoteKey;
        internal void UpdateEmote(string key)
        {
            if(key==emoteKey) return;
            if(emote) emote.Stop();
            emoteKey=key;
            if(key==null) return;
            Bounds b=unit.FormationBody;
            emote=PatchVfx.Play(key,new Vector3(b.center.x,b.max.y+.56f,b.center.z),
                unit.transform,0f,key!="Alert",key=="Alert"?.7f:0f,101,scale:0.9f, target: unit.transform);
        }
        internal float target,start,last,wait,change,until,reserved,launch,land,timeout,phase;
        internal bool freeAttack,seen,held,broken,patrol,rest,disrupted;
        internal int side,rank;
        internal float pressureNext,exchangeUntil,dwell;
        internal bool retiring,tokenOwner,promoted;
        internal float approachGoal, bestGap, progressUntil, retryAt;
        internal bool StartMelee()
        {
            if(Time.time<owner.nextMeleeStart) return false;
            owner.nextMeleeStart=Time.time+owner.meleeStartGap;
            return true;
        }
        internal Agent donor;
        internal bool pressurePlaced,pressureRole;
        internal bool slotValid,opportunitySpent,opportunityAttack;
        internal float formationGoal,opportunityUntil,intercept,opportunityOutside;
        internal bool OpportunityPending=>opportunityUntil>Time.time;
        internal bool FormationComplete=>selected && slotValid && timeout==0 &&
            Mathf.Abs(X-formationGoal)<=owner.arrivalTolerance &&
            (X-owner.PlayerBounds.center.x)*side>=owner.Distances(this).x-.05f &&
            unit.V141InAttackArea;
        public int FormationSide=>selected?side:0;
        public int FormationRank=>selected?rank:-1;
        public bool FormationArrived=>FormationComplete;
        internal bool AtIntercept=>Mathf.Abs(X-intercept)<=owner.arrivalTolerance;
        internal void ClearOpportunity()
        {
            opportunityUntil=0;
        }
        internal bool TickOpportunity()
        {
            if(Pool!=0 || !alert || tokenOwner || retiring || promoted ||
                (selected && !FormationComplete && !OpportunityPending) ||
                until>Time.time || unit.IsPoiseStunned || !unit.V141OpportunityReady)
            {
                opportunityUntil=0;return false;
            }
            if(!OpportunityPending)
            {
                if(opportunitySpent || permit || !unit.V141InFullAttackArea ||
                    !owner.TryIntercept(this,out intercept)) return false;
                opportunitySpent=true;
                opportunityUntil=Time.time+Mathf.Max(.1f,owner.opportunitySeconds);
            }
            else if(!owner.TryIntercept(this,out intercept))
            { opportunityUntil=0;return false; }
            state="Intercept";permit=false;return true;
        }
        internal void BeginOpportunityAttack()
        {
            opportunityUntil=0;opportunityAttack=true;permit=false;state="Opportunity";
        }
        internal float X=>unit.FormationBody.center.x-owner.Offset.x;
        internal float Y=>unit.FormationBody.min.y-owner.Offset.y;
        internal V142Elite elite, summoner;
        internal bool summoned;

        // One battle owns one large island. Membership survives movement between modules.
        internal float ReduceEliteDamage(float damage)
        {
            if (!elite || !owner) return damage;
            int alive = 0;
            foreach (var other in owner.agents)
            {
                if (other == this || other.summoned || other.elite ||
                    !other.unit || !other.hp || other.hp.IsDead) continue;
                if (++alive >= 6) break;
            }
            return damage * (1f - Mathf.Min(.8f, .15f * alive));
        }
        internal float boostEnd, guardEnd, shieldEnd, shield;
        public bool Protected => Time.time < guardEnd;
        public float DamageScale => Time.time < boostEnd ? 1.3f : 1f;
        internal float AbsorbShield(float damage)
        {
            if(Time.time>=shieldEnd) return damage;
            float used=Mathf.Min(shield,damage);
            shield-=used;
            return damage-used;
        }
        public int HomeModule => origin.index;
        public int CurrentModule => owner.Nearest(this).index;
        internal int Pool=>elite?-1:role=="Ranged"?2:role=="Skirmisher"||role=="Charger"?1:0;
        internal bool FixedHome=>origin.module=="Camp"||origin.module=="Storage";
        internal bool Weak=>hp.CurrentHealth<=owner.lowHealth*hp.MaxHealth || unit.IsPoiseStunned ||
            unit.RemainingPoiseFraction<=owner.lowPoise;
        internal float Priority=>role=="Armored"?owner.heavyWeight:role=="Chaser"?owner.chaserWeight:1;
        internal float Limit=>owner.safeRise*(role=="Armored"? .35f:role=="Skirmisher"?1:role=="Guardian"||role=="Charger"? .5f:.7f);
        internal float Distance=>Vector2.Distance(unit.transform.position,owner.player.position);
        internal void Aim(float x)
        {
            G zone=FixedHome?origin:anchor;
            float margin=unit.FormationBody.extents.x+.12f;
            target=FixedHome || !alert ? Mathf.Clamp(x,zone.x+margin,zone.x+zone.width-margin)
                :Mathf.Clamp(x,margin,owner.island.width-margin);
        }

        internal bool CanReach(float x)
        {
            if(FixedHome && (x<origin.x+.6f || x>origin.x+origin.width-.6f)) return false;
            if(origin.upper && Mathf.Abs(Y-origin.yQ*.25f)<.4f) return x>=origin.x && x<=origin.x+origin.width;
            int a=Mathf.FloorToInt(X),b=Mathf.FloorToInt(x);
            if(a<0 || b<0 || a>=owner.floor.Length || b>=owner.floor.Length) return false;
            int dir=b>a?1:-1;
            for(int i=a;i!=b;i+=dir)
                if(owner.floor[i+dir]-owner.floor[i]>Mathf.Max(Limit,.75f)+.01f || owner.floor[i]-owner.floor[i+dir]>Mathf.Max(owner.safeRise,.75f)) return false;
            return true;
        }

        public bool Traverse()
        {
            if(timeout==0) return false;
            if(Time.time>timeout || unit.IsPoiseStunned || unit.CurrentState==EnemyController.EnemyState.Stagger)
            { timeout=0; return false; }
            float dy=launch-Y, dx=land-X;
            if(dy<=.04f && Mathf.Abs(dx)<.06f){timeout=0;unit.rb.linearVelocity=Vector2.zero;return false;}
            float dt=Time.fixedDeltaTime;
            float lift=-Physics2D.gravity.y*unit.rb.gravityScale*dt;
            unit.rb.linearVelocity=new Vector2(dy>.04f?0:Mathf.Clamp(dx/dt,-owner.climbSpeed,owner.climbSpeed),
                Mathf.Clamp(dy/dt,-owner.climbSpeed,owner.climbSpeed)+lift);
            state="Hop";
            return true;
        }

        public void Walk()=>Walk(tokenOwner && !retiring && until<=Time.time ? approachGoal : target);
        internal void Walk(float destination)
        {
            float walkTarget=owner.SafeWalkTarget(this,destination);
            float delta=walkTarget-X;
            float factor=!alert && patrol?.5f : until>Time.time?owner.retreatMultiplier :
                state=="Gather" || state=="Position" || state=="Hop" || state=="Intercept"?owner.gatherMultiplier:1f;
            if(tokenOwner && !retiring && until<=Time.time && !unit.V141Engaged)
            {
                float max=role=="Armored"?owner.armoredRush:role=="Guardian"?owner.guardianRush:owner.chaserRush;
                float tT=Mathf.InverseLerp(.75f*Mathf.Max(.01f,unit.detectionRange),0f,Distance);
                factor=delta*(owner.PlayerBounds.center.x-X)>0f ? Mathf.Lerp(1f,max,tT) : 1f;
            }
            float speed=unit.moveSpeed*factor;
            float vx=Mathf.Clamp(delta/Time.fixedDeltaTime,-speed,speed);
            vx=owner.LimitAllyApproach(this,vx,walkTarget);
            if(Mathf.Abs(vx)<.001f) delta=0;
            int sign=delta>0?1:-1;
            float half=unit.FormationBody.extents.x;
            int col=Mathf.FloorToInt(X+sign*(half+.14f));
            if(col<0 || col>=owner.floor.Length) vx=0;
            else if(Mathf.Abs(delta)>.08f)
            {
                float diff=owner.floor[col]-Y;
                bool onUpper=origin.upper && Mathf.Abs(Y-origin.yQ*.25f)<.4f;
                if(onUpper)
                {
                    if(col<origin.x || col>=origin.x+origin.width) vx=0;
                }
                else if(diff>.025f && TerrainStepAssist.IsShortRise(
                    owner.floor[col]-owner.floor[Mathf.Clamp(Mathf.FloorToInt(X),0,owner.floor.Length-1)],1f))
                {
                    // Advance normally until the actual side contact; then
                    // raise the body without starting a Hop.
                    unit.TryWalkShortStep(vx);
                }
                else if(diff>.025f)
                {
                    if(diff<=Limit+.05f && (!FixedHome || col>=origin.x && col<origin.x+origin.width))
                    {
                        launch=owner.floor[col]+.25f;
                        land=Mathf.Clamp(sign>0?col+half+.12f:col+1-half-.12f,half+.12f,owner.island.width-half-.12f);
                        timeout=Time.time+Mathf.Max(2f,(Mathf.Abs(launch-Y)+Mathf.Abs(land-X))/owner.climbSpeed+1f);
                    }
                    vx=0;
                }
                else if(diff < -Mathf.Max(owner.safeRise,.75f) && !origin.upper) vx=0;
            }
            unit.rb.linearVelocity=new Vector2(vx,unit.rb.linearVelocity.y);
            var t=unit.transform;
            var scale=t.localScale;
            scale.x=Mathf.Abs(scale.x)*Mathf.Sign(alert?owner.LocalPlayer.x-X:delta);
            t.localScale=scale;
        }
    }

    float[] floor;
    void Start()=>InitializeBattle();
    void InitializeBattle()
    {
        if(initialized || !player || island==null) return;
        initialized=true;
        respawnPosition=player.position;
        playerRb=player.GetComponent<Rigidbody2D>();
        playerBody=player.GetComponent<Collider2D>();
        if(!playerBody) playerBody=player.GetComponentInChildren<Collider2D>();
        deathY=Mathf.Min(island.bottom)*.25f-3;
        floor=new float[island.width];
        foreach(var g in island.groups) if(!g.upper)
            for(int i=0;i<g.width;i++) floor[g.x+i]=g.surface[i]*.25f;
        var initial=agents.ToArray();
        agents.Clear();
        foreach(var a in initial) RegisterEnemy(a,null);
    }

    void RegisterEnemy(Agent a,V142Elite source)
    {
        a.elite=a.unit as V142Elite;
        a.summoner=source;
        a.summoned=source != null; // Keep provenance after the caster is destroyed.
        if(a.elite) a.elite.Seed(seed,++serial);
        if(source)
        {
            a.alert=a.seen=true;
            a.last=a.change=Time.time;
            next=0;
        }
        a.owner=this;
        a.origin=a.anchor=island.groups[a.home];
        a.unit.Initialize(player);
        a.unit.v141=a;
        a.hp=a.unit.GetComponent<EnemyLife>();
        if(!a.hp) a.hp=a.unit.gameObject.AddComponent<EnemyLife>();
        a.hp.Initialize(runtimeSpawner,a.unit,a.unit.HealthMultiplier);
        if(runtimeSpawner) runtimeSpawner.TrackV15Enemy(a.unit);
        else PatchnoteEnemyVisual.TryAttach(a.unit); // live editor play test, including summons
        var c=a.unit.GetComponent<Collider2D>();
        foreach(var other in player.GetComponentsInChildren<Collider2D>()) Physics2D.IgnoreCollision(c,other);
        foreach(var other in agents) if(other.unit) Physics2D.IgnoreCollision(c,other.unit.GetComponent<Collider2D>());
        agents.Add(a);
        a.start=a.target=a.X;
        a.rest=a.origin.module=="Camp" && a.origin.enemies[1]=="Armored";
        a.patrol=a.FixedHome && !a.rest && a.role=="Chaser";
        a.label=new GameObject("Awareness").AddComponent<TextMesh>();
        a.label.anchor=TextAnchor.MiddleCenter;
        a.label.fontSize=40;
        a.label.characterSize=.13f;
        a.label.GetComponent<MeshRenderer>().sortingOrder=100;
        a.phase=Mathf.Repeat(a.start*1.73f,10);
        if(a.patrol && !source)
        {
            Idle(a);
            a.unit.rb.position+=Vector2.right*(a.target-a.X);
        }
    }

    void OnDestroy()
    {
        foreach(var a in agents) if(a.label) Destroy(a.label.gameObject);
    }

    G Nearest(Agent a)
    {
        G best=a.origin;
        float score=float.MaxValue;
        foreach(var g in island.groups)
        {
            float d=Mathf.Abs(a.Y-g.yQ*.25f)+Mathf.Abs(a.X-Mathf.Clamp(a.X,g.x,g.x+g.width));
            if(d<score){best=g;score=d;}
        }
        return best;
    }

    void Idle(Agent a)
    {
        a.state=a.patrol?"Patrol":a.rest&&!a.seen?"Rest":"Guard";
        if(!a.patrol){a.Aim(a.start);return;}
        float center=a.origin.x+a.origin.width*.5f;
        float dist=Mathf.Max(.1f,a.origin.width*.5f-.8f);
        float time=dist/Mathf.Max(.1f,a.unit.moveSpeed*.5f);
        float phase=Mathf.Repeat(Time.time+a.phase,2*time+patrolPause);
        float fraction=Mathf.Clamp01(Mathf.Min(phase,2*time+patrolPause-phase)/time);
        a.Aim(center+Mathf.Sign(center-island.width*.5f)*dist*fraction);
    }

    void FixedUpdate()
    {
        if(!player) return;
        if(!initialized) return;
        if(!runtimeSpawner && LocalPlayer.y<deathY)
        {
            player.position=respawnPosition;
            player.GetComponent<Rigidbody2D>().linearVelocity=Vector2.zero;
        }
        float now=Time.time;
        forecastFeet=PredictFallFeet();
        agents.RemoveAll(a=>{if(a.unit && a.hp && !a.hp.IsDead) return false; if(a.selected) next=0; if(a.label) Destroy(a.label.gameObject);return true;});
        var queue=new Queue<Agent>();
        var detected=new HashSet<Agent>();
        foreach(var a in agents)
        {
            a.permit=false;
            if(!a.unit.V141Engaged) {a.freeAttack=false;a.opportunityAttack=false;if(a.held || a.retiring || a.unit.IsPoiseStunned || a.until>now) a.tokenOwner=false;}
            if(a.Pool==0 && a.opportunitySpent)
            {
                bool inside=a.unit.V141InFullAttackArea;
                a.opportunityOutside=inside?0:a.opportunityOutside+Time.fixedDeltaTime;
                if(OpportunityMayRearm(inside,a.opportunityOutside,opportunityRearmDelay,
                    a.OpportunityPending || a.opportunityAttack)) a.opportunitySpent=false;
                if(a.unit.IsPoiseStunned || !a.alert || a.until>now) a.ClearOpportunity();
            }
            if(a.Distance<=(a.alert?a.unit.loseRange:a.unit.detectionRange))
            { queue.Enqueue(a);detected.Add(a); }
            if(a.Y < deathY){next=0;Destroy(a.label.gameObject);a.hp.Die();}
        }
        agents.RemoveAll(a=>!a.unit || !a.hp || a.hp.IsDead);
        while(queue.Count>0)
        {
            var a=queue.Dequeue();
            if(!Alive(a)) continue;
            foreach(var b in agents)
                if(!detected.Contains(b) && (a.origin.index==b.origin.index ||
                    Vector2.Distance(a.unit.transform.position,b.unit.transform.position)<=relay))
                { detected.Add(b);queue.Enqueue(b); }
        }
        foreach(var a in agents)
        {
            if(detected.Contains(a)) a.last=now;
            bool active=detected.Contains(a) || a.alert && now-a.last<lostDelay;
            if(active!=a.alert)
            {
                a.change=now;
                a.alert=active;
                a.seen=true;
                next=0;
                if(!active)
                {
                    a.selected=false;a.slotValid=false;a.ClearOpportunity();a.reserved=0;a.tokenOwner=false;a.promoted=false;a.pressurePlaced=false;a.pressureRole=false;a.dwell=0;
                    if(!a.FixedHome){a.anchor=Nearest(a);a.start=Mathf.Clamp(a.X,a.anchor.x,a.anchor.x+a.anchor.width);}
                }
            }
            if(!active && !a.retiring && !a.unit.V141Engaged) Idle(a);
            else if(a.until>now && Mathf.Abs(a.target-a.X)<.2f) a.state="Recovery";
            float t=Mathf.Repeat(now,1.6f);
            bool sleep=a.rest&&!a.seen;
            a.UpdateEmote(showFormationDebugText ? null :
                a.unit.IsPoiseStunned ? "Stun" :
                active && now-a.change<.7f ? "Alert" :
                a.retiring || a.until>now ? "Retreat" :
                !active && sleep ? "Sleep" : !active && !a.patrol ? "Idle" : null);
            if(showFormationDebugText)
            {
            a.label.text=a.timeout>0?"Hop":a.unit.IsPoiseStunned?"Stagger":
                a.retiring?"Yield":a.unit.V141Engaged && a.freeAttack?"Throw":a.state;
            if(a.OpportunityPending || a.opportunityAttack) a.label.text+=" O";
            else if(a.donor!=null) a.label.text+=" Temp";
            else if(a.tokenOwner) a.label.text+=" T";
            else if(a.pressureRole && a.dwell>0) a.label.text+=$" {a.dwell:F1}s";
            if(a.selected && a.Pool==0) a.label.text+=$" {(a.side<0?"L":"R")}{a.rank+1}";
            if(a.elite) a.label.text=a.role+" "+a.label.text;
            if(a.Protected) a.label.text+=" Guard";
            if(a.DamageScale>1) a.label.text+=" +30%";
            if(a.shieldEnd>now && a.shield>0) a.label.text+=" Shield";
            a.label.color=a.timeout>0?Color.cyan:active?new Color(1f,.65f,.25f):Color.white;
            a.label.transform.position=new Vector3(a.unit.FormationBody.center.x,a.unit.FormationBody.max.y+1.1f,-2);
            }
            else if(a.label.text.Length>0) a.label.text="";
            bool broke=a.unit.IsPoiseStunned && !a.broken;
            a.broken=a.unit.IsPoiseStunned;
            if(a.selected && !a.retiring && (broke || a.held && !a.unit.V141Engaged && a.Weak)) Swap(a);
            if(a.disrupted)
            {
                a.disrupted=false;
                a.ClearOpportunity();
                a.pressurePlaced=false;
                a.timeout=0;
                a.until=now+retreatTime;
                a.Aim(a.X+(a.X<LocalPlayer.x?-1:1)*spacing*2);
                a.state="Retreat";
                next=0;
            }
            if(!a.alert) a.until=0;
            bool dwelling=a.Pool==0 && a.alert && a.pressureRole && !a.selected && !a.retiring &&
                a.until<=now && a.exchangeUntil<=now && !a.unit.IsPoiseStunned && a.unit.V141InAttackArea;
            a.dwell=NextDwell(a.dwell,dwelling,Time.fixedDeltaTime,temporaryDwell);
            a.held=a.unit.V141Engaged;
        }
        ResolveExchanges();
        if(now>=nextExchange){nextExchange=now+Mathf.Max(.1f,exchangeRefresh);Exchange();}
        if(now>=next){next=now+refresh;Assign();}
        TrackSlots();
        for(int pool=0;pool<3;pool++) Grant(pool);
    }

    void Swap(Agent old)
    {
        Agent best=null;
        float score=-1;
        foreach(var a in agents)
        {
            if(a==old || a.Pool!=0 || !a.alert || a.selected || a.retiring || a.donor!=null || a.Weak || a.unit.V141Engaged ||
                a.until>Time.time || !a.CanReach(old.target)) continue;
            float v=a.Priority/(1+Mathf.Abs(a.X-old.target));
            if(v>score){best=a;score=v;}
        }
        if(best!=null)
        {
            best.ClearOpportunity();best.selected=true;best.side=old.side;best.rank=old.rank;
            best.Aim(old.target);best.formationGoal=old.formationGoal;best.slotValid=old.slotValid;
            best.reserved=Time.time+reservationTime;best.pressurePlaced=false;best.pressureRole=false;best.dwell=0;
        }
        else if(!old.unit.IsPoiseStunned) return;
        next=0;
        old.selected=false;old.slotValid=false;old.ClearOpportunity();old.tokenOwner=false;old.promoted=false;old.pressurePlaced=false;old.pressureRole=true;old.dwell=0;old.reserved=0;old.until=Time.time+retreatTime;
        old.Aim(old.X+old.side*spacing*2);
        old.state="Retreat";
    }

    // No horizontal input extrapolation: only the current X and downward
    // physics are used. Sweep the player body to the first solid landing.
    float PredictedPlayerX()=>PlayerBounds.center.x;
    public static float FallDistance(float velocityY,float gravityY,float seconds)
    {
        if(velocityY>=0 || seconds<=0) return 0;
        return Mathf.Max(0,-velocityY*seconds-.5f*gravityY*seconds*seconds);
    }
    Vector2 PredictFallFeet()
    {
        Bounds body=PlayerBounds;
        Vector2 feet=new Vector2(body.center.x,body.min.y);
        if(!playerRb || !playerBody) return feet;
        float drop=FallDistance(playerRb.linearVelocity.y,Physics2D.gravity.y*playerRb.gravityScale,fallPredictionSeconds);
        if(drop<=.01f) return feet;
        float nearest=drop+1;
        foreach(var hit in Physics2D.BoxCastAll(WorldPlayerBounds.center,body.size,0,Vector2.down,drop))
            if(hit.collider && !hit.collider.isTrigger && hit.collider.CompareTag("Ground") &&
                hit.normal.y>.5f && hit.distance<nearest) nearest=hit.distance;
        return nearest<=drop?feet+Vector2.down*nearest:feet;
    }
    bool TryIntercept(Agent a,out float target)
    {
        target=a.X;
        float side=Mathf.Abs(a.X-forecastFeet.x)>.03f?Mathf.Sign(a.X-forecastFeet.x):a.side;
        Vector2 d=Distances(a);
        float ideal=forecastFeet.x+side*d.y;
        float best=float.PositiveInfinity;
        float reach=a.unit.attackRange+a.unit.FormationBody.extents.x+PlayerBounds.extents.x;
        // The predicted landing must be reachable along this enemy's terrain.
        // Try the exact offset as well as supported column centers.
        for(int col=-2;col<floor.Length;col++)
        {
            float x=col==-2?ideal:col==-1?a.X:col+.5f;
            if((x-forecastFeet.x)*side<d.x-.01f || !ValidPosition(a,x)) continue;
            float height=SurfaceY(a,x)-forecastFeet.y;
            if(Vector2.Distance(new Vector2(x,SurfaceY(a,x)),forecastFeet)>reach) continue;
            float score=Mathf.Abs(x-ideal)+2*Mathf.Abs(height)+.1f*Mathf.Abs(a.X-x);
            if(score<best){best=score;target=x;}
        }
        return best<float.PositiveInfinity;
    }

    Vector2 Distances(Agent a)
    {
        float min=chaserMin,goal=chaserGoal;
        switch(a.role)
        {
            case "Guardian":min=guardianMin;goal=guardianGoal;break;
            case "Armored":min=armoredMin;goal=armoredGoal;break;
            case "Skirmisher":min=skirmisherMin;goal=skirmisherGoal;break;
            case "Charger":min=chargerMin;goal=chargerGoal;break;
            case "Ranged":min=rangedMin;goal=rangedGoal;break;
        }
        float bodyDistance=a.unit.FormationBody.extents.x+PlayerBounds.extents.x+playerBodyGap;
        bool melee=a.Pool==0 || a.elite && a.role=="Commander";
        if(a.Pool==0){min=formationMinFraction;goal=formationGoalFraction;}
        return EngagementDistances(a.unit.attackRange,a.unit.AttackStartFraction,min,goal,
            bodyDistance,distanceDeadband,melee);
    }

    bool SameHeight(Bounds a,Bounds b)
        => Mathf.Abs(a.center.y-b.center.y)<a.extents.y+b.extents.y-.05f;

    float SafeWalkTarget(Agent a,float desired)
    {
        if(!a.alert || a.unit.V141Engaged || a.unit.IsPoiseStunned) return desired;
        Bounds hero=PlayerBounds,body=LocalBounds(a.unit.FormationBody);
        if(!SameHeight(body,hero)) return desired;
        float px=hero.center.x,dx=a.X-px;
        Vector2 distances=Distances(a);
        float side=Mathf.Abs(dx)>.03f?Mathf.Sign(dx):
            (a.side!=0?a.side:Mathf.Sign(desired-px));
        // Explicit opposite-side slots may be crossed; never stop inside the
        // gap. This keeps the existing non-solid enemy traversal functional.
        bool crossing=!a.elite && Mathf.Abs(desired-px)>=distances.x &&
            (desired-px)*side<0 && ValidPosition(a,desired);
        if(crossing) return desired;
        if(Mathf.Abs(dx)<distances.x)
        {
            float retreat=px+side*distances.y;
            if(ValidPosition(a,retreat)) return retreat;
            // Find the furthest available outward position instead of walking
            // into an inaccessible wall or forcing a teleport.
            for(float distance=distances.y-.25f;distance>Mathf.Abs(dx)+.05f;distance-=.25f)
            {
                float x=px+side*distance;
                if(ValidPosition(a,x)) return x;
            }
            return a.X;
        }
        float target=desired;
        float minimum=a.Pool==0 && a.selected?distances.x:distances.y;
        if((desired-px)*side<minimum) target=px+side*minimum;
        if(!ValidPosition(a,target)) return a.X;
        if(Mathf.Abs(target-a.X)<=distanceDeadband) return a.X;
        return target;
    }

    // No solid ally colliders: keep physical body separation on arrival, but
    // allow units with distinct distant slots to pass one another.
    float LimitAllyApproach(Agent a,float vx,float goal)
    {
        if(!a.alert || Mathf.Abs(vx)<.001f) return vx;
        Bounds body=a.unit.FormationBody;
        float sign=Mathf.Sign(vx),step=Mathf.Abs(vx)*Time.fixedDeltaTime;
        foreach(var b in agents)
        {
            if(b==a || !Alive(b) || !SameHeight(body,b.unit.FormationBody)) continue;
            float gap=body.extents.x+b.unit.FormationBody.extents.x+allyBodyGap;
            float delta=(b.X-a.X)*sign;
            if(delta<0 || Mathf.Abs(goal-b.X)>=gap && Mathf.Abs(goal-b.target)>=gap) continue;
            step=Mathf.Min(step,Mathf.Max(0,delta-gap));
        }
        return sign*step/Mathf.Max(.0001f,Time.fixedDeltaTime);
    }

    float SlotX(Agent a,float px,int side,int rank)
    {
        float inner=Distances(a).y;
        return px+side*(inner+spacing*rank);
    }
    float SurfaceY(Agent a,float x)
    {
        if(a.origin.upper && Mathf.Abs(a.Y-a.origin.yQ*.25f)<.4f) return a.origin.yQ*.25f;
        return floor[Mathf.Clamp(Mathf.FloorToInt(x),0,floor.Length-1)];
    }
    bool ValidPosition(Agent a,float x)
    {
        float margin=a.unit.FormationBody.extents.x+.12f;
        if(x<margin || x>island.width-margin || !a.CanReach(x)) return false;
        if(a.FixedHome && (x<a.origin.x+margin || x>a.origin.x+a.origin.width-margin)) return false;
        if(a.origin.upper && Mathf.Abs(a.Y-a.origin.yQ*.25f)<.4f &&
           (x<a.origin.x+margin || x>a.origin.x+a.origin.width-margin)) return false;
        return true;
    }
    struct OccupiedStation
    {
        public Vector2 feet;
        public Vector2 extents;
    }
    bool Available(Agent a,Vector2 point,List<OccupiedStation> occupied,float gap)
    {
        Bounds body=a.unit.FormationBody;
        foreach(var other in occupied)
        {
            if(Vector2.Distance(other.feet,point)<gap-.001f) return false;
            float verticalMin=Mathf.Max(point.y,other.feet.y);
            float verticalMax=Mathf.Min(point.y+body.size.y,other.feet.y+other.extents.y*2f);
            if(verticalMax>verticalMin && Mathf.Abs(other.feet.x-point.x)<
                body.extents.x+other.extents.x+allyBodyGap) return false;
        }
        return true;
    }
    Vector2 PositionAt(Agent a,float x)=>new Vector2(x,SurfaceY(a,x));
    void Occupy(Agent a,float x,List<OccupiedStation> occupied)
        =>occupied.Add(new OccupiedStation{feet=PositionAt(a,x),extents=a.unit.FormationBody.extents});

    void TrackSlots()
    {
        foreach(var a in agents)
            if(a.alert && a.selected && !a.retiring && a.Pool==0 && !a.unit.V141Engaged &&
                a.until<=Time.time && !a.unit.IsPoiseStunned)
                a.state=a.OpportunityPending?"Intercept":a.FormationComplete?"Surround":"Gather";
    }

    void Assign()
    {
        float now=Time.time,px=PredictedPlayerX();
        int[] counts={0,0};
        var occupied=new List<OccupiedStation>();
        agents.Sort((a,b)=>Score(b).CompareTo(Score(a)));
        var locked=new HashSet<Agent>();
        var slotKeys=new HashSet<(int side,int rank)>();
        // Reserve the actual locations of committed attacks, hops and retreats.
        foreach(var a in agents)
        {
            if(!a.alert || a.elite) continue;
            if(a.retiring || a.tokenOwner || a.unit.V141Engaged || a.OpportunityPending || a.until>now || a.timeout>0 || a.unit.IsPoiseStunned ||
                (a.selected && (a.reserved>now || a.promoted && (a.exchangeUntil>now || a.donor!=null))))
            {
                locked.Add(a);
                float x=a.unit.V141Engaged || a.unit.IsPoiseStunned?a.X:a.OpportunityPending?a.intercept:a.tokenOwner?a.approachGoal:a.target;
                Occupy(a,x,occupied);
                if(a.selected && !a.retiring && a.slotValid && Mathf.Abs(x-a.formationGoal)>.1f)
                    Occupy(a,a.formationGoal,occupied);
                if(a.Pool==0)
                {
                    if(!a.selected || a.side==0) a.side=x<px?-1:1;
                    counts[a.side<0?0:1]++;
                    if(a.selected && !a.retiring) slotKeys.Add((a.side,a.rank));
                }
            }
        }
        // Reserve a logical side/rank before checking arrival. A temporary
        // height mismatch is not a reason to send a participant to pressure.
        // Only actual exchange lockout prevents a reserve filling a vacancy.
        foreach(var a in agents)
        {
            if(!a.alert || a.Pool!=0 || locked.Contains(a)) continue;
            if(!CanFillFormationVacancy(a.selected,a.exchangeUntil,now)) continue;
            if(a.donor==null && a.exchangeUntil<=now) a.promoted=false;
            float best=float.PositiveInfinity,goal=a.X,waypoint=a.X;
            int chosen=0,rank=0;
            bool exact=false;
            Vector2 distances=Distances(a);
            float reach=Mathf.Max(distances.y,a.unit.attackRange*a.unit.AttackStartFraction+
                a.unit.FormationBody.extents.x+PlayerBounds.extents.x);
            for(int i=0;i<2;i++)
            {
                int side=i==0?-1:1;
                for(int r=0;r<=agents.Count;r++)
                {
                    float ideal=SlotX(a,px,side,r);
                    if(Mathf.Abs(ideal-px)>reach+.001f) break;
                    if(slotKeys.Contains((side,r))) continue;
                    // Slot is defined in player-relative space; find a safe
                    // reachable destination, including intermediate columns.
                    float localBest=float.PositiveInfinity,localGoal=ideal,localWalk=a.X;
                    bool localExact=false;
                    for(int col=-2;col<floor.Length;col++)
                    {
                        float x=col==-2?ideal:col==-1?a.X:col+.5f;
                        float signed=(x-px)*side;
                        if(Mathf.Abs(x-px)<distances.x-.001f || !ValidPosition(a,x) ||
                            !Available(a,PositionAt(a,x),occupied,spacing)) continue;
                        bool fits=signed>=distances.x-.001f && signed<=reach+.001f &&
                            Mathf.Abs(x-ideal)<=Mathf.Max(.5f,spacing*.45f);
                        // If the intended slot cannot yet be reached, advance
                        // along the supported terrain toward it, not away.
                        if(!fits && (Mathf.Abs(x-ideal)>=Mathf.Abs(a.X-ideal)-arrivalTolerance ||
                            Mathf.Abs(x-px)<=reach || Mathf.Abs(x-ideal)<arrivalTolerance)) continue;
                        float value=(fits?0:100f)+Mathf.Abs(x-ideal)*4f+
                            Mathf.Abs(SurfaceY(a,x)-forecastFeet.y)*.4f+Mathf.Abs(a.X-x)*.05f;
                        if(value<localBest){localBest=value;localGoal=fits?x:ideal;localWalk=x;localExact=fits;}
                    }
                    if(float.IsPositiveInfinity(localBest)) continue;
                    float cost=counts[i]*100f+localBest+Mathf.Abs(a.X-localWalk)*.2f+
                        (a.selected && a.side!=side?200f:0)+(a.selected && a.rank!=r?10f:0);
                    if(cost<best){best=cost;goal=localGoal;waypoint=localWalk;chosen=side;rank=r;exact=localExact;}
                }
            }
            a.selected=chosen!=0;
            if(!a.selected){a.slotValid=false;a.ClearOpportunity();a.reserved=0;a.tokenOwner=false;a.promoted=false;continue;}
            a.side=chosen;a.rank=rank;counts[chosen<0?0:1]++;
            slotKeys.Add((chosen,rank));
            a.formationGoal=goal;a.slotValid=exact;
            a.pressurePlaced=false;a.pressureRole=false;a.dwell=0;a.Aim(waypoint);
            a.state=a.FormationComplete?"Surround":"Gather";
            Occupy(a,a.target,occupied);
        }
        // Keep existing pressure stations until their independent refresh.
        foreach(var a in agents)
        {
            if(!a.alert || a.Pool!=0 || a.selected || locked.Contains(a)) continue;
            if(a.pressurePlaced && now<a.pressureNext && ValidPosition(a,a.target) &&
                Available(a,PositionAt(a,a.target),occupied,pressureSpacing) && Mathf.Abs(a.target-LocalPlayer.x)>=Distances(a).x)
            {
                locked.Add(a);
                a.side=a.target<px?-1:1;counts[a.side<0?0:1]++;
                Occupy(a,a.target,occupied);
                a.state="Pressure";
            }
        }
        foreach(var a in agents)
        {
            if(!a.alert || a.elite || a.selected || locked.Contains(a)) continue;
            if(a.Pool==0)
            {
                float best=float.PositiveInfinity,goal=a.X;
                bool found=false;
                // Sample supported columns rather than clamping impossible
                // stations onto the same platform edge. Upper decks stay local.
                for(int col=0;col<floor.Length;col++)
                {
                    float x=col+.5f;
                    if(!ValidPosition(a,x)) continue;
                    Vector2 point=PositionAt(a,x);
                    if(!Available(a,point,occupied,pressureSpacing)) continue;
                    int i=x<px?0:1;
                    float d=Mathf.Abs(x-px);
                    if(d<Mathf.Max(spacing,Distances(a).y)) continue;
                    float cost=counts[i]*30f+Mathf.Abs(d-PressureRange*.75f)*2f+
                        Mathf.Abs(a.X-x)*.35f+Mathf.Abs(point.y-LocalPlayer.y)*.3f+
                        (a.pressurePlaced?Mathf.Abs(a.target-x)*.45f:0);
                    if(cost<best){best=cost;goal=x;found=true;}
                }
                a.pressurePlaced=found;a.pressureRole=true;
                a.pressureNext=now+Mathf.Max(.1f,pressureRefresh);
                if(found) a.Aim(goal); else a.target=a.X;
                a.side=a.target<px?-1:1;counts[a.side<0?0:1]++;
                a.state="Pressure";Occupy(a,a.target,occupied);
                continue;
            }
            a.state="Position";
            float bestValue=float.NegativeInfinity,station=a.X;
            foreach(var g in island.groups)
            {
                if(g.upper!=a.origin.upper || a.FixedHome && g!=a.origin) continue;
                foreach(float c in g.centers)
                {
                    float x=g.x+c;
                    if(!ValidPosition(a,x) || !Available(a,PositionAt(a,x),occupied,spacing)) continue;
                    float range=Distances(a).y;
                    if(Mathf.Abs(x-px)<Distances(a).x) continue;
                    float value=-Mathf.Abs(Mathf.Abs(px-x)-range)-.2f*Mathf.Abs(a.X-x)
                        +(a.Pool==2?g.yQ*.12f:a.role=="Charger"?g.width*.12f:0);
                    if(value>bestValue){bestValue=value;station=x;}
                }
            }
            if(bestValue>float.NegativeInfinity) a.Aim(station); else a.target=a.X;
            Occupy(a,a.target,occupied);
        }
    }

    bool Alive(Agent a)=>a!=null && a.unit && a.hp && !a.hp.IsDead;
    void Yield(Agent a)
    {
        a.retiring=false;a.selected=false;a.slotValid=false;a.ClearOpportunity();a.tokenOwner=false;a.promoted=false;
        a.reserved=0;a.pressurePlaced=false;a.pressureRole=true;a.dwell=0;a.pressureNext=0;
        a.exchangeUntil=Time.time+exchangeLock;
        a.state="Pressure";a.Aim(a.X);next=0;
    }
    void ResolveExchanges()
    {
        foreach(var a in agents)
        {
            if(a.donor==null) continue;
            if(!a.selected || !a.alert)
            {
                if(Alive(a.donor)) a.donor.retiring=false;
                a.donor=null;next=0;continue;
            }
            if(!Alive(a.donor) || !a.donor.unit.V141Engaged)
            {
                if(Alive(a.donor)) Yield(a.donor);
                a.donor=null;
            }
        }
        // A dead/despawned recipient must not leave its donor locked forever.
        foreach(var a in agents)
            if(a.retiring)
            {
                bool paired=agents.Exists(b=>b.donor==a);
                if(!paired){a.retiring=false;next=0;}
                else if(!a.unit.V141Engaged) Yield(a);
            }
    }
    void Exchange()
    {
        float now=Time.time,px=PredictedPlayerX();
        int reserves=0,pending=0;
        foreach(var a in agents)
        {
            if(a.Pool!=0) continue;
            if(a.donor!=null) pending++;
            if(a.alert && !a.retiring && !a.selected) reserves++;
        }
        int headroom=TemporaryCapacity(reserves,reservesPerTemporary)-pending;
        if(headroom<=0) return;
        var candidates=new List<Agent>();
        foreach(var a in agents)
            if(a.Pool==0 && a.alert && !a.selected && !a.retiring && a.donor==null &&
                a.until<=now && a.exchangeUntil<=now && a.pressureRole && a.dwell+.0001f>=temporaryDwell && a.unit.V141Ready)
                candidates.Add(a);
        candidates.Sort((a,b)=>Mathf.Abs(a.X-px).CompareTo(Mathf.Abs(b.X-px)));
        foreach(var incoming in candidates)
        {
            if(headroom<=0) break;
            Agent donor=null;float best=float.NegativeInfinity;
            foreach(var a in agents)
            {
                if(a.Pool!=0 || !a.alert || !a.selected || a.retiring || a.donor!=null ||
                    a.exchangeUntil>now || a.until>now || a.freeAttack || a.OpportunityPending || a.opportunityAttack) continue;
                // Require actual proximity improvement; prevents stationary
                // direction changes and ping-pong exchanges.
                float improvement=Mathf.Abs(a.X-px)-Mathf.Abs(incoming.X-px);
                if(improvement<.75f) continue;
                float score=improvement+(a.Weak?2f:0)+(a.tokenOwner?1000f:0);
                if(score>best){best=score;donor=a;}
            }
            if(donor==null) continue;
            incoming.ClearOpportunity();donor.retiring=true;donor.permit=false;donor.state="Yield";
            incoming.selected=true;incoming.promoted=true;incoming.pressurePlaced=false;incoming.pressureRole=false;incoming.dwell=0;
            incoming.exchangeUntil=now+exchangeLock;incoming.reserved=0;
            incoming.side=donor.side;incoming.rank=donor.rank;incoming.Aim(incoming.X);incoming.slotValid=false;incoming.formationGoal=donor.formationGoal;
            incoming.state="Surround";incoming.donor=donor;
            if(!donor.unit.V141Engaged){Yield(donor);incoming.donor=null;}
            headroom--;next=0;
        }
    }

    float Score(Agent a)=> (a.unit.V141Engaged && a.selected?200:0)+(a.reserved>Time.time?100:0)+(a.selected? 10f:0)+
        a.Priority/(1+a.Distance/10);

    // Reserve the approach separately from permission to begin a swing.
    bool PrepareApproach(Agent a,float now)
    {
        if(a.retryAt>now || a.unit.IsPoiseStunned || a.OpportunityPending || a.opportunityAttack ||
           !(a.unit.V141OpportunityReady || (a.tokenOwner && a.timeout>0))) return false;
        float px=PlayerBounds.center.x;
        float gap=Mathf.Abs(a.X-px);
        if(!a.tokenOwner || a.unit.V141Ready || gap<a.bestGap-.1f)
        {
            a.bestGap=gap;
            a.progressUntil=now+approachTimeout;
        }
        else if(now>=a.progressUntil)
        {
            a.retryAt=now+Mathf.Max(.25f,refresh);
            next=0;
            return false;
        }
        a.approachGoal=a.X;
        if(a.unit.V141Ready) return true;
        float ideal=px+(a.X<px?-1f:1f)*Distances(a).y;
        if(ValidPosition(a,ideal)) a.approachGoal=ideal;
        else if(ValidPosition(a,a.target) && Mathf.Abs(a.target-px)<gap) a.approachGoal=a.target;
        else if(a.timeout<=0) return false;
        return true;
    }

    void Grant(int pool)
    {
        int count=0,used=0;
        float now=Time.time;
        var ready=new List<Agent>();
        foreach(var a in agents)
        {
            if(a.Pool!=pool || a.retiring) continue;
            bool engaged=a.unit.V141Engaged;
            if(engaged && !a.freeAttack && !a.opportunityAttack) used++;
            if(!a.alert || a.until>now)
            {
                a.tokenOwner=false;
                continue;
            }
            if(pool==0 && !a.selected)
            {
                a.tokenOwner=false;
                // Give a close pass priority over starting a new rock throw.
                if(!a.OpportunityPending && !a.opportunityAttack && a.unit.PressureReady &&
                   (a.opportunitySpent || !a.unit.V141InFullAttackArea || !TryIntercept(a,out _)))
                { a.permit=true; a.freeAttack=true; }
                continue;
            }
            count++;
            if(engaged) continue;
            if(pool==0)
            {
                if(!PrepareApproach(a,now))
                {
                    if(a.tokenOwner) next=0;
                    a.tokenOwner=false;
                    continue;
                }
            }
            else if(!a.unit.V141Ready) continue;
            a.wait+=Time.fixedDeltaTime;
            ready.Add(a);
        }
        float Weight(Agent a)=>(a.promoted?100f:0f)+(a.tokenOwner?50f:0f)+
            (a.reserved>now?10f:0f)+a.Priority+a.wait*.15f;
        ready.Sort((a,b)=>Weight(b).CompareTo(Weight(a)));
        int capacity=Capacity(count);
        foreach(var a in ready)
        {
            if(used>=capacity){a.tokenOwner=false;continue;}
            used++;
            a.wait=0;a.reserved=0;
            a.tokenOwner=pool==0;
            a.permit=a.unit.V141Ready;
            if(a.tokenOwner) a.state=a.permit?"Strike":"Rush";
        }
    }
}

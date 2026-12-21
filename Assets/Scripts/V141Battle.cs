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
    [Min(0f)] public float predictionSeconds=.2f;
    [Min(.05f)] public float arrivalTolerance=.4f;
    public float lowHealth=.3f, lowPoise=.2f, heavyWeight=1.5f, chaserWeight=.75f;
    [Header("V14.4 pressure and token relay")]
    [Min(1f)] public float pressureSpacing=3.5f;
    [Min(.1f)] public float pressureRefresh=1f, exchangeRefresh=.2f;
    [Min(.1f)] public float pressureRange=6f, pressureSpeed=8f, pressureDiameter=.25f;
    [Min(.4f)] public float pressureWindup=.4f;
    [Min(1)] public int reservesPerTemporary=4;
    [Min(.1f)] public float exchangeLock=1.5f;
    public V144Rock pressurePrefab;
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
            foreach(var x in g.centers) Gizmos.DrawWireSphere(new Vector3(g.x+x,g.yQ*.25f,0),.12f);
        }
        if(!Application.isPlaying) return;
        foreach(var a in agents) if(a.unit)
        {
            Gizmos.color=a.selected?Color.green:Color.gray;
            Gizmos.DrawLine(a.unit.transform.position,new Vector3(a.target,a.Y,0));
        }
    }
    public static int Capacity(int participants)=>(participants+1)/2;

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
        internal float target,start,last,wait,change,until,reserved,launch,land,timeout,phase;
        internal bool freeAttack,seen,held,broken,patrol,rest,disrupted;
        internal int side,rank;
        internal float pressureNext,exchangeUntil;
        internal bool retiring,tokenOwner,promoted;
        internal Agent donor;
        internal bool pressurePlaced;
        internal float X=>unit.FormationBody.center.x;
        internal float Y=>unit.FormationBody.min.y;
        internal V142Elite elite, summoner;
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

        public void Walk()
        {
            float delta=target-X;
            float factor=!alert && patrol?.5f : until>Time.time?owner.retreatMultiplier :
                state=="Gather" || state=="Position" || state=="Hop"?owner.gatherMultiplier:1f;
            float speed=unit.moveSpeed*factor;
            float vx=Mathf.Clamp(delta/Time.fixedDeltaTime,-speed,speed);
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
            scale.x=Mathf.Abs(scale.x)*Mathf.Sign(alert?owner.player.position.x-X:delta);
            t.localScale=scale;
        }
    }

    float[] floor;
    void Start()
    {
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
        a.hp.Initialize(null,a.unit,a.unit.HealthMultiplier);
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
        if(player.position.y<deathY)
        {
            player.position=new Vector3(1,1.5f,0);
            player.GetComponent<Rigidbody2D>().linearVelocity=Vector2.zero;
        }
        float now=Time.time;
        agents.RemoveAll(a=>{if(a.unit && a.hp && !a.hp.IsDead) return false; if(a.label) Destroy(a.label.gameObject);return true;});
        var queue=new Queue<Agent>();
        var detected=new HashSet<Agent>();
        foreach(var a in agents)
        {
            a.permit=false;
            if(!a.unit.V141Engaged) {a.freeAttack=false;if(!a.retiring) a.tokenOwner=false;}
            if(a.Distance<=(a.alert?a.unit.loseRange:a.unit.detectionRange))
            { queue.Enqueue(a);detected.Add(a); }
            if(a.Y < deathY){Destroy(a.label.gameObject);a.hp.Die();}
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
                    a.selected=false;a.reserved=0;a.tokenOwner=false;a.promoted=false;a.pressurePlaced=false;
                    if(!a.FixedHome){a.anchor=Nearest(a);a.start=Mathf.Clamp(a.X,a.anchor.x,a.anchor.x+a.anchor.width);}
                }
            }
            if(!active && !a.retiring && !a.unit.V141Engaged) Idle(a);
            else if(a.until>now && Mathf.Abs(a.target-a.X)<.2f) a.state="Recovery";
            float t=Mathf.Repeat(now,1.6f);
            bool sleep=a.rest&&!a.seen;
            a.label.text=a.timeout>0?"Hop":a.unit.IsPoiseStunned?"Stagger":
                a.retiring?"Yield":a.unit.V141Engaged && a.freeAttack?"Throw":a.state;
            if(a.donor!=null) a.label.text+=" Temp";
            else if(a.tokenOwner) a.label.text+=" T";
            if(a.elite) a.label.text=a.role+" "+a.label.text;
            if(a.Protected) a.label.text+=" Guard";
            if(a.DamageScale>1) a.label.text+=" +30%";
            if(a.shieldEnd>now && a.shield>0) a.label.text+=" Shield";
            a.label.color=a.timeout>0?Color.cyan:active?new Color(1f,.65f,.25f):Color.white;
            a.label.transform.position=new Vector3(a.X,a.unit.FormationBody.max.y+1.1f,-2);
            bool broke=a.unit.IsPoiseStunned && !a.broken;
            a.broken=a.unit.IsPoiseStunned;
            if(a.selected && !a.retiring && (broke || a.held && !a.unit.V141Engaged && a.Weak)) Swap(a);
            if(a.disrupted)
            {
                a.disrupted=false;
                a.pressurePlaced=false;
                a.timeout=0;
                a.until=now+retreatTime;
                a.Aim(a.X+(a.X<player.position.x?-1:1)*spacing*2);
                a.state="Retreat";
                next=0;
            }
            if(!a.alert) a.until=0;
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
            best.selected=true;best.side=old.side;best.rank=old.rank;
            best.Aim(old.target);
            best.reserved=Time.time+reservationTime;best.pressurePlaced=false;
        }
        else if(!old.unit.IsPoiseStunned) return;
        next=0;
        old.selected=false;old.tokenOwner=false;old.promoted=false;old.pressurePlaced=false;old.reserved=0;old.until=Time.time+retreatTime;
        old.Aim(old.X+old.side*spacing*2);
        old.state="Retreat";
    }

    float PredictedPlayerX()
    {
        var body=player.GetComponent<Rigidbody2D>();
        return player.position.x+(body?Mathf.Clamp(body.linearVelocity.x*predictionSeconds,-2f,2f):0f);
    }

    float SlotX(Agent a,float px,int side,int rank)
    {
        float inner=Mathf.Min(1.15f,Mathf.Max(.65f,a.unit.attackRange*a.unit.AttackStartFraction));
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
    static bool Available(Vector2 point,List<Vector2> occupied,float gap)
    {
        foreach(var other in occupied)
            if(Vector2.Distance(other,point)<gap-.001f) return false;
        return true;
    }
    Vector2 PositionAt(Agent a,float x)=>new Vector2(x,SurfaceY(a,x));

    void TrackSlots()
    {
        foreach(var a in agents)
            if(a.alert && a.selected && !a.retiring && a.Pool==0 && !a.unit.V141Engaged &&
                a.until<=Time.time && !a.unit.IsPoiseStunned)
                a.state=Mathf.Abs(a.target-a.X)<arrivalTolerance?"Surround":"Gather";
    }

    void Assign()
    {
        float now=Time.time,px=PredictedPlayerX();
        int[] counts={0,0};
        var occupied=new List<Vector2>();
        agents.Sort((a,b)=>Score(b).CompareTo(Score(a)));
        var locked=new HashSet<Agent>();
        // Reserve the actual locations of committed attacks, hops and retreats.
        foreach(var a in agents)
        {
            if(!a.alert || a.elite) continue;
            if(a.retiring || a.unit.V141Engaged || a.until>now || a.timeout>0 || a.unit.IsPoiseStunned ||
                (a.selected && (a.reserved>now || a.promoted && (a.exchangeUntil>now || a.donor!=null))))
            {
                locked.Add(a);
                float x=a.unit.V141Engaged || a.unit.IsPoiseStunned?a.X:a.target;
                occupied.Add(PositionAt(a,x));
                if(a.Pool==0)
                {
                    a.side=x<px?-1:1;
                    counts[a.side<0?0:1]++;
                }
            }
        }
        // Both sides are candidates for every eligible melee unit. Hard
        // reachability and spacing checks precede the balance preference.
        foreach(var a in agents)
        {
            if(!a.alert || a.Pool!=0 || locked.Contains(a)) continue;
            if(a.exchangeUntil>now && !a.selected) continue;
            if(a.donor==null && a.exchangeUntil<=now) a.promoted=false;
            float best=float.PositiveInfinity,goal=a.X;
            int chosen=-1,rank=0;
            for(int i=0;i<2;i++)
            {
                int side=i==0?-1:1;
                float reach=a.unit.attackRange*a.unit.AttackStartFraction+a.unit.FormationBody.extents.x+.5f;
                for(int r=0;r<=agents.Count;r++)
                {
                    float x=SlotX(a,px,side,r);
                    if(Mathf.Abs(x-px)>reach) break;
                    if(!ValidPosition(a,x) || Mathf.Abs(SurfaceY(a,x)-player.position.y)>=safeRise ||
                        !Available(PositionAt(a,x),occupied,spacing)) continue;
                    float cost=counts[i]*100f+Mathf.Abs(a.X-x)+(a.side!=0 && a.side!=side?.6f:0);
                    if(cost<best){best=cost;goal=x;chosen=i;rank=r;}
                    break;
                }
            }
            // A recently promoted unit may attack from its current point
            // without waiting for a slot; after the lock it rejoins normally.
            a.selected=chosen>=0;
            if(!a.selected){a.reserved=0;a.tokenOwner=false;a.promoted=false;continue;}
            a.side=chosen==0?-1:1;a.rank=rank;counts[chosen]++;
            a.pressurePlaced=false;a.Aim(goal);
            a.state=Mathf.Abs(a.X-a.target)<arrivalTolerance?"Surround":"Gather";
            occupied.Add(PositionAt(a,a.target));
        }
        // Keep existing pressure stations until their independent refresh.
        foreach(var a in agents)
        {
            if(!a.alert || a.Pool!=0 || a.selected || locked.Contains(a)) continue;
            if(a.pressurePlaced && now<a.pressureNext && ValidPosition(a,a.target) &&
                Available(PositionAt(a,a.target),occupied,pressureSpacing))
            {
                locked.Add(a);
                a.side=a.target<px?-1:1;counts[a.side<0?0:1]++;
                occupied.Add(PositionAt(a,a.target));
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
                    if(!Available(point,occupied,pressureSpacing)) continue;
                    int i=x<px?0:1;
                    float d=Mathf.Abs(x-px);
                    if(d<spacing) continue;
                    float cost=counts[i]*30f+Mathf.Abs(d-PressureRange*.75f)*2f+
                        Mathf.Abs(a.X-x)*.35f+Mathf.Abs(point.y-player.position.y)*.3f+
                        (a.pressurePlaced?Mathf.Abs(a.target-x)*.45f:0);
                    if(cost<best){best=cost;goal=x;found=true;}
                }
                a.pressurePlaced=found;
                a.pressureNext=now+Mathf.Max(.1f,pressureRefresh);
                if(found) a.Aim(goal); else a.target=a.X;
                a.side=a.target<px?-1:1;counts[a.side<0?0:1]++;
                a.state="Pressure";occupied.Add(PositionAt(a,a.target));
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
                    if(!ValidPosition(a,x) || !Available(PositionAt(a,x),occupied,spacing)) continue;
                    float range=Mathf.Min(a.unit.attackRange*a.unit.AttackStartFraction*.9f,a.Pool==2?6:a.role=="Charger"?3:4);
                    float value=-Mathf.Abs(Mathf.Abs(px-x)-range)-.2f*Mathf.Abs(a.X-x)
                        +(a.Pool==2?g.yQ*.12f:a.role=="Charger"?g.width*.12f:0);
                    if(value>bestValue){bestValue=value;station=x;}
                }
            }
            a.Aim(station);occupied.Add(PositionAt(a,a.target));
        }
    }

    bool Alive(Agent a)=>a!=null && a.unit && a.hp && !a.hp.IsDead;
    void Yield(Agent a)
    {
        a.retiring=false;a.selected=false;a.tokenOwner=false;a.promoted=false;
        a.reserved=0;a.pressurePlaced=false;a.pressureNext=0;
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
                a.until<=now && a.exchangeUntil<=now && a.unit.V141Ready)
                candidates.Add(a);
        candidates.Sort((a,b)=>Mathf.Abs(a.X-px).CompareTo(Mathf.Abs(b.X-px)));
        foreach(var incoming in candidates)
        {
            if(headroom<=0) break;
            Agent donor=null;float best=float.NegativeInfinity;
            foreach(var a in agents)
            {
                if(a.Pool!=0 || !a.alert || !a.selected || a.retiring || a.donor!=null ||
                    a.exchangeUntil>now || a.until>now || a.freeAttack) continue;
                // Require actual proximity improvement; prevents stationary
                // direction changes and ping-pong exchanges.
                float improvement=Mathf.Abs(a.X-px)-Mathf.Abs(incoming.X-px);
                if(improvement<.75f) continue;
                float score=improvement+(a.Weak?2f:0)+(a.tokenOwner?1000f:0);
                if(score>best){best=score;donor=a;}
            }
            if(donor==null) continue;
            donor.retiring=true;donor.permit=false;donor.state="Yield";
            incoming.selected=true;incoming.promoted=true;incoming.pressurePlaced=false;
            incoming.exchangeUntil=now+exchangeLock;incoming.reserved=0;
            incoming.side=incoming.X<px?-1:1;incoming.Aim(incoming.X);
            incoming.state="Surround";incoming.donor=donor;
            if(!donor.unit.V141Engaged){Yield(donor);incoming.donor=null;}
            headroom--;next=0;
        }
    }

    float Score(Agent a)=> (a.unit.V141Engaged && a.selected?200:0)+(a.reserved>Time.time?100:0)+(a.selected? .15f:0)+
        a.Priority/(1+a.Distance/10);

    void Grant(int pool)
    {
        int count=0,used=0;
        foreach(var member in agents)
        {
            if(member.Pool!=pool || member.retiring) continue;
            if(member.unit.V141Engaged && !member.freeAttack) used++;
            if(member.alert && member.until<=Time.time && (pool!=0 || member.selected)) count++;
        }
        var ready=new List<Agent>();
        foreach(var a in agents)
        {
            if(a.Pool!=pool) continue;
            if(!a.alert || a.retiring || a.until>Time.time) continue;
            if(pool==0 && !a.selected)
            {
                if(a.unit.PressureReady)
                    { a.permit=true; a.freeAttack=true; }
                continue;
            }
            if(a.reserved>Time.time && !a.promoted)
            {
                if(Mathf.Abs(a.X-a.target)<.45f && a.unit.V141Ready) ready.Add(a);
                continue;
            }
            if(!a.unit.V141Ready || (pool==0 && !a.promoted && Mathf.Abs(a.X-a.target)>arrivalTolerance)) continue;
            a.wait+=Time.fixedDeltaTime;
            ready.Add(a);
        }
        ready.Sort((a,b)=>((b.promoted?100:0)+(b.reserved>Time.time?10:0)+b.Priority+b.wait*.15f).CompareTo((a.promoted?100:0)+(a.reserved>Time.time?10:0)+a.Priority+a.wait*.15f));
        foreach(var a in ready)
        {
            if(used>=Capacity(count)) break;
            a.permit=true;a.wait=0;a.reserved=0;used++;if(pool==0) a.tokenOwner=true;
        }
    }
}

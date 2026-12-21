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
            if(!a.unit.V141Busy) a.freeAttack=false;
            if(a.Distance<=(a.alert?a.unit.loseRange:a.unit.detectionRange))
            { queue.Enqueue(a);detected.Add(a); }
            if(a.Y < deathY){Destroy(a.label.gameObject);a.hp.Die();}
        }
        while(queue.Count>0)
        {
            var a=queue.Dequeue();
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
                    a.selected=false;a.reserved=0;
                    if(!a.FixedHome){a.anchor=Nearest(a);a.start=Mathf.Clamp(a.X,a.anchor.x,a.anchor.x+a.anchor.width);}
                }
            }
            if(!active) Idle(a);
            else if(a.until>now && Mathf.Abs(a.target-a.X)<.2f) a.state="Recovery";
            float t=Mathf.Repeat(now,1.6f);
            bool sleep=a.rest&&!a.seen;
            a.label.text=a.timeout>0?"Hop":a.unit.IsPoiseStunned?"Stagger":a.state;
            if(a.elite) a.label.text=a.role+" "+a.label.text;
            if(a.Protected) a.label.text+=" Guard";
            if(a.DamageScale>1) a.label.text+=" +30%";
            if(a.shieldEnd>now && a.shield>0) a.label.text+=" Shield";
            a.label.color=a.timeout>0?Color.cyan:active?new Color(1f,.65f,.25f):Color.white;
            a.label.transform.position=new Vector3(a.X,a.unit.FormationBody.max.y+1.1f,-2);
            bool broke=a.unit.IsPoiseStunned && !a.broken;
            a.broken=a.unit.IsPoiseStunned;
            if(a.selected && (broke || a.held && !a.unit.V141Busy && a.Weak)) Swap(a);
            if(a.disrupted)
            {
                a.disrupted=false;
                a.timeout=0;
                a.until=now+retreatTime;
                a.Aim(a.X+(a.X<player.position.x?-1:1)*spacing*2);
                a.state="Retreat";
                next=0;
            }
            if(!a.alert) a.until=0;
            a.held=a.unit.V141Busy;
        }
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
            if(a==old || a.Pool!=0 || !a.alert || a.selected || a.Weak || a.unit.V141Busy ||
                a.until>Time.time || !a.CanReach(old.target)) continue;
            float v=a.Priority/(1+Mathf.Abs(a.X-old.target));
            if(v>score){best=a;score=v;}
        }
        if(best!=null)
        {
            best.selected=true;best.side=old.side;best.rank=old.rank;
            best.Aim(old.target);
            best.reserved=Time.time+reservationTime;
        }
        else if(!old.unit.IsPoiseStunned) return;
        next=0;
        old.selected=false;old.reserved=0;old.until=Time.time+retreatTime;
        old.Aim(old.X+old.side*spacing*2);
        old.state="Retreat";
    }

    float PredictedPlayerX()
    {
        var body=player.GetComponent<Rigidbody2D>();
        return player.position.x+(body?Mathf.Clamp(body.linearVelocity.x*predictionSeconds,-2f,2f):0f);
    }

    float SlotX(Agent a,float px,int rank)
    {
        float inner=Mathf.Min(1.15f,Mathf.Max(.65f,a.unit.attackRange*a.unit.AttackStartFraction));
        return px+a.side*(inner+spacing*rank);
    }

    void TrackSlots()
    {
        float px=PredictedPlayerX();
        foreach(var a in agents)
        {
            if(!a.alert || !a.selected || a.Pool!=0 || a.unit.V141Busy ||
                a.until>Time.time || a.unit.IsPoiseStunned) continue;
            float x=SlotX(a,px,a.rank);
            if(x>.7f && x<island.width-.7f && a.CanReach(x)) a.Aim(x);
            a.state=Mathf.Abs(a.target-a.X)<arrivalTolerance?"Surround":"Gather";
        }
    }

    void Assign()
    {
        float px=PredictedPlayerX();
        int[] counts={0,0};
        var occupied=new List<float>();
        agents.Sort((a,b)=>Score(b).CompareTo(Score(a)));
        foreach(var a in agents)
        {
            if(!a.alert || a.Pool!=0 || a.until>Time.time || a.unit.IsPoiseStunned) continue;
            if(!a.selected && a.unit.V141Busy) continue;
            if(!a.selected || !a.unit.V141Busy && a.reserved<=Time.time && !a.broken && (a.X-px)*a.side<-.5f)
                a.side=a.X<px?-1:1;
            int i=a.side<0?0:1;
            float x=SlotX(a,px,counts[i]);
            bool keep=a.selected && (a.unit.V141Busy || a.reserved>Time.time || a.broken);
            float meleeReach=a.unit.attackRange*a.unit.AttackStartFraction+
                a.unit.FormationBody.extents.x+.5f;
            a.selected=keep || (Mathf.Abs(x-px)<=meleeReach && x>.7f && x<island.width-.7f && a.CanReach(x) &&
                Mathf.Abs(floor[(int)x]-player.position.y)<safeRise);
            if(!a.selected) { a.reserved=0; continue; }
            a.rank=counts[i]++;
            if(!keep) a.Aim(x);
            a.state=Mathf.Abs(a.target-a.X)<.25f?"Surround":"Gather";
            occupied.Add(a.target);
        }
        foreach(var a in agents)
        {
            if(a.elite || !a.alert || a.selected || a.until>Time.time) continue;
            if(a.Pool==0)
            {
                int i=a.side<0?0:1;
                a.Aim(px+a.side*(1.15f+spacing*counts[i]++));
                a.state="Pressure";
                continue;
            }
            a.state="Position";
            if(a.unit.V141Busy) continue;
            float best=float.NegativeInfinity,goal=a.X;
            foreach(var g in island.groups)
            {
                if(g.upper!=a.origin.upper || a.FixedHome && g!=a.origin) continue;
                foreach(float c in g.centers)
                {
                    float x=g.x+c;
                    if(!a.CanReach(x)) continue;
                    float range=Mathf.Min(a.unit.attackRange*a.unit.AttackStartFraction*.9f,a.Pool==2?6:a.role=="Charger"?3:4);
                    float value=-Mathf.Abs(Mathf.Abs(px-x)-range)-.2f*Mathf.Abs(a.X-x)
                        +(a.Pool==2?g.yQ*.12f:a.role=="Charger"?g.width*.12f:0);
                    foreach(float location in occupied) if(Mathf.Abs(location-x)<1) value-=3;
                    if(value>best){best=value;goal=x;}
                }
            }
            a.Aim(goal);occupied.Add(goal);
        }
    }

    float Score(Agent a)=> (a.unit.V141Busy && a.selected?200:0)+(a.reserved>Time.time?100:0)+(a.selected? .15f:0)+
        a.Priority/(1+a.Distance/10);

    void Grant(int pool)
    {
        int count=0,used=0;
        foreach(var member in agents)
        {
            if(member.Pool!=pool) continue;
            if(member.unit.V141Busy && !member.freeAttack) used++;
            if(member.alert && member.until<=Time.time && (pool!=0 || member.selected)) count++;
        }
        var ready=new List<Agent>();
        foreach(var a in agents)
        {
            if(a.Pool!=pool) continue;
            if(!a.alert || a.until>Time.time) continue;
            if(pool==0 && !a.selected)
            {
                if(a.unit.V141Ready && a.side!=0 && Mathf.Abs(a.X-player.position.x)<=a.unit.attackRange)
                    { a.permit=true; a.freeAttack=true; }
                continue;
            }
            if(a.reserved>Time.time)
            {
                if(used<Capacity(count) && Mathf.Abs(a.X-a.target)<.45f && a.unit.V141Ready)
                { a.permit=true; a.reserved=0; }
                used++;
                continue;
            }
            if(!a.unit.V141Ready || (pool==0 && Mathf.Abs(a.X-a.target)>arrivalTolerance)) continue;
            a.wait+=Time.fixedDeltaTime;
            ready.Add(a);
        }
        ready.Sort((a,b)=>(b.Priority+b.wait*.15f).CompareTo(a.Priority+a.wait*.15f));
        foreach(var a in ready)
        {
            if(used>=Capacity(count)) break;
            a.permit=true;a.wait=0;used++;
        }
    }
}

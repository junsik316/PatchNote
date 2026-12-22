using System;
using System.Collections.Generic;
using UnityEngine;
using Rng = System.Random;

// No scene dependencies. Plan every slot before choosing the preview sample.
public static class V14Island
{
    [Serializable]
    public class Settings
    {
        public bool enhancedRelief;
        [Range(0,1)] public float stepsHigh=.35f,hillHigh=.6f,valleyHigh=.7f;
        public float campChance=.65f, storageChance=.25f, campShare=.2f, storageShare=.15f;
        public float buildingPenalty=2, countPenalty=1.5f, costPenalty=1, roughness=.5f;
        public int pointWidth=2, patrolRange=4;
        public float jumpSpeed=10, gravity=9.81f, runSpeed=10, safety=.7f;
        // jumpSpeed is the unscaled impulse per mass. Faster ascent preserves its height.
        // Preview player has mass 1, no vertical damping.
        [Min(.005f)] public float fixedStep=.02f;
        [Range(.1f,.95f)] public float terrainMaxFraction=.9f;

        public int[] prices={15,20,25,30,35};
    }

    public static readonly string[] Elites={"Hybrid","Healer","Barrier","Summoner","Commander"};
    static readonly string[] Shapes={"Flat","Steps","Hill","Valley","Deck"};
    static readonly int[][] Weights={
        new[]{20,20,20,20,20},new[]{40,20,25,10,5},new[]{15,10,15,40,20},
        new[]{10,10,30,5,45},new[]{10,30,40,5,15},new[]{30,20,20,15,15}
    };

    [Serializable] public class Slot
    {
        public int seed,id,load;
        public float buildingCost;
        public string building;
        public List<int> elites=new List<int>();
    }
    [Serializable] public class Group
    {
        public string module;
        public int index,x,yQ,width;
        public bool upper;
        public string[] enemies=new string[3];
        public float[] centers=new float[3];
        public int[] surface;
    }
    [Serializable] public class Island
    {
        public List<Group> groups=new List<Group>();
        public int width;
        public int[] bottom;
    }

    static int Pick(Rng r,double[] weights)
    {
        double total=0;
        foreach(double w in weights) total+=w;
        if(!(total>0)) throw new ArgumentException("Empty V14 draw");
        double v=r.NextDouble()*total;
        for(int i=0;i<weights.Length;i++)
            if((v-=weights[i])<0) return i;
        throw new InvalidOperationException("V14 draw overflow");
    }

    public static List<Slot> Plan(MapTree.Node n,Settings s,bool commonOnly=false)
    {
        var room=new RoomData{node=n,roomSeed=n.roomSeed};
        RoomPlatformPlanner.EnsurePlan(room);
        var slots=new List<Slot>();
        foreach(var a in room.largePlatformSlots) slots.Add(new Slot{id=a.slotId,seed=a.seed});
        if(slots.Count==0) return slots;
        var r=new Rng(GenerationSeed.Derive(n.roomSeed,GenerationSeed.Stream.StructureContent));
        float left=n.combatBudget;
        void Building(string kind,float chance,float share)
        {
            var free=slots.FindAll(item=>item.building==null);
            float cost=n.combatBudget*share;
            if(free.Count==0 || cost>left || r.NextDouble()>=chance) return;
            var a=free[r.Next(free.Count)];
            a.building=kind;
            a.buildingCost=cost;
            left-=cost;
        }
        if(!commonOnly && n.type==MapTree.NodeType.reward) Building("Storage",1,s.storageShare);
        if(n.type==MapTree.NodeType.common || !commonOnly && n.type==MapTree.NodeType.hard)
        {
            float ratio=left/(n.type==MapTree.NodeType.common?75f:150f);
            Building("Camp",s.campChance*ratio,s.campShare);
            Building("Storage",s.storageChance*Mathf.Pow(ratio,1.5f),s.storageShare);
        }
        r=new Rng(GenerationSeed.Derive(n.roomSeed,GenerationSeed.Stream.Encounters));
        double bias=Math.Log(Math.Max(1,left)/50.0,2);
        while(left>0)
        {
            var weights=new double[Elites.Length];
            bool any=false;
            for(int i=0;i<weights.Length;i++)
            {
                int c=s.prices[i];
                if(c<=0 || c>left) continue;
                weights[i]=Math.Pow(c/25.0,bias);
                any=true;
            }
            if(!any) break;
            int elite=Pick(r,weights);
            var chances=new double[slots.Count];
            for(int i=0;i<slots.Count;i++)
            {
                var b=slots[i];
                chances[i]=1.0/(1+(b.building==null?0:s.buildingPenalty)
                    +s.countPenalty*b.elites.Count+s.costPenalty*b.load/25);
            }
            var target=slots[Pick(r,chances)];
            target.elites.Add(elite);
            target.load+=s.prices[elite];
            left-=s.prices[elite];
        }
        return slots;
    }

    static int Extra(string e)
    {
        if(e==null || e=="Chaser") return 0;
        if(e=="Guardian" || e=="Ranged") return 1;
        return e=="Charger"?3:2;
    }

    // Same semi-implicit integration as Rigidbody2D without damping:
    // the second press at the first apex resets vertical speed to jumpSpeed.
    public static float DoubleJumpHeight(Settings s)
    {
        if(s.jumpSpeed<=0f || s.gravity<=0f || s.fixedStep<=0f) return 0f;
        double dt=s.fixedStep, v=s.jumpSpeed, g=s.gravity;
        double n=Math.Floor(v/(g*dt));
        return (float)(2.0*Math.Max(0.0,n*dt*v-g*dt*dt*n*(n+1.0)*.5));
    }

    public static int MaxTerrainRiseQ(Settings s) =>
        Mathf.Max(0,Mathf.FloorToInt(4f*DoubleJumpHeight(s)*Mathf.Clamp(s.terrainMaxFraction,.1f,.95f)));

    // Independent seeded height delta for every height-changing group edge.
    // Preserve the existing content RNG and its width/actor choices.
    static int ReliefStep(Rng rng,Settings s,string kind,int width)
    {
        int max=MaxTerrainRiseQ(s);
        if(max<4) return 0; // impossible jump: do not generate a mandatory wall
        double draw=rng.NextDouble();
        if(s.enhancedRelief)
        {
            float high=kind=="Steps"?s.stepsHigh:kind=="Hill"?s.hillHigh:s.valleyHigh;
            // Higher relief is favored on wider modules, as before.
            double chance=Math.Min(.95,Math.Max(0,high+Math.Min(.15,Math.Max(0,width-18)*.008)));
            if(draw<chance) draw=.7+draw/Math.Max(.001,chance)*.3;
            else draw=(draw-chance)/Math.Max(.001,1-chance)*.7;
        }
        float lo=draw<.30?.15f:draw<.70?.30f:draw<.95?.55f:.80f;
        float hi=draw<.30?.30f:draw<.70?.55f:draw<.95?.80f:.90f;
        float percent=Mathf.Lerp(lo,hi,(float)rng.NextDouble());
        return Mathf.Clamp(Mathf.RoundToInt(4f*DoubleJumpHeight(s)*percent),4,max);
    }

    // Q is a signed quarter-unit coordinate. Only finalized lower surfaces
    // determine the underside; never shift or reroll the upper terrain.
    public static int MinimumThicknessQ(Settings s)
    {
        float rise=s.jumpSpeed*s.jumpSpeed/(2*s.gravity);
        int safe=Mathf.Max(1,Mathf.FloorToInt(4*rise*s.safety));
        return Mathf.Max(safe,MaxTerrainRiseQ(s))+2;
    }

    public static void BuildUnderside(Island island,Settings s,int seed)
    {
        var top=new int[island.width];
        int low=int.MaxValue;
        foreach(var g in island.groups)
        {
            if(g.upper) continue;
            for(int j=0;j<g.width;j++)
            {
                int h=g.surface[j];
                top[g.x+j]=h;
                low=Math.Min(low,h);
            }
        }
        int thickness=MinimumThicknessQ(s);
        island.bottom=new int[island.width];
        for(int x=0;x<island.width;x++)
        {
            float t=1-Mathf.Abs((2*x+1f)/island.width-1);
            float noise=Mathf.PerlinNoise(x*.19f,(seed&65535)*.01f)-.5f;
            int raw=low-thickness-Math.Max(0,Mathf.RoundToInt(t*island.width*.65f+noise*12));
            island.bottom[x]=Math.Min(raw,top[x]-thickness);
        }
    }

    public static Island Build(Slot slot,Settings s,int grade)
    {
        var island=new Island();
        var r=new Rng(slot.seed);
        var terrain=new Rng(GenerationSeed.Derive(slot.seed,GenerationSeed.Stream.Terrain));
        if(s.gravity<=0 || s.jumpSpeed<=0) throw new ArgumentException("Positive gravity and jump speed required");
        float rise=s.jumpSpeed*s.jumpSpeed/(2*s.gravity);
        int safe=Mathf.Max(1,Mathf.FloorToInt(4*rise*s.safety));
        if(s.pointWidth<2 || s.runSpeed<=0 || s.safety<=0 || s.safety>1)
            throw new ArgumentException("Invalid V14 movement or width");
        int y=0;
        int Step()
        {
            double p=terrain.NextDouble()+.45*s.roughness;
            float f=p < .6 ? .2f : p < .95 ? .5f : .8f;
            int a=Math.Max(1,Mathf.CeilToInt(safe*f));
            return terrain.Next(a,Math.Max(a,Mathf.FloorToInt(safe*(f+.1f)))+1);
        }

        int count=Math.Max(slot.elites.Count+(slot.building==null?0:1),
            slot.elites.Count==2 && r.Next(2)==0?2:r.Next(3,5));
        int structure=slot.building==null?-1:(count-1+r.Next(2))/2;
        int next=0;
        for(int m=-1;m<=count;m++)
        {
            bool edge=m<0 || m==count;
            int elite=!edge && m!=structure && next<slot.elites.Count?slot.elites[next++]:-1;
            string kind=edge?(m<0?"Entry":"Exit"):m==structure?slot.building:
                Shapes[Pick(r,Array.ConvertAll(Weights[elite<0?5:elite],v=>(double)v))];
            bool deck=kind=="Deck",camp=kind=="Camp",fixedSize=edge || kind=="Storage";
            int[] profile;
            int sign=r.Next(2)==0?1:-1;
            switch(kind)
            {
                case "Hill": profile=new[]{0,1,0};break;
                case "Valley": profile=new[]{0,-1,0};break;
                case "Steps": profile=new[]{0,sign,2*sign};break;
                case "Camp": profile=new[]{0,0,0};break;
                default: profile=new[]{0};break;
            }
            string role=elite<0?kind:Elites[elite];
            var actors=new List<string>();
            if(elite>=0) actors.Add(role);
            switch(role)
            {
                case "Commander":actors.AddRange(new[]{"Armored","Charger","Ranged"});break;
                case "Barrier":case "Healer":actors.AddRange(new[]{"Armored","Guardian","Guardian"});break;
                case "Summoner":actors.Add("Guardian");actors.Add("Chaser");break;
                case "Hill":actors.AddRange(new[]{"Ranged","Guardian","Ranged"});break;
                case "Valley":actors.AddRange(new[]{"Armored","Guardian","Guardian"});break;
                case "Deck":actors.AddRange(new[]{"Skirmisher","Chaser"});break;
                case "Steps":actors.AddRange(new[]{"Skirmisher","Chaser"});break;
                case "Storage":actors.AddRange(new[]{"Guardian","Chaser"});break;
                case "Entry":case "Exit":actors.Add(grade>=3?"Guardian":"Chaser");break;
                case "Camp":break;
                default:actors.Add("Chaser");if(r.Next(2)==0) actors.Add("Charger");break;
            }
            if(!deck && actors.Count>3*profile.Length) Array.Resize(ref profile,profile.Length+1);
            int step=Step();
            var groups=new List<Group>();
            for(int i=0;i<profile.Length+(deck?1:0);i++)
            {
                bool upper=i==profile.Length;
                int h=y+(upper?0:profile[i]*step);
                groups.Add(new Group{module=kind,index=m+1,yQ=h,upper=upper});
            }
            int previousY=y;
            y+=profile[profile.Length-1]*step;
            if(camp)
            {
                groups[1].enemies=new[]{ "Chaser","Armored",r.Next(2)==0?"Chaser":null };
                groups[0].enemies[1]=groups[2].enemies[1]="Chaser";
                if(r.Next(2)==0) groups[0].enemies[2]="Chaser";
            }
            foreach(string actor in actors)
            {
                Group best=null;
                double score=double.NegativeInfinity;
                foreach(var g in groups)
                {
                    if(g.upper && g.enemies[1]!=null) continue;
                    if(Array.IndexOf(g.enemies,null)<0) continue;
                    double h=g.upper?10:(g.yQ-y)/(double)step;
                    double v=actor=="Armored" ? -h : actor=="Chaser" ? 0 : h;
                    v+=r.NextDouble()*.4-Array.FindAll(g.enemies,e=>e!=null).Length*.45;
                    if(v>score){best=g;score=v;}
                }
                best.enemies[best.enemies[1]==null?1:best.enemies[0]==null?0:2]=actor;
            }
            int start=island.width;
            foreach(var g in groups)
            {
                g.x=island.width;
                for(int i=0;i<3;i++)
                {
                    int w=g.upper?1:fixedSize?s.pointWidth:s.pointWidth+Extra(g.enemies[i])+r.Next(2);
                    if(g.upper && i==1) w+=r.Next(2);
                    if(deck && !g.upper) w=Math.Max(w,4);
                    if(camp) w=Math.Max(w,groups[1]==g?4:s.patrolRange);
                    g.centers[i]=g.width+w*.5f;
                    g.width+=w;
                }
                if(g.upper)
                {
                    int deckRise=Mathf.Min(Mathf.FloorToInt(4*rise*s.safety*1.65f),MaxTerrainRiseQ(s));
                    float remaining=DoubleJumpHeight(s)-deckRise*.25f;
                    if(deckRise<8 || remaining<=0f ||
                       (1f/JumpGravity.RiseSpeed+JumpGravity.FallTimeScale)*Mathf.Sqrt(2*remaining/s.gravity)*s.runSpeed*s.safety<1.5f)
                    {
                        // Preserve the assigned actor and width draw when
                        // physics cards make an overhead deck impossible.
                        g.upper=false;
                        g.x=island.width;
                        g.yQ=y;
                        island.width+=g.width;
                    }
                    else
                    {
                        g.x=start+(island.width-start-g.width)/2;
                        g.yQ=y+deckRise;
                    }
                }
                else
                {

                    island.width+=g.width;
                }
                g.surface=new int[g.width];
                for(int j=0;j<g.width;j++)
                {
                    int d=0;
                    if(!deck && !camp && !fixedSize && !g.upper && j>0 && j<g.width-1 &&
                       !Array.Exists(g.centers,c=>Math.Abs(c-j-.5f)<=1) && terrain.NextDouble()<.4)
                        d=terrain.Next(2)*2-1;
                    if(j>0 && Math.Abs(g.yQ+d-g.surface[j-1])>1) d=0;
                    g.surface[j]=g.yQ+d;
                }
                island.groups.Add(g);
            }
            // Height changes are independent; the same seed/geometry inputs
            // reproduce the terrain without re-rolling enemies or structures.
            if(kind=="Steps" || kind=="Hill" || kind=="Valley")
            {
                var relief=new Rng(GenerationSeed.Derive(slot.seed,GenerationSeed.Stream.Infill,m));
                int height=previousY;
                for(int j=0;j<groups.Count;j++)
                {
                    if(j>0)
                    {
                        int direction=Math.Sign(profile[j]-profile[j-1]);
                        if(direction!=0) height+=direction*ReliefStep(relief,s,kind,island.width-start);
                    }
                    int offset=height-groups[j].yQ;
                    groups[j].yQ=height;
                    for(int c=0;c<groups[j].width;c++) groups[j].surface[c]+=offset;
                }
                y=height;
            }
        }
        BuildUnderside(island,s,slot.seed);
        return island;
    }
}

// V15 layout pass. Coordinates are local to the room, in world units.
public static class V15Room
{
    public enum Shape { Seeded, Horizontal, Rising, Branch, Loop }
    public class Piece
    {
        public V14Island.Slot slot;
        public V14Island.Island island;
        public Rect bounds;
        public Vector2 offset;
        public bool infill;
    }
    struct Candidate
    {
        public Rect box;
        public float growth,density,links;
    }
    public static Shape Resolve(Shape shape,int seed) =>
        shape==Shape.Seeded?(Shape)new Rng(seed).Next(1,5):shape;

    public static bool Clear(Rect a,Rect b,float gap) =>
        a.xMax+gap<=b.xMin || b.xMax+gap<=a.xMin ||
        a.yMax+gap<=b.yMin || b.yMax+gap<=a.yMin;

    public static List<Piece> Build(MapTree.Node node,V14Island.Settings settings,Shape shape,float fraction)
    {
        var slots=V14Island.Plan(node,settings,true);
        var result=new List<Piece>();
        shape=Resolve(shape,node.roomSeed);
        int minimum=shape==Shape.Loop?4:shape==Shape.Branch?3:2;
        int skeleton=Mathf.Max(minimum,Mathf.RoundToInt(slots.Count*Mathf.Clamp01(fraction)));
        float rise=Mathf.Max(1,Mathf.Floor(V14Island.DoubleJumpHeight(settings)*settings.safety*4)/4);
        float stride=Mathf.Clamp(settings.runSpeed*settings.jumpSpeed/JumpGravity.RiseSpeed/Mathf.Max(.01f,settings.gravity)*settings.safety,2,20);
        Rect envelope=default;
        foreach(var slot in slots)
        {
            var island=V14Island.Build(slot,settings,node.combatGrade);
            float bottom=Mathf.Min(island.bottom)*.25f,top=float.MinValue;
            foreach(var group in island.groups) top=Mathf.Max(top,Mathf.Max(group.surface)*.25f);
            int i=result.Count;
            var box=new Rect(0,bottom,island.width,top-bottom);
            bool fill=i>=skeleton;
            if(i>0)
            {
                Vector2 target=Vector2.right;
                int parent=i-1;
                if(shape==Shape.Rising) target=new Vector2(1,.65f);
                if(shape==Shape.Branch)
                {
                    parent=i<=2?0:i-2;
                    target=new Vector2(i%2==1?1:-1,.45f);
                }
                if(shape==Shape.Loop)
                {
                    float angle=2*Mathf.PI*(i-1f)/skeleton;
                    target=new Vector2(Mathf.Cos(angle),Mathf.Sin(angle));
                }
                var choices=new List<Candidate>();
                for(int j=0;j<i;j++)
                {
                    var anchor=result[j].bounds;
                    for(int sign=-1;sign<=1;sign+=2)
                    for(int k=-4;k<=4;k++)
                    for(int gap=0;gap<3;gap++)
                    {
                        float dx=sign*(.5f*(anchor.width+box.width)+Mathf.Max(2,Mathf.Round(stride*(.5f+.25f*gap))));
                        float dy=Mathf.Round(k*rise*2)*.25f;
                        Add(anchor.center+new Vector2(dx,dy),j);
                        float vertical=sign*((anchor.height+box.height)*.5f+4+gap*2);
                        Add(anchor.center+new Vector2(Mathf.Round(k*box.width*.2f),vertical),j);
                    }
                }
                void Add(Vector2 center,int j)
                {
                    Rect b=box;
                    b.position=new Vector2(Mathf.Round(center.x-b.width*.5f),Mathf.Round((center.y-b.height*.5f)*4)*.25f);
                    float density=0,links=0;
                    foreach(var other in result)
                    {
                        Rect r=other.bounds;
                        if(!Clear(b,r,2)) return;
                        float x=Mathf.Max(0,Mathf.Max(r.xMin-b.xMax,b.xMin-r.xMax));
                        float y=Mathf.Max(0,Mathf.Max(r.yMin-b.yMax,b.yMin-r.yMax));
                        float distance=new Vector2(x/stride,y/rise).magnitude;
                        density+=1/(1+distance*distance);
                        if(distance<=1.25f) links++;
                    }
                    Vector2 delta=b.center-result[j].bounds.center;
                    float growth=Vector2.Dot(delta.normalized,target.normalized)-(j==parent?0:2);
                    if(shape==Shape.Loop && i==skeleton-1)
                        growth-=Vector2.Distance(b.center,result[0].bounds.center)/box.width;
                    float expand=Mathf.Max(0,envelope.xMin-b.xMin)+Mathf.Max(0,b.xMax-envelope.xMax)
                        +Mathf.Max(0,envelope.yMin-b.yMin)+Mathf.Max(0,b.yMax-envelope.yMax);
                    // Prefer internal vacancies. If none fit, expand as little as possible.
                    if(fill) density+=expand*10;
                    choices.Add(new Candidate{box=b,growth=growth,density=density,links=links});
                }
                choices.Sort((a,b)=>fill?a.density.CompareTo(b.density):b.growth.CompareTo(a.growth));
                if(choices.Count==0) throw new InvalidOperationException("No clear V15 placement");
                float best=float.NegativeInfinity;
                for(int k=0;k<Mathf.Min(10,choices.Count);k++)
                {
                    var c=choices[k];
                    float score=fill?c.links-.001f*c.density:-Mathf.Abs(c.density-.65f);
                    if(score>best){best=score;box=c.box;}
                }
            }
            result.Add(new Piece{slot=slot,island=island,bounds=box,offset=new Vector2(box.x,box.y-bottom),infill=fill});
            envelope=i==0?box:Rect.MinMaxRect(Mathf.Min(envelope.xMin,box.xMin),Mathf.Min(envelope.yMin,box.yMin),
                Mathf.Max(envelope.xMax,box.xMax),Mathf.Max(envelope.yMax,box.yMax));
        }
        return result;
    }
}

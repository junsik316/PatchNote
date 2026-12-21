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

    public static List<Slot> Plan(MapTree.Node n,Settings s)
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
        if(n.type==MapTree.NodeType.reward) Building("Storage",1,s.storageShare);
        if(n.type==MapTree.NodeType.common || n.type==MapTree.NodeType.hard)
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

    public static Island Build(Slot slot,Settings s,int grade)
    {
        var island=new Island();
        var r=new Rng(slot.seed);
        var terrain=new Rng(GenerationSeed.Derive(slot.seed,GenerationSeed.Stream.Terrain));
        if(s.gravity<=0 || s.jumpSpeed<=0) throw new ArgumentException("Positive gravity and jump speed required");
        float rise=s.jumpSpeed*s.jumpSpeed/(2*s.gravity);
        int safe=Mathf.FloorToInt(4*rise*s.safety);
        if(safe<1 || s.pointWidth<2 || s.runSpeed<=0 || s.safety<=0 || s.safety>1)
            throw new ArgumentException("Invalid V14 movement or width");
        int y=0,low=0;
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
                low=Math.Min(low,h);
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
                    g.x=start+(island.width-start-g.width)/2;
                    g.yQ=y+Mathf.FloorToInt(4*rise*s.safety*1.65f);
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
            // Keep the V14 random streams and widths intact.
            if(s.enhancedRelief && (kind=="Steps" || kind=="Hill" || kind=="Valley"))
            {
                float high=kind=="Steps"?s.stepsHigh:kind=="Hill"?s.hillHigh:s.valleyHigh;
                var relief=new Rng(GenerationSeed.Derive(slot.seed,GenerationSeed.Stream.Infill,m));
                double draw=relief.NextDouble()-Math.Min(.15,(island.width-start-18)*.008);
                float band=draw<high? .8f:draw<(kind=="Steps"? .9:.95)? .5f:.2f;
                int newStep=Math.Max(1,Mathf.RoundToInt(safe*(band+.1f*(float)relief.NextDouble())));
                for(int j=0;j<groups.Count;j++)
                {
                    int offset=profile[j]*(newStep-step);
                    groups[j].yQ+=offset;
                    for(int c=0;c<groups[j].width;c++) groups[j].surface[c]+=offset;
                    low=Math.Min(low,groups[j].yQ);
                }
                y=previousY+profile[profile.Length-1]*newStep;
            }
        }
        island.bottom=new int[island.width];
        for(int x=0;x<island.width;x++)
        {
            float t=1-Mathf.Abs((2*x+1f)/island.width-1);
            float noise=Mathf.PerlinNoise(x*.19f,(slot.seed&65535)*.01f)-.5f;
            island.bottom[x]=low-safe-2-Math.Max(0,Mathf.RoundToInt(t*island.width*.65f+noise*12));
        }
        return island;
    }
}

using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Island = V14Island.Island;
using Settings = V14Island.Settings;

public class V14Preview : EditorWindow
{
    [SerializeField] int stageSeed=14;
    [SerializeField] Settings settings=new Settings();
    int roomNumber,slotNumber;
    Vector2 scroll;
    Scene preview;

    [MenuItem("PatchNote/Diagnostics/V14 island preview")]
    public static void Open() => GetWindow<V14Preview>("V14 islands");

    void OnGUI()
    {
        using(new EditorGUI.DisabledScope(EditorApplication.isPlayingOrWillChangePlaymode))
        {
            stageSeed=EditorGUILayout.IntField("Stage seed",stageSeed);
            if(GUILayout.Button("Preview one island per room")) Run(stageSeed,1,settings,true);
            if(GUILayout.Button("Check 64 stages")) Run(stageSeed,64,settings,false);
            if(GUILayout.Button("Reset provisional settings")) settings=new Settings();
            roomNumber=EditorGUILayout.IntField("V14.1 room index (0 = first)",roomNumber);
            slotNumber=EditorGUILayout.IntField("Slot (-1 = building first)",slotNumber);
            if(GUILayout.Button("V14.1 Create combat scene")) Combat();
            scroll=EditorGUILayout.BeginScrollView(scroll);
            var serialized=new SerializedObject(this);
            EditorGUILayout.PropertyField(serialized.FindProperty("settings"),true);
            serialized.ApplyModifiedProperties();
            EditorGUILayout.EndScrollView();
        }
    }

    [MenuItem("PatchNote/Diagnostics/Check V14.1 combat plans")]
    public static void CheckCombat()
    {
        for(int n=0;n<=100;n++) Require(V141Battle.Capacity(n)==Mathf.CeilToInt(n*.5f),"Token capacity");
        var config=new Settings();
        for(int seed=1;seed<=256;seed++)
        {
            var slot=new V14Island.Slot{seed=seed,building=seed%2==0?"Camp":"Storage"};
            slot.elites.Add(seed%5);
            config.enhancedRelief=false;
            var original=V14Island.Build(slot,config,2);
            config.enhancedRelief=true;
            var enhanced=V14Island.Build(slot,config,2);
            Check(enhanced,config);
            Require(original.width==enhanced.width && original.groups.Count==enhanced.groups.Count,"Layout drift");
            for(int j=0;j<original.groups.Count;j++)
            {
                var g=original.groups[j];
                var h=enhanced.groups[j];
                Require(g.width==h.width && g.module==h.module,"Group drift");
                for(int k=0;k<3;k++) Require(g.enemies[k]==h.enemies[k],"Enemy drift");
            }
        }
        Debug.Log("[V14.1] PASS 256 layout pairs and 101 token counts");
    }

    void Combat()
    {
        var temp=new GameObject("Temporary map");
        temp.SetActive(false);
        MapTree.Node node;
        try
        {
            var map=temp.AddComponent<MapTree>();
            map.GenerateMap(stageSeed);
            node=map.GetRooms().Find(n=>n.plannedLargePlatformCount>0 &&
                (roomNumber==0 || n.roomIndex==roomNumber));
        }
        finally{DestroyImmediate(temp);}
        Require(node!=null,"Choose a room with large platforms.");
        var plan=V14Island.Plan(node,settings);
        int i=slotNumber<0?Math.Max(0,plan.FindIndex(b=>!string.IsNullOrEmpty(b.building))):slotNumber;
        Require(i<plan.Count,"Slot must be below "+plan.Count);
        var slot=plan[i];
        var config=JsonUtility.FromJson<Settings>(JsonUtility.ToJson(settings));
        config.enhancedRelief=true;
        var island=V14Island.Build(slot,config,node.combatGrade);
        Check(island,config);
        if(!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
        EditorSceneManager.NewScene(NewSceneSetup.EmptyScene,NewSceneMode.Single);
        var root=new GameObject($"V14.1 room {node.roomIndex} slot {i}");
        var battle=root.AddComponent<V141Battle>();
        battle.island=island;
        battle.safeRise=config.safety*config.jumpSpeed*config.jumpSpeed/(2*config.gravity);
        var hero=Spawn("Assets/Prefabs/Player",root.transform,1,1.5f);
        battle.player=hero.transform;
        var physics=hero.GetComponent<PlayerPhysicsEffects>();
        physics.baseJumpForce=config.jumpSpeed;
        hero.GetComponent<Rigidbody2D>().gravityScale=config.gravity/Mathf.Max(.01f,-Physics2D.gravity.y);
        var camera=hero.GetComponentInChildren<Camera>(true);
        if(camera) camera.tag="MainCamera";
        var light=new GameObject("Sun").AddComponent<Light>();
        light.type=LightType.Directional;
        light.transform.rotation=Quaternion.Euler(35,-25,0);
        int decor=0,actors=0;
        Draw(root.transform,island,slot,ref decor,ref actors,battle);
        Selection.activeGameObject=root;
        Debug.Log($"[V14.1] room={node.roomIndex} slots={plan.Count} seed={slot.seed} building={slot.building} agents={battle.agents.Count}. Press Play.");
    }

    static void Require(bool ok,string message)
    {
        if(!ok) throw new InvalidOperationException(message);
    }

    // For a flat lower deck, jump vertically outside the lip, reset speed at
    // the apex and move inward only after clearing the top on the second rise.
    static void Check(Island a,Settings s)
    {
        int end=0,last=0;
        foreach(var g in a.groups)
        {
            Require(g.width>=3 && g.x>=0 && g.x+g.width<=a.width,"Group bounds");
            for(int j=0;j<3;j++)
                Require(g.centers[j]>0 && g.centers[j]<g.width &&
                    (j==0 || g.centers[j]>g.centers[j-1]),"Point order");
            float rise=s.jumpSpeed*s.jumpSpeed/(2*s.gravity);
            if(g.upper)
            {
                var floor=a.groups.Find(b=>b.index==g.index && !b.upper);
                float height=(g.yQ-floor.yQ)*.25f;
                float remaining=2*rise-height;
                Require(g.width>=3 && g.width<=4 && g.x-floor.x>=2 &&
                    floor.x+floor.width-g.x-g.width>=2 && height>=2 &&
                    remaining>0 && 2*Mathf.Sqrt(2*remaining/s.gravity)*s.runSpeed*s.safety>=1.5f,
                    "Double jump or headroom failed");
                continue;
            }
            Require(g.x==end && Math.Abs(last-g.surface[0])*.25f<=rise*s.safety+.0001f,"Unsafe step");
            for(int j=0;j<g.width;j++)
                Require(g.surface[j]>a.bottom[g.x+j] &&
                    (j==0 || Math.Abs(g.surface[j]-g.surface[j-1])<=1),"Surface");
            last=g.surface[g.width-1];
            end+=g.width;
        }
        Require(end==a.width,"Missing columns");
    }

    void Run(int seed,int rounds,Settings s,bool render)
    {
        Require(!Application.isPlaying && s.prices.Length==5 && Array.TrueForAll(s.prices,p=>p>0),
            "Use Edit Mode and five positive elite prices");
        var temp=new GameObject("V14 temporary tree");
        temp.SetActive(false);
        var state=UnityEngine.Random.state;
        int rooms=0,skipped=0,decor=0,enemies=0;
        float row=0;
        string context="";
        try
        {
            var tree=temp.AddComponent<MapTree>();
            if(render)
            {
                if(preview.IsValid() && preview.isLoaded && (!preview.isDirty || EditorUtility.DisplayDialog("V14","Discard previous preview scene changes?","Discard","Keep open")))
                    EditorSceneManager.CloseScene(preview,true);
                preview=EditorSceneManager.NewScene(NewSceneSetup.EmptyScene,NewSceneMode.Additive);
            }
            for(int k=0;k<rounds;k++)
            {
                tree.GenerateMap(seed+k);
                foreach(var node in tree.GetRooms())
                {
                    context=$"stage={seed+k} room={node.roomIndex} seed={node.roomSeed}";
                    var plan=V14Island.Plan(node,s);
                    Require(plan.Count==node.plannedLargePlatformCount,"Slot count");
                    if(plan.Count==0){skipped++;continue;}
                    float spent=0;
                    foreach(var slot in plan) spent+=slot.load+slot.buildingCost;
                    Require(spent<=node.combatBudget+.001f,"Overspent");
                    int pick=new System.Random(GenerationSeed.Derive(node.roomSeed,GenerationSeed.Stream.Layout)).Next(plan.Count);
                    var b=plan[pick];
                    context+=$" slot={pick}";
                    var a=V14Island.Build(b,s,node.combatGrade);
                    Check(a,s);
                    var again=V14Island.Plan(node,s)[pick];
                    Require(JsonUtility.ToJson(a)==JsonUtility.ToJson(V14Island.Build(again,s,node.combatGrade)),"Replay");
                    if(render)
                    {
                        int top=0;
                        foreach(var g in a.groups) top=Math.Max(top,g.yQ);
                        row-=top*.25f+5;
                        var root=new GameObject($"{node.type} {context} budget={node.combatBudget:F1}");
                        SceneManager.MoveGameObjectToScene(root,preview);
                        root.transform.position=new Vector3(0,row,0);
                        Draw(root.transform,a,b,ref decor,ref enemies);
                        if(rooms==0) Selection.activeGameObject=root;
                        row+=Mathf.Min(a.bottom)*.25f-4;
                    }
                    rooms++;
                }
            }
            Require(rooms>0,"No samples");
            if(render && SceneView.lastActiveSceneView!=null) SceneView.lastActiveSceneView.FrameSelected();
            Debug.Log($"[V14] PASS stages={rounds} islands={rooms} skipped={skipped} structures drawn={decor} actors drawn={enemies}");
        }
        catch(Exception e){throw new InvalidOperationException("[V14] "+context,e);}
        finally{UnityEngine.Random.state=state;DestroyImmediate(temp);}
    }

    static GameObject Spawn(string path,Transform parent,float x,float y)
    {
        var prefab=AssetDatabase.LoadAssetAtPath<GameObject>(path+".prefab");
        Require(prefab!=null,"Missing "+path);
        var obj=(GameObject)PrefabUtility.InstantiatePrefab(prefab,parent);
        obj.transform.localPosition=new Vector3(x,y,0);
        return obj;
    }

    static void Draw(Transform root,Island a,V14Island.Slot slot,ref int decor,ref int enemies,V141Battle battle=null)
    {
        int before=decor;
        foreach(var g in a.groups)
        {
            var parent=new GameObject($"{g.index} {g.module} x={g.x} Q={g.yQ}").transform;
            parent.SetParent(root,false);
            float y=g.yQ*.25f;
            for(int j=0;j<g.width;j++)
            {
                float top=g.surface[j]*.25f;
                float bottom=g.upper?top-.5f:a.bottom[g.x+j]*.25f;
                var block=GameObject.CreatePrimitive(PrimitiveType.Cube);
                block.transform.SetParent(parent,false);
                DestroyImmediate(block.GetComponent<BoxCollider>());
                block.transform.localPosition=new Vector3(g.x+j+.5f,(top+bottom)*.5f,1);
                block.transform.localScale=new Vector3(1,top-bottom,1);
                block.AddComponent<BoxCollider2D>();
                if(battle) block.tag="Ground";
            }
            if(g.module=="Storage" || (g.module=="Camp" && g.enemies[1]=="Armored"))
            {
                string asset=g.module=="Camp"?"CampMain":"CampSupply";
                Spawn("Assets/Resources/Structures/Camp/"+asset,parent,g.x+g.width*.5f,y);
                if(battle && g.module=="Storage")
                {
                    for(int j=-1;j<=1;j++)
                    {
                        var box=new GameObject(j==0?"Chest":"Breakable");
                        box.transform.SetParent(parent,false);
                        box.transform.localPosition=new Vector3(g.x+g.width*.5f+j*2,y+.55f,-.3f);
                        var prop=box.AddComponent<V141Storage>();
                        prop.hero=battle.player;
                        prop.key=slot.seed+"/"+g.index+"/"+j;
                        prop.chest=j==0;
                        var sprite=box.AddComponent<SpriteRenderer>();
                        sprite.sprite=AssetDatabase.LoadAssetAtPath<Sprite>("Assets/Resources/Structures/Camp/Art/Crate.png");
                        if(sprite.sprite) box.transform.localScale=Vector3.one/Mathf.Max(.01f,sprite.sprite.bounds.size.x);
                        sprite.color=j==0?Color.yellow:Color.white;
                        sprite.sortingOrder=-1;
                        if(j!=0)
                        {
                            box.AddComponent<BoxCollider2D>().isTrigger=true;
                            box.AddComponent<EnemyLife>();
                        }
                    }
                }
                decor++;
            }
            for(int i=0;i<3;i++)
            {
                float x=g.x+g.centers[i];
                var marker=new GameObject("Point "+i).transform;
                marker.SetParent(parent,false);
                marker.localPosition=new Vector3(x,y,0);
                string actor=g.enemies[i];
                if(string.IsNullOrEmpty(actor)) continue;
                bool dummy=Array.IndexOf(V14Island.Elites,actor)>=0 || actor=="Ranged";
                var obj=Spawn("Assets/Prefabs/"+(dummy?"V14Dummy":"")+actor,marker,0,0);
                bool live=battle && (!dummy || actor=="Ranged");
                if(live)
                {
                    if(actor=="Ranged")
                    {
                        var rb=obj.AddComponent<Rigidbody2D>();
                        rb.freezeRotation=true;
                        var shooter=obj.AddComponent<V141Ranged>();
                        shooter.attackRange=10;
                        shooter.detectionRange=12;
                        shooter.loseRange=16;
                        obj.AddComponent<EnemyLife>();
                    }
                    var controller=obj.GetComponent<EnemyController>();
                    Require(controller!=null,"No controller for "+actor);
                    battle.agents.Add(new V141Battle.Agent{unit=controller,home=a.groups.IndexOf(g),role=actor});
                }
                else
                {
                foreach(var script in obj.GetComponentsInChildren<MonoBehaviour>()) if(script) script.enabled=false;
                foreach(var body in obj.GetComponentsInChildren<Rigidbody2D>()) body.bodyType=RigidbodyType2D.Static;
                if(battle && dummy) obj.GetComponent<Collider2D>().isTrigger=true;
                }
                var collider=obj.GetComponentInChildren<Collider2D>();
                Require(collider!=null,"Missing collider "+actor);
                Physics2D.SyncTransforms();
                Require(collider.bounds.size.y>0,"Inactive collider "+actor);
                obj.transform.position+=Vector3.up*(marker.position.y-collider.bounds.min.y);
                if(dummy && !live)
                {
                    var label=new GameObject("Role").AddComponent<TextMesh>();
                    label.transform.SetParent(marker,false);
                    label.transform.localPosition=new Vector3(0,1.55f,-1);
                    label.anchor=TextAnchor.MiddleCenter;
                    label.fontSize=48;
                    label.characterSize=.06f;
                    label.text=actor;
                }
                enemies++;
            }
        }
        Require(decor-before==(string.IsNullOrEmpty(slot.building)?0:1),"Structure mismatch");
    }
}

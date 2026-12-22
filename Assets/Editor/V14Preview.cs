using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.Tilemaps;
using Island = V14Island.Island;
using Settings = V14Island.Settings;

public class V14Preview : EditorWindow
{
    [SerializeField] int stageSeed=14;
    [SerializeField] Settings settings=new Settings();
    [SerializeField] int roomNumber;
    [SerializeField] int slotNumber=-1;
    int testType=10,forceRare;
    bool allies=true;

    [MenuItem("PatchNote/Diagnostics/Check V14.4 combat settings")]
    public static void CheckV144()
    {
        for(int n=0;n<=100;n++)
        {
            Require(V141Battle.TemporaryCapacity(n)==(n+3)/4,"Temporary token ceiling");
            Require(V141Battle.TemporaryCapacity(n,2)==(n+1)/2,"Configurable ratio");
        }
        Require(V144Rock.CircleBox(new Vector2(1.1f,0),.125f,Vector2.zero,new Vector2(2,2)),
            "Rock touching attack edge");
        Require(!V144Rock.CircleBox(new Vector2(1.2f,1.2f),.125f,Vector2.zero,new Vector2(2,2)),
            "Rock outside attack corner");
        Require(V144Rock.SegmentCircle(Vector2.zero,Vector2.right*5,Vector2.right*2,.125f,out float hit)
            && Mathf.Abs(hit-1.875f)<.001f,"Swept arrow-rock hit");
        Require(!V144Rock.SegmentCircle(Vector2.zero,Vector2.right*5,Vector2.right*2+Vector2.up,.125f,out _),
            "Arrow miss");
        Debug.Log("[V14.4] PASS token limits and projectile geometry");
    }

    [MenuItem("PatchNote/Diagnostics/Check V14.4.1 spacing, dwell & signed terrain")]
    public static void CheckV1441()
    {
        float dwell=0;
        for(int i=0;i<24;i++) dwell=V141Battle.NextDwell(dwell,true,.02f,.5f);
        Require(dwell<.5f,"Early token");
        dwell=V141Battle.NextDwell(dwell,true,.02f,.5f);
        Require(Mathf.Abs(dwell-.5f)<.0001f,"Dwell boundary");
        Require(V141Battle.NextDwell(dwell,false,.02f,.5f)==0,"Exit resets dwell");
        var spacing=V141Battle.EngagementDistances(1.5f,.75f,.5f,.7f,1.2f,.2f,true);
        Require(spacing.x>=1.2f && spacing.y>=spacing.x,"Melee body spacing");
        spacing=V141Battle.EngagementDistances(4.8f,.75f,.8f,1f,1.2f,.2f,false);
        Require(spacing.y<=3.6f+.0001f && spacing.x<spacing.y,"Charge start range");
        var config=new Settings();
        var island=new Island{width=5};
        var surface=new[]{0,-1,-2,-1,0};
        island.groups.Add(new V14Island.Group{width=5,surface=surface});
        island.groups.Add(new V14Island.Group{upper=true,x=1,width=3,surface=new[]{8,8,8}});
        V14Island.BuildUnderside(island,config,1441);
        int thickness=V14Island.MinimumThicknessQ(config);
        Require(Array.TrueForAll(island.bottom,b=>b<=-2-thickness),"Final signed minimum");
        Require(surface[0]==0 && surface[2]==-2,"Upper terrain changed");
        Debug.Log("[V14.4.1] PASS dwell, spacing, signed underside");
    }

    [MenuItem("PatchNote/Diagnostics/Check V14.4.2 formation & opportunity")]
    public static void CheckV1442()
    {
        Require(V141Battle.CanFillFormationVacancy(false,0,1),"Vacant slot cannot require dwell");
        Require(!V141Battle.CanFillFormationVacancy(false,2,1),"Exchange lock respected");
        Require(V141Battle.CanFillFormationVacancy(true,2,1),"Existing slot retained");
        Require(!V141Battle.OpportunityMayRearm(true,2,.15f,false),"Same encounter cannot rearm");
        Require(!V141Battle.OpportunityMayRearm(false,.1f,.15f,false),"Brief exit cannot rearm");
        Require(!V141Battle.OpportunityMayRearm(false,.2f,.15f,true),"Pending attack cannot rearm");
        Require(V141Battle.OpportunityMayRearm(false,.2f,.15f,false),"Exit rearms");
        Require(V141Battle.FallDistance(4,-10,1)==0,"Rising player not predicted");
        Require(V141Battle.FallDistance(0,-10,1)==0,"Standing player not predicted");
        Require(Mathf.Abs(V141Battle.FallDistance(-2,-10,1)-7)<.001f,"Actual gravity used");
        Require(Mathf.Abs(V141Battle.FallDistance(-2,-20,1)-12)<.001f,"Gravity modifier used");
        var gap=V141Battle.EngagementDistances(10,.75f,.15f,.60f,1,.2f,true);
        Require(Mathf.Abs(gap.x-1.5f)<.001f && Mathf.Abs(gap.y-6f)<.001f,"Formation spacing");
        for(int n=0;n<=100;n++)
        {
            Require(V141Battle.Capacity(n)==(n+1)/2,"Normal token formula unchanged");
            Require(V141Battle.TemporaryCapacity(n)==(n+3)/4,"Temporary token formula unchanged");
        }
        Debug.Log("[V14.4.2] PASS formation vacancy, opportunity rearm, fall prediction and token formulas");
    }

    [MenuItem("PatchNote/Diagnostics/V14.4 Formation & Pressure Test")]
    public static void PressureTest()
    {
        const int width=48;
        var island=new Island{width=width,bottom=new int[width]};
        for(int x=0;x<width;x++) island.bottom[x]=-8;
        // Twelve enemies start on one side; the other half is open.
        for(int i=0;i<8;i++)
            island.groups.Add(new V14Island.Group{index=i,module="Flat",x=i*6,width=6,
                surface=new int[6],centers=new[]{1f,3f,5f},
                enemies=i<4?new[]{"Chaser","Guardian",i%2==0?"Armored":"Chaser"}:new string[3]});
        RefreshIsland(island,new V14Island.Slot{seed=144},new Settings(),"Formation & Pressure Test",-1,25f);
    }

    [MenuItem("PatchNote/Diagnostics/V14.2.1 Enemy Test")]
    public static void OpenTest() => Open();

    [MenuItem("PatchNote/Diagnostics/V14.2.3 Enemy Test")]
    public static void OpenParryTest() => Open();

    [MenuItem("PatchNote/Diagnostics/Check V14.2.3 combat settings")]
    public static void CheckParrySettings()
    {
        Require(EnemyController.WarningPhase(.41f,.2f,.2f)==0,"Preparation");
        Require(EnemyController.WarningPhase(.4f,.2f,.2f)==1,"Yellow starts at .4s");
        Require(EnemyController.WarningPhase(.21f,.2f,.2f)==1,"Yellow");
        Require(EnemyController.WarningPhase(.2f,.2f,.2f)==2,"Green starts at .2s");
        Require(EnemyController.WarningPhase(.01f,.2f,.2f)==2,"Green");
        Require(EnemyController.WarningPhase(0f,.2f,.2f)==3,"Strike is not a new parry window");
        Require(Mathf.Approximately(EnemyController.RecoveredPoiseDamage(4f,5f,.2f,1f),3f),
            "20% max poise per second");
        Require(EnemyController.RecoveredPoiseDamage(.5f,5f,.2f,1f)==0f,"Poise capped at full");
        var player=AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefabs/Player.prefab");
        Require(player && Mathf.Approximately(player.GetComponent<Playercontroller>().MaxStepHeight,1f),
            "One-unit exclusive player step limit");
        Require(TerrainStepAssist.IsShortRise(.25f,1f) && TerrainStepAssist.IsShortRise(.5f,1f) &&
            TerrainStepAssist.IsShortRise(.75f,1f) && !TerrainStepAssist.IsShortRise(1f,1f) &&
            !TerrainStepAssist.IsShortRise(1.25f,1f),
            "Strict step threshold");
        var settings=new Settings();
        Require(V14Island.DoubleJumpHeight(settings)>9f && V14Island.DoubleJumpHeight(settings)<10.2f,
            "Double jump physical estimate");
        Debug.Log("[V14.2.3] PASS warning phases, recovery, step and jump configuration");
    }

    [MenuItem("PatchNote/Diagnostics/V14.2.3 Step Test")]
    public static void StepTest()
    {
        // .25, .5, .75 rises, descending stairs, then a 1-unit wall.
        var top=new[]{0,0,0,0,1,1,3,3,6,6,3,3,1,1,0,0,0,4,4,4,4,4,4,4};
        var island=new Island{width=top.Length,bottom=new int[top.Length]};
        for(int x=0;x<top.Length;x++) island.bottom[x]=-8;
        island.groups.Add(new V14Island.Group{module="Flat",width=top.Length,
            surface=top,centers=new[]{5f,12f,20f},enemies=new string[3]});
        RefreshIsland(island,new V14Island.Slot{seed=1422},new Settings(),"Step Test",-1);
    }

    [MenuItem("PatchNote/Diagnostics/Check V14.2.1 roster")]
    public static void CheckRoster()
    {
        foreach(string role in V141Battle.Types)
        {
            var asset=AssetDatabase.LoadAssetAtPath<GameObject>(PrefabPath(role));
            Require(asset && asset.GetComponent<Collider2D>(),"Missing body: "+role);
        }
        for(int draw=0;draw<100;draw++)
        {
            Require(V142Elite.Pick(-1,draw)==0,"First summon must be Chaser");
            for(int i=0;i<6;i++) Require(V142Elite.Pick(i,draw)<6,"Invalid transition");
        }
        Debug.Log("[V14.2.1] PASS roster and summon draws");
    }

    static string PrefabPath(string role) =>
        "Assets/Prefabs/"+(Array.IndexOf(V141Battle.Types,role)>=5?"V14Dummy":"")+role+".prefab";

    Vector2 scroll;
    const string TestScenePath="Assets/Scenes/V14 Island Test.unity";
    const string TestRootName="V14 Island Test";
    const string TerrainRootName="Island";
    const string GeneratedName="Generated Content";

    [MenuItem("PatchNote/Diagnostics/V14 island preview")]
    public static void Open() => GetWindow<V14Preview>("V14 islands");

    [SerializeField] V15Room.Shape layout;
    [SerializeField] bool useRoutes=true;
    [SerializeField] float growthShare=.7f;
    [MenuItem("PatchNote/Diagnostics/V15 Room Preview")]
    public static void OpenRoom()=>Open();

    void RoomPreview(bool checkAll)
    {
        if(EditorApplication.isPlayingOrWillChangePlaymode) return;
        var temp=new GameObject("V15 planning");
        temp.SetActive(false);
        MapTree.Node chosen=null;
        var config=JsonUtility.FromJson<Settings>(JsonUtility.ToJson(settings));
        config.enhancedRelief=true;
        int count=0;
        try
        {
            var tree=temp.AddComponent<MapTree>();
            for(int seed=0;seed<(checkAll?16:1);seed++)
            {
                tree.GenerateMap(stageSeed+seed);
                foreach(var n in tree.GetRooms())
                {
                    if(n.plannedLargePlatformCount<=0) continue;
                    if(!checkAll)
                    {
                        if(roomNumber!=0 && n.roomIndex!=roomNumber) continue;
                        if(chosen==null || roomNumber==0 && n.plannedLargePlatformCount>chosen.plannedLargePlatformCount) chosen=n;
                        continue;
                    }
                    for(int mode=1;mode<=4;mode++)
                    {
                        var shape=(V15Room.Shape)mode;
                        var one=useRoutes?new V152Room(n,config,shape,growthShare):null;
                        var two=useRoutes?new V152Room(n,config,shape,growthShare):null;
                        var a=one?.pieces??V15Room.Build(n,config,shape,growthShare);
                        var b=two?.pieces??V15Room.Build(n,config,shape,growthShare);
                        if(useRoutes)
                        {
                            int expected=shape==V15Room.Shape.Loop && a.Count>1?a.Count:a.Count-1;
                            Require(one.connections.Count==expected,"V15.5 connection count");
                            foreach(var edge in one.connections)
                            {
                                Require(edge.cost>0 && !float.IsInfinity(edge.cost),"V15.5 port cost");
                                if(edge.fromSide!=edge.toSide)
                                    Require(edge.to.x>edge.from.x,"V15.5 inward connection");
                            }
                            if(shape==V15Room.Shape.Loop && a.Count>1)
                                Require(one.upperCount>0 && one.upperCount<a.Count,"V15.5 ring distribution");
                            Require(one.steps.Count==two.steps.Count && one.links.Count==two.links.Count,"V15.5 route count");
                            Require(one.infill.SetEquals(two.infill),"V15.5 infill replay");
                            Require(one.fallbackCount==two.fallbackCount &&
                                one.selectionRecoveryCount==two.selectionRecoveryCount,"V15.5 recovery replay");
                            for(int k=0;k<one.steps.Count;k++)
                            {
                                var cells=one.Cells(k);
                                Require(one.steps[k]==two.steps[k] && cells.SetEquals(two.Cells(k)),"V15.5 terrain replay");
                                for(int x=0;x<one.steps[k].width;x++)
                                    Require(cells.Contains(new Vector3Int(x,-1,0)),"Broken landing strip");
                            }
                            for(int k=0;k<one.links.Count;k++) Require(one.links[k]==two.links[k],"V15.5 link replay");
                        }
                        Require(a.Count==n.plannedLargePlatformCount && a.Count==b.Count,"V15 count");
                        for(int i=0;i<a.Count;i++)
                        {
                            Require(a[i].bounds==b[i].bounds,"V15 replay");
                            Require(n.type==MapTree.NodeType.common || a[i].slot.building==null,"V15 building");
                            for(int j=0;j<i;j++) Require(V15Room.Clear(a[i].bounds,a[j].bounds,2),"V15 overlap");
                        }
                        count++;
                    }
                }
            }
        }
        finally{DestroyImmediate(temp);}
        if(checkAll){Require(count>0,"No V15 rooms");Debug.Log($"[V15] PASS layouts={count}");return;}
        Require(chosen!=null,"Choose a room with large platforms");
        var route=useRoutes?new V152Room(chosen,config,layout,growthShare):null;
        var pieces=route?.pieces??V15Room.Build(chosen,config,layout,growthShare);
        Require(pieces.Count>0,"No V15 islands");
        if(!TryGetTestScene(out Scene scene,"Assets/Scenes/V15 Room Test.unity")) return;
        var old=Array.Find(scene.GetRootGameObjects(),o=>o.name=="V15 Room");
        var root=new GameObject("V15 Room");
        SceneManager.MoveGameObjectToScene(root,scene);
        int decor=0,actors=0;
        try
        {
            if(route!=null)
            {
                for(int k=0;k<route.steps.Count;k++)
                {
                    var step=Child(root.transform,(!route.infill.Contains(k)?"Route ":"Infill ")+k);
                    step.localPosition=new Vector3(route.steps[k].xMin,route.steps[k].yMax,0);
                    BuildTerrain(step,null,true,route.Cells(k));
                }
                Debug.Log($"[V15.5] connections={route.connections.Count} steps={route.steps.Count} infill={route.infill.Count} width={route.corridorWidth:F1} fallback={route.fallbackCount} selectionRecovery={route.selectionRecoveryCount} links={route.links.Count}");
            }
            foreach(var p in pieces)
            {
                Check(p.island,config);
                var group=Child(root.transform,$"Island {p.slot.id} {(p.infill?"Infill":"Growth")}");
                group.localPosition=p.offset;
                Draw(group,p.island,p.slot,ref decor,ref actors);
            }
        }
        catch{DestroyImmediate(root);throw;}
        if(old) DestroyImmediate(old);
        EditorSceneManager.MarkSceneDirty(scene);
        Require(EditorSceneManager.SaveScene(scene),"V15 save failed");
        Selection.activeGameObject=root;
        if(SceneView.lastActiveSceneView) SceneView.lastActiveSceneView.FrameSelected();
        Debug.Log($"[V15] room={chosen.roomIndex} {chosen.type} seed={chosen.roomSeed} shape={V15Room.Resolve(layout,chosen.roomSeed)} islands={pieces.Count} structures={decor} actors={actors}");
    }

    void OnGUI()
    {
        using(new EditorGUI.DisabledScope(EditorApplication.isPlayingOrWillChangePlaymode))
        {
            stageSeed=EditorGUILayout.IntField("Stage seed",stageSeed);
            if(GUILayout.Button("Check 64 stages (no scene changes)")) Run(stageSeed,64,settings);
            if(GUILayout.Button("Reset provisional settings")) settings=new Settings();
            roomNumber=EditorGUILayout.IntField("Room index (0 = first)",roomNumber);
            useRoutes=EditorGUILayout.Toggle("V15.5 routes",useRoutes);
            layout=(V15Room.Shape)EditorGUILayout.EnumPopup("V15 layout",layout);
            growthShare=EditorGUILayout.Slider("Growth share",growthShare,.5f,1);
            if(GUILayout.Button("V15 Refresh room (0 = largest, static)"))
                EditorApplication.delayCall+=()=>{if(this) RoomPreview(false);};
            if(GUILayout.Button("Check V15 layouts (16 stages)")) RoomPreview(true);
            slotNumber=EditorGUILayout.IntField("Slot (-1 = building first)",slotNumber);
            if(GUILayout.Button("Refresh selected island"))
                EditorApplication.delayCall+=()=>{if(this && !EditorApplication.isPlayingOrWillChangePlaymode) Combat();};
            testType=EditorGUILayout.Popup("Individual test",testType,V141Battle.Types);
            allies=EditorGUILayout.Toggle("Add two allies",allies);
            if(testType==9) forceRare=EditorGUILayout.Popup("First rare summon",forceRare,
                new[]{"Random","Hybrid","Healer","Barrier","Summoner","Commander"});
            if(GUILayout.Button("Refresh individual test"))
                EditorApplication.delayCall+=()=>{if(this && !EditorApplication.isPlayingOrWillChangePlaymode) Individual();};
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
            Check(original,config);
            Check(enhanced,config);
            Require(JsonUtility.ToJson(enhanced)==JsonUtility.ToJson(V14Island.Build(slot,config,2)),"Relief seed replay");
            Require(original.width==enhanced.width && original.groups.Count==enhanced.groups.Count,"Layout drift");
            for(int j=0;j<original.groups.Count;j++)
            {
                var g=original.groups[j];
                var h=enhanced.groups[j];
                Require(g.width==h.width && g.module==h.module,"Group drift");
                for(int k=0;k<3;k++) Require(g.enemies[k]==h.enemies[k],"Enemy drift");
            }
        }
        for(int seed=1;seed<=64;seed++)
        {
            var slot=new V14Island.Slot{seed=seed};
            slot.elites.Add(seed%5);
            var weak=new Settings{jumpSpeed=3f,gravity=20f};
            var strong=new Settings{jumpSpeed=10f,gravity=5f};
            var a=V14Island.Build(slot,weak,2);
            var b=V14Island.Build(slot,strong,2);
            Check(a,weak);
            Check(b,strong);
            Require(a.groups.Count==b.groups.Count,"Physics changed group count");
            for(int j=0;j<a.groups.Count;j++)
                for(int k=0;k<3;k++)
                    Require(a.groups[j].enemies[k]==b.groups[j].enemies[k],"Physics changed enemy content");
        }
        Debug.Log("[V14.2.3] PASS 256 layout pairs, 64 physics pairs and 101 token counts");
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
        RefreshIsland(island,slot,config,$"room {node.roomIndex} slot {i}",-1);
    }

    void Individual()
    {
        var island=new Island{width=24,bottom=new int[24]};
        for(int x=0;x<24;x++) island.bottom[x]=-8;
        island.groups.Add(new V14Island.Group{module="Flat",width=24,surface=new int[24],
            centers=new[]{8f,12f,16f},enemies=new[]{V141Battle.Types[testType],allies?"Chaser":null,allies?"Guardian":null}});
        RefreshIsland(island,new V14Island.Slot{seed=stageSeed},settings,"Test "+V141Battle.Types[testType],
            testType==9?forceRare-1:-1);
    }

    // Create the dedicated scene only once. Every subsequent button refresh
    // reuses the saved scene, root, player and light, even after domain reload.
    static bool TryGetTestScene(out Scene scene,string path=TestScenePath)
    {
        scene=SceneManager.GetSceneByPath(path);
        if(scene.IsValid() && scene.isLoaded)
        {
            SceneManager.SetActiveScene(scene);
            return true;
        }
        if(!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return false;
        if(AssetDatabase.LoadAssetAtPath<SceneAsset>(path))
        {
            scene=EditorSceneManager.OpenScene(path,OpenSceneMode.Single);
            return true;
        }
        if(!AssetDatabase.IsValidFolder("Assets/Scenes"))
            AssetDatabase.CreateFolder("Assets","Scenes");
        scene=EditorSceneManager.NewScene(NewSceneSetup.EmptyScene,NewSceneMode.Single);
        Require(EditorSceneManager.SaveScene(scene,path),"Could not save V14 test scene");
        return true;
    }

    static Transform Child(Transform parent,string name)
    {
        var child=parent.Find(name);
        if(child) return child;
        child=new GameObject(name).transform;
        child.SetParent(parent,false);
        return child;
    }

    static void RefreshIsland(Island island,V14Island.Slot slot,Settings config,string title,int force,float heroX=1f)
    {
        Require(!EditorApplication.isPlayingOrWillChangePlaymode,"Refresh in Edit Mode");
        if(!TryGetTestScene(out Scene scene)) return;
        var root=Array.Find(scene.GetRootGameObjects(),g=>g.name==TestRootName);
        if(!root)
        {
            root=new GameObject(TestRootName);
            SceneManager.MoveGameObjectToScene(root,scene);
        }
        // V141Battle uses island-local X/Y coordinates, so keep the dedicated
        // test root at world origin. Only generated content is rebuilt.
        root.transform.SetPositionAndRotation(Vector3.zero,Quaternion.identity);
        root.transform.localScale=Vector3.one;
        var terrain=Child(root.transform,TerrainRootName);
        terrain.localPosition=Vector3.zero;terrain.localRotation=Quaternion.identity;terrain.localScale=Vector3.one;
        var persistentHero=root.transform.Find("Test Player");
        GameObject hero=persistentHero?persistentHero.gameObject:Spawn("Assets/Prefabs/Player",root.transform,heroX,1.5f);
        hero.name="Test Player";
        var lightObject=Child(root.transform,"Sun");
        var light=lightObject.GetComponent<Light>();
        if(!light) light=lightObject.gameObject.AddComponent<Light>();
        light.type=LightType.Directional;
        light.transform.rotation=Quaternion.Euler(35,-25,0);

        var old=terrain.Find(GeneratedName);
        var generated=new GameObject(GeneratedName+" (building)");
        generated.transform.SetParent(terrain,false);
        bool oldActive=old && old.gameObject.activeSelf;
        if(old) old.gameObject.SetActive(false);
        try
        {
            var battle=generated.AddComponent<V141Battle>();
            // Preserve tuning from the last generated battle (except data and
            // references that belong to the old island).
            if(old)
            {
                var previous=old.GetComponent<V141Battle>();
                if(previous) EditorUtility.CopySerialized(previous,battle);
            }
            battle.agents=new List<V141Battle.Agent>();
            battle.island=island;
            var rockPrefab=AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefabs/V144PressureRock.prefab");
            if(rockPrefab && !battle.pressurePrefab) battle.pressurePrefab=rockPrefab.GetComponent<V144Rock>();
            battle.seed=slot.seed;
            battle.roster=Array.ConvertAll(V141Battle.Types,role=>
                AssetDatabase.LoadAssetAtPath<GameObject>(PrefabPath(role)));
            Require(Array.TrueForAll(battle.roster,p=>p!=null),"Missing V14 roster prefab");
            battle.safeRise=config.safety*config.jumpSpeed*config.jumpSpeed/(2*config.gravity);
            battle.player=hero.transform;
            int decor=0,actors=0;
            Draw(generated.transform,island,slot,ref decor,ref actors,battle);
            if(force>=0)
            {
                var elite=generated.GetComponentInChildren<V142Elite>();
                if(elite) elite.forceFirstElite=force;
            }
            float x=Mathf.Clamp(heroX,.5f,island.width-.5f);
            int col=Mathf.FloorToInt(x);
            var lower=island.groups.Find(g=>!g.upper && col>=g.x && col<g.x+g.width);
            Require(lower!=null,"Missing player spawn surface");
            hero.transform.localPosition=new Vector3(x,lower.surface[col-lower.x]*.25f+1.5f,0);
            var physics=hero.GetComponent<PlayerPhysicsEffects>();
            physics.baseJumpForce=config.jumpSpeed;
            hero.GetComponent<Rigidbody2D>().gravityScale=config.gravity/Mathf.Max(.01f,-Physics2D.gravity.y);
            var camera=hero.GetComponentInChildren<Camera>(true);
            if(camera) camera.tag="MainCamera";
            Physics2D.SyncTransforms();
            if(old) DestroyImmediate(old.gameObject);
            generated.name=GeneratedName;
            EditorSceneManager.MarkSceneDirty(scene);
            // Save the dedicated test scene so a later editor launch reuses it.
            Require(EditorSceneManager.SaveScene(scene),"Could not save V14 test scene");
            Selection.activeGameObject=terrain.gameObject;
            if(SceneView.lastActiveSceneView!=null) SceneView.lastActiveSceneView.FrameSelected();
            Debug.Log($"[V14.4.1] Refreshed {title} seed={slot.seed} agents={battle.agents.Count}. Press Play.");
        }
        catch
        {
            // A failed build should not erase the last valid island.
            if(old)
            {
                DestroyImmediate(generated);
                old.gameObject.SetActive(oldActive);
            }
            else if(generated.name!=GeneratedName) DestroyImmediate(generated);
            throw;
        }
    }

    static void Require(bool ok,string message)
    {
        if(!ok) throw new InvalidOperationException(message);
    }

    // For a flat lower deck, jump vertically outside the lip, reset speed at
    // the apex and move inward only after clearing the top on the second rise.
    static void Check(Island a,Settings s)
    {
        int end=0,last=0,low=int.MaxValue;
        int thickness=V14Island.MinimumThicknessQ(s);
        V14Island.Group previous=null;
        foreach(var g in a.groups)
        {
            Require(g.width>=3 && g.x>=0 && g.x+g.width<=a.width,"Group bounds");
            for(int j=0;j<3;j++)
                Require(g.centers[j]>0 && g.centers[j]<g.width &&
                    (j==0 || g.centers[j]>g.centers[j-1]),"Point order");
            if(g.upper)
            {
                var floor=a.groups.Find(b=>b.index==g.index && !b.upper);
                float height=(g.yQ-floor.yQ)*.25f;
                float remaining=V14Island.DoubleJumpHeight(s)-height;
                Require(g.width>=3 && g.width<=4 && g.x-floor.x>=2 &&
                    floor.x+floor.width-g.x-g.width>=2 && height>=2 &&
                    remaining>0 && 2*Mathf.Sqrt(2*remaining/s.gravity)*s.runSpeed*s.safety>=1.5f,
                    "Double jump or headroom failed");
                continue;
            }
            int delta=Math.Abs(last-g.surface[0]);
            Require(g.x==end && delta<=V14Island.MaxTerrainRiseQ(s),"Unsafe step");
            if(previous!=null && previous.index==g.index &&
                (g.module=="Steps" || g.module=="Hill" || g.module=="Valley"))
                Require(V14Island.MaxTerrainRiseQ(s)<4 || delta>=4,"Relief must require a jump");
            previous=g;
            for(int j=0;j<g.width;j++)
            {
                low=Math.Min(low,g.surface[j]);
                Require(g.surface[j]-a.bottom[g.x+j]>=thickness &&
                    (j==0 || Math.Abs(g.surface[j]-g.surface[j-1])<=1),"Surface/thickness");
            }
            last=g.surface[g.width-1];
            end+=g.width;
        }
        Require(end==a.width,"Missing columns");
        Require(a.groups[0].surface[0]==0,"Entry height changed");
        Require(Array.TrueForAll(a.bottom,h=>h<=low-thickness),"Underside above final lowest surface");
    }

    void Run(int seed,int rounds,Settings s)
    {
        Require(!Application.isPlaying && s.prices.Length==5 && Array.TrueForAll(s.prices,p=>p>0),
            "Use Edit Mode and five positive elite prices");
        var temp=new GameObject("V14 temporary tree");
        temp.SetActive(false);
        var state=UnityEngine.Random.state;
        int rooms=0,skipped=0;
        string context="";
        try
        {
            var tree=temp.AddComponent<MapTree>();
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
                    rooms++;
                }
            }
            Require(rooms>0,"No samples");
            Debug.Log($"[V14] PASS stages={rounds} islands={rooms} skipped={skipped} (no scene changes)");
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

    const float TerrainCellHeight=.25f;
    const string SolidTilePath="Assets/TileSets/V14 Solid.asset";
    const string VisualTilePath="Assets/TileSets/V14 Visual.asset";

    // Both maps consume the same integer cells, but only the solid map has
    // collision. Scaling the artwork must not scale the physics grid.
    static CompositeCollider2D BuildTerrain(Transform root,Island a,bool render,HashSet<Vector3Int> overrideCells=null)
    {
        var solid=AssetDatabase.LoadAssetAtPath<Tile>(SolidTilePath);
        Require(solid!=null && solid.colliderType==Tile.ColliderType.Grid,"Missing V14 grid collider tile");
        var grid=new GameObject("Terrain Grid").AddComponent<Grid>();
        grid.transform.SetParent(root,false);
        grid.cellSize=new Vector3(1,TerrainCellHeight,1);
        grid.cellGap=Vector3.zero;

        var cells=overrideCells??new HashSet<Vector3Int>();
        if(overrideCells==null)
        {
            foreach(var g in a.groups)
                for(int j=0;j<g.width;j++)
                {
                    int x=g.x+j, top=g.surface[j];
                    int bottom=g.upper?top-2:a.bottom[x];
                    for(int q=bottom;q<top;q++) cells.Add(new Vector3Int(x,q,0));
                }
        }
        Require(cells.Count>0,"Empty V14 terrain");
        var positions=new Vector3Int[cells.Count];
        cells.CopyTo(positions);

        var ground=new GameObject("Ground Tilemap");
        ground.transform.SetParent(grid.transform,false);
        ground.tag="Ground";
        var map=ground.AddComponent<Tilemap>();
        var body=ground.AddComponent<Rigidbody2D>();
        body.bodyType=RigidbodyType2D.Static;
        var composite=ground.AddComponent<CompositeCollider2D>();
        composite.geometryType=CompositeCollider2D.GeometryType.Polygons;
        // Keep vertex merging much smaller than a quarter-unit step.
        composite.vertexDistance=.005f;
        composite.generationType=CompositeCollider2D.GenerationType.Manual;
        var collider=ground.AddComponent<TilemapCollider2D>();
        collider.compositeOperation=Collider2D.CompositeOperation.Merge;
        collider.extrusionFactor=.001f;
        SetTerrainTiles(map,positions,solid);
        collider.ProcessTilemapChanges();
        composite.GenerateGeometry();
        composite.generationType=CompositeCollider2D.GenerationType.Synchronous;
        Physics2D.SyncTransforms();
        Require(composite.pathCount>0,"V14 composite did not generate geometry");

        if(render)
        {
            var tile=AssetDatabase.LoadAssetAtPath<Tile>(VisualTilePath);
            Require(tile!=null && tile.sprite!=null && tile.colliderType==Tile.ColliderType.None,
                "Missing V14 visual tile");
            var art=new GameObject("Terrain Visual Tilemap");
            art.transform.SetParent(grid.transform,false);
            art.transform.localPosition=Vector3.forward;
            var visual=art.AddComponent<Tilemap>();
            var renderer=art.AddComponent<TilemapRenderer>();
            renderer.sortingOrder=-10;
            SetTerrainTiles(visual,positions,tile);
        }

        // Sample occupied cell centers and neighboring empty cell centers.
        // This catches shifted geometry, missing 0.25 steps and filled deck gaps.
        var offsets=new[]{Vector3Int.up,Vector3Int.down,Vector3Int.left,Vector3Int.right};
        foreach(var cell in positions)
        {
            Vector3 inside=grid.GetCellCenterWorld(cell);
            Require(composite.OverlapPoint(inside),"V14 collider missing cell "+cell);
            foreach(var offset in offsets)
            {
                var next=cell+offset;
                if(cells.Contains(next)) continue;
                Vector3 outside=grid.GetCellCenterWorld(next);
                Require(!composite.OverlapPoint(outside),"V14 collider fills empty cell "+next);
            }
        }
        return composite;
    }

    static void SetTerrainTiles(Tilemap map,Vector3Int[] positions,Tile tile)
    {
        var tiles=new TileBase[positions.Length];
        for(int i=0;i<tiles.Length;i++) tiles[i]=tile;
        map.SetTiles(positions,tiles);
        map.CompressBounds();
    }

    [MenuItem("PatchNote/Diagnostics/Check V14.1 tilemap collider")]
    public static void CheckTerrainCollider()
    {
        Require(!EditorApplication.isPlayingOrWillChangePlaymode,"Use Edit Mode");
        var root=new GameObject("V14 collider test");
        // Preview rows are translated; collider samples must also work there.
        root.transform.position=new Vector3(17,-23.5f,0);
        try
        {
            var fixture=new Island
            {
                width=5,
                bottom=new[]{-4,-5,-5,-4,-4}
            };
            fixture.groups.Add(new V14Island.Group{x=0,width=5,surface=new[]{0,0,1,0,-1}});
            fixture.groups.Add(new V14Island.Group{x=1,width=3,upper=true,surface=new[]{12,12,12}});
            var c=BuildTerrain(root.transform,fixture,false);
            // The shared flat boundary must contain solid land, never a seam.
            Vector3 origin=root.transform.position;
            Require(c.OverlapPoint(origin+new Vector3(1,-.125f,0)) &&
                !c.OverlapPoint(origin+new Vector3(1,.125f,0)),"Flat seam or shifted top");
            Require(c.OverlapPoint(origin+new Vector3(2.5f,2.875f,0)) &&
                !c.OverlapPoint(origin+new Vector3(2.5f,2.375f,0)),"Upper deck or gap");
            Debug.Log("[V14.1] PASS merged tilemap: flat seam, quarter steps, underside and upper deck");
        }
        finally{DestroyImmediate(root);}
    }

    static void Draw(Transform root,Island a,V14Island.Slot slot,ref int decor,ref int enemies,V141Battle battle=null)
    {
        BuildTerrain(root,a,true);
        int before=decor;
        foreach(var g in a.groups)
        {
            var parent=new GameObject($"{g.index} {g.module} x={g.x} Q={g.yQ}").transform;
            parent.SetParent(root,false);
            float y=g.yQ*.25f;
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
                bool live=battle!=null;
                if(live)
                {
                    var controller=V141Battle.Attach(obj,actor);
                    Require(controller!=null,"No controller for "+actor);
                    battle.agents.Add(new V141Battle.Agent{unit=controller,home=a.groups.IndexOf(g),role=actor});
                }
                else
                {
                foreach(var script in obj.GetComponentsInChildren<MonoBehaviour>()) if(script) script.enabled=false;
                foreach(var body in obj.GetComponentsInChildren<Rigidbody2D>()) body.bodyType=RigidbodyType2D.Static;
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

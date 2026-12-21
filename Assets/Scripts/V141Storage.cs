using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;

// Session state is scoped to the play test, including reloads of its scene.
public class V141Storage : MonoBehaviour
{
    static readonly HashSet<string> used=new HashSet<string>();
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void ResetRun()=>used.Clear();
    public bool chest;
    public string key;
    public Transform hero;
    EnemyLife life;
    void Start()
    {
        life=GetComponent<EnemyLife>();
        if(used.Contains(key)) gameObject.SetActive(false);
    }
    void Update()
    {
        if(!chest || !hero || Vector2.Distance(hero.position,transform.position)>2 ||
            Keyboard.current==null || !Keyboard.current.fKey.wasPressedThisFrame || !used.Add(key)) return;
        hero.GetComponentInChildren<IDamagable>()?.Heal(15);
        gameObject.SetActive(false);
    }
    void OnDisable()
    {
        if(life && life.IsDead) used.Add(key);
    }
}

using System;
using UnityEditor;
using UnityEngine;

public static class RewardWeaponChecks
{
    [MenuItem("PatchNote/Diagnostics/Check reward weapons")]
    private static void Check()
    {
        if (Application.isPlaying) throw new InvalidOperationException("Run outside Play Mode.");
        if (!Mathf.Approximately(SwordAttack.DashDamageFactor(1, 10), 3.5f) ||
            SwordAttack.DashDamageFactor(30, 1) <= SwordAttack.DashDamageFactor(60, 1) ||
            SwordAttack.DashDamageFactor(30, 4) <= SwordAttack.DashDamageFactor(30, 1))
            throw new InvalidOperationException("Dash bonus or cap changed.");

        var go = new GameObject("Reward weapon check");
        go.SetActive(false);
        try
        {
            go.AddComponent<BoxCollider2D>();
            var weapon = go.AddComponent<SwordAttack>();
            weapon.ResetForNewRun();
            if (weapon.UnlockedCount != 1) throw new InvalidOperationException("Expected sword.");
            weapon.GrantRoomWeapon();
            if (weapon.UnlockedCount != 2) throw new InvalidOperationException("Expected spear.");
            weapon.GrantRoomWeapon();
            if (weapon.UnlockedCount != 3) throw new InvalidOperationException("Expected hammer.");
            weapon.GrantRoomWeapon();
            if (weapon.UnlockedCount != 4) throw new InvalidOperationException("Expected bow.");
            weapon.GrantRoomWeapon();
            if (weapon.UnlockedCount != 4) throw new InvalidOperationException("Unlock cap failed.");
            weapon.ResetForNewRun();
            if (weapon.UnlockedCount != 1) throw new InvalidOperationException("Reward reset failed.");
        }
        finally { UnityEngine.Object.DestroyImmediate(go); }
        Debug.Log("Reward order, reset and dash damage checks passed.");
    }
}

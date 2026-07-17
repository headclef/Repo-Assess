using System;
using HarmonyLib;
using Photon.Pun;
using UnityEngine;

namespace Assess.Patches;

/// <summary>
/// The four hooks that make an enemy's health knowable on every machine. See
/// <see cref="EnemyTracker"/> for why these four are provably the complete set.
///
/// Every one of them is a postfix on a broadcast the game already sends to all peers, so Assess
/// adds no network traffic of its own and cannot affect the connection. That is deliberate: an
/// earlier bridge in this suite hung multiplayer twice, and here there is simply nothing to send.
/// </summary>
[HarmonyPatch]
internal static class EnemyHealthPatch
{
    /// <summary>
    /// Enemy spawned or respawned — back to the prefab maximum. Nothing writes
    /// <c>EnemyHealth.health</c> at runtime, so this is the same number on every machine.
    /// </summary>
    [HarmonyPatch(typeof(EnemyHealth), nameof(EnemyHealth.OnSpawn))]
    [HarmonyPostfix]
    private static void OnSpawn_Postfix(EnemyHealth __instance)
    {
        try { EnemyTracker.Reset(__instance); }
        catch (Exception ex) { Assess.Logger.LogWarning($"OnSpawn hook skipped: {ex.Message}"); }
    }

    /// <summary>
    /// A non-lethal hit. Sent with <c>RpcTarget.All</c> and carrying the raw damage, so this
    /// fires on the host and on every client alike — which is what lets a client keep an exact
    /// count without anyone sending it anything.
    ///
    /// The game's own body is wrapped in <c>if (SemiFunc.MasterOnlyRPC(_info))</c>; a postfix
    /// runs regardless of that check, so we repeat it. Otherwise a message from a non-master —
    /// which the game would reject — would still move our numbers.
    /// </summary>
    [HarmonyPatch(typeof(EnemyHealth), nameof(EnemyHealth.HurtRPC))]
    [HarmonyPostfix]
    private static void HurtRPC_Postfix(EnemyHealth __instance, int _damage, PhotonMessageInfo _info)
    {
        try
        {
            if (!SemiFunc.MasterOnlyRPC(_info)) return;

            int before = EnemyTracker.Remaining(__instance);
            EnemyTracker.ApplyDamage(__instance, _damage, __instance.damageResistance);
            int dealt = before - EnemyTracker.Remaining(__instance);

            AssessHud.AddPopup(__instance, dealt, killed: false);
        }
        catch (Exception ex) { Assess.Logger.LogWarning($"HurtRPC hook skipped: {ex.Message}"); }
    }

    /// <summary>
    /// The killing blow. <c>Hurt</c> calls <c>Death</c> instead of sending <c>HurtRPC</c>, so this
    /// is the only notice we get of the last hit — and it carries no damage value. It does not
    /// need to: the health that was left IS the damage that finished it, and overkill beyond that
    /// is not worth reporting.
    /// </summary>
    [HarmonyPatch(typeof(EnemyHealth), nameof(EnemyHealth.DeathRPC))]
    [HarmonyPostfix]
    private static void DeathRPC_Postfix(EnemyHealth __instance, PhotonMessageInfo _info)
    {
        try
        {
            if (!SemiFunc.MasterOnlyRPC(_info)) return;

            int finishing = EnemyTracker.Remaining(__instance);
            EnemyTracker.SetDead(__instance);

            if (finishing > 0)
                AssessHud.AddPopup(__instance, finishing, killed: true);
        }
        catch (Exception ex) { Assess.Logger.LogWarning($"DeathRPC hook skipped: {ex.Message}"); }
    }
}

/// <summary>
/// <c>EnemyTick</c> — the only enemy in the game that heals, via <c>Suck</c>, which drains a
/// player and calls <c>EnemyHealth.Heal</c>. <c>HealRPC</c> carries no amount, so healing would
/// have been the one thing a client could not reconstruct.
///
/// It does not have to: this enemy already broadcasts its own health with
/// <c>UpdateSyncedHealthRPC</c> (RpcTarget.All), rounded down to the nearest 10. Taking that as
/// ground truth is better than our arithmetic here — it is the host's real number, and it
/// self-corrects after every drain.
/// </summary>
[HarmonyPatch]
internal static class EnemyTickPatch
{
    [HarmonyPatch(typeof(EnemyTick), "UpdateSyncedHealthRPC")]
    [HarmonyPostfix]
    private static void UpdateSyncedHealthRPC_Postfix(EnemyTick __instance, int _currentSyncedHealth)
    {
        try
        {
            var health = __instance.enemy != null ? __instance.enemy.Health : null;
            if (health == null) return;
            EnemyTracker.SetTruth(health, _currentSyncedHealth);
        }
        catch (Exception ex) { Assess.Logger.LogWarning($"Tick sync hook skipped: {ex.Message}"); }
    }
}

/// <summary>Leaving a level: those enemies are gone, and so are their popups.</summary>
[HarmonyPatch]
internal static class SceneSwitchPatch
{
    [HarmonyPatch(typeof(SemiFunc), nameof(SemiFunc.OnSceneSwitch))]
    [HarmonyPrefix]
    private static void OnSceneSwitch_Prefix()
    {
        try
        {
            EnemyTracker.Clear();
            AssessHud.ClearPopups();
        }
        catch (Exception ex) { Assess.Logger.LogWarning($"Scene switch hook skipped: {ex.Message}"); }
    }
}

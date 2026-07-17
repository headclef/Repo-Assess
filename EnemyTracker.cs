using System.Collections.Generic;
using UnityEngine;

namespace Assess;

/// <summary>
/// Knows how much health every enemy has left — including on a co-op client, where the game
/// itself does not.
///
/// ── Why this class has to exist ──
/// <c>EnemyHealth.healthCurrent</c> is only ever decremented inside <c>EnemyHealth.Hurt</c>,
/// which begins with <c>if (!dead &amp;&amp; !deadImpulse &amp;&amp; SemiFunc.IsMasterClientOrSingleplayer())</c>.
/// On a client that method returns immediately, so <c>healthCurrent</c> keeps the value it was
/// given in <c>Awake</c> — the full maximum — forever. The broadcast that follows the hit,
/// <c>HurtRPC</c> (RpcTarget.All), only flashes the material and sets an impulse; it never
/// touches the health. And <c>EnemyHealth</c> has no <c>OnPhotonSerializeView</c>, so the real
/// value is never serialized to anyone. A mod that simply read <c>healthCurrent</c> would show
/// every enemy at full health to every client, forever, and look like it was working.
///
/// ── Why reconstruction is exact, not a guess ──
/// Every path that can hurt an enemy funnels through <c>EnemyHealth.Hurt</c>, and each one is
/// verified in the decompiled game:
///   • weapons, equipment and tumbles → <c>HurtCollider.EnemyHurt</c> → <c>Health.Hurt(...)</c>
///   • falls and collisions → <c>LightImpact</c> / <c>MediumImpact</c> / <c>HeavyImpact</c>,
///     each of which calls <c>Hurt(impact*Damage, ...)</c>
///   • death pits → <c>Health.Hurt(120 / 80 / 40, ...)</c>
///   • instant kills → <c>Hurt(healthCurrent, ...)</c> — even "just delete it" goes through Hurt
/// and <c>Death</c> is private with exactly one caller: <c>Hurt</c> itself. So the four things
/// this class listens to are the whole story:
///   1. <c>OnSpawn</c> — resets to <c>health</c>, which is a prefab value that nothing writes at
///      runtime, so every peer starts from the same number.
///   2. <c>HurtRPC(_damage)</c> — RpcTarget.All, and it carries the raw damage.
///   3. <c>DeathRPC</c> — RpcTarget.All. The killing blow does NOT send HurtRPC (Hurt calls
///      Death instead), so death is how we learn about the last hit.
///   4. <c>EnemyTick.UpdateSyncedHealthRPC</c> — see below.
///
/// The two things that could have made this drift both turned out not to:
///   • <c>damageResistance</c> — has no caller anywhere in the assembly, and <c>Update</c> resets
///     it to 0 every frame, so it is always 0. The formula is mirrored anyway, for free, in case
///     the game ever starts using it.
///   • healing — the only caller of <c>EnemyHealth.Heal</c> in the entire game is
///     <c>EnemyTick.Suck</c>, and that enemy already broadcasts its own health via
///     <c>UpdateSyncedHealthRPC</c> (RpcTarget.All). <c>HealRPC</c> carries no amount and would
///     have been a blind spot; for the one enemy that heals we take the game's own synced value
///     as ground truth instead, which is exact to within its 10-point rounding.
///
/// This is why Assess needs no networking of its own: nothing has to be sent, because the game
/// already tells every client everything required to know the answer.
/// </summary>
internal static class EnemyTracker
{
    // Reconstructed health per enemy. Maintained identically on every peer — on the host it
    // simply mirrors healthCurrent, which is a useful invariant: if the two ever disagreed, the
    // reconstruction would be wrong, and the host is where we could notice.
    private static readonly Dictionary<EnemyHealth, int> _tracked = new();

    /// <summary>Scene changed — those enemies are gone. Drop everything.</summary>
    internal static void Clear() => _tracked.Clear();

    /// <summary>Enemy (re)spawned: back to full, on every peer, from the same prefab value.</summary>
    internal static void Reset(EnemyHealth eh)
    {
        if (eh == null) return;
        _tracked[eh] = eh.health;
    }

    /// <summary>
    /// A non-lethal hit landed. <c>_damage</c> is the raw value off the wire; the host applies
    /// damage resistance before subtracting, so we mirror that exactly.
    /// </summary>
    internal static void ApplyDamage(EnemyHealth eh, int rawDamage, float damageResistance)
    {
        if (eh == null) return;
        int applied = Mathf.RoundToInt(rawDamage * (1f - Mathf.Min(damageResistance, 1f)));
        _tracked[eh] = Mathf.Max(0, Remaining(eh) - applied);
    }

    /// <summary>Ground truth for the one enemy that heals — its own broadcast beats our maths.</summary>
    internal static void SetTruth(EnemyHealth eh, int value)
    {
        if (eh == null) return;
        _tracked[eh] = Mathf.Max(0, value);
    }

    internal static void SetDead(EnemyHealth eh)
    {
        if (eh == null) return;
        _tracked[eh] = 0;
    }

    /// <summary>
    /// What we believe is left, before the current hit is applied. On the host we could read
    /// <see cref="Current"/> instead, but this is what the killing-blow popup needs on every
    /// peer: the health remaining is exactly the damage that finished it.
    /// </summary>
    internal static int Remaining(EnemyHealth eh)
    {
        if (eh == null) return 0;
        if (_tracked.TryGetValue(eh, out int v)) return v;
        _tracked[eh] = eh.health;   // first sight (spawned before we loaded)
        return eh.health;
    }

    /// <summary>
    /// Health to display. On the host and in single player the game's own value is the truth —
    /// there is no reason to trust our arithmetic over it. On a client it is the only answer.
    /// </summary>
    internal static int Current(EnemyHealth eh)
    {
        if (eh == null) return 0;
        return SemiFunc.IsMasterClientOrSingleplayer() ? eh.healthCurrent : Remaining(eh);
    }

    internal static int Max(EnemyHealth eh) => eh == null ? 0 : eh.health;
}

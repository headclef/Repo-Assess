using System.Collections.Generic;
using UnityEngine;

namespace Assess;

/// <summary>
/// Draws what <see cref="EnemyTracker"/> knows: floating damage numbers, and a health bar for
/// the enemy you are looking at (or, if you ask for it, every enemy in range).
///
/// Everything is drawn with IMGUI in <c>OnGUI</c> and projected from world space, so there are
/// no assets to ship and nothing to attach to the enemy prefabs.
/// </summary>
internal sealed class AssessHud : MonoBehaviour
{
    private sealed class Popup
    {
        public Vector3 World;
        public int Amount;
        public bool Killed;
        public float Born;
    }

    private static readonly List<Popup> _popups = new();
    private static readonly Color KillColor = new(1f, 0.35f, 0.25f);
    private static readonly Color HitColor = new(1f, 0.86f, 0.3f);

    private GUIStyle? _damageStyle;
    private GUIStyle? _barTextStyle;
    private Texture2D? _white;

    internal static void ClearPopups() => _popups.Clear();

    /// <summary>
    /// Record a hit. Anchored to the enemy's position at the moment it was struck rather than
    /// following it — a number that chases a fleeing enemy is harder to read than one that stays
    /// where the hit happened.
    /// </summary>
    internal static void AddPopup(EnemyHealth health, int amount, bool killed)
    {
        if (!Assess.ShowDamageNumbers.Value || amount <= 0 || health == null) return;

        // Start the number at the head, the same anchor the bar uses, so it never spawns inside
        // the body and stays consistent with the bar the player is reading.
        Vector3 pos = HeadOf(health);
        if (pos == Vector3.zero) return;

        _popups.Add(new Popup
        {
            World = pos,
            Amount = amount,
            Killed = killed,
            Born = Time.unscaledTime
        });
    }

    private static Vector3 AnchorOf(EnemyHealth health)
    {
        var enemy = health.enemy;
        if (enemy == null) return Vector3.zero;
        if (enemy.CenterTransform != null) return enemy.CenterTransform.position;
        return health.transform.position;
    }

    /// <summary>
    /// The world point just above the enemy's head, so a bar or number drawn there clears the
    /// body instead of sitting inside it.
    ///
    /// The horizontal position (x / z) always comes from <c>CenterTransform</c>, which is
    /// reliable. Only the HEIGHT is taken from the enemy's mesh bounds, so the marker scales with
    /// the creature — a fixed offset would sink into a tall enemy and float over a short one.
    /// Renderers whose bounds sit far from the centre are ignored and the height is clamped to a
    /// sane range: a single stray or uninitialised renderer (bounds near the world origin) would
    /// otherwise drag the union box across the map and throw the marker into a screen corner,
    /// which is exactly what it did before this guard.
    /// </summary>
    private static Vector3 HeadOf(EnemyHealth health)
    {
        Vector3 centre = AnchorOf(health);
        if (centre == Vector3.zero) return centre;

        float height = 1.0f;   // fallback clearance above the centre (skinned-mesh enemies land here)

        var rends = health.renderers;
        if (rends != null)
        {
            bool has = false;
            Bounds b = default;
            foreach (var r in rends)
            {
                if (r == null || !r.enabled) continue;

                // Reject anything whose bounds are more than 5 m from the enemy horizontally —
                // that is not part of this creature, it is a stray/degenerate renderer.
                Vector3 rc = r.bounds.center;
                if (new Vector2(rc.x - centre.x, rc.z - centre.z).sqrMagnitude > 25f) continue;

                if (!has) { b = r.bounds; has = true; }
                else b.Encapsulate(r.bounds);
            }

            if (has)
                height = Mathf.Clamp(b.max.y - centre.y, 0.3f, 4f);
        }

        return new Vector3(centre.x, centre.y + height + 0.25f, centre.z);
    }

    private void Update()
    {
        if (_popups.Count == 0) return;

        float life = Assess.DamageNumberDuration.Value;
        float now = Time.unscaledTime;
        for (int i = _popups.Count - 1; i >= 0; i--)
            if (now - _popups[i].Born > life)
                _popups.RemoveAt(i);
    }

    private void OnGUI()
    {
        if (!SemiFunc.RunIsLevel()) return;

        var cam = CameraUtils.Instance != null ? CameraUtils.Instance.MainCamera : Camera.main;
        if (cam == null) return;

        EnsureStyles();
        DrawBars(cam);
        DrawPopups(cam);
    }

    /// <summary>
    /// Project a world point to on-screen pixels, IMGUI-style (origin top-left).
    ///
    /// R.E.P.O. renders the world into a RenderTexture whose size is not the window size, so
    /// <c>WorldToScreenPoint</c> returns coordinates in that texture's space. Drawing them as if
    /// they were window pixels puts everything down and to the left of where it belongs. The
    /// game's own <c>SemiFunc.OnScreen</c> corrects for this the same way: scale x and y by
    /// window / texture before use. <c>outBehind</c> is set when the point is behind the camera.
    /// </summary>
    private static Vector2 WorldToScreen(Camera cam, Vector3 world, out bool behind)
    {
        Vector3 p = cam.WorldToScreenPoint(world);
        behind = p.z <= 0f;

        var rt = RenderTextureMain.instance;
        if (rt != null && rt.textureWidth > 0f && rt.textureHeight > 0f)
        {
            p.x *= Screen.width / rt.textureWidth;
            p.y *= Screen.height / rt.textureHeight;
        }

        // WorldToScreenPoint has y=0 at the bottom; IMGUI has it at the top.
        return new Vector2(p.x, Screen.height - p.y);
    }

    // ══════════════════════ Health bars ══════════════════════

    private void DrawBars(Camera cam)
    {
        bool hover = Assess.ShowBarOnHover.Value;
        bool always = Assess.ShowBarAlways.Value;
        if (!hover && !always) return;

        var director = EnemyDirector.instance;
        if (director == null || director.enemiesSpawned == null) return;

        Vector3 eye = cam.transform.position;
        float maxDist = Assess.MaxDistance.Value;

        // When only hovering, we want the single enemy nearest the centre of the screen rather
        // than every one that happens to be roughly ahead — otherwise a crowd all light up.
        EnemyHealth? hovered = null;
        float hoveredScore = float.MaxValue;
        Vector2 screenCentre = new(Screen.width * 0.5f, Screen.height * 0.5f);

        foreach (var parent in director.enemiesSpawned)
        {
            var enemy = parent != null ? parent.Enemy : null;
            if (enemy == null || !enemy.HasHealth) continue;

            var health = enemy.Health;
            if (health == null) continue;

            int current = EnemyTracker.Current(health);
            if (current <= 0) continue;   // dead or dying — nothing to read

            Vector3 world = AnchorOf(health);
            if (world == Vector3.zero) continue;

            float dist = Vector3.Distance(eye, world);
            if (dist > maxDist) continue;

            Vector2 screen = WorldToScreen(cam, world, out bool behind);
            if (behind) continue;

            if (Assess.RequireLineOfSight.Value && !CanSee(eye, world)) continue;

            if (always)
            {
                DrawBar(cam, health, current);
                continue;
            }

            float score = Vector2.Distance(screen, screenCentre);
            if (score < hoveredScore && score < Screen.height * 0.18f)
            {
                hoveredScore = score;
                hovered = health;
            }
        }

        if (!always && hovered != null)
            DrawBar(cam, hovered, EnemyTracker.Current(hovered));
    }

    /// <summary>
    /// Cheap occlusion test. Not a perfect one — it ignores the enemy's own colliders and any
    /// trigger volumes — but it is enough to stop bars reading straight through walls.
    /// </summary>
    private static bool CanSee(Vector3 eye, Vector3 target)
    {
        Vector3 dir = target - eye;
        float dist = dir.magnitude;
        if (dist < 0.5f) return true;
        return !Physics.Raycast(eye, dir.normalized, dist - 0.5f,
            LayerMask.GetMask("Default"), QueryTriggerInteraction.Ignore);
    }

    private void DrawBar(Camera cam, EnemyHealth health, int current)
    {
        int max = EnemyTracker.Max(health);
        if (max <= 0) return;

        Vector3 head = HeadOf(health);
        if (head == Vector3.zero) return;
        Vector2 screen = WorldToScreen(cam, head, out bool behind);
        if (behind) return;

        float frac = Mathf.Clamp01(current / (float)max);

        const float w = 84f;
        const float h = 7f;
        float x = screen.x - w * 0.5f;
        // The projected point is the head; sit the bar just above it, with room for the number.
        float y = screen.y - h - (Assess.ShowHealthNumbers.Value ? 18f : 4f);

        // Backdrop, then fill. Green through amber to red — the colour is the reading you take
        // at a glance, before you have read the number.
        DrawRect(new Rect(x - 1f, y - 1f, w + 2f, h + 2f), new Color(0f, 0f, 0f, 0.65f));
        DrawRect(new Rect(x, y, w, h), new Color(0.15f, 0.15f, 0.15f, 0.85f));
        DrawRect(new Rect(x, y, w * frac, h), Color.Lerp(new Color(0.9f, 0.15f, 0.1f), new Color(0.35f, 0.85f, 0.3f), frac));

        if (Assess.ShowHealthNumbers.Value && _barTextStyle != null)
            GUI.Label(new Rect(x, y - 16f, w, 16f), $"{current} / {max}", _barTextStyle);
    }

    // ══════════════════════ Damage numbers ══════════════════════

    private void DrawPopups(Camera cam)
    {
        if (_popups.Count == 0 || _damageStyle == null) return;

        float life = Assess.DamageNumberDuration.Value;
        float now = Time.unscaledTime;

        foreach (var p in _popups)
        {
            float age = (now - p.Born) / Mathf.Max(life, 0.01f);
            if (age >= 1f) continue;

            Vector2 screen = WorldToScreen(cam, p.World + Vector3.up * (age * 0.9f), out bool behind);
            if (behind) continue;

            // Fade out over the back half only, so the number is solid while it is worth reading.
            float alpha = age < 0.5f ? 1f : 1f - (age - 0.5f) * 2f;
            var colour = p.Killed ? KillColor : HitColor;
            colour.a = alpha;

            var prev = GUI.color;
            GUI.color = colour;
            string text = p.Killed ? $"{p.Amount} ☠" : p.Amount.ToString();
            GUI.Label(new Rect(screen.x - 60f, screen.y - 12f, 120f, 24f), text, _damageStyle);
            GUI.color = prev;
        }
    }

    // ══════════════════════ Styles ══════════════════════

    private void EnsureStyles()
    {
        if (_white == null)
        {
            _white = new Texture2D(1, 1);
            _white.SetPixel(0, 0, Color.white);
            _white.Apply();
            _white.hideFlags = HideFlags.HideAndDontSave;
        }

        _damageStyle ??= new GUIStyle(GUI.skin.label)
        {
            alignment = TextAnchor.MiddleCenter,
            fontStyle = FontStyle.Bold
        };
        _damageStyle.fontSize = Assess.DamageNumberSize.Value;

        _barTextStyle ??= new GUIStyle(GUI.skin.label)
        {
            alignment = TextAnchor.MiddleCenter,
            fontStyle = FontStyle.Bold,
            fontSize = 11
        };
    }

    private void DrawRect(Rect r, Color c)
    {
        if (_white == null) return;
        var prev = GUI.color;
        GUI.color = c;
        GUI.DrawTexture(r, _white);
        GUI.color = prev;
    }
}

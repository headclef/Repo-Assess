using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace Assess;

[BepInPlugin(PluginGuid, PluginName, PluginVersion)]
public class Assess : BaseUnityPlugin
{
    private const string PluginGuid = "headclef.Assess";
    private const string PluginName = "Assess";
    private const string PluginVersion = "1.0.0";

    internal static Assess Instance { get; private set; } = null!;
    internal new static ManualLogSource Logger => Instance._logger;
    private ManualLogSource _logger => base.Logger;
    internal Harmony? Harmony { get; set; }

    // ── Damage numbers ──
    internal static ConfigEntry<bool> ShowDamageNumbers = null!;
    internal static ConfigEntry<float> DamageNumberDuration = null!;
    internal static ConfigEntry<int> DamageNumberSize = null!;

    // ── Health bar ──
    internal static ConfigEntry<bool> ShowBarOnHover = null!;
    internal static ConfigEntry<bool> ShowBarAlways = null!;
    internal static ConfigEntry<bool> ShowHealthNumbers = null!;

    // ── General ──
    internal static ConfigEntry<float> MaxDistance = null!;
    internal static ConfigEntry<bool> RequireLineOfSight = null!;

    private void Awake()
    {
        Instance = this;
        this.gameObject.transform.parent = null;
        this.gameObject.hideFlags = HideFlags.HideAndDontSave;

        BindConfiguration();

        Harmony ??= new Harmony(Info.Metadata.GUID);
        Harmony.PatchAll();

        this.gameObject.AddComponent<AssessHud>();

        Logger.LogInfo($"{Info.Metadata.GUID} v{Info.Metadata.Version} has loaded!");
    }

    private void OnDestroy()
    {
        Harmony?.UnpatchSelf();
    }

    private void BindConfiguration()
    {
        const string damage = "Damage Numbers";

        ShowDamageNumbers = Config.Bind(damage, "Enable", true,
            "Show a floating number every time an enemy takes damage — from your weapons, a tumble, "
            + "a fall, a death pit, anything. This is the point of the mod: it makes the damage you "
            + "deal legible, so upgrades like Improve's Tumble Launch or Increase Tumble Damage's "
            + "multiplier stop being an act of faith.");

        DamageNumberDuration = Config.Bind(damage, "Duration", 1.2f,
            new ConfigDescription("How long a damage number stays on screen, in seconds.",
                new AcceptableValueRange<float>(0.3f, 5f)));

        DamageNumberSize = Config.Bind(damage, "Font Size", 22,
            new ConfigDescription("Font size of the damage numbers.",
                new AcceptableValueRange<int>(8, 72)));

        const string bar = "Health Bar";

        ShowBarOnHover = Config.Bind(bar, "Show On Hover", true,
            "Show an enemy's health bar while you are looking at it. Deliberate and quiet — you "
            + "get the reading when you ask for it.");

        ShowBarAlways = Config.Bind(bar, "Show Above Every Enemy", false,
            "Show a health bar above EVERY enemy in range, all the time, with no need to look at "
            + "them. Off by default on purpose: R.E.P.O. leans on not knowing exactly what is "
            + "around you, and permanent bars over everything spend that tension. Turn it on if "
            + "you would rather have the information.");

        ShowHealthNumbers = Config.Bind(bar, "Show Numbers On Bar", true,
            "Print the actual numbers (current / max) on the health bar, not just its length.");

        const string general = "General";

        MaxDistance = Config.Bind(general, "Max Distance", 30f,
            new ConfigDescription("Only show health bars for enemies within this many metres. "
                + "Damage numbers ignore this — if you hurt something, you are looking at it.",
                new AcceptableValueRange<float>(5f, 100f)));

        RequireLineOfSight = Config.Bind(general, "Require Line Of Sight", true,
            "Only show health bars for enemies you can actually see. With this off you read them "
            + "through walls, which is a real advantage — it is your call, but it is not the "
            + "experience the game was built around.");
    }
}

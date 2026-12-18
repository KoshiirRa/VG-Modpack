using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;

namespace FleetSkills;

[BepInPlugin(MyPluginInfo.PLUGIN_GUID, MyPluginInfo.PLUGIN_NAME, MyPluginInfo.PLUGIN_VERSION)]
public class Plugin : BaseUnityPlugin
{
    internal static ManualLogSource Log { get; private set; } = null!;
    internal static ConfigEntry<bool> EnableMiningTree { get; private set; } = null!;
    internal static ConfigEntry<bool> IncludeMiningMastery { get; private set; } = null!;
    internal static ConfigEntry<bool> IncludeMiningBehaviors { get; private set; } = null!;
    internal static ConfigEntry<bool> DebugLogging { get; private set; } = null!;

    private Harmony? _harmony;

    private void Awake()
    {
        Log = Logger;

        EnableMiningTree = Config.Bind(
            "Mining",
            "EnableMiningTree",
            true,
            "Apply commander Mining skill tree stat boosts to non-flagship player fleet ships.");

        IncludeMiningMastery = Config.Bind(
            "Mining",
            "IncludeMiningMastery",
            true,
            "Also apply Mining tree passive mastery stat bonuses to non-flagship player fleet ships.");

        IncludeMiningBehaviors = Config.Bind(
            "Mining",
            "IncludeMiningBehaviors",
            true,
            "Also apply Mining behavioral skills (Core Bleed, Yield Stacks / Resonance Yield, Combat Share) to non-flagship player fleet ships.");

        DebugLogging = Config.Bind(
            "General",
            "DebugLogging",
            false,
            "Log detailed diagnostic messages when fleet mining skills are applied or refreshed.");

        _harmony = new Harmony(MyPluginInfo.PLUGIN_GUID);
        _harmony.PatchAll();

        Log.LogInfo($"Plugin {MyPluginInfo.PLUGIN_GUID} v{MyPluginInfo.PLUGIN_VERSION} loaded (Mining tree enabled={EnableMiningTree.Value}).");
    }

    private void OnDestroy()
    {
        _harmony?.UnpatchSelf();
    }
}

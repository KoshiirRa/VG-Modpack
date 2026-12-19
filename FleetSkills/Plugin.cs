using BepInEx;
using BepInEx.Logging;
using FleetSkills.Patches;
using HarmonyLib;

namespace FleetSkills;

[BepInPlugin(MyPluginInfo.PLUGIN_GUID, MyPluginInfo.PLUGIN_NAME, MyPluginInfo.PLUGIN_VERSION)]
public sealed class Plugin : BaseUnityPlugin
{
    internal static ManualLogSource Log { get; private set; }
    internal static FleetSkillsConfig Settings { get; private set; }

    private Harmony _harmony;

    private void Awake()
    {
        Log = Logger;
        Settings = new FleetSkillsConfig(Config);

        _harmony = new Harmony(MyPluginInfo.PLUGIN_GUID);

        // Save patches are always applied so disabling Empire Doctrine in config keeps saved ranks
        // (agreed spec, decision 3). Effect and UI patches check EnableEmpireDoctrine at runtime.
        DoctrinePatchInstaller.Apply(_harmony);

        Log.LogInfo($"Plugin {MyPluginInfo.PLUGIN_GUID} v{MyPluginInfo.PLUGIN_VERSION} loaded (Empire Doctrine enabled={Settings.EnableEmpireDoctrine.Value}, scale={Settings.Scale:0.##}).");
    }

    private void OnDestroy()
    {
        try
        {
            _harmony?.UnpatchSelf();
        }
        catch
        {
            // Unpatching during shutdown is best-effort.
        }
    }

    internal static void Debug(string message)
    {
        if (Settings?.DebugLogging.Value == true)
            Log?.LogInfo("[Doctrine] " + message);
    }
}

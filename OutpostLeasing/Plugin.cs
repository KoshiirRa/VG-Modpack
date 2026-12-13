using BepInEx;
using BepInEx.Logging;
using HarmonyLib;
using OutpostLeasing.Patches;
using Source.Galaxy.POI;

namespace OutpostLeasing
{
    [BepInPlugin(MyPluginInfo.PLUGIN_GUID, MyPluginInfo.PLUGIN_NAME, MyPluginInfo.PLUGIN_VERSION)]
    public sealed class Plugin : BaseUnityPlugin
    {
        public static ManualLogSource Log { get; private set; }
        public static OutpostLeasingConfig Settings { get; private set; }

        private Harmony _harmony;

        private void Awake()
        {
            Log = Logger;
            Settings = new OutpostLeasingConfig(Config);

            if (!Settings.Enabled.Value)
            {
                Log.LogInfo("OutpostLeasing is disabled in config.");
                return;
            }

            // Disallow Defense stations in allied leased systems by default (host faction defends its own space)
            OutpostLeasingApi.RegisterDisallowedType(
                PlayerStationType.Defense,
                "Defense stations cannot be built in allied leased systems (the host faction defends this system).");

            _harmony = new Harmony(MyPluginInfo.PLUGIN_GUID);
            LeasingPatches.Apply(_harmony);

            Log.LogInfo($"Plugin {MyPluginInfo.PLUGIN_GUID} v{MyPluginInfo.PLUGIN_VERSION} is loaded!");
        }

        private void OnDestroy()
        {
            try
            {
                _harmony?.UnpatchSelf();
            }
            catch { }
        }
    }
}

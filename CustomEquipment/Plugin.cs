using BepInEx;
using BepInEx.Logging;
using CustomEquipment.Core;
using CustomEquipment.Weapons;
using HarmonyLib;

namespace CustomEquipment
{
    [BepInPlugin(MyPluginInfo.PLUGIN_GUID, MyPluginInfo.PLUGIN_NAME, MyPluginInfo.PLUGIN_VERSION)]
    public sealed class Plugin : BaseUnityPlugin
    {
        public static ManualLogSource Log { get; private set; }
        public static CustomEquipmentConfig ModConfig { get; private set; }

        private Harmony _harmony;

        private void Awake()
        {
            Log = Logger;
            ModConfig = new CustomEquipmentConfig(Config);

            if (ModConfig.EnableLargeMicrocellSwarm.Value)
            {
                CustomEquipmentRegistry.Register(new LargeMicrocellSwarmDefinition(ModConfig));
            }

            _harmony = new Harmony(MyPluginInfo.PLUGIN_GUID);
            _harmony.PatchAll();

            Log.LogInfo($"Plugin {MyPluginInfo.PLUGIN_NAME} v{MyPluginInfo.PLUGIN_VERSION} loaded ({CustomEquipmentRegistry.All.Count} custom equipment type(s) registered).");
        }

        private void OnDestroy()
        {
            _harmony?.UnpatchSelf();
        }
    }
}

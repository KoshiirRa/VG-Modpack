using System;
using System.IO;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using Behaviour.UI.NotificationAlert;
using Behaviour.Util;
using FleetSkills.Patches;
using HarmonyLib;
using Source.Player;

namespace FleetSkills;

[BepInPlugin(MyPluginInfo.PLUGIN_GUID, MyPluginInfo.PLUGIN_NAME, MyPluginInfo.PLUGIN_VERSION)]
public sealed class Plugin : BaseUnityPlugin
{
    internal static ManualLogSource Log { get; private set; }
    internal static FleetSkillsConfig Settings { get; private set; }

    /// <summary>True once both save hooks installed; Empire Doctrine stays off without them.</summary>
    internal static bool PersistenceReady { get; private set; }

    private Harmony _harmony;
    private string _startupError;

    private void Awake()
    {
        Log = Logger;
        string configPath = Path.Combine(Paths.ConfigPath, "EmpireDoctrine.cfg");
        if (!File.Exists(configPath) && File.Exists(Config.ConfigFilePath))
            File.Copy(Config.ConfigFilePath, configPath);

        Settings = new FleetSkillsConfig(new ConfigFile(configPath, true, Info.Metadata));

        _harmony = new Harmony(MyPluginInfo.PLUGIN_GUID);

        // Save patches are always applied so disabling Empire Doctrine in config keeps saved ranks
        // (agreed spec, decision 3). Effect and UI patches check EnableEmpireDoctrine at runtime.
        var install = DoctrinePatchInstaller.Apply(_harmony);
        PersistenceReady = install.PersistenceReady;
        _startupError = install.StartupError;

        Log.LogInfo($"Plugin {MyPluginInfo.PLUGIN_GUID} v{MyPluginInfo.PLUGIN_VERSION} loaded (Empire Doctrine enabled={Settings.EnableEmpireDoctrine.Value && PersistenceReady}, scale={Settings.Scale:0.##}).");
    }

    private void Update()
    {
        if (_startupError == null || GamePlayer.current == null) return;
        try
        {
            var notifications = Singleton<NotificationManager>.Instance;
            if (notifications == null) return;
            notifications.CreateNotification(_startupError).WithColor(UnityEngine.Color.red).Show();
        }
        catch (Exception ex)
        {
            Log.LogError($"Could not show the Empire Doctrine startup error in game. {ex.Message}");
        }
        _startupError = null;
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

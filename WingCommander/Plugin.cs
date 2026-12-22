using System;
using BepInEx;
using BepInEx.Logging;
using Behaviour.Crew;
using Behaviour.UI.NotificationAlert;
using Behaviour.Util;
using HarmonyLib;
using Source.Player;
using WingCommander.Core;
using WingCommander.Patches;
using WingCommander.Runtime;

namespace WingCommander;

[BepInPlugin(MyPluginInfo.PLUGIN_GUID, MyPluginInfo.PLUGIN_NAME, MyPluginInfo.PLUGIN_VERSION)]
public sealed class Plugin : BaseUnityPlugin
{
    private const float TickSeconds = 0.5f;

    internal static ManualLogSource Log { get; private set; }
    internal static WingCommanderConfig Settings { get; private set; }

    /// <summary>
    /// <c>EnableWingCommander</c> as read at startup (changing it needs a restart), and only while the save hooks
    /// installed: without them the tree would be written into vanilla data or lost on save.
    /// </summary>
    internal static bool Active { get; private set; }

    private Harmony _harmony;
    private string _startupError;
    private float _nextTick;

    private void Awake()
    {
        Log = Logger;
        Settings = new WingCommanderConfig(Config);
        Active = Settings.EnableWingCommander.Value;

        _harmony = new Harmony(MyPluginInfo.PLUGIN_GUID);
        var install = WingCommanderPatchInstaller.Apply(_harmony, Active);
        _startupError = install.StartupError;
        Active = Active && install.PersistenceReady;

        if (Active)
        {
            RefreshStrings();
            Settings.GlobalScaleMultiplier.SettingChanged += (_, __) => RefreshStrings();
            Settings.CommandersOversightSharePct.SettingChanged += (_, __) => RefreshStrings();
            TryRegisterTree();
        }

        Log.LogInfo($"Plugin {MyPluginInfo.PLUGIN_GUID} v{MyPluginInfo.PLUGIN_VERSION} loaded (Wing Commander enabled={Active}, scale={Settings.Scale:0.##}, oversight share={Settings.OversightShare:0.##}).");
    }

    private void Update()
    {
        if (_startupError != null && GamePlayer.current != null) ShowStartupError();
        if (!Active || UnityEngine.Time.unscaledTime < _nextTick) return;
        _nextTick = UnityEngine.Time.unscaledTime + TickSeconds;
        try
        {
            GamePlayer player = GamePlayer.current;
            if (player?.commander == null || !WingCommanderState.Active) return;
            WingCommanderState.EnsureTree(player.commander, locked: !PersonalFleet.IsUnlocked(player));
            WingCommanderState.TryUnlock(player);
            WingCommanderEffects.Refresh(player);
        }
        catch (Exception ex)
        {
            Debug("Tick: " + ex.Message);
        }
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

    private void ShowStartupError()
    {
        try
        {
            var notifications = Singleton<NotificationManager>.Instance;
            if (notifications == null) return;
            notifications.CreateNotification(_startupError).WithColor(UnityEngine.Color.red).Show();
            _startupError = null;
        }
        catch (Exception ex)
        {
            _startupError = null;
            Log.LogError($"Could not show the Wing Commander startup error in game. {ex.Message}");
        }
    }

    private static void TryRegisterTree()
    {
        // Vanilla loads its trees in the bootstrapper; if that already happened, register now. Otherwise the
        // Skilltree.LoadAll postfix registers the tree.
        try
        {
            if (Skilltree.Get("Leadership") != null) WingCommanderTree.EnsureRegistered();
        }
        catch (Exception ex)
        {
            Log.LogError($"Could not register the Wing Commander tree; it stays inactive. {ex}");
        }
    }

    private static void RefreshStrings()
    {
        WingCommanderTreePatches.SetStrings(WingCommanderStrings.Build(Settings.Scale, Settings.OversightShare));
        WingCommanderTree.RefreshTooltipValues();
    }

    internal static void Debug(string message)
    {
        if (Settings?.DebugLogging.Value == true)
            Log?.LogInfo("[WingCommander] " + message);
    }
}

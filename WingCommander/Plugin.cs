using System;
using BepInEx;
using BepInEx.Logging;
using Behaviour.Crew;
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

    /// <summary><c>EnableWingCommander</c> as read at startup (changing it needs a restart).</summary>
    internal static bool Active { get; private set; }

    private Harmony _harmony;
    private float _nextTick;

    private void Awake()
    {
        Log = Logger;
        Settings = new WingCommanderConfig(Config);
        Active = Settings.EnableWingCommander.Value;

        _harmony = new Harmony(MyPluginInfo.PLUGIN_GUID);
        WingCommanderPatchInstaller.Apply(_harmony, Active);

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

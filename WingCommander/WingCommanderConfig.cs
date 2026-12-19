using BepInEx.Configuration;
using WingCommander.Core;

namespace WingCommander;

public sealed class WingCommanderConfig
{
    public ConfigEntry<bool> EnableWingCommander { get; }
    public ConfigEntry<float> GlobalScaleMultiplier { get; }
    public ConfigEntry<float> CommandersOversightSharePct { get; }
    public ConfigEntry<bool> DebugLogging { get; }

    public WingCommanderConfig(ConfigFile config)
    {
        EnableWingCommander = config.Bind("WingCommander", "EnableWingCommander", true,
            "Add the Wing Commander tree to the Captain skill trees and apply its effects. When false, the tree and every effect are off, its points count as unspent, and the saved ranks stay untouched in the save. Takes effect after a game restart.");

        GlobalScaleMultiplier = config.Bind("General", "GlobalScaleMultiplier", 1.0f,
            new ConfigDescription(
                "Multiplies every numeric Wing Commander effect, including the mastery passive and the Commander's Oversight share. Ship cap bonuses round to whole numbers (at least 1 per invested node).",
                new AcceptableValueRange<float>(WingCommanderMath.MinScale, WingCommanderMath.MaxScale)));

        CommandersOversightSharePct = config.Bind("WingCommander", "CommandersOversightSharePct", WingCommanderMath.DefaultOversightShare,
            new ConfigDescription(
                "Fraction of each activated Commander Mining and Salvaging node (and of their mastery passives) that Keystone: Commander's Oversight shares with wingmen and carrier fighters lacking a matching Ship Captain. Rounded up, at least 1 rank, never more than your own rank.",
                new AcceptableValueRange<float>(0.05f, 1f)));

        DebugLogging = config.Bind("General", "DebugLogging", false,
            "Log save/load, point clamping, mastery XP and effect rebuilds.");
    }

    public float Scale => WingCommanderMath.ClampScale(GlobalScaleMultiplier.Value);
    public float OversightShare => WingCommanderMath.ClampShare(CommandersOversightSharePct.Value);
}

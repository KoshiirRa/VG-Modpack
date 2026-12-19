using System;
using System.Collections.Generic;
using System.Globalization;

namespace WingCommander.Core;

/// <summary>
/// English strings for the tree, served through a <c>Translation.Get</c> postfix so no game asset changes.
/// Descriptions keep vanilla's single <c>{0}</c> placeholder (filled with the node's current value); any
/// second number is written out with the current scale because vanilla formats with one argument only.
/// </summary>
public static class WingCommanderStrings
{
    public const string TreeNameKey = "SkillTree" + WingCommanderCatalog.TreeId;
    public const string MasteryKey = "SkillTree" + WingCommanderCatalog.TreeId + "Mastery";
    public const string MasteryBudgetKey = "WingCommanderMasteryBudget";
    public const string MasteryDefenseKey = "WingCommanderMasteryDefense";
    public const string LockedKey = "WingCommanderLockedDescription";

    public static string FormatPct(float fraction)
    {
        return (fraction * 100f).ToString("0.##", CultureInfo.InvariantCulture) + "%";
    }

    /// <summary>Builds every key this plugin serves (without the leading <c>@</c>).</summary>
    public static Dictionary<string, string> Build(float scale, float oversightShare)
    {
        float s = WingCommanderMath.ClampScale(scale);
        var strings = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [TreeNameKey] = "Wing Commander",
            [MasteryKey] = "Wing Commander Mastery",
            [MasteryBudgetKey] = "Personal Fleet point budget",
            [MasteryDefenseKey] = "Wingman and fighter hull and shield",
            [LockedKey] = "Unlocks at Level 10, together with your Personal Fleet.",
        };

        foreach (var node in WingCommanderCatalog.Nodes)
        {
            strings[node.Identifier + "Name"] = node.Name;
            strings[node.Identifier + "Description"] = Describe(node.Id, s, oversightShare);
        }
        return strings;
    }

    public static string Describe(string nodeId, float scale, float oversightShare)
    {
        float s = WingCommanderMath.ClampScale(scale);
        switch (nodeId)
        {
            case WingCommanderCatalog.WingmanCommandBudget:
                return "Raises your Personal Fleet point budget by {0}.";
            case WingCommanderCatalog.ExpandedEscortWing:
                return "Raises your Personal Fleet ship cap by {0} (rounded to whole ships, at least 1).";
            case WingCommanderCatalog.FormationDrives:
                return "Wingmen and carrier fighters gain {0} engine thrust and warp speed. Your fleet warps at the average speed of its ships, so faster wingmen speed up the whole fleet.";
            case WingCommanderCatalog.FleetShieldHarmonics:
                return "Wingmen and carrier fighters gain {0} shield and armor capacity.";
            case WingCommanderCatalog.CoordinatedFire:
            {
                float perRank = WingCommanderMath.Pct(1, WingCommanderMath.CoordinatedFireTargetPerRank, s);
                float max = WingCommanderMath.Pct(5, WingCommanderMath.CoordinatedFireTargetPerRank, s);
                return $"Wingmen and carrier fighters gain {{0}} combat power, and deal a further #{FormatPct(perRank)}# per rank (#{FormatPct(max)}# at max rank) damage to your flagship's current target.";
            }
            case WingCommanderCatalog.FieldLogistics:
                return "Wingmen and carrier fighters gain {0} hull and shield regeneration and cargo capacity.";
            case WingCommanderCatalog.FlagshipPresence:
                return "Your flagship gains {0} combat power and hull, armor and shield capacity while at least one wingman or carrier fighter is deployed and alive.";
            case WingCommanderCatalog.OfficerMentorship:
                return "Ship Captains flying in your Personal Fleet earn {0} more experience.";
            case WingCommanderCatalog.BoardingSupport:
            {
                float perRank = WingCommanderMath.Pct(1, WingCommanderMath.BoardingStrengthPerRank, s);
                float max = WingCommanderMath.Pct(5, WingCommanderMath.BoardingStrengthPerRank, s);
                return $"During your boardings, the chance that a nearby Personal Fleet wingman stands by with marine reinforcements rises by {{0}} (added to the base #{FormatPct(WingCommanderMath.VanillaReinforcementChance)}#, or #{FormatPct(WingCommanderMath.VanillaReinforcementChanceWithEnemyReinforcements)}# when enemy reinforcements are coming; at most #{FormatPct(WingCommanderMath.MaxReinforcementChance)}#), and the wingman sends #{FormatPct(perRank)}# more marines per rank (#{FormatPct(max)}# at max rank, at least 1 more, limited to the marines it carries).";
            }
            case WingCommanderCatalog.TaskForceDoctrine:
                return "Wingmen and carrier fighters in space with your flagship gain {0} attack speed, mining power and salvage power.";
            case WingCommanderCatalog.CommandersOversight:
                return "Wingmen and carrier fighters without a matching Ship Captain inherit {0} (rounded up, at least 1 rank) of each activated Commander Mining and Salvaging node, including stat boosts, special effects and the mastery passive. A Mining captain blocks only the Mining share, and a Salvaging captain only the Salvaging share.";
            default:
                return "";
        }
    }

    /// <summary>The per-rank tooltip value for a node (<c>SkilltreeNode.customIncrease</c>).</summary>
    public static float TooltipPerRank(WingCommanderNodeDef node, float scale, float oversightShare)
    {
        float s = WingCommanderMath.ClampScale(scale);
        if (node.Id == WingCommanderCatalog.CommandersOversight)
            return WingCommanderMath.ClampShare(WingCommanderMath.ClampShare(oversightShare) * s);
        return node.PerRank * s;
    }
}

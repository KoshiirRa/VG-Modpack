using System;
using Behaviour.UI;
using Behaviour.UI.Side_Menu.SideTabs;
using HarmonyLib;
using Source.Player;
using Source.UI.Tooltip;
using Source.Util;
using UnityEngine;
using UnityEngine.UI;
using WingCommander.Core;
using WingCommander.Runtime;
using SkilltreeType = Behaviour.Crew.Skilltree;

namespace WingCommander.Patches;

/// <summary>Captain window integration: badge icon and tooltip, unlock check, 10-badge fit and mastery tooltip.</summary>
[HarmonyPatch]
internal static class WingCommanderUiPatches
{
    private const string BadgeIconTree = "Leadership";

    private static readonly AccessTools.FieldRef<SkillTreeBadge, Image> BadgeIcon =
        AccessTools.FieldRefAccess<SkillTreeBadge, Image>("icon");

    private static readonly AccessTools.FieldRef<CaptainSkillTree, Transform> BadgesContainer =
        AccessTools.FieldRefAccess<CaptainSkillTree, Transform>("badgesContainer");

    private static Sprite _badgeSprite;

    [HarmonyPatch(typeof(SkillTreeBadge), nameof(SkillTreeBadge.SetSkillTree))]
    [HarmonyPostfix]
    private static void SkillTreeBadge_SetSkillTree_Postfix(SkillTreeBadge __instance, SkilltreeType tree)
    {
        if (!WingCommanderTree.IsOurs(tree)) return;
        try
        {
            if (_badgeSprite == null) _badgeSprite = Resources.Load<Sprite>("Sprites/Crew/SkillTrees/" + BadgeIconTree);
            Image icon = BadgeIcon(__instance);
            if (icon != null && icon.sprite == null && _badgeSprite != null) icon.sprite = _badgeSprite;
        }
        catch (Exception ex)
        {
            Plugin.Debug("Badge icon: " + ex.Message);
        }
    }

    [HarmonyPatch(typeof(SkillTreeBadge), nameof(SkillTreeBadge.BuildTooltipCard))]
    [HarmonyPostfix]
    private static void SkillTreeBadge_BuildTooltipCard_Postfix(SkillTreeBadge __instance, TooltipCard __result)
    {
        if (__result == null || !WingCommanderTree.IsOurs(__instance.skillTree) || !__instance.skillTree.IsLocked()) return;
        __result.description = Translation.Translate("@" + WingCommanderStrings.LockedKey);
    }

    [HarmonyPatch(typeof(CaptainSkillTree), nameof(CaptainSkillTree.SetCommander))]
    [HarmonyPrefix]
    private static void CaptainSkillTree_SetCommander_Prefix()
    {
        try
        {
            WingCommanderState.EnsureTree(GamePlayer.current?.commander, locked: !PersonalFleet.IsUnlocked(GamePlayer.current));
            WingCommanderState.TryUnlock(GamePlayer.current);
        }
        catch (Exception ex)
        {
            Plugin.Debug("Unlock check: " + ex.Message);
        }
    }

    [HarmonyPatch(typeof(CaptainSkillTree), "SetSkillTrees")]
    [HarmonyPostfix]
    private static void CaptainSkillTree_SetSkillTrees_Postfix(CaptainSkillTree __instance)
    {
        if (!WingCommanderState.Active) return;
        try
        {
            BadgeLayoutFitter.Fit(BadgesContainer(__instance));
        }
        catch (Exception ex)
        {
            Plugin.Log.LogWarning($"Could not fit the skill tree badges. {ex.Message}");
        }
    }

    [HarmonyPatch(typeof(MasteryBadge), "BuildBonusSection")]
    [HarmonyPostfix]
    private static void MasteryBadge_BuildBonusSection_Postfix(MasteryBadge __instance, int masteryLevel, TooltipSection __result)
    {
        if (__result == null || !WingCommanderTree.IsOurs(__instance.skillTree) || masteryLevel <= 0) return;
        float bonus = WingCommanderMath.MasteryBonus(masteryLevel, Plugin.Settings.Scale);
        string value = "+" + WingCommanderStrings.FormatPct(bonus);
        __result.rows.Add(new TooltipRow(Translation.Translate("@" + WingCommanderStrings.MasteryBudgetKey), value, ColorHelper.greenish));
        __result.rows.Add(new TooltipRow(Translation.Translate("@" + WingCommanderStrings.MasteryDefenseKey), value, ColorHelper.greenish));
    }
}

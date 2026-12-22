using System;
using Behaviour.UI;
using Behaviour.UI.NotificationAlert;
using Behaviour.Util;
using CustomOutposts.Academy;
using HarmonyLib;
using Source.Galaxy.POI;
using Source.Personnel;
using Source.Player;
using Source.Util;
using TMPro;

namespace CustomOutposts.Patches;

/// <summary>
/// Harmony patches powering Officer Academy cap expansion, Captain promotion discounts,
/// roster UI counters, save-session isolation, and per-station simulation ticks.
/// </summary>
[HarmonyPatch]
internal static class OfficerAcademyPatches
{
    private static readonly AccessTools.FieldRef<OfficerPanelBase, TMP_Text> RosterCountLabel =
        AccessTools.FieldRefAccess<OfficerPanelBase, TMP_Text>("rosterCountLabel");

    // 1. Dynamic Officer Roster cap (replaces hardcoded 200)
    [HarmonyPatch(typeof(GamePlayer), nameof(GamePlayer.IsOfficerRosterFull), MethodType.Getter)]
    [HarmonyPostfix]
    private static void GamePlayer_IsOfficerRosterFull_Postfix(GamePlayer __instance, ref bool __result)
    {
        if (__instance == null) return;
        int maxOfficers = OfficerAcademyService.GetEffectiveMaxOfficers(__instance);
        __result = __instance.officers.Count >= maxOfficers;
    }

    [HarmonyPatch(typeof(OfficerRosterLimit), nameof(OfficerRosterLimit.CheckRoomOrNotify))]
    [HarmonyPrefix]
    private static bool OfficerRosterLimit_CheckRoomOrNotify_Prefix(ref bool __result)
    {
        var current = GamePlayer.current;
        if (current == null) return true;

        if (!current.IsOfficerRosterFull)
        {
            __result = true;
            return false;
        }

        int maxOfficers = OfficerAcademyService.GetEffectiveMaxOfficers(current);
        Singleton<NotificationManager>.Instance
            .CreateNotification(Translation.Translate("@OfficerRosterFull", GameMath.FormatNumber(maxOfficers)))
            .WithColor(ColorHelper.red90)
            .Show();
        __result = false;
        return false;
    }

    [HarmonyPatch(typeof(OfficerPanelBase), "UpdateRosterCount")]
    [HarmonyPostfix]
    private static void OfficerPanelBase_UpdateRosterCount_Postfix(OfficerPanelBase __instance)
    {
        if (__instance == null) return;
        var label = RosterCountLabel(__instance);
        var current = GamePlayer.current;
        if (label == null || current == null) return;

        int bonus = OfficerAcademyService.GetTotalOfficerCapBonus();
        if (bonus <= 0) return;

        int maxOfficers = OfficerAcademyService.GetEffectiveMaxOfficers(current);
        // Only override default officer count label (subclasses that override SetRosterCount return custom text)
        string vanillaText = Translation.Translate("@OfficerRosterCount", GameMath.FormatNumber(current.officers.Count), GameMath.FormatNumber(200f));
        if (string.Equals(label.text, vanillaText, StringComparison.Ordinal))
        {
            label.text = Translation.Translate("@OfficerRosterCount", GameMath.FormatNumber(current.officers.Count), GameMath.FormatNumber(maxOfficers));
            label.color = current.IsOfficerRosterFull ? ColorHelper.red90 : ColorHelper.boringGrey;
        }
    }

    // 2. Dynamic Ship Captain cap (adds active Academy bonuses when Ship Captains are unlocked)
    [HarmonyPatch(typeof(ShipCaptains), nameof(ShipCaptains.MaxCaptains))]
    [HarmonyPostfix]
    private static void ShipCaptains_MaxCaptains_Postfix(GamePlayer player, ref int __result)
    {
        if (player == null || __result <= 0) return;
        __result += OfficerAcademyService.GetTotalCaptainCapBonus();
    }

    // 3. Empire-wide Ship Captain promotion cost discount (highest active Academy tier)
    [HarmonyPatch(typeof(ShipCaptains), nameof(ShipCaptains.PromoteCost))]
    [HarmonyPostfix]
    private static void ShipCaptains_PromoteCost_Postfix(ref long __result)
    {
        if (__result <= 1L) return;
        float discount = OfficerAcademyService.GetBestCaptainPromoteDiscount();
        if (discount <= 0f) return;

        __result = Math.Max(1L, (long)Math.Round((double)__result * (1.0 - (double)discount)));
    }

    // 4. Session isolation on New Game / Test Arena / Save Load (before LoadGalaxyStaged)
    [HarmonyPatch(typeof(GamePlayer), nameof(GamePlayer.CreateNewGamePlayer))]
    [HarmonyPrefix]
    private static void GamePlayer_CreateNewGamePlayer_Prefix()
    {
        OfficerAcademyService.ClearAllStates();
    }

    [HarmonyPatch(typeof(GamePlayer), nameof(GamePlayer.CreateTestArenaPlayer))]
    [HarmonyPrefix]
    private static void GamePlayer_CreateTestArenaPlayer_Prefix()
    {
        OfficerAcademyService.ClearAllStates();
    }

    [HarmonyPatch(typeof(GamePlayer), "LoadCrewSection")]
    [HarmonyPrefix]
    private static void GamePlayer_LoadCrewSection_Prefix(GamePlayer player)
    {
        // LoadCrewSection is static: the incoming save's player is the 'player' argument (no __instance).
        OfficerAcademyService.EnsurePlayerSession(player);
    }

    // 5. Bypass autopilot XP penalty during Academy passive bench training grants
    [HarmonyPatch(typeof(AbstractPersonnelData), "ApplyAutopilotExperiencePenalty")]
    [HarmonyPrefix]
    private static bool AbstractPersonnelData_ApplyAutopilotExperiencePenalty_Prefix(float exp, ref float __result)
    {
        if (AcademyTrainingService.BypassAutopilotXpPenalty)
        {
            __result = exp;
            return false;
        }
        return true;
    }

    // 6. Immediately prune trainees/retraining jobs whenever crew/officer assignments change
    [HarmonyPatch(typeof(CrewData), nameof(CrewData.NotifyOfficerChanged))]
    [HarmonyPostfix]
    private static void CrewData_NotifyOfficerChanged_Postfix()
    {
        OfficerAcademyService.PruneAllAcademies();
    }

    // 7. Simulation tick hook for Officer Academies
    [HarmonyPatch(typeof(PlayerStation), "UpdateJobs")]
    [HarmonyPostfix]
    private static void PlayerStation_UpdateJobs_Postfix(PlayerStation __instance, float delta)
    {
        if (__instance == null || delta <= 0f || !OfficerAcademyService.IsAcademy(__instance))
            return;
        // OutpostLeasing skips vanilla UpdateJobs for a suspended lease, but postfixes still run.
        if (Core.LeasingExclusion.IsLeaseSuspended(__instance))
            return;

        OfficerAcademyService.EnsurePlayerSession(GamePlayer.current);
        AcademyTrainingService.Tick(__instance, delta);
        AcademyHeadhuntService.Tick(__instance, delta);
        AcademyRetrainingService.Tick(__instance, delta);
    }
}

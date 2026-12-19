using System;
using FleetSkills.Doctrine;
using HarmonyLib;
using Source.Galaxy;
using Source.Personnel;
using Source.Player;
using Source.Util;

namespace FleetSkills.Patches;

/// <summary>
/// Admiralty branch: Officer Academy, upkeep, and Imperial Spoils. Order-hop range lives in
/// <see cref="DoctrineHopsPatches"/>; battle strength in <see cref="DoctrineBattleStrengthPatches"/>.
/// </summary>
[HarmonyPatch]
internal static class DoctrineAdmiraltyPatches
{
    // Officer Academy: captain slots add on top of vanilla (and on top of CustomOutposts' Officer Academy
    // outposts, which postfix the same method), and the promotion discount multiplies with any other
    // discount because each postfix scales the price it receives (decision 2).
    [HarmonyPatch(typeof(ShipCaptains), nameof(ShipCaptains.MaxCaptains))]
    [HarmonyPostfix]
    private static void ShipCaptains_MaxCaptains_Postfix(GamePlayer player, ref int __result)
    {
        if (!DoctrineRuntime.Enabled || player == null || __result <= 0) return;
        __result += DoctrineRuntime.Live.ExtraShipCaptains;
    }

    [HarmonyPatch(typeof(ShipCaptains), nameof(ShipCaptains.PromoteCost))]
    [HarmonyPostfix]
    private static void ShipCaptains_PromoteCost_Postfix(ref long __result)
    {
        if (!DoctrineRuntime.Enabled || __result <= 1L) return;
        float factor = DoctrineRuntime.Live.PromoteCostFactor;
        if (factor >= 1f) return;
        // Never below 1 credit, the smallest positive price (decision 5).
        __result = DoctrineEffects.ApplyCostFactor(__result, factor);
    }

    // Forward Logistics: hourly empire upkeep (shown and charged through the same method).
    [HarmonyPatch(typeof(EmpireUpkeep), nameof(EmpireUpkeep.GetHourly))]
    [HarmonyPostfix]
    private static void EmpireUpkeep_GetHourly_Postfix(ref long __result)
    {
        if (!DoctrineRuntime.Enabled || __result <= 0L) return;
        float factor = DoctrineRuntime.Live.UpkeepFactor;
        if (factor >= 1f) return;
        __result = DoctrineEffects.ApplyCostFactor(__result, factor);
    }

    // Imperial Spoils: the player's raid payout (credits and haul value cap) both come from
    // MissionCreditScale.BestBoardCredits inside StationRaid.PayPlayer.
    [ThreadStatic] private static int _payingRaid;

    [HarmonyPatch(typeof(StationRaid), "PayPlayer")]
    [HarmonyPrefix]
    private static void StationRaid_PayPlayer_Prefix() => _payingRaid++;

    [HarmonyPatch(typeof(StationRaid), "PayPlayer")]
    [HarmonyFinalizer]
    private static void StationRaid_PayPlayer_Finalizer() => _payingRaid = Math.Max(0, _payingRaid - 1);

    [HarmonyPatch(typeof(MissionCreditScale), nameof(MissionCreditScale.BestBoardCredits))]
    [HarmonyPostfix]
    private static void MissionCreditScale_BestBoardCredits_Postfix(ref long __result)
    {
        if (_payingRaid <= 0 || !DoctrineRuntime.Enabled || __result <= 0L) return;
        float mult = DoctrineRuntime.Live.SpoilsMultiplier;
        if (mult <= 1f) return;
        __result = (long)Math.Min(long.MaxValue, Math.Round(__result * (double)mult));
    }

    // Imperial Spoils: Empire XP from battles (attack and defense wins) and from conquering systems.
    [ThreadStatic] private static int _battleOrConquestXp;

    [HarmonyPatch(typeof(EmpireExperience), nameof(EmpireExperience.OnBattleEnded))]
    [HarmonyPrefix]
    private static void EmpireExperience_OnBattleEnded_Prefix() => _battleOrConquestXp++;

    [HarmonyPatch(typeof(EmpireExperience), nameof(EmpireExperience.OnBattleEnded))]
    [HarmonyFinalizer]
    private static void EmpireExperience_OnBattleEnded_Finalizer() => _battleOrConquestXp = Math.Max(0, _battleOrConquestXp - 1);

    [HarmonyPatch(typeof(EmpireExperience), nameof(EmpireExperience.OnSystemGained))]
    [HarmonyPrefix]
    private static void EmpireExperience_OnSystemGained_Prefix() => _battleOrConquestXp++;

    [HarmonyPatch(typeof(EmpireExperience), nameof(EmpireExperience.OnSystemGained))]
    [HarmonyFinalizer]
    private static void EmpireExperience_OnSystemGained_Finalizer() => _battleOrConquestXp = Math.Max(0, _battleOrConquestXp - 1);

    [HarmonyPatch(typeof(EmpireExperience), nameof(EmpireExperience.Grant))]
    [HarmonyPrefix]
    private static void EmpireExperience_Grant_Prefix(ref double amount)
    {
        if (_battleOrConquestXp <= 0 || !DoctrineRuntime.Enabled || amount <= 0d) return;
        float mult = DoctrineRuntime.Live.SpoilsMultiplier;
        if (mult > 1f) amount *= mult;
    }
}

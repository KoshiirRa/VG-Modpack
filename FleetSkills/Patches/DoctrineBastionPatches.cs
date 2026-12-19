using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using FleetSkills.Doctrine;
using HarmonyLib;
using Source.Galaxy;
using Source.Galaxy.POI;
using Source.Player;

namespace FleetSkills.Patches;

/// <summary>Bastion branch: station hulls, deterrence, garrison readiness and the Rapid Response travel bonus.</summary>
[HarmonyPatch]
internal static class DoctrineBastionPatches
{
    // Reinforced Station Hulls: scale the structure a siege or raid stage starts with when the target is the player's.
    [HarmonyPatch(typeof(BattleInstance), nameof(BattleInstance.StartStationStructure))]
    [HarmonyPostfix]
    private static void BattleInstance_StartStationStructure_Postfix(BattleInstance __instance)
    {
        if (!DoctrineRuntime.Enabled || !PlayerAttackCooldown.IsAttackOnPlayer(__instance)) return;
        float mult = DoctrineBattles.Snapshot(__instance).StationHullMultiplier;
        if (mult <= 1f) return;
        __instance.stationHull *= mult;
        __instance.stationHullMax *= mult;
        Plugin.Debug($"Station hull x{mult:0.##} for battle {__instance.battleId} ({__instance.stage}).");
    }

    // Deterrence Protocol: lengthen the per-faction cooldown and the shared gap set after an attack on the player ends.
    [HarmonyPatch(typeof(PlayerAttackCooldown), nameof(PlayerAttackCooldown.OnBattleEnded))]
    [HarmonyPostfix]
    private static void PlayerAttackCooldown_OnBattleEnded_Postfix(BattleInstance battle)
    {
        if (!DoctrineRuntime.Enabled || battle == null || !PlayerAttackCooldown.IsAttackOnPlayer(battle)) return;
        float mult = DoctrineRuntime.Live.DeterrenceMultiplier;
        if (mult <= 1f) return;

        var universe = GamePlayer.current?.GetStoryteller<Source.Simulation.Story.LivingUniverse>();
        if (universe == null) return;
        Faction faction = Faction.Get(battle.attackerFactionId);
        if (faction != null)
            universe.GetFactionEconomy(faction).playerAttackCooldownSeconds = PlayerAttackCooldown.PerFactionSeconds * mult;
        universe.battleManager.playerAttackGapSeconds = PlayerAttackCooldown.SharedGapSeconds * mult;
        Plugin.Debug($"Attack cooldown x{mult:0.##} after battle {battle.battleId}.");
    }

    // Garrison Readiness: tag casualties that belong to player Empire Fleets so the damage roll can be reduced
    // by the share of the defending side they make up.
    private static readonly ConditionalWeakTable<Action, object> EmpireFleetCasualties = new();
    private static readonly object Tag = new();

    [HarmonyPatch(typeof(BattleSimulation), "GetFleetCasualties")]
    [HarmonyPostfix]
    private static void BattleSimulation_GetFleetCasualties_Postfix(ConquestFleet fleet, List<BattleCasualty> __result)
    {
        if (!DoctrineRuntime.Enabled || fleet == null || !fleet.isEmpireFleet || __result == null) return;
        foreach (var casualty in __result)
        {
            if (casualty.destroy != null && !EmpireFleetCasualties.TryGetValue(casualty.destroy, out _))
                EmpireFleetCasualties.Add(casualty.destroy, Tag);
        }
    }

    [HarmonyPatch(typeof(BattleSimulation), "FireAtDefenders")]
    [HarmonyPrefix]
    private static void BattleSimulation_FireAtDefenders_Prefix(BattleInstance battle, List<BattleCasualty> defenders, ref float attackerStrength)
    {
        if (!DoctrineRuntime.Enabled || battle == null || defenders == null || defenders.Count == 0) return;
        float factor = DoctrineBattles.Snapshot(battle).GarrisonDamageFactor;
        if (factor >= 1f) return;

        long total = 0, empire = 0;
        foreach (var casualty in defenders)
        {
            int points = Math.Max(1, casualty.pointValue);
            total += points;
            if (casualty.destroy != null && EmpireFleetCasualties.TryGetValue(casualty.destroy, out _))
                empire += points;
        }
        if (empire <= 0 || total <= 0) return;

        float share = empire / (float)total;
        attackerStrength *= 1f - (1f - factor) * share;
    }

    // Keystone: Rapid Response. Applied when travel starts, so the bonus is fixed for that intercept.
    [HarmonyPatch(typeof(ConquestFleet), nameof(ConquestFleet.BeginTravel))]
    [HarmonyPrefix]
    private static void ConquestFleet_BeginTravel_Prefix(ConquestFleet __instance, SystemMapData destination, ref float duration)
    {
        if (!DoctrineRuntime.Enabled || __instance == null || !__instance.isEmpireFleet) return;
        float speed = DoctrineRuntime.Live.RapidResponseSpeedMultiplier;
        if (speed <= 1f || !DoctrineBattles.IsFriendlyBattleSystem(destination)) return;
        duration /= speed;
        Plugin.Debug($"Rapid Response: {__instance.displayName} travel time /{speed:0.##}.");
    }
}

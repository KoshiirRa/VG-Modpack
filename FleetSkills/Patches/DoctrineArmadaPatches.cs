using System.Collections.Generic;
using System.Linq;
using System.Reflection.Emit;
using FleetSkills.Doctrine;
using HarmonyLib;
using Source.Galaxy;
using Source.Galaxy.POI;
using Source.Player;
using Source.SpaceShip;
using Source.Spacestation;
using UnityEngine;

namespace FleetSkills.Patches;

/// <summary>
/// Armada branch: Empire Fleet caps, slots, shipyard cost and speed, and the replacement retry cadence.
/// Caps are read by vanilla whenever a fleet is formed, a ship is assigned, a build is ordered or a queued
/// replacement is retried, so a lower cap after respec blocks new additions while existing ships stay
/// (decision 4). Nothing here disbands or removes ships.
/// </summary>
[HarmonyPatch]
internal static class DoctrineArmadaPatches
{
    // Expanded Fleet Budget
    [HarmonyPatch(typeof(FleetLevelSteps), nameof(FleetLevelSteps.EmpirePoints))]
    [HarmonyPostfix]
    private static void FleetLevelSteps_EmpirePoints_Postfix(ref int __result)
    {
        if (!DoctrineRuntime.Enabled || __result <= 0) return;
        __result = DoctrineEffects.ScaleCap(__result, DoctrineRuntime.Live.FleetBudgetBonus);
    }

    [HarmonyPatch(typeof(FleetLevelSteps), nameof(FleetLevelSteps.EmpireShips))]
    [HarmonyPostfix]
    private static void FleetLevelSteps_EmpireShips_Postfix(ref int __result)
    {
        if (!DoctrineRuntime.Enabled || __result <= 0) return;
        __result = DoctrineEffects.ScaleCap(__result, DoctrineRuntime.Live.FleetBudgetBonus);
    }

    // Wartime Shipyards: credit part of builds at the player's own Construction Yards (manual and automatic).
    [HarmonyPatch(typeof(ShipBlueprintCostCalculator), nameof(ShipBlueprintCostCalculator.GetBuildCost))]
    [HarmonyPostfix]
    private static void ShipBlueprintCostCalculator_GetBuildCost_Postfix(IConstructionYard yard, ref (int creditCost, Dictionary<string, int> materials) __result)
    {
        if (!DoctrineRuntime.Enabled || !(yard is PlayerStation)) return;
        float factor = DoctrineRuntime.Live.ShipyardCostFactor;
        if (factor >= 1f) return;
        __result = (DoctrineEffects.ApplyCostFactor(__result.creditCost, factor), __result.materials);
    }

    // Rapid Drydocks: build duration is fixed when the job is created.
    [HarmonyPatch(typeof(ShipBlueprintCostCalculator), nameof(ShipBlueprintCostCalculator.GetBuildDuration))]
    [HarmonyPostfix]
    private static void ShipBlueprintCostCalculator_GetBuildDuration_Postfix(IConstructionYard yard, ref float __result)
    {
        if (!DoctrineRuntime.Enabled || !(yard is PlayerStation)) return;
        float speed = DoctrineRuntime.Live.YardSpeedMultiplier;
        if (speed <= 1f || __result <= 0f) return;
        __result /= speed;
    }

    // Accelerated Expansion: extra fleet slots once the first slot is unlocked by holding a war-zone system.
    [HarmonyPatch(typeof(EmpireFleets), nameof(EmpireFleets.MaxFleets))]
    [HarmonyPostfix]
    private static void EmpireFleets_MaxFleets_Postfix(ref int __result)
    {
        if (!DoctrineRuntime.Enabled || __result <= 0) return;
        if (GamePlayer.current != null && GamePlayer.current.debugEmpireFleetSlots > 0) return;
        __result += DoctrineRuntime.Live.ExtraFleetSlots;
    }

    // Keep "next slot at N systems" pointing at the next real vanilla threshold despite the bonus slots.
    [HarmonyPatch(typeof(EmpireFleets), nameof(EmpireFleets.GetNextSlotSystems))]
    [HarmonyPrefix]
    private static bool EmpireFleets_GetNextSlotSystems_Prefix(ref int __result)
    {
        if (!DoctrineRuntime.Enabled) return true;
        int bonus = DoctrineRuntime.Live.ExtraFleetSlots;
        if (bonus <= 0) return true;
        if (GamePlayer.current != null && GamePlayer.current.debugEmpireFleetSlots > 0) return true;

        int held = ConquestScope.CountWarZoneSystems(Faction.player);
        int baseSlots = EmpireFleets.FleetSlotSystems.Count(threshold => held >= threshold);
        int index = Mathf.Max(baseSlots, EmpireFleets.GetFleets().Count - bonus);
        __result = index >= EmpireFleets.FleetSlotSystems.Length ? 0 : EmpireFleets.FleetSlotSystems[index];
        return false;
    }

    // Standing Reserves: replace the 60s retry constant in FleetReplacements.Tick with the doctrine interval.
    [HarmonyPatch(typeof(FleetReplacements), nameof(FleetReplacements.Tick))]
    [HarmonyTranspiler]
    private static IEnumerable<CodeInstruction> FleetReplacements_Tick_Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var getter = AccessTools.Method(typeof(DoctrineArmadaPatches), nameof(ReplacementRetrySeconds));
        int replaced = 0;
        foreach (var ins in instructions)
        {
            if (ins.opcode == OpCodes.Ldc_R4 && ins.operand is float f && Mathf.Approximately(f, FleetReplacements.RetrySeconds))
            {
                replaced++;
                yield return new CodeInstruction(OpCodes.Call, getter).MoveLabelsFrom(ins).MoveBlocksFrom(ins);
                continue;
            }
            yield return ins;
        }
        if (replaced == 0)
            Plugin.Log?.LogWarning("Standing Reserves: FleetReplacements.Tick retry constant not found; the node has no effect on this game build.");
    }

    private static float ReplacementRetrySeconds()
    {
        return DoctrineRuntime.Enabled ? DoctrineRuntime.Live.ReplacementRetrySeconds : FleetReplacements.RetrySeconds;
    }
}

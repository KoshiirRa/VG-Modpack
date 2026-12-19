using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using FleetSkills.Doctrine;
using HarmonyLib;
using Source.Galaxy;

namespace FleetSkills.Patches;

/// <summary>
/// Empire Fleet order range. Vanilla caps player fleets at <c>EmpireFleets.MaxOrderHops</c> (a compile-time
/// constant, 30) in two places: <c>ConquestFleet.maxTravelHops</c> (path finding) and literal 30s inside
/// <c>EmpireFleets</c> reachability checks. Forward Logistics adds hops everywhere; Rapid Response adds
/// more when the destination is a friendly system under siege or raid.
/// </summary>
[HarmonyPatch]
internal static class DoctrineHopsPatches
{
    [ThreadStatic] private static SystemMapData _sendDestination;

    /// <summary>Extra hops for a player Empire Fleet heading to <paramref name="destination"/> (null if unknown).</summary>
    public static int ExtraHops(ConquestFleet fleet, SystemMapData destination)
    {
        if (!DoctrineRuntime.Enabled || fleet == null || !fleet.isEmpireFleet) return 0;
        var values = DoctrineRuntime.Live;
        int extra = values.ExtraOrderHops;
        if (values.RapidResponseExtraHops > 0)
        {
            SystemMapData target = destination ?? _sendDestination;
            if (target == null && fleet.state == ConquestFleetState.Traveling && !string.IsNullOrEmpty(fleet.destinationSystemGuid))
                target = GalaxyMapData.current?.GetSystem(fleet.destinationSystemGuid);
            if (DoctrineBattles.IsFriendlyBattleSystem(target))
                extra += values.RapidResponseExtraHops;
        }
        return extra;
    }

    /// <summary>Called from the transpiled EmpireFleets methods right after the literal 30 is loaded.</summary>
    public static int AdjustHops(int baseHops, ConquestFleet fleet, SystemMapData destination)
    {
        return baseHops + ExtraHops(fleet, destination);
    }

    [HarmonyPatch(typeof(ConquestFleet), nameof(ConquestFleet.maxTravelHops), MethodType.Getter)]
    [HarmonyPostfix]
    private static void ConquestFleet_maxTravelHops_Postfix(ConquestFleet __instance, ref int __result)
    {
        __result += ExtraHops(__instance, null);
    }

    // Remember the destination while TrySendFleet asks for maxTravelHops, so Rapid Response can see it.
    [HarmonyPatch(typeof(ConquestFleetOrders), nameof(ConquestFleetOrders.TrySendFleet))]
    [HarmonyPrefix]
    private static void ConquestFleetOrders_TrySendFleet_Prefix(SystemMapData destination, out SystemMapData __state)
    {
        __state = _sendDestination;
        _sendDestination = destination;
    }

    [HarmonyPatch(typeof(ConquestFleetOrders), nameof(ConquestFleetOrders.TrySendFleet))]
    [HarmonyFinalizer]
    private static void ConquestFleetOrders_TrySendFleet_Finalizer(SystemMapData __state)
    {
        _sendDestination = __state;
    }

    [HarmonyPatch(typeof(EmpireFleets), "IsReachable")]
    [HarmonyTranspiler]
    private static IEnumerable<CodeInstruction> EmpireFleets_IsReachable_Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase original)
    {
        // IsReachable(ConquestFleet fleet, SystemMapData system)
        return ReplaceHopConstant(instructions, original, OpCodes.Ldarg_1);
    }

    [HarmonyPatch(typeof(EmpireFleets), nameof(EmpireFleets.GetReturnTrip))]
    [HarmonyTranspiler]
    private static IEnumerable<CodeInstruction> EmpireFleets_GetReturnTrip_Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase original)
    {
        return ReplaceHopConstant(instructions, original, OpCodes.Ldnull);
    }

    [HarmonyPatch(typeof(EmpireFleets), "FindNearestHeldSystem")]
    [HarmonyTranspiler]
    private static IEnumerable<CodeInstruction> EmpireFleets_FindNearestHeldSystem_Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase original)
    {
        return ReplaceHopConstant(instructions, original, OpCodes.Ldnull);
    }

    private static IEnumerable<CodeInstruction> ReplaceHopConstant(IEnumerable<CodeInstruction> instructions, MethodBase original, OpCode destinationLoad)
    {
        var adjust = AccessTools.Method(typeof(DoctrineHopsPatches), nameof(AdjustHops));
        int replaced = 0;
        foreach (var ins in instructions)
        {
            yield return ins;
            if (IsLoadInt(ins, EmpireFleets.MaxOrderHops))
            {
                replaced++;
                yield return new CodeInstruction(OpCodes.Ldarg_0); // ConquestFleet fleet
                yield return new CodeInstruction(destinationLoad);
                yield return new CodeInstruction(OpCodes.Call, adjust);
            }
        }
        if (replaced == 0)
            Plugin.Log?.LogWarning($"Order hops: no {EmpireFleets.MaxOrderHops}-hop constant found in EmpireFleets.{original?.Name}; doctrine hop bonuses skip that check.");
    }

    private static bool IsLoadInt(CodeInstruction ins, int value)
    {
        if (ins.opcode == OpCodes.Ldc_I4_S && ins.operand is sbyte sb) return sb == value;
        if (ins.opcode == OpCodes.Ldc_I4 && ins.operand is int i) return i == value;
        return false;
    }
}

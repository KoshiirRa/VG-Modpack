using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Behaviour.GalaxyMap;
using CustomOutposts.JumpGates;
using HarmonyLib;
using LightJson;
using Source.Galaxy;
using Source.Galaxy.POI;
using Source.Galaxy.Trade;
using Source.Player;
using Source.Simulation.Economy;
using Source.Simulation.Story;
using Source.Simulation.World;
using Source.Simulation.World.Util;
using Source.Spacestation;

namespace CustomOutposts.Patches;

/// <summary>
/// Jump Gate Outpost hooks: session isolation, rebuilding player gates when a save loads, keeping them out of the
/// vanilla save, the per-station tick, and the traffic rules (player and allied traffic only).
/// </summary>
[HarmonyPatch]
internal static class JumpGatePatches
{
    // 1. Session isolation on New Game / Test Arena / Save Load
    [HarmonyPatch(typeof(GamePlayer), nameof(GamePlayer.CreateNewGamePlayer))]
    [HarmonyPrefix]
    private static void GamePlayer_CreateNewGamePlayer_Prefix()
    {
        JumpGateService.ClearAllStates();
    }

    [HarmonyPatch(typeof(GamePlayer), nameof(GamePlayer.CreateTestArenaPlayer))]
    [HarmonyPrefix]
    private static void GamePlayer_CreateTestArenaPlayer_Prefix()
    {
        JumpGateService.ClearAllStates();
    }

    [HarmonyPatch(typeof(GamePlayer), "LoadCrewSection")]
    [HarmonyPrefix]
    private static void GamePlayer_LoadCrewSection_Prefix(GamePlayer player)
    {
        JumpGateService.EnsurePlayerSession(player);
    }

    // 2. Rebuild player gates once the galaxy (and every outpost's jumpGateData) has loaded, before the player's
    //    current location and waypoints are resolved so they can still point at a gate.
    [HarmonyPatch(typeof(GamePlayer), "LoadGalaxyReferences")]
    [HarmonyPrefix]
    private static void GamePlayer_LoadGalaxyReferences_Prefix(GamePlayer player)
    {
        try
        {
            JumpGateService.RebuildAll(player);
        }
        catch (Exception ex)
        {
            Plugin.Log?.LogError($"[JumpGate] Rebuilding player gates failed: {ex}");
        }
    }

    // 3. Gates are never saved (PlayerJumpGate.persistent is false); the player's location and route must not name one.
    [HarmonyPatch(typeof(GamePlayer), nameof(GamePlayer.ToJson))]
    [HarmonyPostfix]
    private static void GamePlayer_ToJson_Postfix(GamePlayer __instance, ref JsonValue __result)
    {
        if (__instance == null || !__result.IsJsonObject) return;
        try
        {
            JumpGateService.RewriteSaveReferences(__instance, __result.AsJsonObject);
        }
        catch (Exception ex)
        {
            Plugin.Log?.LogError($"[JumpGate] Could not clean gate references from the save: {ex}");
        }
    }

    // 4. Per-station tick: keep gates present and open only while both ends operate
    [HarmonyPatch(typeof(PlayerStation), "UpdateJobs")]
    [HarmonyPostfix]
    private static void PlayerStation_UpdateJobs_Postfix(PlayerStation __instance, float delta)
    {
        if (__instance == null || delta <= 0f || !JumpGateService.IsJumpGate(__instance))
            return;

        JumpGateService.EnsurePlayerSession(GamePlayer.current);
        JumpGateService.Tick(__instance, delta);
    }

    // 5. Galaxy-wide tick (next to the game's own Rift shift tick): remove retired gates once the player has left them
    [HarmonyPatch(typeof(RiftShifts), nameof(RiftShifts.Tick))]
    [HarmonyPostfix]
    private static void RiftShifts_Tick_Postfix(GamePlayer player)
    {
        JumpGateService.GalaxyTick(player);
    }

    // 6. Traffic: NPC-routed traffic may use a player gate only for the player and allies
    [HarmonyPatch(typeof(JumpGate), nameof(JumpGate.CanTraverse))]
    [HarmonyPrefix]
    private static bool JumpGate_CanTraverse_Prefix(JumpGate __instance, bool npcTraffic, ref bool __result)
    {
        if (!npcTraffic || __instance is not PlayerJumpGate gate)
            return true;

        // Frontier links carry no NPC traffic at all (there is nobody out there, and it keeps the Frontier unraidable).
        __result = gate.canUseJumpGate && !gate.IsFrontierLink && JumpGateTraffic.AllowsCurrentNpcTraffic();
        return false;
    }

    // 7. A locked player gate (an end is raided) says so instead of pointing at jumpgate pass sellers
    private static readonly ConstructorInfo GateLockReasonCtor = AccessTools.Constructor(
        typeof(GateLockReason),
        new[] { typeof(GateLockKind), typeof(SystemMapData), typeof(Faction), typeof(List<Faction>) });

    [HarmonyPatch(typeof(GateLockReason), nameof(GateLockReason.For))]
    [HarmonyPrefix]
    private static bool GateLockReason_For_Prefix(JumpGate gate, ref GateLockReason __result)
    {
        if (gate is not PlayerJumpGate || gate.canUseJumpGate || GateLockReasonCtor == null)
            return true;

        __result = (GateLockReason)GateLockReasonCtor.Invoke(new object[] { GateLockKind.ClosedForNow, null, null, null });
        return false;
    }

    // 8. Like embassy gates, player gates are not war-zone borders and not part of the sector link layout
    [HarmonyPatch(typeof(ConquestScope), nameof(ConquestScope.IsWarZoneEdge))]
    [HarmonyPrefix]
    private static bool ConquestScope_IsWarZoneEdge_Prefix(SystemMapData system, ref bool __result)
    {
        if (system?.pointsOfInterest == null || !system.pointsOfInterest.Any(JumpGateService.IsPlayerGate))
            return true;

        __result = ConquestScope.IsWarZone(system) && system.GetPointsOfInterest<JumpGate>().Any(gate =>
            gate is not EmbassyJumpgate && gate is not PlayerJumpGate
            && gate.targetSystem != null && !ConquestScope.IsWarZone(gate.targetSystem));
        return false;
    }

    [HarmonyPatch(typeof(ConquestLinkClassifier), "RealGates")]
    [HarmonyPostfix]
    private static void ConquestLinkClassifier_RealGates_Postfix(ref IEnumerable<JumpGate> __result)
    {
        if (__result != null) __result = __result.Where(gate => gate is not PlayerJumpGate);
    }
}

/// <summary>
/// Pushes the faction whose routes are being planned onto <see cref="JumpGateTraffic"/> while the game's faction
/// planners, fleet movement, NPC deliveries and NPC cargo routes run, so a player gate can tell allied traffic
/// from neutral or hostile traffic. Harmony binds prefix parameters by name, so the targets are grouped by the name
/// of the argument that carries the faction. Methods missing in a future game version are skipped.
/// </summary>
internal static class JumpGateTrafficContext
{
    public static IEnumerable<MethodBase> Existing(params MethodBase[] methods) => methods.Where(m => m != null);

    public static bool Push(Faction faction)
    {
        if (faction == null) return false;
        JumpGateTraffic.Push(faction);
        return true;
    }

    public static Exception Pop(Exception exception, bool pushed)
    {
        if (pushed) JumpGateTraffic.Pop();
        return exception;
    }
}

/// <summary>Faction planners and NPC logistics that take the faction's economy as <c>economy</c>.</summary>
[HarmonyPatch]
internal static class JumpGateTrafficEconomyPatches
{
    private static IEnumerable<MethodBase> TargetMethods() => JumpGateTrafficContext.Existing(
        AccessTools.Method(typeof(LivingUniverse), "TickFactionPlanners"),
        AccessTools.Method(typeof(ConquestFleetPlanner), nameof(ConquestFleetPlanner.Tick)),
        AccessTools.Method(typeof(ConquestFleetPlanner), nameof(ConquestFleetPlanner.PlanBetweenTicks)),
        AccessTools.Method(typeof(ConquestFleetPlanner), nameof(ConquestFleetPlanner.ProgressTravel)),
        AccessTools.Method(typeof(ConquestFleetOrders), nameof(ConquestFleetOrders.RespondToDistress)),
        AccessTools.Method(typeof(CanisecPatrols), nameof(CanisecPatrols.Tick)),
        AccessTools.Method(typeof(BayShipSupply), nameof(BayShipSupply.CheckOrders)));

    private static void Prefix(FactionEconomy economy, out bool __state) => __state = JumpGateTrafficContext.Push(economy?.faction);

    private static Exception Finalizer(Exception __exception, bool __state) => JumpGateTrafficContext.Pop(__exception, __state);
}

/// <summary>Fleet orders, fleet travel legs and the map's fleet paths, which take the fleet as <c>fleet</c>.</summary>
[HarmonyPatch]
internal static class JumpGateTrafficFleetPatches
{
    private static IEnumerable<MethodBase> TargetMethods() => JumpGateTrafficContext.Existing(
        AccessTools.Method(typeof(ConquestFleetPlanner), nameof(ConquestFleetPlanner.GetCurrentLeg)),
        AccessTools.Method(typeof(ConquestFleetOrders), nameof(ConquestFleetOrders.TrySendFleet)),
        AccessTools.Method(typeof(ConquestFleetOrders), nameof(ConquestFleetOrders.TrySendToRaid)),
        AccessTools.Method(typeof(PlayerThreats), nameof(PlayerThreats.GetJumpsLeft)),
        AccessTools.Method(typeof(MapFleetSectorPath), nameof(MapFleetSectorPath.TryGet)));

    private static void Prefix(ConquestFleet fleet, out bool __state) => __state = JumpGateTrafficContext.Push(fleet?.faction);

    private static Exception Finalizer(Exception __exception, bool __state) => JumpGateTrafficContext.Pop(__exception, __state);
}

/// <summary>Warship deliveries and bay ship orders, run per faction economy.</summary>
[HarmonyPatch(typeof(FactionEconomy), nameof(FactionEconomy.ProgressConstructions))]
internal static class JumpGateTrafficConstructionPatches
{
    private static void Prefix(FactionEconomy __instance, out bool __state) => __state = JumpGateTrafficContext.Push(__instance?.faction);

    private static Exception Finalizer(Exception __exception, bool __state) => JumpGateTrafficContext.Pop(__exception, __state);
}

/// <summary>NPC suppliers looking for a market.</summary>
[HarmonyPatch(typeof(IntertradeMarket), nameof(IntertradeMarket.FindNearestMarket))]
internal static class JumpGateTrafficMarketPatches
{
    private static void Prefix(Faction supplier, out bool __state) => __state = JumpGateTrafficContext.Push(supplier);

    private static Exception Finalizer(Exception __exception, bool __state) => JumpGateTrafficContext.Pop(__exception, __state);
}

/// <summary>NPC cargo routes (player routes use player routing and never reach the NPC check).</summary>
[HarmonyPatch(typeof(CargoRoute), "TryGetTrip")]
internal static class JumpGateTrafficCargoRoutePatches
{
    private static void Prefix(CargoRoute __instance, out bool __state) => __state = JumpGateTrafficContext.Push(__instance?.owner?.faction);

    private static Exception Finalizer(Exception __exception, bool __state) => JumpGateTrafficContext.Pop(__exception, __state);
}

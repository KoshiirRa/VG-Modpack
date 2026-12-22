using System;
using Behaviour.UI.Tooltip;
using CustomOutposts.SubspaceFrontier;
using HarmonyLib;
using LightJson;
using Source.Galaxy;
using Source.Galaxy.POI;
using Source.Player;
using Source.Simulation.Expeditions;
using Source.Spacestation;

namespace CustomOutposts.Patches;

/// <summary>
/// Subspace Frontier hooks: session isolation, putting the saved Frontier sector back when a save loads and moving it
/// out of the vanilla map when one is written, the chart tick, and the Frontier's larger outpost cap.
/// </summary>
[HarmonyPatch]
internal static class SubspaceFrontierPatches
{
    // 1. Session isolation on New Game / Test Arena / Save Load
    [HarmonyPatch(typeof(GamePlayer), nameof(GamePlayer.CreateNewGamePlayer))]
    [HarmonyPrefix]
    private static void GamePlayer_CreateNewGamePlayer_Prefix()
    {
        SubspaceFrontierService.ClearAll();
    }

    [HarmonyPatch(typeof(GamePlayer), nameof(GamePlayer.CreateTestArenaPlayer))]
    [HarmonyPrefix]
    private static void GamePlayer_CreateTestArenaPlayer_Prefix()
    {
        SubspaceFrontierService.ClearAll();
    }

    [HarmonyPatch(typeof(GamePlayer), "LoadCrewSection")]
    [HarmonyPrefix]
    private static void GamePlayer_LoadCrewSection_Prefix(GamePlayer player)
    {
        SubspaceFrontierService.EnsureSession(player);
    }

    // 2. Put the Frontier back before anything resolves a reference to it. Runs first, so the Jump Gate Outpost rebuild
    //    (which scans every loaded system for outposts) also sees outposts built in the Frontier.
    [HarmonyPatch(typeof(GamePlayer), "LoadGalaxyReferences")]
    [HarmonyPrefix]
    [HarmonyPriority(Priority.First)]
    private static void GamePlayer_LoadGalaxyReferences_Prefix(GamePlayer player, JsonValue val)
    {
        try
        {
            SubspaceFrontierService.RebuildFromSave(player, val);
        }
        catch (Exception ex)
        {
            Plugin.Log?.LogError($"[SubspaceFrontier] Restoring the Frontier failed: {ex}");
        }
    }

    // 3. Move the Frontier sector into frontierData. Runs after the Jump Gate patch has replaced any gate in the player's
    //    location, so a Frontier location is overridden last.
    [HarmonyPatch(typeof(GamePlayer), nameof(GamePlayer.ToJson))]
    [HarmonyPostfix]
    [HarmonyPriority(Priority.Last)]
    private static void GamePlayer_ToJson_Postfix(GamePlayer __instance, ref JsonValue __result)
    {
        if (__instance == null || !__result.IsJsonObject) return;
        try
        {
            SubspaceFrontierService.WriteSave(__instance, __result.AsJsonObject);
        }
        catch (Exception ex)
        {
            Plugin.Log?.LogError($"[SubspaceFrontier] Could not write the Frontier into the save: {ex}");
        }
    }

    // 4. Galaxy-wide tick (next to the game's own Rift shift tick): runs the chart and the link state
    [HarmonyPatch(typeof(RiftShifts), nameof(RiftShifts.Tick))]
    [HarmonyPostfix]
    private static void RiftShifts_Tick_Postfix(GamePlayer player)
    {
        try
        {
            SubspaceFrontierService.GalaxyTick(player);
        }
        catch (Exception ex)
        {
            Plugin.Log?.LogError($"[SubspaceFrontier] Tick failed: {ex}");
        }
    }

    // 5. Frontier systems are not charged empire upkeep unless the config says so (charting them is the price)
    [HarmonyPatch(typeof(EmpireSystems), nameof(EmpireSystems.CountHeld))]
    [HarmonyPostfix]
    private static void EmpireSystems_CountHeld_Postfix(ref int __result)
    {
        if (__result <= 0 || Plugin.FrontierConfig == null || Plugin.FrontierConfig.CountsTowardUpkeep.Value) return;
        int frontier = SubspaceFrontierService.CountHeldFrontierSystems();
        if (frontier > 0) __result = Math.Max(0, __result - frontier);
    }

    // 6. Frontier systems hold more outposts than the game's 2
    [HarmonyPatch(typeof(StationSiteRules), nameof(StationSiteRules.GetRefusal))]
    [HarmonyPrefix]
    private static bool StationSiteRules_GetRefusal_Prefix(SystemMapData system, ref string __result)
    {
        if (system == null || !SubspaceFrontierService.IsFrontierSystem(system)) return true;

        if (system.faction != Faction.player) __result = "@PlayerStationBuildNotOwned";
        else if (!ConquestScope.AllowsStations(system)) __result = "@PlayerStationBuildNotHere";
        else if (StationSiteRules.CountUsedSlots(system) >= SubspaceFrontierService.OutpostCap(system)) __result = "@PlayerStationBuildNoSlots";
        else __result = null;
        return false;
    }

    // 7. Outposts in Frontier systems can be the home station (the game never allows it for outposts, and a Frontier
    //    system has no other station to pick)
    [HarmonyPatch(typeof(PlayerStation), nameof(PlayerStation.canBeHomeStation), MethodType.Getter)]
    [HarmonyPostfix]
    private static void PlayerStation_canBeHomeStation_Postfix(PlayerStation __instance, ref bool __result)
    {
        if (__result || Plugin.FrontierConfig == null || !Plugin.FrontierConfig.OutpostsCanBeHome.Value) return;
        if (SubspaceFrontierService.IsFrontierSystem(__instance.system)) __result = true;
    }

    // 8. The game shows and checks a hard-coded 2 build slots in two more places. Without these the Empire window hides
    //    its "+ N slots free" build row (the way to build from the map) and the map tooltip says the system is full.
    [HarmonyPatch(typeof(EmpireSystemInfo), nameof(EmpireSystemInfo.GetBuildSlots))]
    [HarmonyPostfix]
    private static void EmpireSystemInfo_GetBuildSlots_Postfix(SystemMapData system, ref int __result)
    {
        if (__result > 0 && SubspaceFrontierService.IsFrontierSystem(system)) __result = SubspaceFrontierService.OutpostCap(system);
    }

    [HarmonyPatch(typeof(MapTooltipCardBuilder), "GetBuildSlots")]
    [HarmonyPostfix]
    private static void MapTooltipCardBuilder_GetBuildSlots_Postfix(SystemMapData system, ref int __result)
    {
        if (__result > 0 && SubspaceFrontierService.IsFrontierSystem(system)) __result = SubspaceFrontierService.OutpostCap(system);
    }
}

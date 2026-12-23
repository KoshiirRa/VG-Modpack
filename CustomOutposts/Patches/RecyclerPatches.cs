using System;
using Behaviour.Item;
using CustomOutposts.Recycler;
using HarmonyLib;
using LightJson;
using Source.Galaxy.POI;
using Source.Galaxy.Trade;
using Source.Player;

namespace CustomOutposts.Patches;

/// <summary>
/// Recycler Outpost hooks: session isolation, the per-station simulation tick, and Supply Network
/// export of the Refined Materials it produces. No Salvage Workshop hook: Workshop Credit stays vanilla-only.
/// </summary>
[HarmonyPatch]
internal static class RecyclerPatches
{
    // 1. Session isolation on New Game / Test Arena / Save Load
    [HarmonyPatch(typeof(GamePlayer), nameof(GamePlayer.CreateNewGamePlayer))]
    [HarmonyPrefix]
    private static void GamePlayer_CreateNewGamePlayer_Prefix()
    {
        RecyclerService.ClearAllStates();
    }

    [HarmonyPatch(typeof(GamePlayer), nameof(GamePlayer.CreateTestArenaPlayer))]
    [HarmonyPrefix]
    private static void GamePlayer_CreateTestArenaPlayer_Prefix()
    {
        RecyclerService.ClearAllStates();
    }

    [HarmonyPatch(typeof(GamePlayer), "LoadCrewSection")]
    [HarmonyPrefix]
    private static void GamePlayer_LoadCrewSection_Prefix(GamePlayer player)
    {
        // LoadCrewSection is static: the incoming save's player is the 'player' argument (no __instance).
        RecyclerService.EnsurePlayerSession(player);
    }

    // 1b. Held items whose Recycler was removed before they could be returned live in the player save until
    // they are handed back (issue #44, B2). Restore after the Armory loads, then retry the return.
    [HarmonyPatch(typeof(GamePlayer), "LoadRemainingSection")]
    [HarmonyPostfix]
    private static void GamePlayer_LoadRemainingSection_Postfix(GamePlayer player, JsonValue val)
    {
        try
        {
            RecyclerService.LoadRecoveryForSession(player, val[RecyclerService.RecoveryJsonKey]);
            RecyclerService.RetryRecovery();
        }
        catch (Exception ex)
        {
            Plugin.Log?.LogError($"[Recycler] Restoring held items from removed Recyclers failed: {ex}");
        }
    }

    [HarmonyPatch(typeof(GamePlayer), nameof(GamePlayer.ToJson))]
    [HarmonyPostfix]
    private static void GamePlayer_ToJson_Postfix(GamePlayer __instance, ref JsonValue __result)
    {
        if (__instance == null || !__result.IsJsonObject) return;
        try
        {
            RecyclerService.WriteRecovery(__instance, __result.AsJsonObject);
        }
        catch (Exception ex)
        {
            Plugin.Log?.LogError($"[Recycler] Could not save held items from removed Recyclers: {ex}");
        }
    }

    // 2. Simulation tick
    [HarmonyPatch(typeof(PlayerStation), "UpdateJobs")]
    [HarmonyPostfix]
    private static void PlayerStation_UpdateJobs_Postfix(PlayerStation __instance, float delta)
    {
        if (__instance == null || delta <= 0f || !RecyclerService.IsRecycler(__instance))
            return;

        RecyclerService.EnsurePlayerSession(GamePlayer.current);
        RecyclerService.Tick(__instance, delta);
    }

    // 3. Recyclers export their Refined Material output to the nearest depot, like Refinery outposts.
    [HarmonyPatch(typeof(SupplyExport), nameof(SupplyExport.IsExporterType))]
    [HarmonyPostfix]
    private static void SupplyExport_IsExporterType_Postfix(PlayerStationType type, ref bool __result)
    {
        if (type == RecyclerService.StationType)
            __result = true;
    }

    // Only finished Refined Material canisters leave by default; parts and salvage waiting to be
    // recycled stay put. Players can still change this with vanilla stock rules.
    [HarmonyPatch(typeof(SupplyExport), nameof(SupplyExport.ExportsByDefault))]
    [HarmonyPrefix]
    private static bool SupplyExport_ExportsByDefault_Prefix(PlayerStation outpost, InventoryItemType item, ref bool __result)
    {
        if (outpost == null || !RecyclerService.IsRecycler(outpost))
            return true;

        __result = RecyclerService.IsRefinedCanister(item);
        return false;
    }
}

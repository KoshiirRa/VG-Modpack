using System.Linq;
using CustomOutposts.AnomalyGenerator;
using HarmonyLib;
using LightJson;
using Source.Galaxy;
using Source.Galaxy.POI;
using Source.Player;
using Source.Simulation.Expeditions;
using Source.Simulation.World;
using UnityEngine;

namespace CustomOutposts.Patches;

/// <summary>
/// Anomaly Generator hooks: session isolation, the per-station tick, saving the generator tag on the Rifts and
/// Wormholes it opens, collapsing generated Rifts on time, and keeping the game's natural Rift / Wormhole
/// spawners and the hourly Rift shift from touching generated ones.
/// </summary>
[HarmonyPatch]
internal static class AnomalyGeneratorPatches
{
    // 1. Session isolation on New Game / Test Arena / Save Load
    [HarmonyPatch(typeof(GamePlayer), nameof(GamePlayer.CreateNewGamePlayer))]
    [HarmonyPrefix]
    private static void GamePlayer_CreateNewGamePlayer_Prefix()
    {
        AnomalyGeneratorService.ClearAllStates();
    }

    [HarmonyPatch(typeof(GamePlayer), nameof(GamePlayer.CreateTestArenaPlayer))]
    [HarmonyPrefix]
    private static void GamePlayer_CreateTestArenaPlayer_Prefix()
    {
        AnomalyGeneratorService.ClearAllStates();
    }

    [HarmonyPatch(typeof(GamePlayer), "LoadCrewSection")]
    [HarmonyPrefix]
    private static void GamePlayer_LoadCrewSection_Prefix(GamePlayer player)
    {
        // LoadCrewSection is static: the incoming save's player is the 'player' argument (no __instance).
        AnomalyGeneratorService.EnsurePlayerSession(player);
    }

    // 2. Per-station tick: notice closings so cooldowns start
    [HarmonyPatch(typeof(PlayerStation), "UpdateJobs")]
    [HarmonyPostfix]
    private static void PlayerStation_UpdateJobs_Postfix(PlayerStation __instance, float delta)
    {
        if (__instance == null || delta <= 0f || !AnomalyGeneratorService.IsGenerator(__instance))
            return;

        AnomalyGeneratorService.EnsurePlayerSession(GamePlayer.current);
        AnomalyGeneratorService.Tick(__instance, delta);
    }

    // 3. Galaxy-wide collapse of generated Rift Sites, next to the game's own Rift shift tick
    [HarmonyPatch(typeof(RiftShifts), nameof(RiftShifts.Tick))]
    [HarmonyPostfix]
    private static void RiftShifts_Tick_Postfix(GamePlayer player)
    {
        AnomalyGeneratorService.CollapseDueRifts(player);
    }

    // 4. Generated Rifts keep their chosen size: no hourly re-roll, and the post-cache renewal keeps the restriction
    [HarmonyPatch(typeof(Rift), nameof(Rift.Shift))]
    [HarmonyPrefix]
    private static bool Rift_Shift_Prefix(Rift __instance, double now)
    {
        if (!AnomalyGeneratorService.IsGenerated(__instance))
            return true;

        // Mark the shift as done so RiftShifts stops asking; the Rift collapses on its own timer instead.
        __instance.shiftEpoch = __instance.Epoch(now);
        return false;
    }

    [HarmonyPatch(typeof(Rift), nameof(Rift.Renew))]
    [HarmonyPostfix]
    private static void Rift_Renew_Postfix(Rift __instance)
    {
        AnomalyGeneratorService.RestoreRestriction(__instance);
    }

    // 5. The generator tag travels inside the POI's own save data (vanilla ignores the extra key)
    [HarmonyPatch(typeof(Rift), nameof(Rift.DataToJson))]
    [HarmonyPostfix]
    private static void Rift_DataToJson_Postfix(Rift __instance, JsonObject data)
    {
        AnomalyGeneratorService.WriteTag(__instance, data);
    }

    [HarmonyPatch(typeof(Rift), nameof(Rift.LoadFromJson))]
    [HarmonyPostfix]
    private static void Rift_LoadFromJson_Postfix(Rift __instance, JsonObject data)
    {
        AnomalyGeneratorService.ReadTag(__instance, data);
    }

    [HarmonyPatch(typeof(ExpeditionWormhole), nameof(ExpeditionWormhole.DataToJson))]
    [HarmonyPostfix]
    private static void ExpeditionWormhole_DataToJson_Postfix(ExpeditionWormhole __instance, JsonObject data)
    {
        AnomalyGeneratorService.WriteTag(__instance, data);
    }

    [HarmonyPatch(typeof(ExpeditionWormhole), nameof(ExpeditionWormhole.LoadFromJson))]
    [HarmonyPostfix]
    private static void ExpeditionWormhole_LoadFromJson_Postfix(ExpeditionWormhole __instance, JsonObject data)
    {
        AnomalyGeneratorService.ReadTag(__instance, data);
    }

    // 6. Level boost on generated Expedition Wormholes
    [HarmonyPatch(typeof(ExpeditionWormhole), nameof(ExpeditionWormhole.ExpeditionLevel), MethodType.Getter)]
    [HarmonyPostfix]
    private static void ExpeditionWormhole_ExpeditionLevel_Postfix(ExpeditionWormhole __instance, ref int __result)
    {
        var tag = AnomalyGeneratorService.GetTag(__instance);
        if (tag == null || tag.LevelBoost <= 0) return;
        __result = Mathf.Max(__result, AnomalyGeneratorRules.WormholeLevel(__instance.system?.level ?? 0, tag.LevelBoost));
    }

    // 7. Natural spawners ignore generated Rifts / Wormholes, so a generated one neither blocks a natural spawn
    //    nor makes a sector "crowded" (which would make the game remove every Rift in it).
    [HarmonyPatch(typeof(RiftSpawner), nameof(RiftSpawner.IsCrowded))]
    [HarmonyPrefix]
    private static bool RiftSpawner_IsCrowded_Prefix(SectorMapData sector, ref bool __result)
    {
        __result = sector.allSystems.Sum(system => system.GetPointsOfInterest<Rift>().Count(r => !AnomalyGeneratorService.IsGenerated(r))) > 2;
        return false;
    }

    [HarmonyPatch(typeof(RiftSpawner), nameof(RiftSpawner.HasRift))]
    [HarmonyPrefix]
    private static bool RiftSpawner_HasRift_Prefix(SectorMapData sector, ref bool __result)
    {
        __result = sector.allSystems.Any(system => system.GetPointsOfInterest<Rift>().Any(r => !AnomalyGeneratorService.IsGenerated(r)));
        return false;
    }

    [HarmonyPatch(typeof(ExpeditionSpawner), "SectorHasWormhole")]
    [HarmonyPrefix]
    private static bool ExpeditionSpawner_SectorHasWormhole_Prefix(SectorMapData sector, ref bool __result)
    {
        __result = sector.allSystems.Any(system => system.GetPointsOfInterest<ExpeditionWormhole>().Any(w => !AnomalyGeneratorService.IsGenerated(w)));
        return false;
    }
}

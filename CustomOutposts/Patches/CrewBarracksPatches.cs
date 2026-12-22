using CustomOutposts.Barracks;
using HarmonyLib;
using Source.Galaxy.POI;
using Source.Player;

namespace CustomOutposts.Patches;

[HarmonyPatch]
internal static class CrewBarracksPatches
{
    // 1. Expand GamePlayer.maxReserve by active Crew Barracks bonuses
    [HarmonyPatch(typeof(GamePlayer), nameof(GamePlayer.maxReserve), MethodType.Getter)]
    [HarmonyPostfix]
    private static void GamePlayer_MaxReserve_Postfix(ref int __result)
    {
        int bonus = CrewBarracksService.GetTotalReserveCapBonus();
        if (bonus > 0)
        {
            __result += bonus;
        }
    }

    // 2. Session isolation on New Game / Test Arena / Save Load
    [HarmonyPatch(typeof(GamePlayer), nameof(GamePlayer.CreateNewGamePlayer))]
    [HarmonyPrefix]
    private static void GamePlayer_CreateNewGamePlayer_Prefix()
    {
        CrewBarracksService.ClearAllStates();
    }

    [HarmonyPatch(typeof(GamePlayer), nameof(GamePlayer.CreateTestArenaPlayer))]
    [HarmonyPrefix]
    private static void GamePlayer_CreateTestArenaPlayer_Prefix()
    {
        CrewBarracksService.ClearAllStates();
    }

    [HarmonyPatch(typeof(GamePlayer), "LoadCrewSection")]
    [HarmonyPrefix]
    private static void GamePlayer_LoadCrewSection_Prefix(GamePlayer player)
    {
        // LoadCrewSection is static: the incoming save's player is the 'player' argument (no __instance).
        CrewBarracksService.EnsurePlayerSession(player);
    }

    // 3. Simulation tick hook for Crew Barracks outposts
    [HarmonyPatch(typeof(PlayerStation), "UpdateJobs")]
    [HarmonyPostfix]
    private static void PlayerStation_UpdateJobs_Postfix(PlayerStation __instance, float delta)
    {
        if (__instance == null || delta <= 0f || !CrewBarracksService.IsBarracks(__instance))
            return;
        // OutpostLeasing skips vanilla UpdateJobs for a suspended lease, but postfixes still run.
        if (Core.LeasingExclusion.IsLeaseSuspended(__instance))
            return;

        CrewBarracksService.EnsurePlayerSession(GamePlayer.current);
        CrewBarracksService.Tick(__instance, delta);
    }

    // 4. Replenish active fleet from Reserve BEFORE vanilla ECHO buys crew while docked
    [HarmonyPatch(typeof(Behaviour.Gameplay.IdleManager), "PurchaseCrewIfNeeded")]
    [HarmonyPrefix]
    private static void IdleManager_PurchaseCrewIfNeeded_Prefix()
    {
        CrewBarracksService.EnsurePlayerSession(GamePlayer.current);
        CrewBarracksService.TryReplenishAllActiveBarracksNow();
    }
}

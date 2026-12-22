using System;
using System.Collections.Generic;
using CustomOutposts.CommsBeacon;
using HarmonyLib;
using Source.Galaxy;
using Source.Galaxy.POI;
using Source.Galaxy.Trade;
using Source.Item;
using Source.Player;
using Source.Simulation.World.System;
using Source.SpaceShip;
using Source.Spacestation;
using Source.Util;

namespace CustomOutposts.Patches;

/// <summary>
/// Comms Beacon hooks: session isolation, the per-station tick, and the channel effects. Every effect is a no-op
/// unless a beacon's coverage reaches the system concerned; errors are logged once and never reach the game.
/// </summary>
[HarmonyPatch]
internal static class CommsBeaconPatches
{
    private static bool _warned;

    private static void Warn(string where, Exception ex)
    {
        if (_warned) return;
        _warned = true;
        Plugin.Log?.LogWarning($"[CommsBeacon] {where} failed (further errors are not logged): {ex}");
    }

    // 1. Session isolation on New Game / Test Arena / Save Load
    [HarmonyPatch(typeof(GamePlayer), nameof(GamePlayer.CreateNewGamePlayer))]
    [HarmonyPrefix]
    private static void GamePlayer_CreateNewGamePlayer_Prefix()
    {
        CommsBeaconService.ClearAllStates();
    }

    [HarmonyPatch(typeof(GamePlayer), nameof(GamePlayer.CreateTestArenaPlayer))]
    [HarmonyPrefix]
    private static void GamePlayer_CreateTestArenaPlayer_Prefix()
    {
        CommsBeaconService.ClearAllStates();
    }

    [HarmonyPatch(typeof(GamePlayer), "LoadCrewSection")]
    [HarmonyPrefix]
    private static void GamePlayer_LoadCrewSection_Prefix(GamePlayer player)
    {
        CommsBeaconService.EnsurePlayerSession(player);
    }

    // 2. Per-station tick: Propaganda reputation
    [HarmonyPatch(typeof(PlayerStation), "UpdateJobs")]
    [HarmonyPostfix]
    private static void PlayerStation_UpdateJobs_Postfix(PlayerStation __instance, float delta)
    {
        if (__instance == null || delta <= 0f || !CommsBeaconService.IsBeacon(__instance))
            return;
        try
        {
            CommsBeaconService.EnsurePlayerSession(GamePlayer.current);
            CommsBeaconService.Tick(__instance, delta);
        }
        catch (Exception ex)
        {
            Warn("Beacon tick", ex);
        }
    }

    // 3. Trade: extra credits on every Trade Bay sale by an outpost in range
    [HarmonyPatch(typeof(TradeBay), "SellCargo")]
    [HarmonyPrefix]
    private static void TradeBay_SellCargo_Prefix(TradeRun run, out long __state)
    {
        __state = run?.earned ?? 0L;
    }

    [HarmonyPatch(typeof(TradeBay), "SellCargo")]
    [HarmonyPostfix]
    private static void TradeBay_SellCargo_Postfix(TradeRun run, long __state)
    {
        if (run == null) return;
        try
        {
            CommsBeaconService.ApplyTradeBonus(run, run.earned - __state);
        }
        catch (Exception ex)
        {
            Warn("Trade bonus", ex);
        }
    }

    // 4. Early Warning: station firepower of your systems (sieges, and the defence estimates the AI plans with)
    [HarmonyPatch(typeof(ConquestCombat), nameof(ConquestCombat.GetStationFirepower))]
    [HarmonyPostfix]
    private static void ConquestCombat_GetStationFirepower_Postfix(ConquestSystem target, ref float __result)
    {
        try
        {
            __result = CommsBeaconService.ApplyStationFirepower(target, __result);
        }
        catch (Exception ex)
        {
            Warn("Station firepower", ex);
        }
    }

    // 5. Early Warning: off-screen siege rounds lose less hull
    [HarmonyPatch(typeof(BattleSimulation), nameof(BattleSimulation.RunSiegeRound))]
    [HarmonyPrefix]
    private static void BattleSimulation_RunSiegeRound_Prefix(BattleInstance battle, out float __state)
    {
        __state = battle?.stationHull ?? 0f;
    }

    [HarmonyPatch(typeof(BattleSimulation), nameof(BattleSimulation.RunSiegeRound))]
    [HarmonyPostfix]
    private static void BattleSimulation_RunSiegeRound_Postfix(BattleInstance battle, float __state)
    {
        SlowDrain(battle, __state);
    }

    // 6. Early Warning: raided outposts fire harder and lose less hull off-screen
    [HarmonyPatch(typeof(BattleSimulation), nameof(BattleSimulation.RunRaidRound))]
    [HarmonyPrefix]
    private static void BattleSimulation_RunRaidRound_Prefix(BattleInstance battle, ref float outpostFirepower, out float __state)
    {
        __state = battle?.stationHull ?? 0f;
        try
        {
            outpostFirepower = CommsBeaconService.ApplyRaidFirepower(battle, outpostFirepower);
        }
        catch (Exception ex)
        {
            Warn("Raid firepower", ex);
        }
    }

    [HarmonyPatch(typeof(BattleSimulation), nameof(BattleSimulation.RunRaidRound))]
    [HarmonyPostfix]
    private static void BattleSimulation_RunRaidRound_Postfix(BattleInstance battle, float __state)
    {
        SlowDrain(battle, __state);
    }

    private static void SlowDrain(BattleInstance battle, float hullBefore)
    {
        if (battle == null || battle.stationHull >= hullBefore) return;
        try
        {
            float multiplier = CommsBeaconService.GetDrainMultiplier(battle);
            if (multiplier < 1f) battle.stationHull = CommsBeaconRules.SlowDrain(hullBefore, battle.stationHull, multiplier);
        }
        catch (Exception ex)
        {
            Warn("Siege drain", ex);
        }
    }

    // 7. Propaganda: hostile fleets attacking you in range hit weaker in off-screen rounds
    [HarmonyPatch(typeof(BattleSimulation), "FireAtDefenders")]
    [HarmonyPrefix]
    private static void BattleSimulation_FireAtDefenders_Prefix(BattleInstance battle, ref float attackerStrength)
    {
        try
        {
            attackerStrength = CommsBeaconService.ApplyAttackerStrength(battle, attackerStrength);
        }
        catch (Exception ex)
        {
            Warn("Attacker strength", ex);
        }
    }

    // 8. Fleet Telemetry: Empire fleets stationed in range fight stronger
    [HarmonyPatch(typeof(FleetMixBonus), nameof(FleetMixBonus.GetBattleStrength))]
    [HarmonyPostfix]
    private static void FleetMixBonus_GetBattleStrength_Postfix(ConquestFleet fleet, ref float __result)
    {
        if (fleet == null || !fleet.isEmpireFleet) return;
        try
        {
            float bonus = CommsBeaconService.GetFleetStrengthBonus(fleet);
            if (bonus > 0f) __result += fleet.totalPoints * bonus;
        }
        catch (Exception ex)
        {
            Warn("Fleet strength", ex);
        }
    }

    // 9. Early Warning: alert when a hostile Conquest fleet sets out for a system of yours in range
    [HarmonyPatch(typeof(ConquestFleetOrders), nameof(ConquestFleetOrders.TrySendFleet))]
    [HarmonyPostfix]
    private static void ConquestFleetOrders_TrySendFleet_Postfix(ConquestFleet fleet, SystemMapData destination, ConquestFleetOrderReason reason, bool __result)
    {
        if (!__result) return;
        try
        {
            CommsBeaconService.OnFleetSent(fleet, destination, reason);
        }
        catch (Exception ex)
        {
            Warn("Early warning alert", ex);
        }
    }
}

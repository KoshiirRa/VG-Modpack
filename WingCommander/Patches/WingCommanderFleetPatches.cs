using System.Collections.Generic;
using Behaviour.Travel;
using HarmonyLib;
using Source.Player;
using Source.SpaceShip;
using WingCommander.Core;
using WingCommander.Runtime;
using SpaceShipUnit = Behaviour.Unit.SpaceShip;

namespace WingCommander.Patches;

/// <summary>
/// Personal Fleet budget (Wingman Command Budget, Expanded Escort Wing and the mastery passive's budget bonus)
/// and fleet warp speed (Formation Drives). The budget is applied only to <c>PersonalFleet.MaxPoints / MaxShips</c>,
/// which wrap <c>FleetLevelSteps.PersonalPoints / PersonalShips</c> for the player and are read only by the
/// Personal Fleet cap checks and UI. The raw <c>FleetLevelSteps</c> table is never patched: it also drives enemy
/// threat (<c>MapPointOfInterest.ThreatPointsAt</c>), the Ship Captain cap (<c>ShipCaptains.MaxCaptains</c>) and
/// rift restrictions (<c>RiftRestrictionRoll.ShipCap</c>), which therefore never see Wing Commander bonuses.
/// Ships above a lowered cap stay in the fleet (vanilla only checks the cap for new assignments).
/// </summary>
[HarmonyPatch]
internal static class WingCommanderFleetPatches
{
    [HarmonyPatch(typeof(PersonalFleet), nameof(PersonalFleet.MaxPoints))]
    [HarmonyPostfix]
    private static void PersonalFleet_MaxPoints_Postfix(GamePlayer player, ref int __result)
    {
        var data = WingCommanderState.DataOf(player?.commander);
        if (data == null || data.locked) return;
        __result = WingCommanderMath.PersonalPoints(__result,
            WingCommanderState.Rank(data, WingCommanderCatalog.WingmanCommandBudget),
            WingCommanderState.MasteryLevel(data),
            Plugin.Settings.Scale);
    }

    [HarmonyPatch(typeof(PersonalFleet), nameof(PersonalFleet.MaxShips))]
    [HarmonyPostfix]
    private static void PersonalFleet_MaxShips_Postfix(GamePlayer player, ref int __result)
    {
        var data = WingCommanderState.DataOf(player?.commander);
        if (data == null || data.locked) return;
        __result = WingCommanderMath.PersonalShips(__result,
            WingCommanderState.Rank(data, WingCommanderCatalog.ExpandedEscortWing),
            Plugin.Settings.Scale);
    }

    /// <summary>Fleet warp speed is the average of its ships; Formation Drives speeds up the escorts' share.</summary>
    [HarmonyPatch(typeof(FleetWarpSpeed), nameof(FleetWarpSpeed.Average))]
    [HarmonyPostfix]
    private static void FleetWarpSpeed_Average_Postfix(SpaceShipUnit flown, IReadOnlyList<SpaceShipUnit> fleetShips, ref float __result)
    {
        int ranks = WingCommanderEffects.FormationDrivesRank;
        if (ranks <= 0 || flown == null || fleetShips == null || !WingCommanderState.Active) return;
        if (flown.spaceShipData == null || flown.spaceShipData != GamePlayer.current?.currentSpaceShip) return;

        float bonus = WingCommanderMath.Pct(ranks, WingCommanderMath.FormationDrivesPerRank, Plugin.Settings.Scale);
        float sum = flown.baseMaxWarpSpeed;
        int count = 1;
        bool changed = false;
        foreach (var ship in fleetShips)
        {
            if (!TravelsWithFleet(ship, flown)) continue;
            float speed = ship.baseMaxWarpSpeed;
            if (WingCommanderEffects.IsEscortCached(ship.spaceShipData))
            {
                speed *= 1f + bonus;
                changed = true;
            }
            sum += speed;
            count++;
        }
        if (changed) __result = sum / count;
    }

    // Mirrors the private vanilla FleetWarpSpeed.TravelsWithFleet.
    private static bool TravelsWithFleet(SpaceShipUnit ship, SpaceShipUnit flown)
    {
        if (!ship || ship == flown || ship.isDestroyed) return false;
        if (ship.autoActions != null) return !ship.autoActions.leaving;
        return true;
    }
}

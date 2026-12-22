using System.Collections.Generic;
using System.Linq;
using Behaviour.UI.NotificationAlert;
using Behaviour.Util;
using Source.Galaxy;
using Source.Galaxy.POI;
using Source.Galaxy.Trade;
using Source.Player;
using Source.Simulation.Story;
using Source.Util;

namespace CustomOutposts.Depot;

/// <summary>
/// Operational queries and lifecycle helpers for Depot Outposts.
/// </summary>
public static class DepotOutpostService
{
    public const string TypeId = "depot";
    public const PlayerStationType StationType = (PlayerStationType)100;

    public static bool IsDepotOutpost(SpaceStation station)
        => station is PlayerStation ps && ps.stationType == StationType;

    public static bool IsDepotOutpost(PlayerStationType type)
        => type == StationType;

    /// <summary>
    /// Returns true when the Depot Outpost is player-owned, enabled (useDepot == true),
    /// its sector network is not turned off, and it is not currently raided.
    /// Remains active at its current tier while upgrading.
    /// </summary>
    public static bool IsActiveDepotOutpost(PlayerStation station)
    {
        if (station == null || station.stationType != StationType) return false;
        if (station.faction != Faction.player) return false;
        if (station.system?.sector == null) return false;
        if (!station.useDepot) return false;
        if (IsRaided(station)) return false;
        if (Core.LeasingExclusion.IsLeaseSuspended(station)) return false;

        // If the sector has a ConquestStation depot whose network toggle is explicitly OFF,
        // still allow the Depot Outpost to respect its own toggle unless the sector is explicitly off.
        if (GamePlayer.current?.supplyDepots != null && GamePlayer.current.supplyDepots.IsOff(station.system.sector.guid))
            return false;

        return true;
    }

    public static bool IsRaided(PlayerStation station)
    {
        if (station == null) return false;
        if (station.productionPausedFor > 0f) return true;
        var battleManager = GamePlayer.current?.GetStoryteller<LivingUniverse>()?.battleManager;
        return battleManager?.GetRaidAt(station.guid) != null;
    }

    public static List<PlayerStation> GetAllDepotOutposts()
    {
        var list = new List<PlayerStation>();
        if (GamePlayer.current == null) return list;

        foreach (var st in PlayerStation.GetAllOwned())
        {
            if (st != null && st.stationType == StationType && st.faction == Faction.player)
                list.Add(st);
        }
        return list;
    }

    public static List<PlayerStation> GetActiveDepotOutposts()
    {
        var list = new List<PlayerStation>();
        if (GamePlayer.current == null) return list;

        foreach (var st in PlayerStation.GetAllOwned())
        {
            if (IsActiveDepotOutpost(st))
                list.Add(st);
        }
        return list;
    }

    /// <summary>
    /// Redirects any active/scheduled supply routes targeting a dismantled or destroyed Depot Outpost
    /// to the nearest remaining reachable depot (or retires them if none exist).
    /// </summary>
    public static void RedirectIncomingConvoys(PlayerStation removedDepot)
    {
        // The removed depot must not be served from a cached cluster or depot list (here or anywhere else).
        DepotNetworkGraph.InvalidateLookups();
        if (removedDepot == null || GamePlayer.current?.supplyRoutes == null) return;

        var candidates = DepotNetworkGraph.GetReachableDepotsNearestFirst(removedDepot.system, excludeStation: removedDepot);
        SpaceStation fallback = candidates.FirstOrDefault();

        var routes = GamePlayer.current.supplyRoutes.routes
            .Where(r => r != null && r.destination == removedDepot)
            .ToList();

        int redirected = 0;
        foreach (var route in routes)
        {
            if (fallback != null && route.source != fallback)
            {
                route.destination = fallback;
                route.destinationGuid = fallback.guid;
                int jumps = DepotNetworkGraph.GetJumpDistanceSafe(route.source?.system, fallback.system);
                route.jumpDistance = jumps >= 0 ? jumps : 0;
                redirected++;
            }
            else if (route.activeRun == null)
            {
                route.owner?.RemoveRoute(route);
            }
            else
            {
                route.isRepeating = false;
                route.keepWhenDone = false;
            }
        }

        if (redirected > 0 && fallback != null)
        {
            Plugin.Log?.LogInfo($"Redirected {redirected} supply route(s) from removed Depot Outpost '{removedDepot.name}' to '{fallback.name}'.");
            Singleton<NotificationManager>.Instance?
                .CreateNotification($"Redirected {redirected} depot convoy(s) from {removedDepot.name} to {fallback.name}.")
                .WithColor(ColorHelper.mapFilterIconSupplyDepots)
                .WithCustomTime(4f)
                .Show();
        }
    }
}

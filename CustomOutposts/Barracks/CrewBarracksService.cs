using System;
using System.Collections.Generic;
using System.Linq;
using Behaviour.Crew;
using Source.Galaxy;
using Source.Galaxy.POI;
using Source.Personnel;
using Source.Player;
using Source.Simulation.Story;
using Source.SpaceShip;
using Source.Util;
using UnityEngine;
using CrewType = Behaviour.Crew.CrewType;

namespace CustomOutposts.Barracks;

public static class CrewBarracksService
{
    public const string TypeId = "crew_barracks";
    public const PlayerStationType StationType = (PlayerStationType)102;

    private static readonly Dictionary<string, CrewBarracksState> States = new(StringComparer.Ordinal);
    private static object _sessionPlayer;

    public static bool IsBarracks(PlayerStation station)
        => station != null && station.stationType == StationType;

    public static bool IsRaided(PlayerStation station)
    {
        if (station == null) return false;
        if (station.productionPausedFor > 0f) return true;
        var bm = GamePlayer.current?.GetStoryteller<LivingUniverse>()?.battleManager;
        return bm?.GetRaidAt(station.guid) != null;
    }

    public static bool IsActiveBarracks(PlayerStation station)
        => IsBarracks(station) && station.faction == Faction.player && !IsRaided(station) && !CustomOutposts.Core.LeasingExclusion.IsLeaseSuspended(station);

    public static void ClearAllStates()
    {
        States.Clear();
        _sessionPlayer = null;
    }

    public static void EnsurePlayerSession(GamePlayer player) => EnsureSessionToken(player);

    /// <summary>
    /// Clears per-station states when a different player session becomes active. A null session is
    /// ignored, so a hook that cannot see the player never resets anything.
    /// </summary>
    public static void EnsureSessionToken(object session)
    {
        if (session == null) return;
        if (!ReferenceEquals(_sessionPlayer, session))
        {
            States.Clear();
            _sessionPlayer = session;
        }
    }

    /// <summary>
    /// Stores a state read from a save, binding the session that is being restored first so the first
    /// tick of that session keeps it instead of recreating defaults.
    /// </summary>
    public static void SetLoadedStateForSession(object session, string stationGuid, CrewBarracksState state)
    {
        if (string.IsNullOrEmpty(stationGuid) || state == null) return;
        EnsureSessionToken(session);
        States[stationGuid] = state;
    }

    public static bool TryGetState(string stationGuid, out CrewBarracksState state)
    {
        if (string.IsNullOrEmpty(stationGuid))
        {
            state = null;
            return false;
        }
        return States.TryGetValue(stationGuid, out state);
    }

    public static CrewBarracksState GetOrCreateState(PlayerStation station)
    {
        if (station == null || string.IsNullOrEmpty(station.guid))
            return new CrewBarracksState();

        if (!States.TryGetValue(station.guid, out var state))
        {
            state = new CrewBarracksState();
            States[station.guid] = state;
        }
        return state;
    }

    public static void SetState(PlayerStation station, CrewBarracksState state)
    {
        if (station == null || string.IsNullOrEmpty(station.guid) || state == null) return;
        States[station.guid] = state;
    }

    public static void RemoveState(PlayerStation station)
    {
        if (station != null && !string.IsNullOrEmpty(station.guid))
        {
            States.Remove(station.guid);
        }
    }

    public static List<CrewType> GetHireableCrewTypes()
    {
        return CrewType.all
            .Where(c => c != null && c.availableForPlayer && !string.IsNullOrEmpty(c.identifier))
            .OrderBy(c => c.cost)
            .ThenBy(c => c.identifier, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static string GetLocalizedCrewName(CrewType crew, bool plural = false)
    {
        if (crew == null) return "Crew";
        string raw = plural ? crew.DisplayNamePlural : crew.displayName;
        if (string.IsNullOrEmpty(raw)) raw = crew.identifier ?? "Crew";
        return raw.StartsWith("@", StringComparison.Ordinal) ? (Translation.Translate(raw) ?? raw) : raw;
    }

    public static int CountBarracksInSector(SectorMapData sector)
    {
        if (sector == null) return 0;
        int owned = PlayerStation.GetAllOwned().Count(st => IsBarracks(st) && st.system?.sector == sector);
        int pending = GamePlayer.current?.pendingStationConstructions?
            .Count(p => p != null && p.stationType == StationType && GalaxyMapData.current?.GetSystem(p.systemGuid)?.sector == sector) ?? 0;
        return owned + pending;
    }

    public static int CountBarracksEmpireWide()
    {
        int owned = PlayerStation.GetAllOwned().Count(IsBarracks);
        int pending = GamePlayer.current?.pendingStationConstructions?
            .Count(p => p != null && p.stationType == StationType) ?? 0;
        return owned + pending;
    }

    public static int GetTotalReserveCapBonus()
    {
        var cfg = Plugin.BarracksConfig;
        if (cfg == null) return 0;

        int total = 0;
        foreach (var st in PlayerStation.GetAllOwned())
        {
            if (IsActiveBarracks(st))
            {
                total += cfg.GetReserveCapBonus(st.tier);
            }
        }
        return total;
    }

    public static long GetDiscountedUnitCost(CrewType crew, PlayerStation station)
    {
        if (crew == null) return 0L;
        float discount = (station != null && Plugin.BarracksConfig != null)
            ? Mathf.Clamp(Plugin.BarracksConfig.GetHireDiscount(station.tier), 0f, 0.9f)
            : 0f;
        return Math.Max(1L, (long)Math.Round(crew.cost * (1.0 - discount)));
    }

    public static int HireBulk(PlayerStation station, CrewType crew, int requestedCount, out string message)
    {
        message = string.Empty;
        var gp = GamePlayer.current;
        if (gp == null || station == null || crew == null || requestedCount <= 0)
        {
            message = "Invalid hire request.";
            return 0;
        }

        if (!IsActiveBarracks(station))
        {
            message = "Barracks is paused (raided).";
            return 0;
        }

        int freeSpace = Math.Max(0, gp.maxReserve - gp.unassignedCrew.totalCrew);
        if (freeSpace <= 0)
        {
            message = $"Crew Reserve is full ({gp.unassignedCrew.totalCrew}/{gp.maxReserve}).";
            return 0;
        }

        long unitCost = GetDiscountedUnitCost(crew, station);
        int maxAffordable = unitCost > 0L ? (int)Math.Min(int.MaxValue, gp.credits / unitCost) : requestedCount;
        int toHire = Math.Min(requestedCount, Math.Min(freeSpace, maxAffordable));
        if (toHire <= 0)
        {
            message = $"Not enough credits (need {GameMath.FormatNumber(unitCost)} cr per {GetLocalizedCrewName(crew)}).";
            return 0;
        }

        long totalCost = unitCost * toHire;
        gp.RemoveCreditsForCrew(totalCost, crew.identifier);
        gp.unassignedCrew.AddCrew(crew.identifier, toHire, notify: true);

        var state = GetOrCreateState(station);
        state.TotalRecruited += toHire;
        string name = GetLocalizedCrewName(crew, plural: toHire > 1);
        state.LastNote = $"Hired {toHire} {name} ({GameMath.FormatNumber(totalCost)} cr)";
        message = state.LastNote;
        return toHire;
    }

    public static void Tick(PlayerStation station, float delta)
    {
        if (!IsActiveBarracks(station) || delta <= 0f) return;

        var gp = GamePlayer.current;
        var cfg = Plugin.BarracksConfig;
        if (gp == null || cfg == null) return;

        var state = GetOrCreateState(station);

        // 1. Passive Target-Stock Recruitment
        if (state.PassiveEnabled)
        {
            float interval = Math.Max(10f, cfg.GetRecruitIntervalSec(station.tier));
            state.RecruitTimer += delta;
            if (state.RecruitTimer >= interval)
            {
                state.RecruitTimer = 0f;
                RunPassiveRecruitTick(station, state, gp, cfg);
            }
        }

        // 2. Auto-Replenish Fleet Crew from Reserve
        if (state.AutoReplenishEnabled)
        {
            float repInterval = Math.Max(5f, cfg.AutoReplenishIntervalSec.Value);
            state.ReplenishTimer += delta;
            if (state.ReplenishTimer >= repInterval)
            {
                state.ReplenishTimer = 0f;
                RunAutoReplenishTick(station, state, gp, cfg);
            }
        }
    }

    private static void RunPassiveRecruitTick(PlayerStation station, CrewBarracksState state, GamePlayer gp, CrewBarracksConfig cfg)
    {
        int freeSpace = Math.Max(0, gp.maxReserve - gp.unassignedCrew.totalCrew);
        if (freeSpace <= 0)
        {
            state.PausedReserveFull = true;
            state.PausedLowCredits = false;
            return;
        }
        state.PausedReserveFull = false;

        // Find the role furthest below its target count
        CrewType bestRole = null;
        int bestDeficit = 0;
        foreach (var crew in GetHireableCrewTypes())
        {
            int target = state.GetTarget(crew.identifier);
            if (target <= 0) continue;
            int current = gp.unassignedCrew.GetCrewCount(crew.identifier);
            int deficit = target - current;
            if (deficit > bestDeficit)
            {
                bestDeficit = deficit;
                bestRole = crew;
            }
        }

        if (bestRole == null || bestDeficit <= 0)
        {
            state.PausedLowCredits = false;
            return;
        }

        int batch = Math.Max(1, cfg.GetRecruitBatch(station.tier));
        int desired = Math.Min(batch, Math.Min(bestDeficit, freeSpace));
        long unitCost = GetDiscountedUnitCost(bestRole, station);
        long reserveFloor = Math.Max(0L, cfg.CreditReserve.Value);
        long spendable = Math.Max(0L, gp.credits - reserveFloor);
        int affordable = unitCost > 0L ? (int)Math.Min(int.MaxValue, spendable / unitCost) : desired;

        if (affordable <= 0)
        {
            state.PausedLowCredits = true;
            return;
        }

        state.PausedLowCredits = false;
        int toRecruit = Math.Min(desired, affordable);
        long totalCost = unitCost * toRecruit;

        gp.RemoveCreditsForCrew(totalCost, bestRole.identifier);
        gp.unassignedCrew.AddCrew(bestRole.identifier, toRecruit, notify: true);
        state.TotalRecruited += toRecruit;
        string name = GetLocalizedCrewName(bestRole, plural: toRecruit > 1);
        state.LastNote = $"Recruited {toRecruit} {name} ({GameMath.FormatNumber(totalCost)} cr)";

        if (cfg.VerboseLog.Value)
        {
            Plugin.Log?.LogInfo($"[CrewBarracks] '{station.name}' passively recruited {toRecruit} {name} for {totalCost:N0} cr.");
        }
    }

    /// <summary>
    /// Immediately runs Auto-Replenish from Reserve across all active Crew Barracks that have it enabled.
    /// Called right before vanilla ECHO's IdleManager.PurchaseCrewIfNeeded so Reserve is used before buying crew.
    /// </summary>
    public static void TryReplenishAllActiveBarracksNow()
    {
        if (!(Source.Galaxy.MapPointOfInterest.current is Source.Galaxy.POI.SpaceStation)) return;
        var gp = GamePlayer.current;
        var cfg = Plugin.BarracksConfig;
        if (gp == null || cfg == null || gp.unassignedCrew == null || gp.unassignedCrew.totalCrew <= 0) return;

        foreach (var station in PlayerStation.GetAllOwned())
        {
            if (!IsActiveBarracks(station)) continue;
            var state = GetOrCreateState(station);
            if (!state.AutoReplenishEnabled) continue;

            RunAutoReplenishTick(station, state, gp, cfg);
            state.ReplenishTimer = 0f;
            if (gp.unassignedCrew.totalCrew <= 0) break;
        }
    }

    private static void RunAutoReplenishTick(PlayerStation station, CrewBarracksState state, GamePlayer gp, CrewBarracksConfig cfg)
    {
        if (!(Source.Galaxy.MapPointOfInterest.current is Source.Galaxy.POI.SpaceStation)) return;
        if (gp.unassignedCrew == null || gp.unassignedCrew.totalCrew <= 0) return;

        var fleet = new List<SpaceShipData>();
        if (gp.currentSpaceShip != null) fleet.Add(gp.currentSpaceShip);
        if (gp.activeFleet != null)
        {
            foreach (var s in gp.activeFleet)
            {
                if (s != null && !fleet.Contains(s)) fleet.Add(s);
            }
        }

        var allRoles = Behaviour.Crew.CrewType.all.Where(c => c != null && c.availableForPlayer).ToList();
        if (allRoles.Count == 0) return;

        int totalMoved = 0;
        foreach (var ship in fleet)
        {
            if (ship?.crewData == null) continue;
            int maxGrunts = ship.GetMaxGrunts();
            int freeSlots = maxGrunts - ship.crewData.totalCrew;
            if (maxGrunts <= 0 || freeSlots <= 0) continue;

            var settings = ship.crewAutopilotSettings;
            if (settings == null) continue;

            float ratioScale = Behaviour.Crew.CrewTargets.GetRatioScale(settings);
            foreach (var role in allRoles)
            {
                if (freeSlots <= 0) break;
                int shortfall = Behaviour.Crew.CrewTargets.GetShortfall(role, maxGrunts, ratioScale, settings, ship);
                if (shortfall <= 0) continue;

                int avail = gp.unassignedCrew.GetCrewCount(role.identifier);
                if (avail <= 0) continue;

                int move = Math.Min(Math.Min(shortfall, freeSlots), avail);
                if (move <= 0) continue;

                gp.unassignedCrew.RemoveCrew(role.identifier, move, notify: false);
                ship.crewData.AddCrew(role.identifier, move, notify: false);
                freeSlots -= move;
                totalMoved += move;
            }
        }

        if (totalMoved > 0)
        {
            CrewData.NotifyCrewChanged();
            state.TotalReplenished += totalMoved;
            state.LastNote = $"Auto-replenished {totalMoved} fleet crew from Reserve";
            if (cfg.VerboseLog.Value)
            {
                Plugin.Log?.LogInfo($"[CrewBarracks] '{station.name}' auto-replenished {totalMoved} missing fleet crew from Reserve.");
            }
        }
    }
}

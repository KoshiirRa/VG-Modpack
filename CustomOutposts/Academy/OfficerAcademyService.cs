using System;
using System.Collections.Generic;
using System.Linq;
using CustomOutposts.Depot;
using LightJson;
using Source.Galaxy;
using Source.Galaxy.POI;
using Source.Personnel;
using Source.Player;

namespace CustomOutposts.Academy;

/// <summary>
/// Central state and cap-aggregation service for Officer Academy outposts.
/// </summary>
public static class OfficerAcademyService
{
    public const string TypeId = "academy";
    public const PlayerStationType StationType = (PlayerStationType)101;
    public const int VanillaMaxOfficers = 200;

    private static readonly Dictionary<string, AcademyState> StatesByStationGuid =
        new(StringComparer.Ordinal);

    private static object _lastKnownSession;

    public static bool IsAcademy(PlayerStation station)
        => station != null && station.stationType == StationType;

    public static bool IsRaided(PlayerStation station)
        => DepotOutpostService.IsRaided(station);

    public static bool IsActiveAcademy(PlayerStation station)
        => IsAcademy(station) && !IsRaided(station) && !Core.LeasingExclusion.IsLeaseSuspended(station);

    /// <summary>
    /// Ensures in-memory per-station states are cleared when a new GamePlayer session is loaded.
    /// </summary>
    public static void EnsurePlayerSession(GamePlayer player)
        => EnsureSessionToken(player);

    public static void EnsureSessionToken(object session)
    {
        if (session != null && !ReferenceEquals(session, _lastKnownSession))
        {
            StatesByStationGuid.Clear();
            _lastKnownSession = session;
        }
    }

    public static void ClearAllStates()
    {
        StatesByStationGuid.Clear();
        _lastKnownSession = null;
    }

    public static AcademyState GetOrCreateState(PlayerStation station)
    {
        if (station == null || string.IsNullOrEmpty(station.guid))
            return new AcademyState();

        EnsurePlayerSession(GamePlayer.current);

        if (!StatesByStationGuid.TryGetValue(station.guid, out var state))
        {
            state = new AcademyState();
            StatesByStationGuid[station.guid] = state;
        }
        return state;
    }

    public static bool TryGetState(string stationGuid, out AcademyState state)
    {
        if (string.IsNullOrEmpty(stationGuid))
        {
            state = null;
            return false;
        }
        return StatesByStationGuid.TryGetValue(stationGuid, out state);
    }

    public static void SetLoadedState(PlayerStation station, AcademyState state)
    {
        if (station == null || string.IsNullOrEmpty(station.guid)) return;
        SetLoadedStateForSession(GamePlayer.current, station.guid, state);
    }

    public static void SetLoadedStateForSession(object session, string stationGuid, AcademyState state)
    {
        if (string.IsNullOrEmpty(stationGuid)) return;
        EnsureSessionToken(session);
        StatesByStationGuid[stationGuid] = state ?? new AcademyState();
    }

    public static void RemoveState(string stationGuid)
    {
        if (!string.IsNullOrEmpty(stationGuid))
        {
            StatesByStationGuid.Remove(stationGuid);
        }
    }

    public static List<PlayerStation> GetAllOwnedAcademies()
    {
        var result = new List<PlayerStation>();
        foreach (var st in PlayerStation.GetAllOwned())
        {
            if (IsAcademy(st))
                result.Add(st);
        }
        return result;
    }

    public static List<PlayerStation> GetActiveAcademies()
    {
        var result = new List<PlayerStation>();
        foreach (var st in PlayerStation.GetAllOwned())
        {
            if (IsActiveAcademy(st))
                result.Add(st);
        }
        return result;
    }

    public static int CountAcademiesInSector(SectorMapData sector)
    {
        if (sector == null) return 0;

        int count = 0;
        foreach (var st in PlayerStation.GetAllOwned())
        {
            if (IsAcademy(st) && st.system?.sector == sector)
                count++;
        }

        var pendingList = GamePlayer.current?.pendingStationConstructions;
        if (pendingList != null)
        {
            foreach (var p in pendingList)
            {
                if (p == null || p.stationType != StationType) continue;
                var sys = GalaxyMapData.current?.GetSystem(p.systemGuid);
                if (sys?.sector == sector)
                    count++;
            }
        }

        return count;
    }

    public static int CountAcademiesEmpireWide()
    {
        int count = 0;
        foreach (var st in PlayerStation.GetAllOwned())
        {
            if (IsAcademy(st)) count++;
        }

        var pendingList = GamePlayer.current?.pendingStationConstructions;
        if (pendingList != null)
        {
            foreach (var p in pendingList)
            {
                if (p != null && p.stationType == StationType)
                    count++;
            }
        }

        return count;
    }

    public static int GetTotalOfficerCapBonus()
    {
        var cfg = Plugin.AcademyConfig;
        if (cfg == null) return 0;

        int bonus = 0;
        foreach (var st in PlayerStation.GetAllOwned())
        {
            if (IsActiveAcademy(st))
                bonus += cfg.GetOfficerCapBonus(st.tier);
        }
        return bonus;
    }

    public static int GetTotalCaptainCapBonus()
    {
        var cfg = Plugin.AcademyConfig;
        if (cfg == null) return 0;

        int bonus = 0;
        foreach (var st in PlayerStation.GetAllOwned())
        {
            if (IsActiveAcademy(st))
                bonus += cfg.GetCaptainCapBonus(st.tier);
        }
        return bonus;
    }

    public static int GetEffectiveMaxOfficers(GamePlayer player)
    {
        if (player == null) return VanillaMaxOfficers;
        return VanillaMaxOfficers + GetTotalOfficerCapBonus();
    }

    public static float GetBestCaptainPromoteDiscount()
    {
        var cfg = Plugin.AcademyConfig;
        if (cfg == null) return 0f;

        float best = 0f;
        foreach (var st in PlayerStation.GetAllOwned())
        {
            if (IsActiveAcademy(st))
            {
                float d = cfg.GetPromoteDiscount(st.tier);
                if (d > best) best = d;
            }
        }
        return best;
    }

    public static OfficerData FindOfficerByGuid(GamePlayer player, string guid)
    {
        if (player?.officers == null || string.IsNullOrEmpty(guid)) return null;
        for (int i = 0; i < player.officers.Count; i++)
        {
            var o = player.officers[i];
            if (o != null && string.Equals(o.guid, guid, StringComparison.Ordinal))
                return o;
        }
        return null;
    }

    public static bool IsSteppedDownFlagshipCaptain(GamePlayer player, OfficerData officer)
    {
        if (player?.spaceShips == null || officer == null || !officer.isShipCaptain || string.IsNullOrEmpty(officer.guid))
            return false;

        for (int i = 0; i < player.spaceShips.Count; i++)
        {
            var ship = player.spaceShips[i];
            if (ship != null && string.Equals(ship.shipCaptain.steppedDownGuid, officer.guid, StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    public static bool IsReserveCaptain(GamePlayer player, OfficerData officer)
    {
        if (player == null || officer == null || !officer.isShipCaptain)
            return false;
        return ShipCaptains.IsInPool(player, officer) && !IsSteppedDownFlagshipCaptain(player, officer);
    }

    public static bool IsOfficerUnassigned(GamePlayer player, OfficerData officer)
    {
        if (player == null || officer == null) return false;
        if (officer.isShipCaptain)
            return IsReserveCaptain(player, officer);
        return player.GetOfficerShip(officer) == null;
    }

    public static void PruneAllAcademies()
    {
        var player = GamePlayer.current;
        if (player == null) return;
        foreach (var st in GetAllOwnedAcademies())
        {
            if (!TryGetState(st.guid, out var state) || state == null) continue;
            AcademyTrainingService.PruneState(player, state);
            AcademyRetrainingService.PruneState(player, state);
        }
    }

    public static void WriteStateToJson(PlayerStation station, JsonObject data)
    {
        if (station == null || data == null || string.IsNullOrEmpty(station.guid)) return;
        if (StatesByStationGuid.TryGetValue(station.guid, out var state) && state != null)
        {
            data[AcademyState.SaveJsonKey] = state.ToJson();
        }
    }

    public static void ReadStateFromJson(PlayerStation station, JsonObject data)
    {
        if (station == null || data == null || string.IsNullOrEmpty(station.guid)) return;
        if (data.ContainsKey(AcademyState.SaveJsonKey))
        {
            SetLoadedState(station, AcademyState.FromJson(data[AcademyState.SaveJsonKey]));
        }
        else
        {
            SetLoadedState(station, new AcademyState());
        }
    }

    public static string FormatSeconds(float seconds)
    {
        int total = Math.Max(0, (int)Math.Ceiling(seconds));
        int mins = total / 60;
        int secs = total % 60;
        if (mins >= 60)
        {
            int hrs = mins / 60;
            mins %= 60;
            return $"{hrs}h {mins}m";
        }
        if (mins > 0) return $"{mins}m {secs:D2}s";
        return $"{secs}s";
    }
}

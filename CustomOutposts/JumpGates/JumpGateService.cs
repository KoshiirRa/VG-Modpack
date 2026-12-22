using System;
using System.Collections.Generic;
using System.Linq;
using Behaviour.Managers;
using Behaviour.UI.NotificationAlert;
using Behaviour.Util;
using LightJson;
using Source.Galaxy;
using Source.Galaxy.POI;
using Source.Player;
using Source.Simulation.Story;
using Source.Util;
using UnityEngine;

namespace CustomOutposts.JumpGates;

/// <summary>What linking a Jump Gate Outpost to another would cost right now, and whether it is allowed.</summary>
public sealed class JumpLinkQuote
{
    public PlayerStation Partner;
    public JumpLinkRefusal Refusal;
    public long Credits;
    /// <summary>Sector hops between the two outposts' sectors (-1 = not connected by the game's sector gates).</summary>
    public int SectorHops;
    /// <summary>Range the link would have (negative = galaxy-wide).</summary>
    public int RangeHops;

    public bool CanLink => Refusal == JumpLinkRefusal.None;
}

/// <summary>
/// Game-side logic for the Jump Gate Outpost: links pairs of outposts with player-owned <see cref="PlayerJumpGate"/>
/// POIs (one in each system), keeps them open only while both outposts operate, tears them down when a link is
/// broken or an outpost is lost, rebuilds them from <c>jumpGateData</c> when a save loads, and keeps every reference
/// to them out of the vanilla save.
/// </summary>
public static class JumpGateService
{
    public const string TypeId = "jump_gate";
    public const PlayerStationType StationType = (PlayerStationType)105;
    public const string CreditCategory = "JumpGate";

    private const float ReconcileIntervalSec = 5f;

    private static readonly Dictionary<string, JumpGateState> StatesByStationGuid = new(StringComparer.Ordinal);
    private static object _lastKnownSession;

    /// <summary>Gates whose link is gone but which the player is sitting at; removed once the player leaves.</summary>
    private static readonly List<PlayerJumpGate> PendingRemoval = new();

    private static GalaxyMapData _sectorGraphGalaxy;
    private static int _sectorGraphSectorCount = -1;
    private static Dictionary<SectorMapData, HashSet<SectorMapData>> _sectorGraph;

    private static JumpGateConfig Cfg => Plugin.JumpGateConfig;

    // =====================================================================
    // Identity, placement counts and session
    // =====================================================================

    public static bool IsJumpGate(PlayerStation station) => station != null && station.stationType == StationType;

    public static bool IsRaided(PlayerStation station)
    {
        if (station == null) return false;
        if (station.productionPausedFor > 0f) return true;
        var bm = GamePlayer.current?.GetStoryteller<LivingUniverse>()?.battleManager;
        return bm?.GetRaidAt(station.guid) != null;
    }

    /// <summary>A gate operates while the player owns it, it is not being raided and its lease (if leased) is not suspended. It keeps working while upgrading.</summary>
    public static bool IsActive(PlayerStation station)
        => IsJumpGate(station) && station.faction == Faction.player && station.system != null && !IsRaided(station)
           && !Core.LeasingExclusion.IsLeaseSuspended(station);

    public static int CountInSector(SectorMapData sector)
    {
        if (sector == null) return 0;
        int owned = PlayerStation.GetAllOwned().Count(st => IsJumpGate(st) && st.system?.sector == sector);
        int pending = GamePlayer.current?.pendingStationConstructions?
            .Count(p => p != null && p.stationType == StationType && GalaxyMapData.current?.GetSystem(p.systemGuid)?.sector == sector) ?? 0;
        return owned + pending;
    }

    public static int CountEmpireWide()
    {
        int owned = PlayerStation.GetAllOwned().Count(IsJumpGate);
        int pending = GamePlayer.current?.pendingStationConstructions?
            .Count(p => p != null && p.stationType == StationType) ?? 0;
        return owned + pending;
    }

    public static void EnsurePlayerSession(GamePlayer player) => EnsureSessionToken(player);

    public static void EnsureSessionToken(object session)
    {
        if (session != null && !ReferenceEquals(session, _lastKnownSession))
        {
            StatesByStationGuid.Clear();
            PendingRemoval.Clear();
            _lastKnownSession = session;
            _sectorGraph = null;
        }
    }

    public static void ClearAllStates()
    {
        StatesByStationGuid.Clear();
        PendingRemoval.Clear();
        _lastKnownSession = null;
        _sectorGraph = null;
    }

    public static JumpGateState GetOrCreateState(PlayerStation station)
    {
        if (station == null || string.IsNullOrEmpty(station.guid))
            return new JumpGateState();

        EnsurePlayerSession(GamePlayer.current);
        if (!StatesByStationGuid.TryGetValue(station.guid, out var state))
        {
            state = new JumpGateState();
            StatesByStationGuid[station.guid] = state;
        }
        return state;
    }

    /// <summary>Read-only lookup (never creates state), for telemetry and tooltips.</summary>
    public static bool TryGetState(string stationGuid, out JumpGateState state)
    {
        if (string.IsNullOrEmpty(stationGuid))
        {
            state = null;
            return false;
        }
        return StatesByStationGuid.TryGetValue(stationGuid, out state);
    }

    public static void SetLoadedStateForSession(object session, string stationGuid, JumpGateState state)
    {
        if (string.IsNullOrEmpty(stationGuid)) return;
        EnsureSessionToken(session);
        StatesByStationGuid[stationGuid] = state ?? new JumpGateState();
    }

    // =====================================================================
    // Lookups
    // =====================================================================

    public static PlayerStation FindStation(string guid)
    {
        if (string.IsNullOrEmpty(guid)) return null;
        return GalaxyMapData.current?.GetPointOfInterest(guid) as PlayerStation;
    }

    /// <summary>Every Jump Gate Outpost you own, in map order.</summary>
    public static List<PlayerStation> GetOwnedGates()
        => PlayerStation.GetAllOwned().Where(st => IsJumpGate(st) && st.faction == Faction.player).ToList();

    /// <summary>The gate <paramref name="station"/> keeps in its own system for its link to <paramref name="partnerGuid"/>.</summary>
    public static PlayerJumpGate FindGate(PlayerStation station, string partnerGuid)
    {
        var link = station == null ? null : GetOrCreateState(station).FindLink(partnerGuid);
        if (link == null || station.system == null || string.IsNullOrEmpty(link.GateGuid)) return null;
        return station.system.GetPoiWithId(link.GateGuid) as PlayerJumpGate;
    }

    public static IEnumerable<PlayerJumpGate> AllPlayerGates(GalaxyMapData map)
    {
        if (map == null) yield break;
        foreach (var system in map.allSystems)
        {
            if (system?.pointsOfInterest == null) continue;
            foreach (var poi in system.pointsOfInterest)
            {
                if (poi is PlayerJumpGate gate) yield return gate;
            }
        }
    }

    public static bool IsPlayerGate(MapPointOfInterest poi) => poi is PlayerJumpGate;

    // =====================================================================
    // Range (sector hops over the game's own gates, never over player gates)
    // =====================================================================

    /// <summary>
    /// Sector hops between <paramref name="a"/> and <paramref name="b"/> following the game's own jump gates between
    /// sectors (player gates and embassy gates do not count), or -1 if no chain of sectors connects them.
    /// </summary>
    public static int GetSectorHops(SystemMapData a, SystemMapData b)
    {
        if (a?.sector == null || b?.sector == null) return -1;
        if (a.sector == b.sector) return 0;
        var graph = GetSectorGraph();
        if (graph == null) return -1;
        return JumpGateRules.SectorHops(a.sector, b.sector,
            s => graph.TryGetValue(s, out var n) ? n : Enumerable.Empty<SectorMapData>(), maxHops: -1);
    }

    private static Dictionary<SectorMapData, HashSet<SectorMapData>> GetSectorGraph()
    {
        var map = GalaxyMapData.current;
        if (map == null) return null;
        int sectorCount = map.allSectors.Count();
        if (_sectorGraph != null && ReferenceEquals(map, _sectorGraphGalaxy) && sectorCount == _sectorGraphSectorCount)
            return _sectorGraph;

        var graph = new Dictionary<SectorMapData, HashSet<SectorMapData>>();
        foreach (var system in map.allSystems)
        {
            var from = system?.sector;
            if (from == null || system.pointsOfInterest == null) continue;
            foreach (var poi in system.pointsOfInterest)
            {
                if (poi is not JumpGate gate || gate is PlayerJumpGate || gate is EmbassyJumpgate) continue;
                if (string.IsNullOrEmpty(gate.targetSystemGuid)) continue;
                var to = map.GetSystem(gate.targetSystemGuid)?.sector;
                if (to == null || to == from) continue;
                Neighbours(graph, from).Add(to);
                Neighbours(graph, to).Add(from);
            }
        }

        _sectorGraph = graph;
        _sectorGraphGalaxy = map;
        _sectorGraphSectorCount = sectorCount;
        return graph;
    }

    private static HashSet<SectorMapData> Neighbours(Dictionary<SectorMapData, HashSet<SectorMapData>> graph, SectorMapData sector)
    {
        if (!graph.TryGetValue(sector, out var set))
        {
            set = new HashSet<SectorMapData>();
            graph[sector] = set;
        }
        return set;
    }

    // =====================================================================
    // Quotes
    // =====================================================================

    public static JumpLinkQuote GetQuote(PlayerStation station, PlayerStation partner)
    {
        var cfg = Cfg;
        var quote = new JumpLinkQuote { Partner = partner, SectorHops = -1, RangeHops = 0 };
        if (station == null || partner == null || cfg == null)
        {
            quote.Refusal = JumpLinkRefusal.Inactive;
            return quote;
        }

        var state = GetOrCreateState(station);
        var partnerState = GetOrCreateState(partner);
        quote.Credits = cfg.GetLinkCredits(station.tier);
        quote.SectorHops = GetSectorHops(station.system, partner.system);
        quote.RangeHops = cfg.GetLinkRangeHops(station.tier, partner.tier);

        quote.Refusal = JumpGateRules.CheckLink(new JumpLinkCheck
        {
            SameStation = station == partner || station.guid == partner.guid,
            Active = IsActive(station),
            PartnerActive = IsActive(partner),
            AlreadyLinked = state.HasLink(partner.guid),
            Links = state.LinkCount,
            MaxLinks = cfg.GetMaxLinks(station.tier),
            PartnerLinks = partnerState.LinkCount,
            PartnerMaxLinks = cfg.GetMaxLinks(partner.tier),
            SectorHops = quote.SectorHops,
            RangeHops = quote.RangeHops,
            Credits = GamePlayer.current?.credits ?? 0L,
            Cost = quote.Credits,
        });
        return quote;
    }

    /// <summary>Quotes for linking <paramref name="station"/> to each of your other Jump Gate Outposts not already linked to it.</summary>
    public static List<JumpLinkQuote> GetCandidates(PlayerStation station)
    {
        var list = new List<JumpLinkQuote>();
        if (station == null) return list;
        var state = GetOrCreateState(station);
        foreach (var other in GetOwnedGates())
        {
            if (other == station || state.HasLink(other.guid)) continue;
            list.Add(GetQuote(station, other));
        }
        return list
            .OrderBy(q => q.CanLink ? 0 : 1)
            .ThenBy(q => q.SectorHops < 0 ? int.MaxValue : q.SectorHops)
            .ThenBy(q => q.Partner?.system?.name ?? string.Empty, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    // =====================================================================
    // Linking and unlinking
    // =====================================================================

    public static bool TryCreateLink(PlayerStation station, PlayerStation partner, out string message)
    {
        var gp = GamePlayer.current;
        if (station?.system == null || partner?.system == null || gp == null || Cfg == null)
        {
            message = "The gate is not ready.";
            return false;
        }

        var quote = GetQuote(station, partner);
        if (!quote.CanLink)
        {
            message = Refused(quote);
            return false;
        }

        var link = new JumpLinkRecord { PartnerStationGuid = partner.guid, CreatedAt = gp.elapsedTime };
        var partnerLink = new JumpLinkRecord { PartnerStationGuid = station.guid, CreatedAt = gp.elapsedTime };
        PlayerJumpGate gate = null;
        PlayerJumpGate partnerGate = null;
        try
        {
            gate = CreateGate(station, partner, link);
            partnerGate = CreateGate(partner, station, partnerLink);
            Wire(gate, partnerGate);
            bool open = IsActive(station) && IsActive(partner);
            gate.SetOpen(open);
            partnerGate.SetOpen(open);
        }
        catch (Exception ex)
        {
            DetachNow(gate);
            DetachNow(partnerGate);
            Plugin.Log?.LogError($"[JumpGate] Link '{station.name}' <-> '{partner.name}' failed: {ex}");
            message = "The game refused to open a gate here; nothing was charged.";
            return false;
        }

        var state = GetOrCreateState(station);
        var partnerState = GetOrCreateState(partner);
        state.AddLink(link);
        partnerState.AddLink(partnerLink);
        gp.RemoveCredits(quote.Credits, CreditCategory);
        state.TotalLinksMade++;
        state.TotalCreditsSpent += quote.Credits;
        partnerState.TotalLinksMade++;

        message = $"Subspace link open: {station.system.name} <-> {partner.system.name}.";
        Verbose($"Linked '{station.name}' ({station.system.name}) <-> '{partner.name}' ({partner.system.name}) for {quote.Credits} cr; " +
                $"gates {gate.guid} / {partnerGate.guid}, {quote.SectorHops} sector hop(s).");
        Notify(message, ColorHelper.greenish);
        return true;
    }

    /// <summary>Breaks the link between <paramref name="station"/> and <paramref name="partnerGuid"/>. Refused while you are at either gate.</summary>
    public static bool TryRemoveLink(PlayerStation station, string partnerGuid, out string message)
    {
        var state = station == null ? null : GetOrCreateState(station);
        var link = state?.FindLink(partnerGuid);
        if (link == null)
        {
            message = "There is no such link.";
            return false;
        }

        var partner = FindStation(partnerGuid);
        var gate = FindGate(station, partnerGuid);
        var partnerGate = partner != null ? FindGate(partner, station.guid) : null;
        var current = GamePlayer.current?.currentPointOfInterest;
        if (current != null && (current == gate || current == partnerGate))
        {
            message = "Move away from the gate before breaking its link.";
            return false;
        }

        TearDownLink(station, partner, partnerGuid);
        string other = partner?.system?.name ?? "the other gate";
        message = $"Link to {other} closed.";
        Notify(message, ColorHelper.orange75);
        return true;
    }

    /// <summary>A dismantled or destroyed Jump Gate Outpost closes every link it holds, at both ends.</summary>
    public static void OnStationRemoved(PlayerStation station)
    {
        if (station == null || string.IsNullOrEmpty(station.guid)) return;
        if (StatesByStationGuid.TryGetValue(station.guid, out var state))
        {
            foreach (var link in state.Links.ToList())
            {
                TearDownLink(station, FindStation(link.PartnerStationGuid), link.PartnerStationGuid);
            }
        }
        StatesByStationGuid.Remove(station.guid);

        // Also catch gates whose records were lost (e.g. state reset): anything that points at or belongs to this outpost.
        var map = GalaxyMapData.current;
        foreach (var gate in AllPlayerGates(map).Where(g => g.OwnerStationGuid == station.guid || g.PartnerStationGuid == station.guid).ToList())
        {
            RetireGate(gate);
        }
    }

    private static void TearDownLink(PlayerStation station, PlayerStation partner, string partnerGuid)
    {
        var gate = FindGate(station, partnerGuid);
        var partnerGate = partner != null ? FindGate(partner, station.guid) : null;

        GetOrCreateState(station).RemoveLink(partnerGuid);
        if (partner != null) GetOrCreateState(partner).RemoveLink(station.guid);
        else if (StatesByStationGuid.TryGetValue(partnerGuid ?? string.Empty, out var orphanState)) orphanState.RemoveLink(station.guid);

        RetireGate(gate);
        RetireGate(partnerGate);
        if (partner == null && station != null)
        {
            // The partner outpost is gone without our hook running: retire the gate it kept for this link too.
            foreach (var stray in AllPlayerGates(GalaxyMapData.current)
                         .Where(g => g.OwnerStationGuid == partnerGuid && g.PartnerStationGuid == station.guid).ToList())
            {
                RetireGate(stray);
            }
        }
        Verbose($"Link '{station?.name}' <-> '{partner?.name ?? partnerGuid}' closed.");
    }

    // =====================================================================
    // Gate POIs
    // =====================================================================

    private static PlayerJumpGate CreateGate(PlayerStation owner, PlayerStation partner, JumpLinkRecord link)
    {
        var system = owner.system;
        if (string.IsNullOrEmpty(link.GateGuid) || system.GetPoiWithId(link.GateGuid) != null || GalaxyMapData.current?.GetPointOfInterest(link.GateGuid) != null)
            link.GateGuid = Guid.NewGuid().ToString();

        if (!link.HasPosition)
        {
            Vector2 p = owner.position;
            Vector2 pos = system.GetRandomPosition(p.x - 4.5f, p.x + 4.5f, p.y - 3.5f, p.y + 3.5f);
            link.X = pos.x;
            link.Y = pos.y;
            link.HasPosition = true;
        }

        var gate = new PlayerJumpGate
        {
            OwnerStationGuid = owner.guid,
            PartnerStationGuid = partner.guid,
        };
        gate.SetIdentifier(link.GateGuid);
        gate.system = system;
        gate.level = system.level;
        gate.name = $"Jump Gate to {partner.system?.name ?? "?"}";
        gate.position = new Vector2(link.X, link.Y);
        gate.hidden = false;
        gate.sectorJumpgate = false;
        system.pointsOfInterest.Add(gate);
        GalaxyMapData.current?.RegisterPointOfInterest(gate);
        return gate;
    }

    private static void Wire(PlayerJumpGate a, PlayerJumpGate b)
    {
        a.targetSystemGuid = b.system.guid;
        a.targetPoiGuid = b.guid;
        b.targetSystemGuid = a.system.guid;
        b.targetPoiGuid = a.guid;
    }

    /// <summary>
    /// Locks and hides a gate at once (so any cached route through it is re-planned), cancels a route of yours that
    /// runs through it, and removes it from its system unless you are sitting at it, in which case it goes once you leave.
    /// </summary>
    private static void RetireGate(PlayerJumpGate gate)
    {
        if (gate == null) return;
        gate.SetOpen(false);
        gate.hidden = true;

        var gp = GamePlayer.current;
        if (gp?.waypoints != null && gp.waypoints.Contains(gate))
        {
            try
            {
                Singleton<TravelManager>.Instance?.CancelTravel();
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"[JumpGate] Could not cancel a route through a closed gate: {ex.Message}");
            }
        }

        if (gp != null && gp.currentPointOfInterest == gate)
        {
            if (!PendingRemoval.Contains(gate)) PendingRemoval.Add(gate);
            return;
        }
        DetachNow(gate);
    }

    private static void DetachNow(PlayerJumpGate gate)
    {
        if (gate == null) return;
        PendingRemoval.Remove(gate);
        gate.system?.RemovePointOfInterest(gate);
    }

    // =====================================================================
    // Ticks
    // =====================================================================

    /// <summary>Per-station tick: keeps this outpost's gates present, open while both ends operate, and drops dead links.</summary>
    public static void Tick(PlayerStation station, float delta)
    {
        var state = GetOrCreateState(station);
        state.ReconcileTimer -= delta;
        if (state.ReconcileTimer > 0f) return;
        state.ReconcileTimer = ReconcileIntervalSec;
        Reconcile(station, state);
    }

    public static void Reconcile(PlayerStation station, JumpGateState state = null)
    {
        if (station?.system == null || Cfg == null) return;
        state ??= GetOrCreateState(station);
        bool active = IsActive(station);

        foreach (var link in state.Links.ToList())
        {
            var partner = FindStation(link.PartnerStationGuid);
            if (!IsJumpGate(partner) || partner.faction != Faction.player || partner.system == null)
            {
                Verbose($"'{station.name}': partner {link.PartnerStationGuid} is gone; closing the link.");
                TearDownLink(station, null, link.PartnerStationGuid);
                continue;
            }

            var partnerState = GetOrCreateState(partner);
            var partnerLink = partnerState.FindLink(station.guid);
            if (partnerLink == null)
            {
                // The other end forgot this link (should not happen); restore it rather than strand a one-sided gate.
                partnerLink = new JumpLinkRecord { PartnerStationGuid = station.guid, CreatedAt = link.CreatedAt };
                partnerState.AddLink(partnerLink);
            }

            var gate = FindGate(station, partner.guid);
            var partnerGate = FindGate(partner, station.guid);
            try
            {
                gate ??= CreateGate(station, partner, link);
                partnerGate ??= CreateGate(partner, station, partnerLink);
                if (gate.targetPoiGuid != partnerGate.guid || partnerGate.targetPoiGuid != gate.guid) Wire(gate, partnerGate);
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogError($"[JumpGate] Could not restore the gate between '{station.name}' and '{partner.name}': {ex.Message}");
                continue;
            }

            bool open = active && IsActive(partner);
            if (gate.IsOpen != open || partnerGate.IsOpen != open)
            {
                gate.SetOpen(open);
                partnerGate.SetOpen(open);
                Verbose($"Link '{station.name}' <-> '{partner.name}' {(open ? "reopened" : "locked (an end is raided)")}.");
            }
        }
    }

    /// <summary>Galaxy-wide tick: removes retired gates once the player has left them.</summary>
    public static void GalaxyTick(GamePlayer player)
    {
        if (PendingRemoval.Count == 0 || player == null) return;
        foreach (var gate in PendingRemoval.ToList())
        {
            if (player.currentPointOfInterest != gate) DetachNow(gate);
        }
    }

    // =====================================================================
    // Save / load
    // =====================================================================

    /// <summary>
    /// Builds every gate from the loaded outposts' <c>jumpGateData</c>. Runs after the galaxy has loaded and before
    /// the player's own references (current location, waypoints) are resolved, so those can point at a rebuilt gate.
    /// One-sided links (the other outpost is gone or forgot the link) are dropped.
    /// </summary>
    public static void RebuildAll(GamePlayer player)
    {
        var map = player?.map;
        if (map == null || Cfg == null) return;
        EnsurePlayerSession(player);

        var stations = new Dictionary<string, PlayerStation>(StringComparer.Ordinal);
        foreach (var system in map.allSystems)
        {
            if (system?.pointsOfInterest == null) continue;
            foreach (var poi in system.pointsOfInterest)
            {
                if (poi is PlayerStation st && IsJumpGate(st) && !string.IsNullOrEmpty(st.guid))
                    stations[st.guid] = st;
            }
        }

        var linksByStation = new Dictionary<string, IReadOnlyList<JumpLinkRecord>>(StringComparer.Ordinal);
        foreach (var kv in stations)
        {
            if (StatesByStationGuid.TryGetValue(kv.Key, out var st)) linksByStation[kv.Key] = st.Links;
        }

        var pairs = JumpGateRules.PlanRebuild(linksByStation, out var orphans);
        foreach (var (stationGuid, partnerGuid) in orphans)
        {
            if (StatesByStationGuid.TryGetValue(stationGuid, out var st)) st.RemoveLink(partnerGuid);
            Plugin.Log?.LogWarning($"[JumpGate] Dropped a one-sided link from {stationGuid} to {partnerGuid} (the other outpost is gone).");
        }

        int built = 0;
        foreach (var pair in pairs)
        {
            var a = stations[pair.StationA];
            var b = stations[pair.StationB];
            if (a.system == null || b.system == null) continue;
            if (!string.IsNullOrEmpty(pair.LinkA.GateGuid) && pair.LinkA.GateGuid == pair.LinkB.GateGuid)
                pair.LinkB.GateGuid = string.Empty;

            PlayerJumpGate gateA = null;
            PlayerJumpGate gateB = null;
            try
            {
                gateA = a.system.GetPoiWithId(pair.LinkA.GateGuid) as PlayerJumpGate ?? CreateGate(a, b, pair.LinkA);
                gateB = b.system.GetPoiWithId(pair.LinkB.GateGuid) as PlayerJumpGate ?? CreateGate(b, a, pair.LinkB);
                Wire(gateA, gateB);
                bool open = a.faction == Faction.player && b.faction == Faction.player
                            && a.productionPausedFor <= 0f && b.productionPausedFor <= 0f;
                gateA.SetOpen(open);
                gateB.SetOpen(open);
                built++;
            }
            catch (Exception ex)
            {
                DetachNow(gateA);
                DetachNow(gateB);
                Plugin.Log?.LogError($"[JumpGate] Could not rebuild the link '{a.name}' <-> '{b.name}': {ex.Message}");
            }
        }

        if (built > 0 || orphans.Count > 0)
            Plugin.Log?.LogInfo($"[JumpGate] Rebuilt {built} subspace link(s){(orphans.Count > 0 ? $", dropped {orphans.Count} one-sided link record(s)" : string.Empty)}.");
    }

    /// <summary>
    /// Keeps the vanilla save free of player gates: the gates are never saved, so the player's current location and
    /// waypoints must not name one either. A gate is replaced by the outpost that keeps it (same system), or by any
    /// saved station in that system, or dropped.
    /// </summary>
    public static void RewriteSaveReferences(GamePlayer player, JsonObject data)
    {
        if (player == null || data == null) return;

        if (player.currentPointOfInterest is PlayerJumpGate current)
        {
            var standIn = StandInFor(current);
            data["currentPointOfInterest"] = standIn != null ? (JsonValue)standIn.guid : JsonValue.Null;
        }

        if (player.waypoints != null && player.waypoints.Any(w => w is PlayerJumpGate) && data["waypoints"].IsJsonArray)
        {
            var rewritten = new JsonArray();
            string last = null;
            foreach (var waypoint in player.waypoints)
            {
                string guid = waypoint is PlayerJumpGate gate ? StandInFor(gate)?.guid : waypoint?.guid;
                if (string.IsNullOrEmpty(guid) || guid == last) continue;
                rewritten.Add(guid);
                last = guid;
            }
            data["waypoints"] = rewritten;
        }
    }

    private static MapPointOfInterest StandInFor(PlayerJumpGate gate)
    {
        var owner = FindStation(gate.OwnerStationGuid);
        if (owner != null && owner.system == gate.system) return owner;
        return gate.system?.pointsOfInterest?.FirstOrDefault(p => p != null && p.persistent && p is SpaceStation);
    }

    // =====================================================================
    // Text helpers
    // =====================================================================

    public static string Refused(JumpLinkQuote quote)
    {
        string text = "Cannot link: " + JumpGateRules.Describe(quote.Refusal);
        if (quote.Refusal == JumpLinkRefusal.OutOfRange)
            text += $" ({DescribeHops(quote.SectorHops)} away, range {JumpGateRules.DescribeRange(quote.RangeHops).ToLowerInvariant()})";
        else if (quote.Refusal == JumpLinkRefusal.NotEnoughCredits)
            text += $" (need {GameMath.FormatNumber(quote.Credits)} cr)";
        return text + ".";
    }

    public static string DescribeHops(int hops)
    {
        if (hops < 0) return "no sector route";
        if (hops == 0) return "same sector";
        return hops == 1 ? "1 sector hop" : $"{hops} sector hops";
    }

    private static void Notify(string text, Color color)
    {
        try
        {
            var manager = Singleton<NotificationManager>.Instance;
            if (manager != null) manager.CreateNotification(text).WithColor(color).WithCustomTime(4f);
        }
        catch
        {
            // Notifications are cosmetic; the outcome is also shown in the operations section.
        }
    }

    private static void Verbose(string text)
    {
        if (Cfg?.VerboseLog.Value == true) Plugin.Log?.LogInfo("[JumpGate] " + text);
    }
}

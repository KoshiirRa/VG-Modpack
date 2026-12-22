using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using Behaviour.UI.NotificationAlert;
using Behaviour.Util;
using CustomOutposts.Core;
using CustomOutposts.Depot;
using HarmonyLib;
using Source.Galaxy;
using Source.Galaxy.POI;
using Source.Galaxy.Trade;
using Source.Player;
using Source.Simulation.Story;
using Source.Simulation.World.System;
using Source.Spacestation;
using Source.Util;
using UnityEngine;

namespace CustomOutposts.CommsBeacon;

/// <summary>
/// Game-side logic for the Comms Beacon Outpost: which channels each beacon broadcasts, which sectors they reach
/// (highest tier wins per channel), and the effects the Harmony patches apply: Trade Bay sale bonuses, weaker
/// attackers and reputation (Propaganda), stronger Empire fleets (Fleet Telemetry), and stronger, slower-draining
/// station defence plus attack alerts (Early Warning).
/// </summary>
public static class CommsBeaconService
{
    public const string TypeId = "comms_beacon";
    public const PlayerStationType StationType = (PlayerStationType)106;

    public const string AlertAttackKey = "CommsBeaconEarlyWarningAttack";
    public const string AlertRaidKey = "CommsBeaconEarlyWarningRaid";

    public const float ReputationIntervalSec = 3600f;
    private const long CoverageTtlMs = 2000;

    private static readonly Stopwatch Clock = Stopwatch.StartNew();
    private static readonly Dictionary<string, CommsBeaconState> StatesByStationGuid = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, double> LastAlerts = new(StringComparer.Ordinal);
    private static object _lastKnownSession;

    private static BeaconCoverage _coverage;
    private static object _coverageScope;
    private static long _coverageAtMs;

    private static bool _leaseLookedUp;
    private static MethodInfo _isLeaseSuspended;

    private static readonly Action<long> PayOutTradeCredits = CreatePayOut();

    private static CommsBeaconConfig Cfg => Plugin.CommsBeaconConfig;

    // =====================================================================
    // Identity, placement counts and session
    // =====================================================================

    public static bool IsBeacon(PlayerStation station) => station != null && station.stationType == StationType;

    public static bool IsRaided(PlayerStation station)
    {
        if (station == null) return false;
        if (station.productionPausedFor > 0f) return true;
        var bm = GamePlayer.current?.GetStoryteller<LivingUniverse>()?.battleManager;
        return bm?.GetRaidAt(station.guid) != null;
    }

    /// <summary>True while OutpostLeasing (if installed) has suspended this outpost's lease.</summary>
    public static bool IsLeaseSuspended(PlayerStation station)
    {
        if (station == null) return false;
        if (!_leaseLookedUp)
        {
            _leaseLookedUp = true;
            try
            {
                _isLeaseSuspended = LeasingExclusion.FindApiType()?.GetMethod(
                    "IsLeaseSuspended", BindingFlags.Public | BindingFlags.Static, null,
                    new[] { typeof(PlayerStation), typeof(string).MakeByRefType() }, null);
            }
            catch
            {
                _isLeaseSuspended = null;
            }
        }
        if (_isLeaseSuspended == null) return false;
        try
        {
            var args = new object[] { station, null };
            return _isLeaseSuspended.Invoke(null, args) is bool b && b;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>A beacon broadcasts while you own it, it is not raided and its lease (if leased) is not suspended. It keeps broadcasting while upgrading.</summary>
    public static bool IsActive(PlayerStation station)
        => IsBeacon(station) && station.faction == Faction.player && station.system != null && !IsRaided(station) && !IsLeaseSuspended(station);

    public static int CountInSector(SectorMapData sector)
    {
        if (sector == null) return 0;
        int owned = PlayerStation.GetAllOwned().Count(st => IsBeacon(st) && st.system?.sector == sector);
        int pending = GamePlayer.current?.pendingStationConstructions?
            .Count(p => p != null && p.stationType == StationType && GalaxyMapData.current?.GetSystem(p.systemGuid)?.sector == sector) ?? 0;
        return owned + pending;
    }

    public static int CountEmpireWide()
    {
        int owned = PlayerStation.GetAllOwned().Count(IsBeacon);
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
            LastAlerts.Clear();
            _lastKnownSession = session;
            _coverage = null;
        }
    }

    public static void ClearAllStates()
    {
        StatesByStationGuid.Clear();
        LastAlerts.Clear();
        _lastKnownSession = null;
        _coverage = null;
    }

    public static CommsBeaconState GetOrCreateState(PlayerStation station)
    {
        if (station == null || string.IsNullOrEmpty(station.guid))
            return new CommsBeaconState();

        EnsurePlayerSession(GamePlayer.current);
        if (!StatesByStationGuid.TryGetValue(station.guid, out var state))
        {
            state = new CommsBeaconState();
            StatesByStationGuid[station.guid] = state;
        }
        EnsureInitialized(state);
        return state;
    }

    /// <summary>Read-only lookup (never creates state), for telemetry.</summary>
    public static bool TryGetState(string stationGuid, out CommsBeaconState state)
    {
        if (string.IsNullOrEmpty(stationGuid))
        {
            state = null;
            return false;
        }
        return StatesByStationGuid.TryGetValue(stationGuid, out state);
    }

    public static void SetLoadedStateForSession(object session, string stationGuid, CommsBeaconState state)
    {
        if (string.IsNullOrEmpty(stationGuid)) return;
        EnsureSessionToken(session);
        StatesByStationGuid[stationGuid] = state ?? new CommsBeaconState();
        _coverage = null;
    }

    private static void EnsureInitialized(CommsBeaconState state)
    {
        if (state.Initialized) return;
        state.Initialized = true;
        if (state.Channels.Count == 0)
        {
            var channel = Cfg?.DefaultChannel.Value ?? BeaconChannel.EarlyWarning;
            if (CommsBeaconRules.IsKnown(channel)) state.Channels.Add(channel);
        }
    }

    public static void OnStationRemoved(PlayerStation station)
    {
        if (station == null || string.IsNullOrEmpty(station.guid)) return;
        StatesByStationGuid.Remove(station.guid);
        _coverage = null;
    }

    public static PlayerStation FindStation(string guid)
    {
        if (string.IsNullOrEmpty(guid)) return null;
        return GalaxyMapData.current?.GetPointOfInterest(guid) as PlayerStation;
    }

    // =====================================================================
    // Channels
    // =====================================================================

    public static List<BeaconChannel> GetEffectiveChannels(PlayerStation station)
    {
        if (station == null || Cfg == null) return new List<BeaconChannel>();
        return CommsBeaconRules.EffectiveChannels(GetOrCreateState(station).Channels, Cfg.GetMaxChannels(station.tier));
    }

    public static ChannelToggleResult ToggleChannel(PlayerStation station, BeaconChannel channel, out string message)
    {
        if (!IsBeacon(station) || Cfg == null)
        {
            message = "The beacon is not ready.";
            return ChannelToggleResult.NoSlots;
        }

        var state = GetOrCreateState(station);
        int max = Cfg.GetMaxChannels(station.tier);
        var previous = state.Channels.ToList();
        var result = CommsBeaconRules.Toggle(state.Channels, channel, max);
        string name = CommsBeaconRules.DisplayName(channel);
        switch (result)
        {
            case ChannelToggleResult.Enabled:
                message = $"Now broadcasting {name}.";
                break;
            case ChannelToggleResult.Disabled:
                message = $"{name} switched off.";
                break;
            case ChannelToggleResult.Replaced:
                string old = previous.Count > 0 ? CommsBeaconRules.DisplayName(previous[0]) : "the old channel";
                message = $"Switched from {old} to {name}.";
                break;
            case ChannelToggleResult.Full:
                message = $"All {max} channels are in use; switch one off first.";
                break;
            default:
                message = "This beacon has no channel slots.";
                break;
        }

        if (result != ChannelToggleResult.Full && result != ChannelToggleResult.NoSlots)
        {
            _coverage = null;
            Verbose($"'{station.name}' ({station.system?.name}): {message}");
        }
        return result;
    }

    // =====================================================================
    // Coverage (highest tier wins per channel and sector)
    // =====================================================================

    public static BeaconCoverage GetCoverage()
    {
        var gp = GamePlayer.current;
        var cfg = Cfg;
        if (gp == null || cfg == null) return BeaconCoverage.Empty;
        EnsurePlayerSession(gp);

        long now = Clock.ElapsedMilliseconds;
        if (_coverage != null && ReferenceEquals(_coverageScope, gp) && now - _coverageAtMs < CoverageTtlMs)
            return _coverage;

        BeaconCoverage built;
        try
        {
            built = CommsBeaconRules.BuildCoverage(GetSources(cfg), (sector, hops) => DepotNetworkGraph.GetSectorsWithinHops(sector, hops));
        }
        catch (Exception ex)
        {
            Plugin.Log?.LogWarning($"[CommsBeacon] Could not work out beacon coverage: {ex.Message}");
            built = BeaconCoverage.Empty;
        }
        _coverage = built;
        _coverageScope = gp;
        _coverageAtMs = now;
        return built;
    }

    public static void InvalidateCoverage() => _coverage = null;

    private static List<BeaconSource> GetSources(CommsBeaconConfig cfg)
    {
        var list = new List<BeaconSource>();
        foreach (var st in PlayerStation.GetAllOwned())
        {
            if (!IsBeacon(st) || st.system?.sector == null) continue;
            list.Add(new BeaconSource
            {
                StationGuid = st.guid ?? string.Empty,
                SectorGuid = st.system.sector.guid ?? string.Empty,
                Tier = st.tier,
                RangeHops = cfg.GetRangeHops(st.tier),
                MaxChannels = cfg.GetMaxChannels(st.tier),
                Active = IsActive(st),
                Channels = GetOrCreateState(st).Channels.ToList(),
            });
        }
        return list;
    }

    public static BeaconHit GetHit(BeaconChannel channel, SystemMapData system)
    {
        string sector = system?.sector?.guid;
        if (string.IsNullOrEmpty(sector)) return BeaconHit.None;
        return GetCoverage().Get(channel, sector);
    }

    /// <summary>Names of the sectors <paramref name="station"/> reaches at its tier (home sector first).</summary>
    public static List<string> GetSectorNamesInRange(PlayerStation station)
    {
        var names = new List<string>();
        var home = station?.system?.sector;
        if (home == null || Cfg == null) return names;
        names.Add(home.name);
        foreach (var guid in DepotNetworkGraph.GetSectorsWithinHops(home.guid, Cfg.GetRangeHops(station.tier)))
        {
            if (guid == home.guid) continue;
            var sector = DepotNetworkGraph.GetSectorByGuid(guid);
            if (sector != null) names.Add(sector.name);
        }
        return names;
    }

    /// <summary>For each effective channel of <paramref name="station"/>: in how many of its sectors it is the beacon that counts.</summary>
    public static Dictionary<BeaconChannel, (int winning, int total)> GetChannelReach(PlayerStation station)
    {
        var result = new Dictionary<BeaconChannel, (int, int)>();
        var home = station?.system?.sector;
        if (home == null || Cfg == null) return result;
        var sectors = DepotNetworkGraph.GetSectorsWithinHops(home.guid, Cfg.GetRangeHops(station.tier));
        sectors.Add(home.guid);
        var coverage = GetCoverage();
        foreach (var channel in GetEffectiveChannels(station))
        {
            int winning = sectors.Count(s => coverage.Get(channel, s).StationGuid == station.guid);
            result[channel] = (winning, sectors.Count);
        }
        return result;
    }

    // =====================================================================
    // Effects (called from CommsBeaconPatches)
    // =====================================================================

    /// <summary>Early Warning: station firepower of a system of yours under attack.</summary>
    public static float ApplyStationFirepower(ConquestSystem target, float firepower)
    {
        if (target?.system == null || Cfg == null || target.faction != Faction.player || firepower <= 0f) return firepower;
        var hit = GetHit(BeaconChannel.EarlyWarning, target.system);
        return hit.Covered ? CommsBeaconRules.Boost(firepower, Cfg.GetEarlyWarningFirepowerPct(hit.Tier)) : firepower;
    }

    /// <summary>Early Warning: firepower of an outpost of yours under raid.</summary>
    public static float ApplyRaidFirepower(BattleInstance battle, float firepower)
    {
        if (!IsAttackOnPlayer(battle) || Cfg == null || firepower <= 0f) return firepower;
        var hit = GetHit(BeaconChannel.EarlyWarning, TargetSystem(battle));
        return hit.Covered ? CommsBeaconRules.Boost(firepower, Cfg.GetEarlyWarningFirepowerPct(hit.Tier)) : firepower;
    }

    /// <summary>Early Warning: share of hull lost per off-screen siege or raid round that is kept lost (1 = no change).</summary>
    public static float GetDrainMultiplier(BattleInstance battle)
    {
        if (!IsAttackOnPlayer(battle) || Cfg == null) return 1f;
        var hit = GetHit(BeaconChannel.EarlyWarning, TargetSystem(battle));
        return hit.Covered ? CommsBeaconRules.DrainMultiplier(Cfg.GetEarlyWarningDrainSlowPct(hit.Tier)) : 1f;
    }

    /// <summary>Propaganda: attacker strength in an off-screen battle against a system or outpost of yours.</summary>
    public static float ApplyAttackerStrength(BattleInstance battle, float attackerStrength)
    {
        if (!IsAttackOnPlayer(battle) || Cfg == null || attackerStrength <= 0f) return attackerStrength;
        var hit = GetHit(BeaconChannel.Propaganda, TargetSystem(battle));
        return hit.Covered ? CommsBeaconRules.Weaken(attackerStrength, Cfg.GetPropagandaAttackerPct(hit.Tier)) : attackerStrength;
    }

    /// <summary>Fleet Telemetry: extra battle strength (fraction of points) for an Empire fleet stationed in range.</summary>
    public static float GetFleetStrengthBonus(ConquestFleet fleet)
    {
        if (fleet == null || !fleet.isEmpireFleet || fleet.state == ConquestFleetState.Traveling || Cfg == null) return 0f;
        var hit = GetHit(BeaconChannel.Telemetry, fleet.currentSystem);
        return hit.Covered ? Cfg.GetTelemetryFleetPct(hit.Tier) / 100f : 0f;
    }

    /// <summary>Trade: pays the bonus on a Trade Bay sale that just earned <paramref name="earned"/>.</summary>
    public static void ApplyTradeBonus(TradeRun run, long earned)
    {
        if (run == null || earned <= 0 || Cfg == null) return;
        var home = TradeBay.ResolveStation(run.homeGuid) as PlayerStation;
        if (home == null || home.faction != Faction.player) return;
        var hit = GetHit(BeaconChannel.Trade, home.system);
        if (!hit.Covered) return;

        long bonus = CommsBeaconRules.TradeBonus(earned, Cfg.GetTradeRevenuePct(hit.Tier));
        if (bonus <= 0) return;
        run.earned += bonus;
        PayOutTradeCredits(bonus);
        if (TryGetState(hit.StationGuid, out var state)) state.TotalTradeBonusCredits += bonus;
        Verbose($"Trade bonus {bonus} cr on a {earned} cr sale for '{home.name}' (T{hit.Tier} beacon).");
    }

    private static Action<long> CreatePayOut()
    {
        try
        {
            var method = AccessTools.Method(typeof(TradeBay), "PayOut", new[] { typeof(long) });
            if (method != null) return credits => method.Invoke(null, new object[] { credits });
        }
        catch
        {
            // Fall through to the copy below.
        }
        return credits =>
        {
            var gp = GamePlayer.current;
            if (gp == null || credits <= 0) return;
            gp.credits += credits;
            EmpireIncome.Book(LedgerEntry.TradeBay, credits);
        };
    }

    private static bool IsAttackOnPlayer(BattleInstance battle)
        => battle != null && PlayerAttackCooldown.IsAttackOnPlayer(battle);

    private static SystemMapData TargetSystem(BattleInstance battle)
        => string.IsNullOrEmpty(battle?.targetSystemGuid) ? null : GalaxyMapData.current?.GetSystem(battle.targetSystemGuid);

    // =====================================================================
    // Early Warning alerts
    // =====================================================================

    /// <summary>A Conquest fleet was just sent toward <paramref name="destination"/>. Warns you if it is coming for you in range.</summary>
    public static void OnFleetSent(ConquestFleet fleet, SystemMapData destination, ConquestFleetOrderReason reason)
    {
        var cfg = Cfg;
        var gp = GamePlayer.current;
        if (cfg == null || gp == null || !cfg.EarlyWarningAlerts.Value) return;
        if (fleet?.faction == null || fleet.isEmpireFleet || destination == null) return;

        bool raid;
        if (reason == ConquestFleetOrderReason.Attacking)
        {
            if (destination.faction != Faction.player) return;
            raid = false;
        }
        else if (reason == ConquestFleetOrderReason.Raiding)
        {
            if (fleet.raidTargetOwnerId != Faction.player.identifier) return;
            raid = true;
        }
        else
        {
            return;
        }

        var hit = GetHit(BeaconChannel.EarlyWarning, destination);
        if (!hit.Covered) return;

        double now = gp.elapsedTime;
        double cooldown = cfg.GetAlertCooldownSeconds();
        CommsBeaconRules.PruneAlerts(LastAlerts, now, cooldown);
        if (!CommsBeaconRules.ShouldAlert(LastAlerts, fleet.guid + "|" + destination.guid, now, cooldown)) return;

        string fleetName = fleet.displayName;
        string factionName = fleet.faction.name;
        string eta = CommsBeaconRules.FormatMinutes(fleet.travelDuration);
        string key;
        object[] args;
        if (raid)
        {
            var target = FindStation(fleet.raidTargetGuid) as SpaceStation ?? GalaxyMapData.current?.GetPointOfInterest(fleet.raidTargetGuid) as SpaceStation;
            key = AlertRaidKey;
            args = new object[] { fleetName, factionName, destination.name, target?.name ?? "an outpost", eta };
            EmpireLogBook.PostPlayer(EmpireLogKind.UnderRaid, destination.guid, "@" + key, args);
        }
        else
        {
            key = AlertAttackKey;
            args = new object[] { fleetName, factionName, destination.name, eta };
            EmpireLogBook.PostPlayer(EmpireLogKind.UnderSiege, destination.guid, "@" + key, args);
        }

        if (TryGetState(hit.StationGuid, out var state)) state.TotalAlertsPosted++;
        Notify(Translation.Translate("@" + key, args), ColorHelper.orange75);
        Verbose($"Early warning: {fleetName} ({fleet.faction.identifier}) -> {destination.name} ({(raid ? "raid" : "attack")}), T{hit.Tier} beacon.");
    }

    // =====================================================================
    // Ticks: Propaganda reputation
    // =====================================================================

    public static void Tick(PlayerStation station, float delta)
    {
        var cfg = Cfg;
        if (cfg == null || station == null || delta <= 0f) return;
        var state = GetOrCreateState(station);
        if (!IsActive(station) || !GetEffectiveChannels(station).Contains(BeaconChannel.Propaganda))
            return;

        state.ReputationTimer += delta;
        if (state.ReputationTimer < ReputationIntervalSec) return;
        state.ReputationTimer -= ReputationIntervalSec;
        if (state.ReputationTimer >= ReputationIntervalSec) state.ReputationTimer = 0f;

        try
        {
            GrantReputation(station, state, cfg);
        }
        catch (Exception ex)
        {
            Plugin.Log?.LogWarning($"[CommsBeacon] Propaganda reputation tick failed for '{station.name}': {ex.Message}");
        }
    }

    private static void GrantReputation(PlayerStation station, CommsBeaconState state, CommsBeaconConfig cfg)
    {
        var coverage = GetCoverage();
        var candidates = new List<(string, BeaconHit)>();
        foreach (var kv in coverage.Sectors(BeaconChannel.Propaganda))
        {
            var sector = DepotNetworkGraph.GetSectorByGuid(kv.Key);
            if (sector == null) continue;
            foreach (var system in sector.allSystems)
            {
                var owner = system?.faction;
                if (owner == null || owner == Faction.player) continue;
                candidates.Add((owner.identifier, kv.Value));
            }
        }

        int cap = ReputationLevelExtensions.ReputationThresholds.TryGetValue(cfg.PropagandaReputationCap.Value, out int t) ? t : int.MaxValue;
        foreach (var kv in CommsBeaconRules.ResolveFactionWinners(candidates))
        {
            if (kv.Value.StationGuid != station.guid) continue;
            var faction = Faction.Get(kv.Key);
            if (faction == null || faction == Faction.player || Faction.player.IsEnemy(faction)) continue;

            int gain = CommsBeaconRules.ReputationGain(faction.GetReputation(Faction.player), cfg.GetPropagandaReputation(kv.Value.Tier), cap);
            if (gain <= 0) continue;
            faction.ChangePlayerReputation(gain);
            state.TotalReputationGranted += gain;
            Verbose($"Propaganda: +{gain} reputation with {faction.identifier} from '{station.name}' (T{kv.Value.Tier}).");
        }
    }

    // =====================================================================
    // Text helpers
    // =====================================================================

    private static void Notify(string text, Color color)
    {
        try
        {
            var manager = Singleton<NotificationManager>.Instance;
            if (manager != null) manager.CreateNotification(text).WithColor(color).WithCustomTime(6f).Show();
        }
        catch
        {
            // Notifications are cosmetic; the Empire Log has the alert.
        }
    }

    private static void Verbose(string text)
    {
        if (Cfg?.VerboseLog.Value == true) Plugin.Log?.LogInfo("[CommsBeacon] " + text);
    }
}

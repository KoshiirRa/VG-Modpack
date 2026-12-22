using System;
using System.Collections.Generic;
using System.Linq;
using Behavior.UI.GalaxyMap;
using Behaviour.UI.NotificationAlert;
using Behaviour.Util;
using LightJson;
using Source.Galaxy;
using Source.Galaxy.POI;
using Source.Galaxy.Trade;
using Source.Player;
using Source.Spacestation;
using Source.Util;

namespace OutpostLeasing
{
    public static class LeaseManager
    {
        public const string JsonKeyTurnkey = "outpostLeasingTurnkey";
        public const string JsonKeyHostFaction = "outpostLeasingHostFaction";

        public const string JsonKeyUpkeepElapsed = "outpostLeasingUpkeepElapsed";
        public const string JsonKeyLowCredit = "outpostLeasingLowCreditSuspended";

        /// <summary>Lease state for one loaded save. Station GUIDs are only unique within a save.</summary>
        private sealed class LeaseState
        {
            public readonly HashSet<string> TurnkeyGuids = new HashSet<string>(StringComparer.Ordinal);
            public readonly Dictionary<string, string> TurnkeyHostFactions = new Dictionary<string, string>(StringComparer.Ordinal);
            public readonly Dictionary<string, float> UpkeepTimers = new Dictionary<string, float>(StringComparer.Ordinal);
            public readonly HashSet<string> LowCreditSuspended = new HashSet<string>(StringComparer.Ordinal);
        }

        // GamePlayer.current is already the new player while its stations load, so ReadLeaseJson fills the new state.
        private static readonly PerSession<LeaseState> States = new PerSession<LeaseState>(() => new LeaseState());
        private static LeaseState State => States.For(GamePlayer.current);
        private static HashSet<string> TurnkeyGuids => State.TurnkeyGuids;
        private static Dictionary<string, string> TurnkeyHostFactions => State.TurnkeyHostFactions;
        private static Dictionary<string, float> UpkeepTimers => State.UpkeepTimers;
        private static HashSet<string> LowCreditSuspended => State.LowCreditSuspended;

        public static bool IsAlliedLeasableSystem(SystemMapData system)
        {
            if (Plugin.Settings == null || !Plugin.Settings.Enabled.Value) return false;
            if (system == null || system.faction == null || system.faction == Faction.player) return false;
            if (system.pocketSystem || system.isReservedSlot) return false;
            if (system.sector != null && system.sector.quadrant == SectorMapData.quadrantPrologue) return false;
            if (!ConquestScope.AllowsStations(system)) return false;
            if (system.faction.IsEnemy(Faction.player)) return false;
            return GetAllowedLeasedSlots(system) > 0;
        }

        public static int GetAllowedLeasedSlots(SystemMapData system)
        {
            if (Plugin.Settings == null || !Plugin.Settings.Enabled.Value) return 0;
            if (system?.faction == null || system.faction == Faction.player) return 0;
            if (system.faction.IsEnemy(Faction.player)) return 0;

            if (system.faction.ReputationIsAtLeast(Plugin.Settings.MinReputationTwoSlots.Value, Faction.player))
            {
                return 2;
            }
            if (system.faction.ReputationIsAtLeast(Plugin.Settings.MinReputationOneSlot.Value, Faction.player))
            {
                return 1;
            }
            return 0;
        }

        public static int CountPlayerLeasedInSystem(SystemMapData system)
        {
            if (system == null) return 0;
            int pending = GamePlayer.current?.pendingStationConstructions?
                .Count(p => p != null && p.systemGuid == system.guid) ?? 0;
            return PlayerStation.CountIn(system) + pending;
        }

        public static List<SystemMapData> GetAllSystemsWithLeasedOutposts()
        {
            var result = new List<SystemMapData>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var galaxy = GalaxyMapData.current;
            if (galaxy == null) return result;

            foreach (var ps in PlayerStation.GetAllOwned())
            {
                if (ps != null && IsLeasedStation(ps) && ps.system != null && seen.Add(ps.system.guid))
                {
                    result.Add(ps.system);
                }
            }

            var pending = GamePlayer.current?.pendingStationConstructions;
            if (pending != null)
            {
                foreach (var p in pending)
                {
                    if (p == null || string.IsNullOrEmpty(p.systemGuid)) continue;
                    var sys = galaxy.GetSystem(p.systemGuid);
                    if (sys != null && sys.faction != Faction.player && seen.Add(sys.guid))
                    {
                        result.Add(sys);
                    }
                }
            }

            result.Sort((a, b) => string.Compare(a.name, b.name, StringComparison.OrdinalIgnoreCase));
            return result;
        }

        public static long GetTotalLeasedUpkeepPerHour()
        {
            long total = 0L;
            foreach (var ps in PlayerStation.GetAllOwned())
            {
                if (ps != null && IsLeasedStation(ps) && !IsLeaseSuspended(ps, out _))
                {
                    total += GetUpkeepPerHour(ps);
                }
            }
            return total;
        }

        public static bool IsLeasedStation(PlayerStation station)
        {
            if (station == null || station.faction != Faction.player) return false;
            if (station.system == null) return false;
            return station.system.faction != null && station.system.faction != Faction.player;
        }

        public static bool IsTurnkeyLeased(PlayerStation station)
        {
            return station != null && !string.IsNullOrEmpty(station.guid) && TurnkeyGuids.Contains(station.guid);
        }

        public static long GetUpkeepPerHour(PlayerStation station)
        {
            if (station == null || Plugin.Settings == null) return 0L;
            long baseUpkeep = Plugin.Settings.GetSlotUpkeepPerHour(station.tier);
            if (IsTurnkeyLeased(station))
            {
                float mult = Math.Max(1.0f, Plugin.Settings.TurnkeyLeaseMultiplier.Value);
                return (long)Math.Round(baseUpkeep * mult);
            }
            return baseUpkeep;
        }

        public static long GetTurnkeyUpkeepPerHour(FactionStation npcStation)
        {
            if (npcStation == null || Plugin.Settings == null) return 0L;
            long baseUpkeep = Plugin.Settings.GetSlotUpkeepPerHour(npcStation.tier);
            float mult = Math.Max(1.0f, Plugin.Settings.TurnkeyLeaseMultiplier.Value);
            return (long)Math.Round(baseUpkeep * mult);
        }

        public static string GetLocalizedHostFactionName(PlayerStation station)
        {
            string raw = station?.system?.faction?.name;
            if (string.IsNullOrEmpty(raw)) return "Unknown";
            return raw.StartsWith("@", StringComparison.Ordinal) ? (Translation.Translate(raw) ?? raw) : raw;
        }

        public static bool IsLeaseSuspended(PlayerStation station, out string reason)
        {
            reason = string.Empty;
            if (!IsLeasedStation(station)) return false;

            var settings = Plugin.Settings;
            if (settings == null || !settings.Enabled.Value) return false;

            Faction host = station.system.faction;
            if (host == null)
            {
                reason = "System control lost";
                return true;
            }

            if (host.IsEnemy(Faction.player))
            {
                reason = $"Hostile system ({GetLocalizedHostFactionName(station)})";
                return true;
            }

            // Grandfathering: staying at least MinReputationOneSlot keeps all existing leased outposts active
            if (!host.ReputationIsAtLeast(settings.MinReputationOneSlot.Value, Faction.player))
            {
                reason = $"Standing below {settings.MinReputationOneSlot.Value}";
                return true;
            }

            if (!string.IsNullOrEmpty(station.guid) && LowCreditSuspended.Contains(station.guid))
            {
                reason = "Credits below lease reserve";
                return true;
            }

            return false;
        }

        public static bool TickUpkeepAndCheckSuspended(PlayerStation station, float delta)
        {
            if (!IsLeasedStation(station)) return false;

            var settings = Plugin.Settings;
            if (settings == null || !settings.Enabled.Value) return false;

            string guid = station.guid;
            if (string.IsNullOrEmpty(guid)) return false;

            // Check non-credit suspension reasons first (hostile takeover / standing drop)
            Faction host = station.system?.faction;
            if (host == null || host.IsEnemy(Faction.player) || !host.ReputationIsAtLeast(settings.MinReputationOneSlot.Value, Faction.player))
            {
                return true;
            }

            var gp = GamePlayer.current;
            if (gp == null) return false;

            float interval = Math.Max(60f, settings.UpkeepBillingIntervalSeconds.Value);
            long upkeepPerHour = GetUpkeepPerHour(station);
            long periodCost = upkeepPerHour > 0L ? Math.Max(1L, (long)Math.Round(upkeepPerHour * (interval / 3600.0))) : 0L;
            long reserve = Math.Max(0L, settings.LeaseCreditReserve.Value);

            // Auto-resume if previously suspended for low credits and player now has enough
            if (LowCreditSuspended.Contains(guid))
            {
                if (periodCost == 0L || gp.credits - periodCost >= reserve)
                {
                    LowCreditSuspended.Remove(guid);
                    if (settings.VerboseLog.Value)
                    {
                        Plugin.Log?.LogInfo($"[OutpostLeasing] Resumed leased outpost '{station.name}' (credits recovered).");
                    }
                }
                else
                {
                    return true;
                }
            }

            if (periodCost <= 0L) return false;

            // Time past a bill carries into the next period; one long tick bills at most a bounded number of periods.
            float elapsed = (UpkeepTimers.TryGetValue(guid, out float prev) ? prev : 0f) + Math.Max(0f, delta);
            int due = LeaseBilling.TakeDuePeriods(ref elapsed, interval, LeaseBilling.MaxCatchUpPeriods, out int forgiven);
            if (forgiven > 0 && settings.VerboseLog.Value)
            {
                Plugin.Log?.LogInfo($"[OutpostLeasing] Skipped {forgiven} overdue upkeep period(s) for '{station.name}' after a long pause.");
            }
            for (int i = 0; i < due; i++)
            {
                if (gp.credits - periodCost >= reserve && gp.CanAfford(periodCost))
                {
                    gp.RemoveCredits(periodCost, "Stations");
                    if (settings.VerboseLog.Value)
                    {
                        Plugin.Log?.LogInfo($"[OutpostLeasing] Billed {periodCost:N0} cr lease upkeep for '{station.name}' ({(IsTurnkeyLeased(station) ? "Turnkey" : "Slot")}, {upkeepPerHour:N0}/hr).");
                    }
                }
                else
                {
                    LowCreditSuspended.Add(guid);
                    Plugin.Log?.LogInfo($"[OutpostLeasing] Suspended leased outpost '{station.name}': credits below lease reserve ({reserve:N0} cr).");
                    UpkeepTimers[guid] = 0f;
                    return true;
                }
            }

            UpkeepTimers[guid] = elapsed;
            return false;
        }

        public static FactionStation FindBuyoutCandidate(SystemMapData system)
        {
            if (system == null) return null;
            return system.GetPointsOfInterest<FactionStation>()
                .Where(fs => fs != null
                    && !fs.wrecked
                    && fs.faction != Faction.player
                    && fs.stationType != PlayerStationType.Defense
                    && !ReferenceEquals(MapPointOfInterest.currentOrNext, fs))
                .OrderBy(fs => fs.tier)
                .FirstOrDefault();
        }

        public static bool CanBuyOutOrTurnkeyInSystem(SystemMapData system, out FactionStation candidate)
        {
            candidate = null;
            if (!IsAlliedLeasableSystem(system)) return false;
            if (CountPlayerLeasedInSystem(system) >= GetAllowedLeasedSlots(system)) return false;
            candidate = FindBuyoutCandidate(system);
            return candidate != null;
        }

        public static bool ExecuteSlotBuyout(SystemMapData system, FactionStation npcStation)
        {
            if (system == null || npcStation == null || Plugin.Settings == null) return false;
            if (!IsAlliedLeasableSystem(system)) return false;
            if (CountPlayerLeasedInSystem(system) >= GetAllowedLeasedSlots(system)) return false;
            if (npcStation.stationType == PlayerStationType.Defense || npcStation.wrecked) return false;

            var gp = GamePlayer.current;
            if (gp == null) return false;

            long fee = Plugin.Settings.GetBuyoutFee(npcStation.tier);
            if (!gp.CanAfford(fee))
            {
                Singleton<NotificationManager>.Instance?
                    .CreateNotification($"Need {GameMath.FormatNumber(fee)} credits to buy out {npcStation.name}.")
                    .WithColor(ColorHelper.reddish)
                    .WithCustomTime(3f)
                    .Show();
                return false;
            }

            gp.RemoveCredits(fee, "Stations");
            CleanupNpcStationLinks(npcStation);
            string vacatedName = npcStation.name;
            system.RemovePointOfInterest(npcStation);
            EmpireHoldings.NotifyChanged();

            Plugin.Log?.LogInfo($"[OutpostLeasing] Bought out NPC outpost '{vacatedName}' (T{npcStation.tier}) in '{system.name}' for {fee:N0} cr.");
            Singleton<NotificationManager>.Instance?
                .CreateNotification($"Bought out {vacatedName} for {GameMath.FormatNumber(fee)} cr — slot open!")
                .WithColor(ColorHelper.greenish)
                .WithCustomTime(3f)
                .Show();

            PlayerStationBuildPopup.Show(system);
            return true;
        }

        public static bool ExecuteTurnkeyLease(FactionStation npcStation)
        {
            if (npcStation == null || npcStation.system == null || Plugin.Settings == null) return false;
            SystemMapData system = npcStation.system;
            if (!IsAlliedLeasableSystem(system)) return false;
            if (CountPlayerLeasedInSystem(system) >= GetAllowedLeasedSlots(system)) return false;
            if (npcStation.stationType == PlayerStationType.Defense || npcStation.wrecked) return false;

            string hostId = npcStation.faction?.identifier ?? system.faction?.identifier ?? string.Empty;
            string stationName = npcStation.name;
            int tier = npcStation.tier;

            CleanupNpcStationLinks(npcStation);

            var ps = new PlayerStation
            {
                stationType = npcStation.stationType,
                tier = npcStation.tier,
                tradeGood = null,
                prosperity = npcStation.prosperity
            };

            system.AddSpaceStation(new HashSet<SpaceStationFacility>(), npcStation.position, Faction.player, stationName, ps);
            ps.materialStorage?.Clear();
            ps.constructionJobs?.Clear();
            ps.refinery?.jobs?.Clear();
            ps.forge?.jobs?.Clear();
            system.RemovePointOfInterest(npcStation);

            if (!string.IsNullOrEmpty(ps.guid))
            {
                TurnkeyGuids.Add(ps.guid);
                TurnkeyHostFactions[ps.guid] = hostId;
            }

            EmpireHoldings.NotifyChanged();

            long upkeepHr = GetUpkeepPerHour(ps);
            Plugin.Log?.LogInfo($"[OutpostLeasing] Turnkey-leased NPC outpost '{stationName}' (T{tier} {ps.stationType}) in '{system.name}' at {upkeepHr:N0} cr/hr.");
            Singleton<NotificationManager>.Instance?
                .CreateNotification($"Leased {stationName} (T{tier} {ps.stationType}) · {GameMath.FormatNumber(upkeepHr)} cr/hr")
                .WithColor(ColorHelper.greenish)
                .WithCustomTime(4f)
                .Show();

            return true;
        }

        public static bool TerminateTurnkeyLease(PlayerStation station)
        {
            if (station == null || station.system == null || !IsTurnkeyLeased(station)) return false;
            SystemMapData system = station.system;

            Faction returnOwner = system.faction;
            if (returnOwner == null || returnOwner == Faction.player)
            {
                if (TurnkeyHostFactions.TryGetValue(station.guid, out string hostId) && !string.IsNullOrEmpty(hostId))
                {
                    returnOwner = Faction.Get(hostId);
                }
            }

            // Clean up player routes & claims touching this station
            foreach (CargoRoute route in StationTrade.GetRoutesTouching(station).ToList())
            {
                route.owner?.RemoveRoute(route);
            }
            if (!string.IsNullOrEmpty(station.claimPoiGuid))
            {
                StationClaim.Abandon(station);
            }

            string name = station.name;
            if (returnOwner != null && returnOwner != Faction.player)
            {
                var returned = new FactionStation
                {
                    stationType = station.stationType,
                    tier = station.tier,
                    tradeGood = station.tradeGood,
                    prosperity = station.prosperity
                };
                system.AddSpaceStation(new HashSet<SpaceStationFacility>(), station.position, returnOwner, name, returned);
            }

            TurnkeyGuids.Remove(station.guid);
            TurnkeyHostFactions.Remove(station.guid);
            UpkeepTimers.Remove(station.guid);
            LowCreditSuspended.Remove(station.guid);

            system.RemovePointOfInterest(station);
            EmpireHoldings.NotifyChanged();

            Plugin.Log?.LogInfo($"[OutpostLeasing] Terminated turnkey lease for '{name}' in '{system.name}' (returned to host faction, no salvage refund).");
            Singleton<NotificationManager>.Instance?
                .CreateNotification($"Ended turnkey lease on {name} — returned to host faction.")
                .WithColor(ColorHelper.greenish)
                .WithCustomTime(3f)
                .Show();

            return true;
        }

        public static void WriteLeaseJson(PlayerStation station, JsonObject data)
        {
            if (station == null || data == null || string.IsNullOrEmpty(station.guid)) return;
            if (TurnkeyGuids.Contains(station.guid))
            {
                data[JsonKeyTurnkey] = true;
                if (TurnkeyHostFactions.TryGetValue(station.guid, out string hostId) && !string.IsNullOrEmpty(hostId))
                {
                    data[JsonKeyHostFaction] = hostId;
                }
            }
            // Billing progress and a low-credit suspension belong to this save, so they are saved with the station.
            if (UpkeepTimers.TryGetValue(station.guid, out float elapsed) && elapsed > 0f)
            {
                data[JsonKeyUpkeepElapsed] = elapsed;
            }
            if (LowCreditSuspended.Contains(station.guid))
            {
                data[JsonKeyLowCredit] = true;
            }
        }

        public static void ReadLeaseJson(PlayerStation station, JsonObject data)
        {
            if (station == null || data == null || string.IsNullOrEmpty(station.guid)) return;
            if (data[JsonKeyTurnkey].IsBoolean && data[JsonKeyTurnkey].AsBoolean)
            {
                TurnkeyGuids.Add(station.guid);
                if (data[JsonKeyHostFaction].IsString && !string.IsNullOrWhiteSpace(data[JsonKeyHostFaction].AsString))
                {
                    TurnkeyHostFactions[station.guid] = data[JsonKeyHostFaction].AsString;
                }
            }
            if (data[JsonKeyUpkeepElapsed].IsNumber)
            {
                UpkeepTimers[station.guid] = LeaseBilling.SanitizeSaved(data[JsonKeyUpkeepElapsed].AsNumber);
            }
            if (data[JsonKeyLowCredit].IsBoolean && data[JsonKeyLowCredit].AsBoolean)
            {
                LowCreditSuspended.Add(station.guid);
            }
        }

        private static void CleanupNpcStationLinks(FactionStation npcStation)
        {
            try
            {
                foreach (CargoRoute route in StationTrade.GetRoutesTouching(npcStation).ToList())
                {
                    route.owner?.RemoveRoute(route);
                }
                if (!string.IsNullOrEmpty(npcStation.claimPoiGuid))
                {
                    StationClaim.Abandon(npcStation);
                }
            }
            catch { }
        }
    }
}

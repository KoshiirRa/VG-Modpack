using System;
using System.Collections.Generic;
using Behaviour.Gameplay;
using Behaviour.Item;
using Behaviour.Item.Usable;
using Behaviour.Managers;
using Behaviour.UI;
using Behaviour.UI.Spacestation;
using Behaviour.Util;
using LightJson;
using Source.Galaxy;
using Source.Galaxy.POI;
using Source.Item;
using Source.Player;
using Source.SpaceShip;

namespace EchoEnhanced.Exploration
{
    public sealed class AutoExplorer
    {
        private readonly EchoEnhancedConfig _config;
        private readonly BepInEx.Configuration.ConfigFile _configFile;

        private bool _dedicatedRunActive;
        private bool _expectedEchoActive;
        private SystemMapData _lastObservedSystem;
        private bool _lastObservedSystemWasUndiscovered;
        private SpaceStation _lastHandledDockedStation;
        private SpaceStation _waitingDockedStation;
        private float _waitingDockedStartTime;

        public bool IsDedicatedRunActive => _dedicatedRunActive;
        public int SessionSystemsDiscovered { get; private set; }
        public int SessionFuelCellsAdded { get; private set; }
        public string LastTargetSystem { get; private set; } = string.Empty;
        public string LastTargetPoi { get; private set; } = string.Empty;
        public int LastTargetJumps { get; private set; }
        public string LastAction { get; private set; } = "Idle";
        public string LastRefuelSummary { get; private set; } = string.Empty;

        public AutoExplorer(EchoEnhancedConfig config, BepInEx.Configuration.ConfigFile configFile = null)
        {
            _config = config;
            _configFile = configFile;
        }

        public bool IsPassiveFallbackEnabled()
        {
            return _config != null
                && _config.Enabled.Value
                && _config.ExplorePassiveFallbackEnabled.Value
                && GamePlayer.current?.autopilotSettings != null
                && !GamePlayer.current.autopilotSettings.noTravel;
        }

        public bool ReturnHomeOnComplete => _config != null && _config.ExploreReturnHomeOnComplete.Value;

        public JsonObject GetStatusObject()
        {
            ComputeScopeCounts(out int totalInScope, out int discoveredInScope, out int unvisitedInScope, out int unlockableGatesInScope);
            int cargoFuel = CountCargoWarpFuelCells(GamePlayer.current?.currentSpaceShip?.cargo);

            return new JsonObject
            {
                { "dedicatedRunActive", _dedicatedRunActive },
                { "passiveFallbackEnabled", _config.ExplorePassiveFallbackEnabled.Value },
                { "dockAtSafeStations", _config.ExploreDockAtSafeStations.Value },
                { "topOffWarpFuel", _config.ExploreTopOffWarpFuel.Value },
                { "warpFuelTargetCells", _config.ExploreWarpFuelTargetCells.Value },
                { "warpFuelMinCreditsReserve", (double)_config.ExploreWarpFuelMinCreditsReserve.Value },
                { "maxJumps", _config.ExploreMaxJumps.Value },
                { "sameSectorOnly", _config.ExploreSameSectorOnly.Value },
                { "skipHostileSystems", _config.ExploreSkipHostileSystems.Value },
                { "minSystemLevel", _config.ExploreMinSystemLevel.Value },
                { "maxSystemLevel", _config.ExploreMaxSystemLevel.Value },
                { "maxLevelAboveCurrent", _config.ExploreMaxLevelAboveCurrent.Value },
                { "returnHomeOnComplete", _config.ExploreReturnHomeOnComplete.Value },
                { "unlockGatesWithPass", _config.ExploreUnlockGatesWithPass.Value },
                { "verboseLog", _config.ExploreVerboseLog.Value },
                { "totalInScope", totalInScope },
                { "discoveredInScope", discoveredInScope },
                { "unvisitedInScope", unvisitedInScope },
                { "unlockableGatesInScope", unlockableGatesInScope },
                { "sessionSystemsDiscovered", SessionSystemsDiscovered },
                { "sessionFuelCellsAdded", SessionFuelCellsAdded },
                { "currentCargoFuelCells", cargoFuel },
                { "lastTargetSystem", LastTargetSystem ?? string.Empty },
                { "lastTargetPoi", LastTargetPoi ?? string.Empty },
                { "lastTargetJumps", LastTargetJumps },
                { "lastAction", LastAction ?? string.Empty },
                { "lastRefuelSummary", LastRefuelSummary ?? string.Empty }
            };
        }

        public string UpdateConfigJson(string body)
        {
            try
            {
                JsonValue parsed = JsonValue.Parse(string.IsNullOrWhiteSpace(body) ? "{}" : body);
                if (!parsed.IsJsonObject)
                {
                    return new JsonObject { { "ok", false }, { "error", "Expected JSON object." } }.ToString();
                }

                JsonObject obj = parsed.AsJsonObject;
                if (obj.ContainsKey("passiveFallbackEnabled") && obj["passiveFallbackEnabled"].IsBoolean)
                    _config.ExplorePassiveFallbackEnabled.Value = obj["passiveFallbackEnabled"].AsBoolean;
                if (obj.ContainsKey("dockAtSafeStations") && obj["dockAtSafeStations"].IsBoolean)
                    _config.ExploreDockAtSafeStations.Value = obj["dockAtSafeStations"].AsBoolean;
                if (obj.ContainsKey("topOffWarpFuel") && obj["topOffWarpFuel"].IsBoolean)
                    _config.ExploreTopOffWarpFuel.Value = obj["topOffWarpFuel"].AsBoolean;
                if (obj.ContainsKey("warpFuelTargetCells") && obj["warpFuelTargetCells"].IsNumber)
                    _config.ExploreWarpFuelTargetCells.Value = Math.Max(1, Math.Min(100, obj["warpFuelTargetCells"].AsInteger));
                if (obj.ContainsKey("warpFuelMinCreditsReserve") && obj["warpFuelMinCreditsReserve"].IsNumber)
                    _config.ExploreWarpFuelMinCreditsReserve.Value = Math.Max(0L, (long)obj["warpFuelMinCreditsReserve"].AsNumber);
                if (obj.ContainsKey("maxJumps") && obj["maxJumps"].IsNumber)
                    _config.ExploreMaxJumps.Value = Math.Max(0, Math.Min(100, obj["maxJumps"].AsInteger));
                if (obj.ContainsKey("sameSectorOnly") && obj["sameSectorOnly"].IsBoolean)
                    _config.ExploreSameSectorOnly.Value = obj["sameSectorOnly"].AsBoolean;
                if (obj.ContainsKey("skipHostileSystems") && obj["skipHostileSystems"].IsBoolean)
                    _config.ExploreSkipHostileSystems.Value = obj["skipHostileSystems"].AsBoolean;
                if (obj.ContainsKey("minSystemLevel") && obj["minSystemLevel"].IsNumber)
                    _config.ExploreMinSystemLevel.Value = Math.Max(0, obj["minSystemLevel"].AsInteger);
                if (obj.ContainsKey("maxSystemLevel") && obj["maxSystemLevel"].IsNumber)
                    _config.ExploreMaxSystemLevel.Value = Math.Max(0, obj["maxSystemLevel"].AsInteger);
                if (obj.ContainsKey("maxLevelAboveCurrent") && obj["maxLevelAboveCurrent"].IsNumber)
                    _config.ExploreMaxLevelAboveCurrent.Value = Math.Max(0, obj["maxLevelAboveCurrent"].AsInteger);
                if (obj.ContainsKey("returnHomeOnComplete") && obj["returnHomeOnComplete"].IsBoolean)
                    _config.ExploreReturnHomeOnComplete.Value = obj["returnHomeOnComplete"].AsBoolean;
                if (obj.ContainsKey("unlockGatesWithPass") && obj["unlockGatesWithPass"].IsBoolean)
                    _config.ExploreUnlockGatesWithPass.Value = obj["unlockGatesWithPass"].AsBoolean;
                if (obj.ContainsKey("verboseLog") && obj["verboseLog"].IsBoolean)
                    _config.ExploreVerboseLog.Value = obj["verboseLog"].AsBoolean;

                _configFile?.Save();

                return new JsonObject
                {
                    { "ok", true },
                    { "exploration", GetStatusObject() }
                }.ToString();
            }
            catch (Exception ex)
            {
                return new JsonObject { { "ok", false }, { "error", ex.Message } }.ToString();
            }
        }

        public string StartDedicatedRunJson()
        {
            var gp = GamePlayer.current;
            if (gp == null || SystemMapData.current == null)
            {
                return new JsonObject
                {
                    { "ok", false },
                    { "error", "No active game session." }
                }.ToString();
            }

            if (gp.autopilotSettings != null && gp.autopilotSettings.noTravel)
            {
                return new JsonObject
                {
                    { "ok", false },
                    { "error", "ECHO 'No Travel' is enabled in-game. Disable 'No Travel' before starting an Exploration Run." }
                }.ToString();
            }

            _dedicatedRunActive = true;
            _expectedEchoActive = true;
            _waitingDockedStation = null;
            LastAction = "Dedicated Exploration Run started";

            if (!gp.autoPlay)
            {
                gp.autoPlay = true;
            }

            try
            {
                IdleManager.DelayIdleActivities(0f);
                IdleManager.ForceImmediateActivityCheck();
            }
            catch { }

            Plugin.Log?.LogInfo("[Explore] Dedicated Exploration Run started.");

            return new JsonObject
            {
                { "ok", true },
                { "exploration", GetStatusObject() }
            }.ToString();
        }

        public string StopDedicatedRunJson(string reason = "Stopped by user")
        {
            bool wasActive = _dedicatedRunActive;
            _dedicatedRunActive = false;
            _expectedEchoActive = false;
            _waitingDockedStation = null;
            LastAction = string.IsNullOrWhiteSpace(reason) ? "Stopped" : reason;

            if (wasActive)
            {
                Plugin.Log?.LogInfo($"[Explore] Dedicated Exploration Run stopped ({LastAction}).");
            }

            return new JsonObject
            {
                { "ok", true },
                { "exploration", GetStatusObject() }
            }.ToString();
        }

        public bool ToggleDedicatedRun()
        {
            if (_dedicatedRunActive)
            {
                StopDedicatedRunJson("Stopped via hotkey");
                return false;
            }

            StartDedicatedRunJson();
            return _dedicatedRunActive;
        }

        public void TickState()
        {
            var gp = GamePlayer.current;
            var currentSystem = SystemMapData.current;

            if (gp == null || currentSystem == null)
            {
                if (_dedicatedRunActive)
                {
                    StopDedicatedRunJson("Exited game session");
                }
                _lastObservedSystem = null;
                _lastObservedSystemWasUndiscovered = false;
                _lastHandledDockedStation = null;
                _waitingDockedStation = null;
                return;
            }

            // If player manually turned off ECHO while a Dedicated Run was active, stop the run cleanly.
            if (_dedicatedRunActive && _expectedEchoActive && !gp.autoPlay)
            {
                StopDedicatedRunJson("ECHO disabled by player");
            }

            // Track newly discovered systems during this session
            if (!ReferenceEquals(currentSystem, _lastObservedSystem))
            {
                bool wasTarget = !string.IsNullOrEmpty(LastTargetSystem)
                    && string.Equals(currentSystem.name, LastTargetSystem, StringComparison.Ordinal);

                if (_lastObservedSystem != null && (wasTarget || !currentSystem.isDiscovered))
                {
                    if (wasTarget && (_dedicatedRunActive || IsPassiveFallbackEnabled()))
                    {
                        SessionSystemsDiscovered++;
                        LastAction = $"Discovered {currentSystem.name}";
                    }
                }

                _lastObservedSystem = currentSystem;
                _lastObservedSystemWasUndiscovered = !currentSystem.isDiscovered;
            }
            else if (_lastObservedSystemWasUndiscovered && currentSystem.isDiscovered)
            {
                _lastObservedSystemWasUndiscovered = false;
                if (_dedicatedRunActive || IsPassiveFallbackEnabled())
                {
                    SessionSystemsDiscovered++;
                    LastAction = $"Discovered {currentSystem.name}";
                }
            }

            // Clear dock tracking once we leave a station
            var currentStation = SpaceStationInterior.instance != null ? (MapPointOfInterest.current as SpaceStation) : null;
            if (currentStation == null)
            {
                _lastHandledDockedStation = null;
                _waitingDockedStation = null;
            }
        }

        public bool ShouldWaitAtDockedStation(SpaceStation station)
        {
            if (station == null) return false;
            if (ReferenceEquals(station, _lastHandledDockedStation)) return false;

            float now = UnityEngine.Time.realtimeSinceStartup;
            if (!ReferenceEquals(station, _waitingDockedStation))
            {
                _waitingDockedStation = station;
                _waitingDockedStartTime = now;
                return true;
            }

            // Safety valve: never stall more than 4 seconds waiting for dock handlers
            if (now - _waitingDockedStartTime > 4.0f)
            {
                _lastHandledDockedStation = station;
                _waitingDockedStation = null;
                return false;
            }

            return true;
        }

        public void MarkStationDockedHandled(SpaceStation station)
        {
            if (station == null) return;
            _lastHandledDockedStation = station;
            if (ReferenceEquals(_waitingDockedStation, station))
            {
                _waitingDockedStation = null;
            }
        }

        public int OnDockedAtStation(SpaceStation station)
        {
            if (station == null) return 0;

            int added = 0;
            try
            {
                if (_config.ExploreTopOffWarpFuel.Value && (_dedicatedRunActive || _config.ExplorePassiveFallbackEnabled.Value))
                {
                    added = TopOffWarpFuel(station);
                }
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"[Explore] Warp fuel top-off failed at {station.name}: {ex.Message}");
            }
            finally
            {
                MarkStationDockedHandled(station);
            }

            return added;
        }

        public int TopOffWarpFuel(SpaceStation station)
        {
            var gp = GamePlayer.current;
            var cargo = gp?.currentSpaceShip?.cargo;
            if (gp == null || cargo == null) return 0;

            int targetCells = Math.Max(1, _config.ExploreWarpFuelTargetCells.Value);
            int currentCells = CountCargoWarpFuelCells(cargo);
            int needed = targetCells - currentCells;
            if (needed <= 0)
            {
                if (_config.ExploreVerboseLog.Value)
                {
                    Plugin.Log?.LogInfo($"[Explore] Warp fuel already topped off ({currentCells}/{targetCells} cells).");
                }
                return 0;
            }

            int fromArmory = 0;
            int fromShop = 0;
            long creditsSpent = 0L;

            // 1. Pull from Armory / globalInventory first (prefer highest rarity)
            if (gp.globalInventory?.items != null && needed > 0)
            {
                var armoryFuel = CollectWarpFuelEntries(gp.globalInventory.items);
                for (int i = 0; i < armoryFuel.Count && needed > 0; i++)
                {
                    var entry = armoryFuel[i];
                    while (needed > 0 && entry.count > 0)
                    {
                        if (cargo.IsFull(entry.item.m3)) break;
                        InventoryItemType itemType = entry.item;
                        gp.globalInventory.Remove(entry, 1);
                        cargo.Add(itemType, 1);
                        fromArmory++;
                        needed--;
                    }
                }
            }

            // 2. Buy remaining cells from station store (credits only, respecting reserve, rep, level, and cargo m3)
            if (needed > 0 && station?.shopInventory?.items != null)
            {
                long minReserve = Math.Max(0L, _config.ExploreWarpFuelMinCreditsReserve.Value);
                var shopFuel = CollectWarpFuelEntries(station.shopInventory.items);
                for (int i = 0; i < shopFuel.Count && needed > 0; i++)
                {
                    var entry = shopFuel[i];
                    while (needed > 0 && entry.count > 0)
                    {
                        if (cargo.IsFull(entry.item.m3)) break;
                        if (!CanPurchaseWarpFuel(gp, station, entry, minReserve)) break;

                        long unitCost = entry.cost;
                        InventoryItemType itemType = entry.item;
                        gp.RemoveCredits(unitCost, itemType.GetCreditSpendCategory());
                        cargo.Add(itemType, 1);
                        station.shopInventory.Remove(entry, 1);
                        fromShop++;
                        creditsSpent += unitCost;
                        needed--;
                    }
                }
            }

            int totalAdded = fromArmory + fromShop;
            if (totalAdded > 0)
            {
                SessionFuelCellsAdded += totalAdded;
                InventoryInteractionManager.Instance?.ReloadUI();

                string summary = fromShop > 0 && fromArmory > 0
                    ? $"+{totalAdded} fuel ({fromArmory} Armory, {fromShop} bought for {creditsSpent:N0} cr) at {station?.name}"
                    : fromShop > 0
                        ? $"+{fromShop} fuel bought ({creditsSpent:N0} cr) at {station?.name}"
                        : $"+{fromArmory} fuel from Armory at {station?.name}";

                LastRefuelSummary = summary;
                Plugin.Log?.LogInfo($"[Explore] Topped off warp fuel: {summary} (now {currentCells + totalAdded}/{targetCells}).");
            }
            else if (_config.ExploreVerboseLog.Value)
            {
                Plugin.Log?.LogInfo($"[Explore] Needed {needed} warp fuel cell(s) at {station?.name}, but none available/affordable/fit in cargo.");
            }

            return totalAdded;
        }

        public bool TrySelectNextExplorationTarget(
            out MapPointOfInterest targetPoi,
            out SystemMapData targetSystem,
            out int jumps,
            out bool isStationTarget)
        {
            targetPoi = null;
            targetSystem = null;
            jumps = 0;
            isStationTarget = false;

            SystemMapData start = SystemMapData.current;
            if (start == null) return false;

            bool unlockWithPass = _config.ExploreUnlockGatesWithPass.Value;
            var travel = Singleton<TravelManager>.Instance;
            JumpGate fallbackPassGate = null;
            int fallbackPassGateDepth = int.MaxValue;

            foreach (var (candidate, depth) in EnumerateReachableSystems(start))
            {
                // Check for any locked jumpgate in this reachable system that we already hold a Data Inventory pass for
                if (unlockWithPass && fallbackPassGate == null && travel != null)
                {
                    JumpGate passGate = FindUnlockableGateInSystem(start, candidate, travel);
                    if (passGate != null)
                    {
                        fallbackPassGate = passGate;
                        fallbackPassGateDepth = depth;
                    }
                }

                if (depth <= 0) continue;
                if (candidate.isDiscovered) continue;
                if (!PassesLevelFilters(start, candidate)) continue;

                MapPointOfInterest poi = SelectTargetPoi(candidate, out bool isStation);
                if (poi == null)
                {
                    if (_config.ExploreVerboseLog.Value)
                    {
                        Plugin.Log?.LogInfo($"[Explore] Skipping unvisited '{candidate.name}' ({depth}j): no travelable POI.");
                    }
                    continue;
                }

                targetPoi = poi;
                targetSystem = candidate;
                jumps = depth;
                isStationTarget = isStation;

                LastTargetSystem = candidate.name ?? string.Empty;
                LastTargetPoi = poi.name ?? string.Empty;
                LastTargetJumps = depth;
                LastAction = isStation
                    ? $"Heading to station {poi.name} in {candidate.name} ({depth}j)"
                    : $"Heading to {candidate.name} ({depth}j)";

                Plugin.Log?.LogInfo(
                    $"[Explore] Next unvisited target: '{candidate.name}' (Lv.{candidate.level}, {depth} jump{(depth == 1 ? "" : "s")}) -> POI '{poi.name}' ({(isStation ? "Station" : "JumpGate/POI")}).");
                return true;
            }

            // If no open unvisited system was found (or all open systems are discovered), fly to the nearest locked gate we have a pass for.
            // On arrival, JumpGateManager.TryAutoUnlockWithStoredPass() automatically consumes the pass and opens the gate.
            if (fallbackPassGate != null)
            {
                targetPoi = fallbackPassGate;
                targetSystem = fallbackPassGate.targetSystem ?? fallbackPassGate.system;
                jumps = fallbackPassGateDepth;
                isStationTarget = false;

                string destName = fallbackPassGate.targetSystem?.name ?? fallbackPassGate.name ?? "Unknown";
                LastTargetSystem = destName;
                LastTargetPoi = fallbackPassGate.name ?? string.Empty;
                LastTargetJumps = fallbackPassGateDepth;
                LastAction = $"Unlocking gate to {destName} ({fallbackPassGateDepth}j)";

                Plugin.Log?.LogInfo(
                    $"[Explore] Heading to locked JumpGate '{fallbackPassGate.name}' in '{fallbackPassGate.system?.name}' ({fallbackPassGateDepth}j) to unlock route to '{destName}' using stored pass.");
                return true;
            }

            if (_config.ExploreVerboseLog.Value)
            {
                Plugin.Log?.LogInfo("[Explore] No eligible unvisited systems or pass-unlockable jumpgates found within current scope/filters.");
            }

            return false;
        }

        private JumpGate FindUnlockableGateInSystem(SystemMapData origin, SystemMapData sys, TravelManager travel)
        {
            if (sys == null || travel == null) return null;
            bool sameSector = _config.ExploreSameSectorOnly.Value;
            bool skipHostile = _config.ExploreSkipHostileSystems.Value;

            foreach (JumpGate gate in sys.GetJumpGateList())
            {
                if (gate == null || gate.hidden || gate.canUseJumpGate) continue;
                if (ReferenceEquals(MapPointOfInterest.current, gate)) continue;
                SystemMapData dest = gate.targetSystem;
                if (dest == null || dest.pocketSystem || dest.isReservedSlot) continue;
                if (sameSector && origin?.sector != null && dest.sector != origin.sector) continue;
                if (skipHostile && dest.faction != null && dest.faction.IsEnemy(Faction.player)) continue;
                if (!PassesLevelFilters(origin, dest)) continue;
                if (!HasStoredPassForGate(gate)) continue;
                if (!travel.CanWeTravel(gate)) continue;
                return gate;
            }
            return null;
        }

        private static bool HasStoredPassForGate(JumpGate gate)
        {
            var dataInv = GamePlayer.current?.dataInventory;
            if (gate == null || dataInv?.items == null) return false;
            string gateGuid = gate.guid;
            string partnerGuid = gate.GetTargetPOI()?.guid;
            foreach (var entry in dataInv.items)
            {
                if (entry?.item == null || entry.count <= 0) continue;
                if (entry.item.TryGetState<JumpgatePassState>(out var state))
                {
                    if ((!string.IsNullOrEmpty(gateGuid) && state.jumpgateGuid == gateGuid)
                        || (!string.IsNullOrEmpty(partnerGuid) && state.jumpgateGuid == partnerGuid))
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        private void ComputeScopeCounts(out int totalInScope, out int discoveredInScope, out int unvisitedInScope, out int unlockableGatesInScope)
        {
            totalInScope = 0;
            discoveredInScope = 0;
            unvisitedInScope = 0;
            unlockableGatesInScope = 0;

            SystemMapData start = SystemMapData.current;
            if (start == null) return;

            var travel = Singleton<TravelManager>.Instance;
            var countedGates = new HashSet<string>(StringComparer.Ordinal);

            foreach (var (sys, depth) in EnumerateReachableSystems(start))
            {
                if (travel != null)
                {
                    JumpGate g = FindUnlockableGateInSystem(start, sys, travel);
                    if (g != null && countedGates.Add(g.guid))
                    {
                        unlockableGatesInScope++;
                    }
                }

                if (depth > 0 && !PassesLevelFilters(start, sys)) continue;
                totalInScope++;
                if (sys.isDiscovered) discoveredInScope++;
                else unvisitedInScope++;
            }
        }

        private IEnumerable<(SystemMapData system, int depth)> EnumerateReachableSystems(SystemMapData start)
        {
            if (start == null) yield break;

            int maxJumps = _config.ExploreMaxJumps.Value; // 0 = unlimited
            bool sameSector = _config.ExploreSameSectorOnly.Value;
            bool skipHostile = _config.ExploreSkipHostileSystems.Value;

            var visited = new HashSet<SystemMapData> { start };
            var queue = new Queue<(SystemMapData system, int depth)>();
            queue.Enqueue((start, 0));

            while (queue.Count > 0)
            {
                var (current, depth) = queue.Dequeue();
                yield return (current, depth);

                if (maxJumps > 0 && depth >= maxJumps) continue;

                foreach (JumpGate gate in current.GetJumpGateList())
                {
                    if (gate == null || !gate.canUseJumpGate || gate.targetSystem == null) continue;

                    SystemMapData next = gate.targetSystem;
                    if (next.pocketSystem || next.isReservedSlot) continue;
                    if (sameSector && start.sector != null && next.sector != start.sector) continue;
                    if (skipHostile && next.faction != null && next.faction.IsEnemy(Faction.player)) continue;

                    if (visited.Add(next))
                    {
                        queue.Enqueue((next, depth + 1));
                    }
                }
            }
        }

        private bool PassesLevelFilters(SystemMapData origin, SystemMapData candidate)
        {
            if (candidate == null) return false;

            int minLevel = _config.ExploreMinSystemLevel.Value;
            if (minLevel > 0 && candidate.level < minLevel) return false;

            int maxLevel = _config.ExploreMaxSystemLevel.Value;
            if (maxLevel > 0 && candidate.level > maxLevel) return false;

            int maxAbove = _config.ExploreMaxLevelAboveCurrent.Value;
            if (maxAbove > 0 && origin != null && candidate.level > origin.level + maxAbove) return false;

            return true;
        }

        private MapPointOfInterest SelectTargetPoi(SystemMapData system, out bool isStationTarget)
        {
            isStationTarget = false;
            if (system?.allPointsOfInterest == null) return null;

            var travel = Singleton<TravelManager>.Instance;
            if (travel == null) return null;

            var ship = GameplayManager.Instance?.spaceShip;

            if (_config.ExploreDockAtSafeStations.Value)
            {
                foreach (MapPointOfInterest poi in system.allPointsOfInterest)
                {
                    if (poi == null || poi.hidden) continue;
                    if (poi is SpaceStation ss && ss.PlayerIsFriendly() && (ship == null || ss.DockingAvailableFor(ship)))
                    {
                        if (travel.CanWeTravel(ss))
                        {
                            isStationTarget = true;
                            return ss;
                        }
                    }
                }
            }

            // Prefer an open JumpGate for fast touch-and-go discovery
            foreach (MapPointOfInterest poi in system.allPointsOfInterest)
            {
                if (poi == null || poi.hidden) continue;
                if (poi is JumpGate && travel.CanWeTravel(poi))
                {
                    return poi;
                }
            }

            // Fallback: any non-hidden travelable POI
            foreach (MapPointOfInterest poi in system.allPointsOfInterest)
            {
                if (poi == null || poi.hidden) continue;
                if (travel.CanWeTravel(poi))
                {
                    return poi;
                }
            }

            return null;
        }

        public static int CountCargoWarpFuelCells(Inventory cargo)
        {
            if (cargo?.items == null) return 0;
            int total = 0;
            foreach (var entry in cargo.items)
            {
                if (entry?.item != null
                    && entry.count > 0
                    && entry.item.TryGetState<WarpFuelState>(out var state)
                    && state.remaining > 0f)
                {
                    total += entry.count;
                }
            }
            return total;
        }

        private static List<Inventory.InventoryItem> CollectWarpFuelEntries(IEnumerable<Inventory.InventoryItem> items)
        {
            var list = new List<Inventory.InventoryItem>();
            if (items == null) return list;
            foreach (var entry in items)
            {
                if (entry?.item != null
                    && entry.count > 0
                    && entry.item.TryGetState<WarpFuelState>(out var state)
                    && state.remaining > 0f)
                {
                    list.Add(entry);
                }
            }

            // Prefer highest rarity (e.g., Plasma/HighGrade over Ion/Enhanced)
            list.Sort((a, b) => ((int)b.item.rarity).CompareTo((int)a.item.rarity));
            return list;
        }

        private static bool CanPurchaseWarpFuel(GamePlayer gp, SpaceStation station, Inventory.InventoryItem entry, long minReserve)
        {
            if (gp == null || station == null || entry?.item == null || entry.count <= 0) return false;
            if (entry.costItem != null) return false;

            long cost = entry.cost;
            if (cost <= 0L) return false;
            if (!gp.CanAfford(cost)) return false;
            if (gp.credits - cost < minReserve) return false;

            Faction faction = station.faction ?? gp.currentPointOfInterest?.faction;
            if (faction != null && !entry.item.EnoughRepWithFaction(faction)) return false;
            if (entry.item.shopItemData != null && gp.level < entry.item.shopItemData.levelRequirement) return false;

            return true;
        }
    }
}

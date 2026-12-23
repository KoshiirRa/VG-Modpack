using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Behaviour.Equipment;
using Behaviour.Equipment.Aspect;
using Behaviour.Gameplay;
using Behaviour.Item;
using Behaviour.Item.Builder;
using Behaviour.Item.Usable;
using Behaviour.Managers;
using Behaviour.UI.Spacestation;
using Behaviour.Util;
using EchoEnhanced.AutoFavorite;
using HarmonyLib;
using LightJson;
using Source.Galaxy;
using Source.Galaxy.POI;
using Source.Item;
using Source.Player;
using Source.Util;

namespace EchoEnhanced.AspectExtraction
{
    public sealed class AspectExtractionEvent
    {
        public string Timestamp { get; set; }
        public string StationName { get; set; }
        public string AspectId { get; set; }
        public string AspectName { get; set; }
        public string ItemName { get; set; }
        public int ItemLevel { get; set; }
        public string Rarity { get; set; }
        public long Cost { get; set; }
        public bool DryRun { get; set; }
    }

    public sealed class AspectExtractionRunResult
    {
        public bool Ran { get; set; }
        public string Message { get; set; } = string.Empty;
        public int Planned { get; set; }
        public int Extracted { get; set; }
        public long CreditsSpent { get; set; }
        public bool DryRun { get; set; }
    }

    /// <summary>
    /// Milestone 10 — tracks every aspect ECHO has seen drop, lets the Web UI set a desired quantity per aspect,
    /// and (while the autopilot is running) periodically flies to the nearest Salvage Workshop to extract aspects
    /// from Armory equipment until the desired quantities are met. Extraction DESTROYS the host item, so cheap
    /// (low item level) items are always consumed first and favourited items are never touched.
    /// </summary>
    public sealed class AspectExtractionEngine
    {
        private const int MaxRecentEvents = 50;
        private const double PendingTimeoutSeconds = 20 * 60;

        private enum Phase { Idle, Pending }

        private sealed class PlanEntry
        {
            public Inventory.InventoryItem Entry;
            public string AspectId;
            public string AspectName;
            public long Cost;
        }

        private static readonly MethodInfo SetActivityDelayMethod = AccessTools.Method(typeof(IdleManager), "SetActivityDelay");
        private static readonly MethodInfo RequestDockingMethod = AccessTools.Method(typeof(IdleManager), "RequestDocking");
        private static readonly MethodInfo SetIdleCombatModeMethod = AccessTools.Method(typeof(IdleManager), "SetIdleCombatMode");
        private static readonly MethodInfo TryLootBeforeLeavingMethod = AccessTools.Method(typeof(IdleManager), "TryLootBeforeLeaving");
        private static readonly FieldInfo IdleTravelTargetField = AccessTools.Field(typeof(IdleManager), "idleTravelTarget");

        private readonly EchoEnhancedConfig _config;
        private readonly string _storePath;
        private readonly object _lock = new object();
        private readonly Dictionary<string, string> _known = new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly Dictionary<string, int> _desired = new Dictionary<string, int>(StringComparer.Ordinal);
        private readonly List<AspectExtractionEvent> _recentEvents = new List<AspectExtractionEvent>();

        private Phase _phase = Phase.Idle;
        private double _autopilotSeconds;
        private bool _forceDue;
        private DateTime _pendingSinceUtc = DateTime.MinValue;
        private DateTime _lastRunUtc = DateTime.MinValue;
        private string _lastResult = "Never run this session.";
        private int _sessionExtracted;
        private long _sessionCreditsSpent;

        public string StorePath => _storePath;

        public AspectExtractionEngine(EchoEnhancedConfig config, string bepInExConfigPath)
        {
            _config = config;
            string dir = Path.Combine(bepInExConfigPath, "EchoEnhanced");
            Directory.CreateDirectory(dir);
            _storePath = Path.Combine(dir, "aspect_extraction.json");
            LoadStore();
        }

        // ------------------------------------------------------------------ persistence

        private void LoadStore()
        {
            try
            {
                if (!File.Exists(_storePath)) return;
                var val = JsonValue.Parse(File.ReadAllText(_storePath));
                if (!val.IsJsonObject) return;
                var root = val.AsJsonObject;
                lock (_lock)
                {
                    if (root["known"].IsJsonObject)
                    {
                        foreach (var kv in root["known"].AsJsonObject)
                            _known[kv.Key] = kv.Value.IsString ? kv.Value.AsString : string.Empty;
                    }
                    if (root["desired"].IsJsonObject)
                    {
                        foreach (var kv in root["desired"].AsJsonObject)
                            if (kv.Value.IsNumber) _desired[kv.Key] = Math.Max(0, (int)kv.Value.AsNumber);
                    }
                }
                Plugin.Log?.LogInfo($"[AspectExtraction] Loaded {_known.Count} known aspects from {_storePath}");
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogError($"[AspectExtraction] Failed to load {_storePath}: {ex.Message}");
            }
        }

        private void SaveStore()
        {
            try
            {
                var known = new JsonObject();
                var desired = new JsonObject();
                lock (_lock)
                {
                    foreach (var kv in _known) known[kv.Key] = kv.Value;
                    foreach (var kv in _desired) if (kv.Value > 0) desired[kv.Key] = kv.Value;
                }
                File.WriteAllText(_storePath, new JsonObject { { "known", known }, { "desired", desired } }.ToString(true));
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogError($"[AspectExtraction] Failed to save {_storePath}: {ex.Message}");
            }
        }

        // ------------------------------------------------------------------ known aspects (drop tracking)

        /// <summary>Called from the Inventory.Add postfix: any aspect item entering a player inventory is a "seen drop".</summary>
        public void NoteInventoryAdd(Inventory inventory, InventoryItemType item)
        {
            if (item == null || !ModuleInspector.IsPlayerInventory(inventory)) return;
            bool changed = false;
            string id = GetAspectId(item);
            if (id != null) changed |= RegisterKnown(id);
            changed |= RegisterInstalledAspects(item);
            if (changed) SaveStore();
        }

        /// <summary>Aspects normally drop installed on equipment, so any aspect found on an item we own counts as seen.</summary>
        private bool RegisterInstalledAspects(InventoryItemType item)
        {
            if (item == null || !ModuleInspector.IsEquipmentCategory(item.itemCategory)) return false;
            bool changed = false;
            try
            {
                var slots = item.GetAspectSlots();
                if (slots == null) return false;
                foreach (var slot in slots)
                {
                    var asp = slot?.equipAspect;
                    if (asp != null && !string.IsNullOrEmpty(asp.identifier)) changed |= RegisterKnown(asp.identifier);
                }
            }
            catch { }
            return changed;
        }

        private bool RegisterKnown(string aspectId)
        {
            lock (_lock)
            {
                if (_known.ContainsKey(aspectId)) return false;
                _known[aspectId] = DateTime.UtcNow.ToString("o");
            }
            Plugin.Log?.LogInfo($"[AspectExtraction] New aspect seen: {aspectId}");
            return true;
        }

        private static string GetAspectId(InventoryItemType item)
        {
            try
            {
                if (item.TryGetState<AspectState>(out var state) && !string.IsNullOrEmpty(state.aspectName))
                    return state.aspectName;
            }
            catch { }
            return null;
        }

        private static IEnumerable<Inventory> EnumeratePlayerInventories(GamePlayer gp)
        {
            var seen = new HashSet<Inventory>();
            if (gp.globalInventory != null && seen.Add(gp.globalInventory)) yield return gp.globalInventory;
            if (gp.currentSpaceShip?.cargo != null && seen.Add(gp.currentSpaceShip.cargo)) yield return gp.currentSpaceShip.cargo;
            if (gp.spaceShips != null)
            {
                foreach (var ship in gp.spaceShips)
                {
                    if (ship?.cargo != null && seen.Add(ship.cargo)) yield return ship.cargo;
                }
            }
        }

        private Dictionary<string, int> CountCurrentAspects(GamePlayer gp)
        {
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            bool newlyKnown = false;
            foreach (var inv in EnumeratePlayerInventories(gp))
            {
                if (inv.items == null) continue;
                foreach (var entry in inv.items)
                {
                    if (entry?.item == null || entry.count <= 0) continue;
                    if (RegisterInstalledAspects(entry.item)) newlyKnown = true;
                    string id = GetAspectId(entry.item);
                    if (id == null) continue;
                    counts.TryGetValue(id, out int c);
                    counts[id] = c + entry.count;
                    if (RegisterKnown(id)) newlyKnown = true; // owning an aspect item means it dropped for us at some point
                }
            }
            if (gp.spaceShips != null)
            {
                foreach (var ship in gp.spaceShips)
                {
                    if (ship == null) continue;
                    if (ship.equippedModules != null)
                        foreach (var m in ship.equippedModules)
                            if (RegisterInstalledAspects(m)) newlyKnown = true;
                    if (ship.hardpoints != null)
                        foreach (var h in ship.hardpoints)
                            if (RegisterInstalledAspects(h)) newlyKnown = true;
                }
            }
            if (newlyKnown) SaveStore();
            return counts;
        }

        // ------------------------------------------------------------------ Web UI JSON

        public string GetAspectsJson()
        {
            var gp = GamePlayer.current;
            var arr = new JsonArray();
            if (gp != null)
            {
                var counts = CountCurrentAspects(gp);
                List<string> ids;
                lock (_lock) ids = _known.Keys.ToList();

                var rows = new List<(string name, JsonObject obj)>();
                foreach (var id in ids)
                {
                    counts.TryGetValue(id, out int current);
                    int desired;
                    lock (_lock) _desired.TryGetValue(id, out desired);

                    string name = id, desc = string.Empty;
                    bool common = true, boss = false;
                    if (EquipAspect.TryGet(id, out var asp) && asp != null)
                    {
                        name = SafeTranslate(asp.displayName, id);
                        desc = StripRichText(SafeString(() => asp.description));
                        common = asp.common;
                        boss = asp.bossAspect;
                    }

                    rows.Add((name, new JsonObject
                    {
                        { "id", id },
                        { "name", name },
                        { "description", desc },
                        { "common", common },
                        { "boss", boss },
                        { "current", current },
                        { "desired", desired },
                        { "deficit", Math.Max(0, desired - current) }
                    }));
                }
                foreach (var r in rows.OrderBy(r => r.name, StringComparer.OrdinalIgnoreCase)) arr.Add(r.obj);
            }

            return new JsonObject
            {
                { "ok", true },
                { "inGame", gp != null },
                { "aspects", arr },
                { "status", GetStatusObject() }
            }.ToString();
        }

        public string SaveDesiredJson(string rawJson)
        {
            try
            {
                var val = JsonValue.Parse(rawJson ?? "{}");
                if (!val.IsJsonObject) return Fail("Expected JSON object.");
                var obj = val.AsJsonObject;
                var map = obj["desired"].IsJsonObject ? obj["desired"].AsJsonObject : obj;
                int updated = 0;
                lock (_lock)
                {
                    foreach (var kv in map)
                    {
                        if (!kv.Value.IsNumber || !_known.ContainsKey(kv.Key)) continue; // only aspects we have seen drop
                        int n = Math.Max(0, Math.Min(9999, (int)kv.Value.AsNumber));
                        if (n == 0) _desired.Remove(kv.Key); else _desired[kv.Key] = n;
                        updated++;
                    }
                }
                SaveStore();
                return new JsonObject { { "ok", true }, { "updated", updated } }.ToString();
            }
            catch (Exception ex)
            {
                return Fail(ex.Message);
            }
        }

        public string UpdateConfigJson(string rawJson)
        {
            try
            {
                var val = JsonValue.Parse(rawJson ?? "{}");
                if (!val.IsJsonObject) return Fail("Expected JSON object.");
                var obj = val.AsJsonObject;
                if (obj["enabled"].IsBoolean) _config.AspectExtractEnabled.Value = obj["enabled"].AsBoolean;
                if (obj["dryRun"].IsBoolean) _config.AspectExtractDryRun.Value = obj["dryRun"].AsBoolean;
                if (obj["verboseLog"].IsBoolean) _config.AspectExtractVerboseLog.Value = obj["verboseLog"].AsBoolean;
                if (obj["intervalMinutes"].IsNumber) _config.AspectExtractIntervalMinutes.Value = Math.Max(1f, Math.Min(1440f, (float)obj["intervalMinutes"].AsNumber));
                if (obj["creditThreshold"].IsNumber) _config.AspectExtractCreditThreshold.Value = Math.Max(0L, (long)obj["creditThreshold"].AsNumber);
                if (obj["maxPerRun"].IsNumber) _config.AspectExtractMaxPerRun.Value = Math.Max(1, Math.Min(500, (int)obj["maxPerRun"].AsNumber));
                if (obj["belowPlayerLevel"].IsBoolean) _config.AspectExtractBelowPlayerLevel.Value = obj["belowPlayerLevel"].AsBoolean;
                if (obj["singleAspectOnly"].IsBoolean) _config.AspectExtractSingleAspectOnly.Value = obj["singleAspectOnly"].AsBoolean;
                if (obj["maxItemLevel"].IsNumber) _config.AspectExtractMaxItemLevel.Value = Math.Max(0, Math.Min(9999, (int)obj["maxItemLevel"].AsNumber));
                if (obj["maxRarity"].IsString && Enum.TryParse(obj["maxRarity"].AsString, true, out Rarity maxR)) _config.AspectExtractMaxRarity.Value = maxR;
                if (obj["maxJumps"].IsNumber) _config.AspectExtractMaxJumps.Value = Math.Max(0, Math.Min(10, (int)obj["maxJumps"].AsNumber));
                return new JsonObject { { "ok", true } }.ToString();
            }
            catch (Exception ex)
            {
                return Fail(ex.Message);
            }
        }

        public JsonObject GetStatusObject()
        {
            var events = new JsonArray();
            int known, withTargets;
            lock (_lock)
            {
                known = _known.Count;
                withTargets = _desired.Count(kv => kv.Value > 0);
                for (int i = _recentEvents.Count - 1; i >= 0; i--)
                {
                    var ev = _recentEvents[i];
                    events.Add(new JsonObject
                    {
                        { "timestamp", ev.Timestamp },
                        { "stationName", ev.StationName },
                        { "aspectId", ev.AspectId },
                        { "aspectName", ev.AspectName },
                        { "itemName", ev.ItemName },
                        { "itemLevel", ev.ItemLevel },
                        { "rarity", ev.Rarity },
                        { "cost", (double)ev.Cost },
                        { "dryRun", ev.DryRun }
                    });
                }
            }

            double interval = _config.AspectExtractIntervalMinutes.Value * 60.0;
            double untilDue = _forceDue || _phase == Phase.Pending ? 0 : Math.Max(0, interval - _autopilotSeconds);

            return new JsonObject
            {
                { "enabled", _config.AspectExtractEnabled.Value },
                { "dryRun", _config.AspectExtractDryRun.Value },
                { "verboseLog", _config.AspectExtractVerboseLog.Value },
                { "intervalMinutes", (double)_config.AspectExtractIntervalMinutes.Value },
                { "creditThreshold", (double)_config.AspectExtractCreditThreshold.Value },
                { "maxPerRun", _config.AspectExtractMaxPerRun.Value },
                { "maxJumps", _config.AspectExtractMaxJumps.Value },
                { "maxItemLevel", _config.AspectExtractMaxItemLevel.Value },
                { "belowPlayerLevel", _config.AspectExtractBelowPlayerLevel.Value },
                { "singleAspectOnly", _config.AspectExtractSingleAspectOnly.Value },
                { "maxRarity", _config.AspectExtractMaxRarity.Value.ToString() },
                { "phase", _phase == Phase.Pending ? "Traveling to workshop" : "Idle" },
                { "secondsUntilDue", untilDue },
                { "lastRunUtc", _lastRunUtc == DateTime.MinValue ? string.Empty : _lastRunUtc.ToString("o") },
                { "lastResult", _lastResult },
                { "knownCount", known },
                { "targetCount", withTargets },
                { "sessionExtracted", _sessionExtracted },
                { "sessionCreditsSpent", (double)_sessionCreditsSpent },
                { "storePath", Redact.FileName(_storePath) },
                { "recentEvents", events }
            };
        }

        /// <summary>Web UI "Run Now": extracts immediately if docked at a workshop, otherwise queues a trip on the next autopilot cycle.</summary>
        public AspectExtractionRunResult RunNow()
        {
            var gp = GamePlayer.current;
            if (gp == null) return new AspectExtractionRunResult { Message = "No game loaded." };

            var dock = GetDockedWorkshopStation();
            if (dock != null)
            {
                var res = RunExtraction(gp, dock, manual: true);
                Finish(res.Message, countAsRun: true);
                return res;
            }

            if (!_config.AspectExtractEnabled.Value)
                return new AspectExtractionRunResult { Message = "Aspect extraction is disabled. Enable it so the autopilot can fly to a workshop." };
            if (!gp.autoPlay)
                return new AspectExtractionRunResult { Message = "Autopilot is not running. Start ECHO autopilot (or dock at a Salvage Workshop) and try again." };

            _forceDue = true;
            return new AspectExtractionRunResult
            {
                Ran = false,
                Message = "Queued: autopilot will fly to the nearest Salvage Workshop on its next cycle."
            };
        }

        // ------------------------------------------------------------------ autopilot integration

        /// <summary>Called every frame from Plugin.Update; the interval only counts while the autopilot is running.</summary>
        public void Tick(float unscaledDeltaTime)
        {
            var gp = GamePlayer.current;
            if (gp == null || !gp.autoPlay || !_config.AspectExtractEnabled.Value) return;
            if (_phase == Phase.Idle) _autopilotSeconds += unscaledDeltaTime;
        }

        /// <summary>
        /// Harmony prefix hook for IdleManager.FindActivity. Returns true when this cycle was fully consumed
        /// (the original autopilot logic must be skipped); false lets the normal autopilot run.
        /// </summary>
        public bool TryHandleIdleCycle(IdleManager mgr)
        {
            if (!_config.AspectExtractEnabled.Value)
            {
                _phase = Phase.Idle;
                return false;
            }

            var gp = GamePlayer.current;
            if (gp == null || !gp.autoPlay) return false;

            if (_phase == Phase.Idle)
            {
                bool due = _forceDue || _autopilotSeconds >= _config.AspectExtractIntervalMinutes.Value * 60.0;
                if (!due) return false;

                var plan = BuildPlan(gp);
                if (plan.Count == 0)
                {
                    Finish("Nothing to extract (no desired aspect is short, or no eligible Armory items).", countAsRun: true);
                    return false;
                }

                long threshold = _config.AspectExtractCreditThreshold.Value;
                if (gp.credits < threshold)
                {
                    Finish($"Skipped: credits {gp.credits:N0} are below the threshold {threshold:N0}.", countAsRun: true);
                    return false;
                }

                _phase = Phase.Pending;
                _pendingSinceUtc = DateTime.UtcNow;
                Plugin.Log?.LogInfo($"[AspectExtraction] Extraction due: {plan.Count} extraction(s) planned — heading to a Salvage Workshop.");
            }

            // ---- Pending: get to a workshop, dock, extract, then hand control back.
            if ((DateTime.UtcNow - _pendingSinceUtc).TotalSeconds > PendingTimeoutSeconds)
            {
                Finish("Aborted: could not reach a Salvage Workshop in time.", countAsRun: true);
                return false;
            }

            var station = GetDockedWorkshopStation();
            if (station != null)
            {
                var res = RunExtraction(gp, station, manual: false);
                Finish(res.Message, countAsRun: true);
                return false; // resume normal autopilot behaviour in this same cycle
            }

            // Travel (ours or the autopilot's) already underway, or a dungeon operation is running: stay out of the way.
            if (Singleton<TravelManager>.Instance.TravelActive() || gp.waypoints.Count > 0) return false;
            var dungeons = Singleton<DungeonManager>.Instance;
            if ((object)dungeons != null && dungeons.HasAnyActiveOperation) return false;

            var current = MapPointOfInterest.current;
            if (current is SpaceStation here && here.HasFacility(SpaceStationFacility.SalvageWorkshop) && here.PlayerIsFriendly())
            {
                if (!SpaceStationInterior.instance)
                {
                    InvokeIdle(mgr, RequestDockingMethod);
                    InvokeIdle(mgr, SetActivityDelayMethod);
                    return true;
                }
                return false;
            }

            if (gp.autopilotSettings != null && gp.autopilotSettings.noTravel)
            {
                Finish("Skipped: autopilot travel is disabled (noTravel).", countAsRun: true);
                return false;
            }

            // Same preparation the autopilot does before it leaves a point of interest.
            if (ship() != null) InvokeIdle(mgr, SetIdleCombatModeMethod, ship(), false);
            if (InvokeIdle(mgr, TryLootBeforeLeavingMethod) is bool looting && looting) return true;

            if (!Singleton<TravelManager>.Instance.CanWeTravel())
            {
                IdleManager.UpdateActivity("@IdleTravelNotPossible");
                InvokeIdle(mgr, SetActivityDelayMethod);
                return true;
            }

            var target = Singleton<TravelManager>.Instance.TravelToClosestSpacestationWithFacility(
                SpaceStationFacility.SalvageWorkshop, _config.AspectExtractMaxJumps.Value);
            if (target == null)
            {
                Finish($"Skipped: no friendly Salvage Workshop within {_config.AspectExtractMaxJumps.Value} jumps.", countAsRun: true);
                return false;
            }

            try { IdleTravelTargetField?.SetValue(mgr, target); } catch { }
            IdleManager.UpdateActivity("@IdleGoToSpaceStation");
            InvokeIdle(mgr, SetActivityDelayMethod);
            Plugin.Log?.LogInfo($"[AspectExtraction] Traveling to Salvage Workshop at {target.name}.");
            return true;
        }

        private static Behaviour.Unit.SpaceShip ship() => GameplayManager.Instance?.spaceShip;

        private static object InvokeIdle(IdleManager mgr, MethodInfo method, params object[] args)
        {
            if (method == null || mgr == null) return null;
            try { return method.Invoke(mgr, args); }
            catch (Exception ex) { Plugin.Log?.LogWarning($"[AspectExtraction] {method.Name} failed: {ex.InnerException?.Message ?? ex.Message}"); return null; }
        }

        private void Finish(string message, bool countAsRun)
        {
            _phase = Phase.Idle;
            _forceDue = false;
            _autopilotSeconds = 0;
            _lastResult = message;
            if (countAsRun) _lastRunUtc = DateTime.UtcNow;
            Plugin.Log?.LogInfo($"[AspectExtraction] {message}");
        }

        public static SpaceStation GetDockedWorkshopStation()
        {
            var interior = SpaceStationInterior.instance;
            if (interior == null) return null;
            var station = interior.spacestation;
            return station != null && station.HasFacility(SpaceStationFacility.SalvageWorkshop) ? station : null;
        }

        // ------------------------------------------------------------------ planning & extraction

        private List<PlanEntry> BuildPlan(GamePlayer gp)
        {
            var plan = new List<PlanEntry>();
            var counts = CountCurrentAspects(gp);

            // Remaining deficit per aspect = desired - owned.
            var deficit = new Dictionary<string, int>(StringComparer.Ordinal);
            lock (_lock)
            {
                foreach (var kv in _desired)
                {
                    if (kv.Value <= 0 || !_known.ContainsKey(kv.Key)) continue;
                    counts.TryGetValue(kv.Key, out int have);
                    if (kv.Value > have) deficit[kv.Key] = kv.Value - have;
                }
            }
            bool verbose = _config.AspectExtractVerboseLog.Value;
            if (deficit.Count == 0 || gp.globalInventory?.items == null)
            {
                if (verbose) Plugin.Log?.LogInfo($"[AspectExtraction] [Verbose] BuildPlan: {(deficit.Count == 0 ? "no aspect deficits" : "globalInventory unavailable")}.");
                return plan;
            }

            int maxLevel = _config.AspectExtractMaxItemLevel.Value;
            bool belowPlayer = _config.AspectExtractBelowPlayerLevel.Value;
            Rarity maxRarity = _config.AspectExtractMaxRarity.Value;
            bool singleOnly = _config.AspectExtractSingleAspectOnly.Value;

            if (verbose)
            {
                string defSummary = string.Join(", ", deficit.Select(kv => $"{kv.Key}:{kv.Value}"));
                Plugin.Log?.LogInfo($"[AspectExtraction] [Verbose] BuildPlan filters: maxRarity={maxRarity}, maxItemLevel={maxLevel}, belowPlayerLevel={belowPlayer} (playerLvl={gp.level}), singleAspectOnly={singleOnly}, maxPerRun={_config.AspectExtractMaxPerRun.Value} | deficits=[{defSummary}]");
            }

            int skippedFav = 0, skippedMaxLvl = 0, skippedBelowPlayer = 0, skippedRarity = 0, skippedMulti = 0;

            // Candidates: non-favourited equipment in the Armory that carries at least one needed aspect.
            var candidates = new List<(Inventory.InventoryItem entry, InventoryItemType item)>();
            foreach (var entry in gp.globalInventory.items)
            {
                var item = entry?.item;
                if (item == null || entry.count != 1) continue;
                if (!ModuleInspector.IsEquipmentCategory(item.itemCategory)) continue;
                if (entry.favourite) { skippedFav++; continue; }
                if (maxLevel > 0 && item.itemLevel > maxLevel) { skippedMaxLvl++; continue; }
                if (belowPlayer && item.itemLevel >= gp.level) { skippedBelowPlayer++; continue; }
                if (item.rarity > maxRarity) { skippedRarity++; continue; }
                if (singleOnly && CountInstalledAspects(item) != 1) { skippedMulti++; continue; }
                candidates.Add((entry, item));
            }

            if (verbose)
            {
                Plugin.Log?.LogInfo($"[AspectExtraction] [Verbose] Armory scan: {candidates.Count} eligible equipment item(s) | skipped: fav={skippedFav}, maxLvl={skippedMaxLvl}, >=playerLvl={skippedBelowPlayer}, >rarity={skippedRarity}, multiAspect={skippedMulti}");
            }

            // Lowest item level first (extraction destroys the host item), then cheapest.
            foreach (var c in candidates
                .OrderBy(c => c.item.itemLevel)
                .ThenBy(c => (int)c.item.rarity)
                .ThenBy(c => c.item.sellValue))
            {
                if (plan.Count >= _config.AspectExtractMaxPerRun.Value) break;
                var pick = PickAspect(c.item, deficit);
                if (pick == null) continue;

                long cost = c.item.sellValue;
                if (!pick.common) cost *= 2L;

                deficit[pick.identifier]--;
                if (deficit[pick.identifier] <= 0) deficit.Remove(pick.identifier);

                string aspName = SafeTranslate(pick.displayName, pick.identifier);
                plan.Add(new PlanEntry
                {
                    Entry = c.entry,
                    AspectId = pick.identifier,
                    AspectName = aspName,
                    Cost = cost
                });
                if (verbose)
                {
                    string itemName = SafeTranslate(c.item.displayName, c.item.identifier);
                    Plugin.Log?.LogInfo($"[AspectExtraction] [Verbose] Plan #{plan.Count}: '{aspName}' from '{itemName}' (iLvl {c.item.itemLevel}, {c.item.rarity}, aspects={CountInstalledAspects(c.item)}, cost={cost:N0})");
                }
                if (deficit.Count == 0) break;
            }
            return plan;
        }

        private static int CountInstalledAspects(InventoryItemType item)
        {
            List<AspectSlot> slots;
            try { slots = item.GetAspectSlots(); }
            catch { return 0; }
            if (slots == null) return 0;
            int count = 0;
            foreach (var slot in slots)
            {
                if (slot?.equipAspect != null) count++;
            }
            return count;
        }

        /// <summary>Of the aspects installed on an item, returns the one with the largest remaining deficit (or null).</summary>
        private static EquipAspect PickAspect(InventoryItemType item, Dictionary<string, int> deficit)
        {
            EquipAspect best = null;
            int bestDeficit = 0;
            List<AspectSlot> slots;
            try { slots = item.GetAspectSlots(); }
            catch { return null; }
            if (slots == null) return null;

            foreach (var slot in slots)
            {
                var asp = slot?.equipAspect;
                if (asp == null) continue;
                if (deficit.TryGetValue(asp.identifier, out int d) && d > bestDeficit)
                {
                    best = asp;
                    bestDeficit = d;
                }
            }
            return best;
        }

        private AspectExtractionRunResult RunExtraction(GamePlayer gp, SpaceStation station, bool manual)
        {
            bool dryRun = _config.AspectExtractDryRun.Value;
            var result = new AspectExtractionRunResult { Ran = true, DryRun = dryRun };
            var plan = BuildPlan(gp);
            result.Planned = plan.Count;

            if (plan.Count == 0)
            {
                result.Message = "Nothing to extract (no desired aspect is short, or no eligible Armory items).";
                return result;
            }

            long threshold = _config.AspectExtractCreditThreshold.Value;
            string stationName = station?.name ?? string.Empty;
            string stoppedReason = null;

            foreach (var p in plan)
            {
                if (gp.credits < threshold)
                {
                    stoppedReason = $"credits fell below the threshold {threshold:N0}";
                    break;
                }

                var item = p.Entry.item;
                var ev = new AspectExtractionEvent
                {
                    Timestamp = DateTime.Now.ToString("HH:mm:ss"),
                    StationName = stationName,
                    AspectId = p.AspectId,
                    AspectName = p.AspectName,
                    ItemName = SafeTranslate(item.displayName, item.identifier),
                    ItemLevel = item.itemLevel,
                    Rarity = item.rarity.ToString(),
                    Cost = p.Cost,
                    DryRun = dryRun
                };

                if (dryRun)
                {
                    result.Extracted++;
                    result.CreditsSpent += p.Cost;
                    AddEvent(ev);
                    Plugin.Log?.LogInfo($"[AspectExtraction] [DRY RUN] Would extract '{p.AspectName}' from '{ev.ItemName}' (iLvl {ev.ItemLevel}, {ev.Rarity}) for {p.Cost:N0}.");
                    continue;
                }

                if (!ExtractOne(gp, p, out string failure))
                {
                    stoppedReason = failure;
                    break;
                }

                result.Extracted++;
                result.CreditsSpent += p.Cost;
                _sessionExtracted++;
                _sessionCreditsSpent += p.Cost;
                AddEvent(ev);
                Plugin.Log?.LogInfo($"[AspectExtraction] Extracted '{p.AspectName}' from '{ev.ItemName}' (iLvl {ev.ItemLevel}, {ev.Rarity}) for {p.Cost:N0}.");
            }

            if (!dryRun && result.Extracted > 0)
            {
                try { Behaviour.UI.Side_Menu.SidePanel.instance?.RefreshIfOpen(); } catch { }
            }

            result.Message = (dryRun ? "[Dry run] Would have extracted " : "Extracted ")
                + $"{result.Extracted}/{plan.Count} aspect(s) for {result.CreditsSpent:N0} credits at {stationName}"
                + (stoppedReason != null ? $"; stopped: {stoppedReason}." : ".");
            return result;
        }

        /// <summary>Mirrors SalvageWorkshop.SalvageAspect (pay, strip aspect, destroy host item, add Aspect item) without needing the UI.</summary>
        private bool ExtractOne(GamePlayer gp, PlanEntry p, out string failure)
        {
            failure = null;
            try
            {
                var item = p.Entry.item;
                var inventory = p.Entry.inventory;

                if (!EquipAspect.TryGet(p.AspectId, out var aspect) || aspect == null) { failure = $"unknown aspect {p.AspectId}"; return false; }
                if (inventory == null || item.equipmentBuilder == null) { failure = "item is no longer extractable"; return false; }

                AspectSlot slot = null;
                foreach (var s in item.GetAspectSlots())
                {
                    if (s?.equipAspect != null && s.equipAspect.identifier == p.AspectId) { slot = s; break; }
                }
                if (slot == null) { failure = $"aspect {p.AspectId} no longer present on item"; return false; }

                long cost = item.sellValue;
                if (!aspect.common) cost *= 2L;

                long fromWorkshopCredit = Math.Min(cost, gp.salvageWorkshopShopCredit);
                long cash = cost - fromWorkshopCredit;
                if (cash > 0 && !gp.CanAfford(cash)) { failure = "not enough credits"; return false; }

                InventoryItemType aspectItem = ItemBuilder.Get("Aspect").CreateAspect(aspect);

                if (fromWorkshopCredit > 0) gp.RemoveSalvageShopCredit(fromWorkshopCredit);
                if (cash > 0) gp.RemoveCredits(cash, "Equipment");
                gp.AddSalvageCreditsSpent(cost);

                item.equipmentBuilder.ReplaceAspect(item, null, slot.indexSlot);
                inventory.Remove(item, 1);
                item.ReleaseView();
                gp.globalInventory.Add(aspectItem, 1);
                return true;
            }
            catch (Exception ex)
            {
                failure = ex.Message;
                Plugin.Log?.LogError($"[AspectExtraction] ExtractOne failed: {ex}");
                return false;
            }
        }

        private void AddEvent(AspectExtractionEvent ev)
        {
            lock (_lock)
            {
                _recentEvents.Add(ev);
                while (_recentEvents.Count > MaxRecentEvents) _recentEvents.RemoveAt(0);
            }
        }

        // ------------------------------------------------------------------ helpers

        private static string Fail(string error) => new JsonObject { { "ok", false }, { "error", error } }.ToString();

        private static string SafeTranslate(string key, string fallback)
        {
            try
            {
                string t = Translation.Translate(key);
                return string.IsNullOrEmpty(t) ? fallback : t;
            }
            catch { return fallback; }
        }

        private static readonly System.Text.RegularExpressions.Regex RichTextTag =
            new System.Text.RegularExpressions.Regex("<[^>]*>", System.Text.RegularExpressions.RegexOptions.Compiled);

        /// <summary>Removes Unity rich-text tags such as &lt;color=#FFD100&gt;...&lt;/color&gt; (the Web UI shows plain text).</summary>
        private static string StripRichText(string text) => string.IsNullOrEmpty(text) ? string.Empty : RichTextTag.Replace(text, string.Empty);

        private static string SafeString(Func<string> f)
        {
            try { return f() ?? string.Empty; }
            catch { return string.Empty; }
        }
    }
}

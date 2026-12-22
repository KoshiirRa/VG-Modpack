using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Behaviour.Item;
using Behaviour.Item.Builder;
using Behaviour.Item.Usable;
using LightJson;
using LightJson.Serialization;
using Source.Galaxy;
using Source.Galaxy.POI;
using Source.Galaxy.Trade;
using Source.Item;
using Source.Player;
using Source.Util;
using UnityEngine;

namespace EchoEnhanced.GlobalDepots
{
    public sealed class GlobalDepotDispatchEvent
    {
        public string TimestampUtc { get; set; } = string.Empty;
        public string RuleId { get; set; } = string.Empty;
        public string RuleName { get; set; } = string.Empty;
        public string SourceStationName { get; set; } = string.Empty;
        public string SourceSystemName { get; set; } = string.Empty;
        public string DestinationStationName { get; set; } = string.Empty;
        public string DestinationSystemName { get; set; } = string.Empty;
        public int Jumps { get; set; }
        public int TotalItems { get; set; }
        public double VolumeM3 { get; set; }
        public long Fee { get; set; }
        public int TransitSeconds { get; set; }
        public string ItemsSummary { get; set; } = string.Empty;
        public bool DryRun { get; set; }
        public string Action { get; set; } = string.Empty;

        public JsonObject ToJson()
        {
            return new JsonObject
            {
                { "timestampUtc", TimestampUtc },
                { "ruleId", RuleId },
                { "ruleName", RuleName },
                { "sourceStation", SourceStationName },
                { "sourceSystem", SourceSystemName },
                { "destinationStation", DestinationStationName },
                { "destinationSystem", DestinationSystemName },
                { "jumps", Jumps },
                { "totalItems", TotalItems },
                { "volumeM3", Math.Round(VolumeM3, 1) },
                { "fee", Fee },
                { "transitSeconds", TransitSeconds },
                { "itemsSummary", ItemsSummary },
                { "dryRun", DryRun },
                { "action", Action }
            };
        }
    }

    public sealed class GlobalDepotsEngine
    {
        public const string GroupBossTraps = "BossTraps";

        private const int MaxRecentEvents = 100;
        private const float TickIntervalSeconds = 5f;

        private readonly EchoEnhancedConfig _config;
        private readonly object _lock = new object();
        private readonly List<GlobalDepotRule> _rules = new List<GlobalDepotRule>();
        private readonly List<GlobalDepotDispatchEvent> _recentEvents = new List<GlobalDepotDispatchEvent>();

        private DateTime _lastFileWriteUtc = DateTime.MinValue;
        private float _lastTickRealtime = -100f;
        private int _sessionDispatchedRoutes;
        private int _sessionDispatchedItems;
        private long _sessionTotalFees;
        private DateTime _lastSweepUtc = DateTime.MinValue;

        public string RulesPath { get; }

        public GlobalDepotsEngine(EchoEnhancedConfig config, string bepInExConfigPath)
        {
            _config = config;
            string dir = Path.Combine(bepInExConfigPath, "EchoEnhanced");
            Directory.CreateDirectory(dir);
            RulesPath = Path.Combine(dir, "global_depot_rules.json");

            EnsureRulesFileExists();
            ReloadRulesIfChanged(force: true);
        }

        private void EnsureRulesFileExists()
        {
            if (File.Exists(RulesPath)) return;
            try
            {
                var doc = new JsonObject
                {
                    { "version", 1 },
                    { "rules", new JsonArray() }
                };
                File.WriteAllText(RulesPath, doc.ToString(pretty: true));
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"[GlobalDepots] Failed to create default rules file: {ex.Message}");
            }
        }

        private void ReloadRulesIfChanged(bool force = false)
        {
            try
            {
                if (!File.Exists(RulesPath)) return;
                DateTime mtime = File.GetLastWriteTimeUtc(RulesPath);
                if (!force && mtime <= _lastFileWriteUtc) return;

                string text = File.ReadAllText(RulesPath);
                var parsed = JsonReader.Parse(text);
                if (!parsed.IsJsonObject) return;

                var arr = parsed["rules"];
                var loaded = new List<GlobalDepotRule>();
                if (arr.IsJsonArray)
                {
                    foreach (var v in arr.AsJsonArray)
                    {
                        var r = GlobalDepotRule.FromJson(v);
                        if (r != null) loaded.Add(r);
                    }
                }

                lock (_lock)
                {
                    // Preserve runtime timers for rules with matching IDs
                    var existingById = new Dictionary<string, GlobalDepotRule>(StringComparer.OrdinalIgnoreCase);
                    foreach (var old in _rules)
                    {
                        if (!string.IsNullOrEmpty(old.Id)) existingById[old.Id] = old;
                    }

                    DateTime now = DateTime.UtcNow;
                    foreach (var r in loaded)
                    {
                        if (existingById.TryGetValue(r.Id, out var prev))
                        {
                            r.LastRunUtc = prev.LastRunUtc;
                            r.LastDispatchedRoutes = prev.LastDispatchedRoutes;
                            r.LastDispatchedItems = prev.LastDispatchedItems;
                            r.LastTotalFee = prev.LastTotalFee;
                            r.LastSummary = prev.LastSummary;
                            r.NextRunUtc = prev.IntervalMinutes == r.IntervalMinutes && prev.NextRunUtc > DateTime.MinValue
                                ? prev.NextRunUtc
                                : (r.IntervalMinutes > 0 ? now.AddMinutes(r.IntervalMinutes) : DateTime.MinValue);
                        }
                        else
                        {
                            r.NextRunUtc = r.IntervalMinutes > 0 ? now.AddMinutes(r.IntervalMinutes) : DateTime.MinValue;
                        }
                    }

                    _rules.Clear();
                    _rules.AddRange(loaded);
                    _lastFileWriteUtc = mtime;
                }
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"[GlobalDepots] Failed to load rules from {RulesPath}: {ex.Message}");
            }
        }

        public void Tick()
        {
            float nowRt = Time.realtimeSinceStartup;
            if (nowRt - _lastTickRealtime < TickIntervalSeconds) return;
            _lastTickRealtime = nowRt;

            ReloadRulesIfChanged();

            if (!_config.GlobalDepotsEnabled.Value) return;
            if (!IsGameReady(out _)) return;

            List<GlobalDepotRule> dueRules = null;
            DateTime nowUtc = DateTime.UtcNow;

            lock (_lock)
            {
                foreach (var r in _rules)
                {
                    if (!r.Enabled || r.IntervalMinutes <= 0) continue;
                    if (r.NextRunUtc == DateTime.MinValue)
                    {
                        r.NextRunUtc = nowUtc.AddMinutes(r.IntervalMinutes);
                        continue;
                    }
                    if (nowUtc >= r.NextRunUtc)
                    {
                        if (dueRules == null) dueRules = new List<GlobalDepotRule>();
                        dueRules.Add(r);
                    }
                }
            }

            if (dueRules == null || dueRules.Count == 0) return;

            bool dryRun = _config.GlobalDepotsDryRun.Value;
            foreach (var r in dueRules)
            {
                try
                {
                    EvaluateOrExecuteRule(r, dryRun, isAdHoc: false);
                }
                catch (Exception ex)
                {
                    Plugin.Log?.LogError($"[GlobalDepots] Error executing scheduled rule '{r.Name}': {ex}");
                }
            }
        }

        public JsonObject GetStatusObject()
        {
            ReloadRulesIfChanged();
            int totalRules;
            int enabledRules;
            var eventsArr = new JsonArray();

            lock (_lock)
            {
                totalRules = _rules.Count;
                enabledRules = _rules.Count(r => r.Enabled);
                for (int i = _recentEvents.Count - 1; i >= 0; i--)
                {
                    eventsArr.Add(_recentEvents[i].ToJson());
                }
            }

            bool unlocked = false;
            try
            {
                unlocked = GamePlayer.current != null && CommandTabUnlocks.AreTradeRoutesUnlocked();
            }
            catch { }

            return new JsonObject
            {
                { "enabled", _config.GlobalDepotsEnabled.Value },
                { "dryRun", _config.GlobalDepotsDryRun.Value },
                { "minCreditReserve", _config.GlobalDepotsMinCreditReserve.Value },
                { "discordAlert", _config.GlobalDepotsDiscordAlert.Value },
                { "verboseLog", _config.GlobalDepotsVerboseLog.Value },
                { "tradeRoutesUnlocked", unlocked },
                { "rulesPath", Redact.FileName(RulesPath) },
                { "totalRules", totalRules },
                { "enabledRules", enabledRules },
                { "sessionDispatchedRoutes", _sessionDispatchedRoutes },
                { "sessionDispatchedItems", _sessionDispatchedItems },
                { "sessionTotalFees", _sessionTotalFees },
                { "lastSweepUtc", _lastSweepUtc == DateTime.MinValue ? string.Empty : _lastSweepUtc.ToString("o") },
                { "recentEvents", eventsArr }
            };
        }

        public string GetRulesJson()
        {
            ReloadRulesIfChanged();
            var arr = new JsonArray();
            lock (_lock)
            {
                foreach (var r in _rules)
                {
                    arr.Add(r.ToJson(includeRuntime: true));
                }
            }
            return new JsonObject
            {
                { "ok", true },
                { "rulesPath", Redact.FileName(RulesPath) },
                { "rules", arr }
            }.ToString();
        }

        public string SaveRulesJson(string body)
        {
            try
            {
                var parsed = JsonReader.Parse(body ?? "{}");
                if (!parsed.IsJsonObject || !parsed["rules"].IsJsonArray)
                {
                    return new JsonObject { { "ok", false }, { "error", "Expected JSON object with 'rules' array." } }.ToString();
                }

                var nextRules = new List<GlobalDepotRule>();
                foreach (var item in parsed["rules"].AsJsonArray)
                {
                    var r = GlobalDepotRule.FromJson(item);
                    if (r != null) nextRules.Add(r);
                }

                var saveArr = new JsonArray();
                foreach (var r in nextRules)
                {
                    saveArr.Add(r.ToJson(includeRuntime: false));
                }

                var doc = new JsonObject
                {
                    { "version", 1 },
                    { "rules", saveArr }
                };

                File.WriteAllText(RulesPath, doc.ToString(pretty: true));
                ReloadRulesIfChanged(force: true);

                return GetRulesJson();
            }
            catch (Exception ex)
            {
                return new JsonObject { { "ok", false }, { "error", ex.Message } }.ToString();
            }
        }

        public string UpdateConfigJson(string body)
        {
            try
            {
                var parsed = JsonReader.Parse(body ?? "{}");
                if (!parsed.IsJsonObject)
                {
                    return new JsonObject { { "ok", false }, { "error", "Expected JSON object." } }.ToString();
                }

                var obj = parsed.AsJsonObject;
                if (obj["enabled"].IsBoolean) _config.GlobalDepotsEnabled.Value = obj["enabled"].AsBoolean;
                if (obj["dryRun"].IsBoolean) _config.GlobalDepotsDryRun.Value = obj["dryRun"].AsBoolean;
                if (obj["minCreditReserve"].IsNumber)
                {
                    long val = (long)Math.Max(0, Math.Round(obj["minCreditReserve"].AsNumber));
                    _config.GlobalDepotsMinCreditReserve.Value = val;
                }
                if (obj["discordAlert"].IsBoolean) _config.GlobalDepotsDiscordAlert.Value = obj["discordAlert"].AsBoolean;
                if (obj["verboseLog"].IsBoolean) _config.GlobalDepotsVerboseLog.Value = obj["verboseLog"].AsBoolean;

                return new JsonObject
                {
                    { "ok", true },
                    { "status", GetStatusObject() }
                }.ToString();
            }
            catch (Exception ex)
            {
                return new JsonObject { { "ok", false }, { "error", ex.Message } }.ToString();
            }
        }

        public string GetLogJson()
        {
            var arr = new JsonArray();
            lock (_lock)
            {
                for (int i = _recentEvents.Count - 1; i >= 0; i--)
                {
                    arr.Add(_recentEvents[i].ToJson());
                }
            }
            return new JsonObject
            {
                { "ok", true },
                { "events", arr }
            }.ToString();
        }

        public string GetCatalogJson()
        {
            var stationsArr = new JsonArray();
            var sectorsArr = new JsonArray();
            var materialsArr = new JsonArray();
            var groupsArr = new JsonArray();

            foreach (var g in CargoMaterialGroupExtensions.All)
            {
                groupsArr.Add(new JsonObject
                {
                    { "id", g.ToString() },
                    { "name", TranslateIfNeeded(g.GetDisplayName(), g.ToString()) },
                    { "description", TranslateIfNeeded(g.GetDescription(), string.Empty) }
                });
            }
            groupsArr.Add(new JsonObject
            {
                { "id", GroupBossTraps },
                { "name", "Boss Traps" },
                { "description", "Crafted Signal Traps, Boss Cores, and Signal Fragments" }
            });

            try
            {
                var gp = GamePlayer.current;
                var map = GalaxyMapData.current;
                if (gp != null && map != null)
                {
                    var activeDepots = GetActiveDepotSet(map);

                    if (map.allSectors != null)
                    {
                        var sortedSectors = map.allSectors
                            .Where(s => s != null && !string.IsNullOrEmpty(s.guid))
                            .OrderBy(s => s.name ?? s.guid, StringComparer.OrdinalIgnoreCase);

                        foreach (var sec in sortedSectors)
                        {
                            var dep = SupplyNetwork.GetActiveDepot(sec) ?? SupplyNetwork.GetDepot(sec);
                            sectorsArr.Add(new JsonObject
                            {
                                { "guid", sec.guid },
                                { "name", TranslateIfNeeded(sec.name, sec.guid) },
                                { "hasDepot", dep != null },
                                { "depotName", dep != null ? TranslateIfNeeded(dep.name, dep.guid) : string.Empty }
                            });
                        }
                    }

                    var allStations = CollectAllUsableStations(gp, map, activeDepots);
                    foreach (var st in allStations)
                    {
                        bool isOutpost = st is PlayerStation;
                        bool isDepot = activeDepots.Contains(st);
                        bool isHome = st == gp.homeStation;
                        string kind = isOutpost
                            ? "outpost"
                            : (isDepot ? "depot" : (isHome ? "home" : "npc"));

                        float used = st.materialStorage != null ? st.materialStorage.spaceUsed : 0f;
                        float cap = st.materialStorage != null ? st.materialStorage.capacity : 0f;
                        int itemStacks = st.materialStorage?.items != null
                            ? st.materialStorage.items.Count(i => i != null && i.item != null && i.count > 0 && CanShipInGlobalDepot(i.item))
                            : 0;

                        string outpostType = string.Empty;
                        if (st is PlayerStation ps)
                        {
                            outpostType = ps.stationType.ToString();
                        }

                        stationsArr.Add(new JsonObject
                        {
                            { "guid", st.guid ?? string.Empty },
                            { "name", TranslateIfNeeded(st.name, st.guid ?? "Station") },
                            { "systemName", st.system != null ? TranslateIfNeeded(st.system.name, string.Empty) : string.Empty },
                            { "sectorGuid", st.system?.sector?.guid ?? string.Empty },
                            { "sectorName", st.system?.sector != null ? TranslateIfNeeded(st.system.sector.name, string.Empty) : string.Empty },
                            { "kind", kind },
                            { "outpostType", outpostType },
                            { "isHome", isHome },
                            { "isDepot", isDepot },
                            { "spaceUsed", Math.Round(used, 1) },
                            { "capacity", Math.Round(cap, 1) },
                            { "fillPct", cap > 0f ? Math.Round((used / cap) * 100.0, 1) : 0.0 },
                            { "shippableStacks", itemStacks }
                        });
                    }
                }
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"[GlobalDepots] Error building station/sector catalog: {ex.Message}");
            }

            try
            {
                if (InventoryItemType.all != null)
                {
                    var seen = new HashSet<string>(StringComparer.Ordinal);
                    var items = new List<(string Id, string Name, string Category, string Group, float M3)>();
                    foreach (var it in InventoryItemType.all)
                    {
                        if (it == null || string.IsNullOrEmpty(it.identifier)) continue;
                        if (!CargoRunEntry.CanShip(it)) continue;
                        if (!seen.Add(it.identifier)) continue;

                        string name = TranslateIfNeeded(!string.IsNullOrEmpty(it.displayName) ? it.displayName : it.identifier, it.identifier);
                        string grp = ResolveMaterialGroupName(it);
                        items.Add((it.identifier, name, it.itemCategory.ToString(), grp, it.m3));
                    }

                    items.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
                    foreach (var it in items)
                    {
                        materialsArr.Add(new JsonObject
                        {
                            { "id", it.Id },
                            { "name", it.Name },
                            { "category", it.Category },
                            { "group", it.Group },
                            { "m3", Math.Round(it.M3, 3) }
                        });
                    }
                }
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"[GlobalDepots] Error building material catalog: {ex.Message}");
            }

            return new JsonObject
            {
                { "ok", true },
                { "stations", stationsArr },
                { "sectors", sectorsArr },
                { "materials", materialsArr },
                { "groups", groupsArr }
            }.ToString();
        }

        public string PreviewRuleJson(string body)
        {
            try
            {
                var parsed = JsonReader.Parse(body ?? "{}");
                GlobalDepotRule rule = null;

                if (parsed.IsJsonObject && parsed["rule"].IsJsonObject)
                {
                    rule = GlobalDepotRule.FromJson(parsed["rule"]);
                }
                else if (parsed.IsJsonObject && parsed["ruleId"].IsString)
                {
                    string id = parsed["ruleId"].AsString;
                    lock (_lock)
                    {
                        rule = _rules.FirstOrDefault(r => string.Equals(r.Id, id, StringComparison.OrdinalIgnoreCase));
                    }
                }
                else if (parsed.IsJsonObject)
                {
                    rule = GlobalDepotRule.FromJson(parsed);
                }

                if (rule == null)
                {
                    return new JsonObject { { "ok", false }, { "error", "Rule payload or valid ruleId required." } }.ToString();
                }

                return EvaluateOrExecuteRule(rule, dryRun: true, isAdHoc: true).ToString();
            }
            catch (Exception ex)
            {
                return new JsonObject { { "ok", false }, { "error", ex.Message } }.ToString();
            }
        }

        public string RunJson(string body)
        {
            try
            {
                var parsed = JsonReader.Parse(body ?? "{}");
                if (!parsed.IsJsonObject)
                {
                    return new JsonObject { { "ok", false }, { "error", "Expected JSON object." } }.ToString();
                }

                var obj = parsed.AsJsonObject;
                bool dryRun = obj["dryRun"].IsBoolean ? obj["dryRun"].AsBoolean : _config.GlobalDepotsDryRun.Value;

                if (obj["rule"].IsJsonObject)
                {
                    var adHoc = GlobalDepotRule.FromJson(obj["rule"]);
                    if (adHoc == null)
                    {
                        return new JsonObject { { "ok", false }, { "error", "Invalid ad-hoc rule." } }.ToString();
                    }
                    return EvaluateOrExecuteRule(adHoc, dryRun, isAdHoc: true).ToString();
                }

                if (obj["ruleId"].IsString)
                {
                    string id = obj["ruleId"].AsString;
                    GlobalDepotRule rule;
                    lock (_lock)
                    {
                        rule = _rules.FirstOrDefault(r => string.Equals(r.Id, id, StringComparison.OrdinalIgnoreCase));
                    }
                    if (rule == null)
                    {
                        return new JsonObject { { "ok", false }, { "error", $"Rule '{id}' not found." } }.ToString();
                    }
                    return EvaluateOrExecuteRule(rule, dryRun, isAdHoc: false).ToString();
                }

                if (obj["all"].IsBoolean && obj["all"].AsBoolean)
                {
                    List<GlobalDepotRule> enabled;
                    lock (_lock)
                    {
                        enabled = _rules.Where(r => r.Enabled).ToList();
                    }

                    int totalRoutes = 0;
                    int totalItems = 0;
                    long totalFee = 0;
                    var resultsArr = new JsonArray();

                    foreach (var r in enabled)
                    {
                        var res = EvaluateOrExecuteRule(r, dryRun, isAdHoc: false);
                        resultsArr.Add(res);
                        if (res["dispatchedRoutes"].IsInteger) totalRoutes += res["dispatchedRoutes"].AsInteger;
                        if (res["dispatchedItems"].IsInteger) totalItems += res["dispatchedItems"].AsInteger;
                        if (res["totalFee"].IsNumber) totalFee += (long)res["totalFee"].AsNumber;
                    }

                    return new JsonObject
                    {
                        { "ok", true },
                        { "dryRun", dryRun },
                        { "rulesEvaluated", enabled.Count },
                        { "dispatchedRoutes", totalRoutes },
                        { "dispatchedItems", totalItems },
                        { "totalFee", totalFee },
                        { "results", resultsArr }
                    }.ToString();
                }

                return new JsonObject { { "ok", false }, { "error", "Specify 'ruleId', 'all': true, or 'rule': { ... }." } }.ToString();
            }
            catch (Exception ex)
            {
                return new JsonObject { { "ok", false }, { "error", ex.Message } }.ToString();
            }
        }

        private JsonObject EvaluateOrExecuteRule(GlobalDepotRule rule, bool dryRun, bool isAdHoc)
        {
            if (!IsGameReady(out string reason))
            {
                return new JsonObject
                {
                    { "ok", false },
                    { "dryRun", dryRun },
                    { "error", reason }
                };
            }

            var gp = GamePlayer.current;
            var map = GalaxyMapData.current;
            var activeDepots = GetActiveDepotSet(map);
            var dst = FindStationByGuid(map, rule.DestinationStationGuid);

            if (dst == null || dst.materialStorage == null)
            {
                return new JsonObject
                {
                    { "ok", false },
                    { "dryRun", dryRun },
                    { "error", $"Destination station '{rule.DestinationStationName}' ({rule.DestinationStationGuid}) not found." }
                };
            }

            if (!PlayerRoutes.IsUsableEndpoint(dst))
            {
                return new JsonObject
                {
                    { "ok", false },
                    { "dryRun", dryRun },
                    { "error", $"Destination '{TranslateIfNeeded(dst.name, dst.guid)}' is not a usable trade route endpoint." }
                };
            }

            // Compute in-flight incoming cargo & active route dedup sets for this destination
            float incomingM3ToDest = 0f;
            var incomingCountByItem = new Dictionary<string, int>(StringComparer.Ordinal);
            var activeSourceItems = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            var activeSourceCoversAll = new HashSet<string>(StringComparer.Ordinal);

            foreach (var existing in StationTrade.GetPlayerRoutes())
            {
                if (existing == null || existing.destination != dst) continue;
                bool active = existing.activeRun != null || existing.enabled;
                if (!active) continue;

                if (existing.activeRun != null && !existing.returning)
                {
                    incomingM3ToDest += existing.activeRun.totalM3;
                    if (existing.activeRun.entries != null)
                    {
                        string activeSrcGuid = existing.source != null ? existing.source.guid : null;
                        foreach (var e in existing.activeRun.entries)
                        {
                            if (e?.item == null) continue;
                            string key = GetItemMatchKey(e.item);
                            if (string.IsNullOrEmpty(key)) continue;
                            incomingCountByItem.TryGetValue(key, out int prev);
                            incomingCountByItem[key] = prev + e.amount;

                            if (!string.IsNullOrEmpty(activeSrcGuid))
                            {
                                if (!activeSourceItems.TryGetValue(activeSrcGuid, out var set))
                                {
                                    set = new HashSet<string>(StringComparer.Ordinal);
                                    activeSourceItems[activeSrcGuid] = set;
                                }
                                set.Add(key);
                            }
                        }
                    }
                }
                else if (existing.activeRun == null && existing.enabled)
                {
                    incomingM3ToDest += existing.PreviewShipment().m3;
                }

                if (existing.source != null && !string.IsNullOrEmpty(existing.source.guid))
                {
                    string srcGuid = existing.source.guid;
                    if (existing.rules != null)
                    {
                        foreach (var er in existing.rules)
                        {
                            if (er == null || er.kind != CargoKind.Material) continue;
                            if (er.IsAny)
                            {
                                activeSourceCoversAll.Add(srcGuid);
                            }
                            else
                            {
                                if (!activeSourceItems.TryGetValue(srcGuid, out var set))
                                {
                                    set = new HashSet<string>(StringComparer.Ordinal);
                                    activeSourceItems[srcGuid] = set;
                                }
                                if (er.typeIds != null)
                                {
                                    foreach (var tid in er.typeIds)
                                    {
                                        if (!string.IsNullOrEmpty(tid)) set.Add(tid);
                                    }
                                }
                            }
                        }
                    }
                }
            }

            bool hasFiniteDestCap = dst.materialStorage.capacity > 0f;
            float maxDestUsedM3 = hasFiniteDestCap
                ? dst.materialStorage.capacity * Mathf.Clamp(rule.DestMaxFillPct, 1f, 100f) / 100f
                : float.MaxValue;
            float remainingDestRoomM3 = hasFiniteDestCap
                ? Mathf.Max(0f, maxDestUsedM3 - dst.materialStorage.spaceUsed - incomingM3ToDest)
                : float.MaxValue;

            long remainingCredits = gp.credits;
            long creditReserve = Math.Max(0L, _config.GlobalDepotsMinCreditReserve.Value);
            int maxJumps = rule.MaxJumps > 0 ? Math.Min(200, rule.MaxJumps) : 200;

            var parsedGroups = rule.ParseGroups(rule.Groups);
            var parsedExcludedGroups = rule.ParseGroups(rule.ExcludedGroups);

            var allUsable = CollectAllUsableStations(gp, map, activeDepots);
            var dstSectorDepot = dst.system?.sector != null
                ? (SupplyNetwork.GetActiveDepot(dst.system.sector) ?? SupplyNetwork.GetDepot(dst.system.sector))
                : null;

            var matchesArr = new JsonArray();
            var skippedArr = new JsonArray();
            var liveEventsForAlert = new List<GlobalDepotDispatchEvent>();

            int dispatchedRoutes = 0;
            int dispatchedItems = 0;
            double totalVolumeM3 = 0.0;
            long totalFee = 0L;

            foreach (var src in allUsable)
            {
                if (!IsEligibleSource(rule, src, dst, activeDepots, dstSectorDepot, gp)) continue;

                // Collect matching shippable items at src
                var candidates = new List<(InventoryItemType Item, int Avail, float UnitM3)>();
                int rawMatchingCount = 0;

                if (src.materialStorage?.items != null)
                {
                    foreach (var entry in src.materialStorage.items)
                    {
                        if (entry?.item == null || entry.count <= 0) continue;
                        if (!CoversItem(entry.item, rule, parsedGroups, parsedExcludedGroups))
                        {
                            continue;
                        }

                        rawMatchingCount += entry.count;
                        string itemKey = GetItemMatchKey(entry.item);

                        // Dedup check against existing active route from same src -> dst
                        if (activeSourceCoversAll.Contains(src.guid)) continue;
                        if (activeSourceItems.TryGetValue(src.guid, out var coveredIds)
                            && (coveredIds.Contains(itemKey) || (!string.IsNullOrEmpty(entry.item.identifier) && coveredIds.Contains(entry.item.identifier))))
                        {
                            continue;
                        }

                        int keep = Math.Max(0, rule.ReserveAtSource);
                        if (src is PlayerStation ps)
                        {
                            int exportKeep = SupplyExport.GetKeepAmount(ps, entry.item);
                            if (exportKeep == int.MaxValue) continue;
                            keep = Math.Max(keep, exportKeep);
                        }

                        int avail = entry.count - keep;
                        if (avail <= 0) continue;

                        if (rule.DestTargetCap > 0)
                        {
                            int atDest = dst.materialStorage.GetCount(entry.item);
                            incomingCountByItem.TryGetValue(itemKey, out int inc);
                            int need = rule.DestTargetCap - (atDest + inc);
                            if (need <= 0) continue;
                            avail = Math.Min(avail, need);
                        }

                        float unitM3 = entry.item.m3 > 0f ? entry.item.m3 : 0.01f;
                        candidates.Add((entry.item, avail, unitM3));
                    }
                }

                if (candidates.Count == 0)
                {
                    if (rawMatchingCount > 0)
                    {
                        skippedArr.Add(BuildSkipJson(src, -1, rawMatchingCount, 0f, "Already in transit, reserved, or destination cap met"));
                    }
                    continue;
                }

                int jumps = map.GetJumpDistance(src.system, dst.system, maxJumps);
                if (jumps < 0)
                {
                    skippedArr.Add(BuildSkipJson(src, -1, candidates.Sum(c => c.Avail), 0f, $"Exceeds max jumps ({maxJumps}) or unreachable"));
                    continue;
                }

                // Pack up to min(CargoRoute.MaxConvoyM3, remainingDestRoomM3)
                float convoyBudgetM3 = hasFiniteDestCap
                    ? Mathf.Min(CargoRoute.MaxConvoyM3, remainingDestRoomM3)
                    : CargoRoute.MaxConvoyM3;

                if (convoyBudgetM3 <= 0.001f)
                {
                    skippedArr.Add(BuildSkipJson(src, jumps, candidates.Sum(c => c.Avail), 0f, $"Destination at/above {rule.DestMaxFillPct:0.#}% fill cap"));
                    continue;
                }

                var packed = new List<(InventoryItemType Item, int Qty, float M3)>();
                float packedM3 = 0f;
                int packedCount = 0;

                foreach (var c in candidates)
                {
                    float roomLeft = convoyBudgetM3 - packedM3;
                    if (roomLeft <= 0.001f) break;

                    int maxFit = (int)Math.Floor(roomLeft / c.UnitM3);
                    int qty = Math.Min(c.Avail, maxFit);
                    if (qty <= 0) continue;

                    float m3 = qty * c.UnitM3;
                    packed.Add((c.Item, qty, m3));
                    packedM3 += m3;
                    packedCount += qty;
                }

                if (packed.Count == 0)
                {
                    skippedArr.Add(BuildSkipJson(src, jumps, candidates.Sum(c => c.Avail), 0f, "Insufficient destination room for 1 unit"));
                    continue;
                }

                // Enforce batch threshold
                bool meetsBatch;
                if (rule.MinItemCount > 0 && rule.MinVolumeM3 > 0f)
                {
                    meetsBatch = packedCount >= rule.MinItemCount || packedM3 >= rule.MinVolumeM3;
                }
                else if (rule.MinItemCount > 0)
                {
                    meetsBatch = packedCount >= rule.MinItemCount;
                }
                else if (rule.MinVolumeM3 > 0f)
                {
                    meetsBatch = packedM3 >= rule.MinVolumeM3;
                }
                else
                {
                    meetsBatch = true;
                }

                if (!meetsBatch)
                {
                    skippedArr.Add(BuildSkipJson(src, jumps, packedCount, packedM3, $"Below batch threshold (min {rule.MinItemCount} qty / {rule.MinVolumeM3:0.#} m³)"));
                    continue;
                }

                // Estimate fee & transit time via scratch CargoRoute (works for both standard and stateful items)
                var scratch = CargoRoute.Create(new PlayerRoutes(), src, dst, jumps);
                scratch.isFastTransit = rule.FastTransit;

                float estFeeFloat = scratch.PreviewTripFee(packedM3);
                long estFee = (long)Math.Ceiling(estFeeFloat);
                int estTransitSec = (int)Math.Round(scratch.PreviewTripTime(packedM3));

                if (rule.MaxFeePerRoute > 0f && estFeeFloat > rule.MaxFeePerRoute)
                {
                    skippedArr.Add(BuildSkipJson(src, jumps, packedCount, packedM3, $"Fee ${estFee:N0} exceeds cap ${rule.MaxFeePerRoute:N0}"));
                    continue;
                }

                if (remainingCredits - estFee < creditReserve)
                {
                    skippedArr.Add(BuildSkipJson(src, jumps, packedCount, packedM3, $"Would drop credits below reserve (${creditReserve:N0})"));
                    continue;
                }

                // Commit dispatch (live or dry-run)
                if (!dryRun)
                {
                    bool hasStatefulItem = packed.Any(p => !CargoRunEntry.CanShip(p.Item));
                    if (hasStatefulItem)
                    {
                        if (!gp.CanAfford(estFeeFloat))
                        {
                            skippedArr.Add(BuildSkipJson(src, jumps, packedCount, packedM3, $"Insufficient credits for fee (${estFee:N0})"));
                            continue;
                        }

                        gp.RemoveCredits(estFeeFloat, "TradeGoods");
                        CargoRoute route = gp.routes.AddRoute(src, dst, jumps);
                        route.rules.Clear();
                        route.isFastTransit = rule.FastTransit;
                        route.isRepeating = false;
                        route.keepWhenDone = false;
                        route.Rename(BuildRouteName(rule.Name));

                        var manifest = new List<CargoRunEntry>(packed.Count);
                        foreach (var p in packed)
                        {
                            manifest.Add(new CargoRunEntry(p.Item, p.Qty));
                        }
                        route.DispatchNow(manifest);
                    }
                    else
                    {
                        CargoRoute route = gp.routes.AddRoute(src, dst, jumps);
                        route.rules.Clear();
                        foreach (var p in packed)
                        {
                            route.rules.Add(new CargoRouteRule(
                                CargoKind.Material,
                                new List<string> { p.Item.identifier },
                                RuleMode.FixedAmount,
                                p.Qty));
                        }
                        route.isFastTransit = rule.FastTransit;
                        route.isRepeating = false;
                        route.keepWhenDone = false;
                        route.Rename(BuildRouteName(rule.Name));
                    }
                }

                // Deduct budgets for subsequent sources in this sweep
                remainingCredits -= estFee;
                if (hasFiniteDestCap)
                {
                    remainingDestRoomM3 = Mathf.Max(0f, remainingDestRoomM3 - packedM3);
                }
                foreach (var p in packed)
                {
                    string key = GetItemMatchKey(p.Item);
                    incomingCountByItem.TryGetValue(key, out int prev);
                    incomingCountByItem[key] = prev + p.Qty;
                }

                dispatchedRoutes++;
                dispatchedItems += packedCount;
                totalVolumeM3 += packedM3;
                totalFee += estFee;

                string srcName = TranslateIfNeeded(src.name, src.guid);
                string srcSys = src.system != null ? TranslateIfNeeded(src.system.name, string.Empty) : string.Empty;
                string dstName = TranslateIfNeeded(dst.name, dst.guid);
                string dstSys = dst.system != null ? TranslateIfNeeded(dst.system.name, string.Empty) : string.Empty;
                string itemsSummary = BuildItemsSummary(packed);

                var itemsJson = new JsonArray();
                foreach (var p in packed)
                {
                    itemsJson.Add(new JsonObject
                    {
                        { "id", p.Item.identifier },
                        { "name", TranslateIfNeeded(!string.IsNullOrEmpty(p.Item.displayName) ? p.Item.displayName : p.Item.identifier, p.Item.identifier) },
                        { "count", p.Qty },
                        { "volumeM3", Math.Round(p.M3, 1) }
                    });
                }

                matchesArr.Add(new JsonObject
                {
                    { "sourceGuid", src.guid },
                    { "sourceStation", srcName },
                    { "sourceSystem", srcSys },
                    { "sourceSector", src.system?.sector != null ? TranslateIfNeeded(src.system.sector.name, string.Empty) : string.Empty },
                    { "jumps", jumps },
                    { "totalItems", packedCount },
                    { "volumeM3", Math.Round(packedM3, 1) },
                    { "fee", estFee },
                    { "transitSeconds", estTransitSec },
                    { "itemsSummary", itemsSummary },
                    { "items", itemsJson }
                });

                var evt = new GlobalDepotDispatchEvent
                {
                    TimestampUtc = DateTime.UtcNow.ToString("o"),
                    RuleId = rule.Id ?? string.Empty,
                    RuleName = rule.Name ?? "One-Off Sweep",
                    SourceStationName = srcName,
                    SourceSystemName = srcSys,
                    DestinationStationName = dstName,
                    DestinationSystemName = dstSys,
                    Jumps = jumps,
                    TotalItems = packedCount,
                    VolumeM3 = packedM3,
                    Fee = estFee,
                    TransitSeconds = estTransitSec,
                    ItemsSummary = itemsSummary,
                    DryRun = dryRun,
                    Action = dryRun ? "DryRun" : "Dispatched"
                };

                if (!isAdHoc || !dryRun)
                {
                    RecordEvent(evt);
                }
                if (!dryRun)
                {
                    liveEventsForAlert.Add(evt);
                }

                if (_config.GlobalDepotsVerboseLog.Value || !dryRun)
                {
                    Plugin.Log?.LogInfo(
                        $"[GlobalDepots][{(dryRun ? "DryRun" : "Dispatched")}] Rule '{rule.Name}': {srcName} -> {dstName} ({jumps}j) | {itemsSummary} ({packedM3:0.#} m³, ${estFee:N0})");
                }
            }

            DateTime nowUtc = DateTime.UtcNow;
            if (!isAdHoc)
            {
                lock (_lock)
                {
                    rule.LastRunUtc = nowUtc;
                    rule.NextRunUtc = rule.IntervalMinutes > 0 ? nowUtc.AddMinutes(rule.IntervalMinutes) : DateTime.MinValue;
                    rule.LastDispatchedRoutes = dispatchedRoutes;
                    rule.LastDispatchedItems = dispatchedItems;
                    rule.LastTotalFee = totalFee;
                    rule.LastSummary = dispatchedRoutes > 0
                        ? $"{(dryRun ? "[DryRun] " : string.Empty)}{dispatchedRoutes} route(s), {dispatchedItems:N0} items, ${totalFee:N0}"
                        : "No qualifying stock";
                }
            }

            if (!dryRun && dispatchedRoutes > 0)
            {
                _sessionDispatchedRoutes += dispatchedRoutes;
                _sessionDispatchedItems += dispatchedItems;
                _sessionTotalFees += totalFee;
                _lastSweepUtc = nowUtc;

                if (_config.GlobalDepotsDiscordAlert.Value && liveEventsForAlert.Count > 0)
                {
                    BroadcastGlobalDepotAlert(rule.Name ?? "Global Depot", TranslateIfNeeded(dst.name, dst.guid), dispatchedRoutes, dispatchedItems, totalFee, liveEventsForAlert);
                }
            }

            return new JsonObject
            {
                { "ok", true },
                { "dryRun", dryRun },
                { "ruleName", rule.Name ?? string.Empty },
                { "destinationStation", TranslateIfNeeded(dst.name, dst.guid) },
                { "destinationSystem", dst.system != null ? TranslateIfNeeded(dst.system.name, string.Empty) : string.Empty },
                { "destinationFreeM3", hasFiniteDestCap ? Math.Round(remainingDestRoomM3, 1) : -1 },
                { "dispatchedRoutes", dispatchedRoutes },
                { "dispatchedItems", dispatchedItems },
                { "totalVolumeM3", Math.Round(totalVolumeM3, 1) },
                { "totalFee", totalFee },
                { "matches", matchesArr },
                { "skipped", skippedArr }
            };
        }

        private static bool IsEligibleSource(
            GlobalDepotRule rule,
            SpaceStation src,
            SpaceStation dst,
            HashSet<SpaceStation> activeDepots,
            SpaceStation dstSectorDepot,
            GamePlayer gp)
        {
            if (src == null || src == dst || src.materialStorage == null) return false;
            if (!PlayerRoutes.IsUsableEndpoint(src)) return false;

            if (rule.ExcludedStationGuids != null && rule.ExcludedStationGuids.Contains(src.guid))
            {
                return false;
            }

            switch (rule.SourceScope)
            {
                case GlobalDepotSourceScope.NpcStationsOnly:
                    if (src is PlayerStation) return false;
                    if (activeDepots.Contains(src)) return false;
                    if (src == gp.homeStation) return false;
                    if (src.faction == Faction.player) return false;
                    return true;

                case GlobalDepotSourceScope.OutsideDestinationNetwork:
                    if (src is PlayerStation) return false;
                    if (dstSectorDepot != null && src == dstSectorDepot) return false;
                    if (activeDepots.Contains(dst) && dst.system?.sector != null && src.system?.sector == dst.system.sector && src.faction == Faction.player)
                    {
                        return false;
                    }
                    return true;

                case GlobalDepotSourceScope.SpecificSources:
                    bool matchStation = rule.SourceStationGuids != null && rule.SourceStationGuids.Contains(src.guid);
                    bool matchSector = src.system?.sector != null
                        && rule.SourceSectorGuids != null
                        && rule.SourceSectorGuids.Contains(src.system.sector.guid);
                    return matchStation || matchSector;

                case GlobalDepotSourceScope.AllUsableStations:
                default:
                    return true;
            }
        }

        private static void BroadcastGlobalDepotAlert(
            string ruleName,
            string destinationName,
            int routeCount,
            int totalItems,
            long totalFee,
            List<GlobalDepotDispatchEvent> events)
        {
            try
            {
                var routesArr = new JsonArray();
                foreach (var e in events)
                {
                    routesArr.Add(new JsonObject
                    {
                        { "sourceStation", e.SourceStationName },
                        { "sourceSystem", e.SourceSystemName },
                        { "jumps", e.Jumps },
                        { "totalItems", e.TotalItems },
                        { "volumeM3", Math.Round(e.VolumeM3, 1) },
                        { "fee", e.Fee },
                        { "itemsSummary", e.ItemsSummary }
                    });
                }

                var payload = new JsonObject
                {
                    { "kind", "globaldepot" },
                    { "ruleName", ruleName },
                    { "stationName", destinationName },
                    { "routeCount", routeCount },
                    { "totalItems", totalItems },
                    { "totalFee", totalFee },
                    { "routes", routesArr }
                };

                EchoMonitor.Plugin.BroadcastSseEvent("enhanced_alert", payload.ToString());
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogDebug($"[GlobalDepots] Failed to broadcast Discord alert: {ex.Message}");
            }
        }

        private void RecordEvent(GlobalDepotDispatchEvent evt)
        {
            lock (_lock)
            {
                _recentEvents.Add(evt);
                while (_recentEvents.Count > MaxRecentEvents)
                {
                    _recentEvents.RemoveAt(0);
                }
            }
        }

        private static bool IsGameReady(out string reason)
        {
            var gp = GamePlayer.current;
            if (gp == null || GalaxyMapData.current == null)
            {
                reason = "Not currently in game.";
                return false;
            }
            if (gp.routes == null)
            {
                reason = "Player trade routes system is not initialized.";
                return false;
            }
            if (!CommandTabUnlocks.AreTradeRoutesUnlocked())
            {
                reason = "Player trade routes are not unlocked yet.";
                return false;
            }
            reason = string.Empty;
            return true;
        }

        private static HashSet<SpaceStation> GetActiveDepotSet(GalaxyMapData map)
        {
            var set = new HashSet<SpaceStation>();
            if (map?.allSectors == null) return set;
            foreach (var sec in map.allSectors)
            {
                if (sec == null) continue;
                var dep = SupplyNetwork.GetActiveDepot(sec) ?? SupplyNetwork.GetDepot(sec);
                if (dep != null) set.Add(dep);
            }
            return set;
        }

        private static List<SpaceStation> CollectAllUsableStations(GamePlayer gp, GalaxyMapData map, HashSet<SpaceStation> activeDepots)
        {
            var seen = new HashSet<SpaceStation>();
            var list = new List<SpaceStation>();

            void TryAdd(SpaceStation st)
            {
                if (st != null && st.materialStorage != null && !string.IsNullOrEmpty(st.guid) && PlayerRoutes.IsUsableEndpoint(st) && seen.Add(st))
                {
                    list.Add(st);
                }
            }

            foreach (var ps in PlayerStation.GetAllOwned()) TryAdd(ps);
            foreach (var dep in activeDepots) TryAdd(dep);
            if (gp.homeStation != null) TryAdd(gp.homeStation);

            if (map?.allSystems != null)
            {
                foreach (var sys in map.allSystems)
                {
                    if (sys?.pointsOfInterest == null) continue;
                    foreach (var poi in sys.pointsOfInterest)
                    {
                        if (poi is SpaceStation ss) TryAdd(ss);
                    }
                }
            }

            return list;
        }

        private static SpaceStation FindStationByGuid(GalaxyMapData map, string guid)
        {
            if (string.IsNullOrEmpty(guid) || map?.allSystems == null) return null;
            foreach (var sys in map.allSystems)
            {
                if (sys?.pointsOfInterest == null) continue;
                foreach (var poi in sys.pointsOfInterest)
                {
                    if (poi is SpaceStation ss && string.Equals(ss.guid, guid, StringComparison.OrdinalIgnoreCase))
                    {
                        return ss;
                    }
                }
            }
            return null;
        }

        private static JsonObject BuildSkipJson(SpaceStation src, int jumps, int count, float m3, string reason)
        {
            return new JsonObject
            {
                { "sourceGuid", src.guid ?? string.Empty },
                { "sourceStation", TranslateIfNeeded(src.name, src.guid ?? "Station") },
                { "sourceSystem", src.system != null ? TranslateIfNeeded(src.system.name, string.Empty) : string.Empty },
                { "jumps", jumps },
                { "count", count },
                { "volumeM3", Math.Round(m3, 1) },
                { "reason", reason }
            };
        }

        private static string BuildItemsSummary(List<(InventoryItemType Item, int Qty, float M3)> packed)
        {
            var parts = new List<string>();
            int limit = Math.Min(3, packed.Count);
            for (int i = 0; i < limit; i++)
            {
                var p = packed[i];
                string nm = TranslateIfNeeded(!string.IsNullOrEmpty(p.Item.displayName) ? p.Item.displayName : p.Item.identifier, p.Item.identifier);
                parts.Add($"{p.Qty:N0}x {nm}");
            }
            if (packed.Count > limit)
            {
                parts.Add($"+{packed.Count - limit} more");
            }
            return string.Join(", ", parts);
        }

        private static string BuildRouteName(string ruleName)
        {
            string raw = "GD: " + (string.IsNullOrWhiteSpace(ruleName) ? "Consolidate" : ruleName.Trim());
            return raw.Length > CargoRoute.MaxCustomNameLength
                ? raw.Substring(0, CargoRoute.MaxCustomNameLength)
                : raw;
        }

        private static string ResolveMaterialGroupName(InventoryItemType item)
        {
            if (IsBossTrapGroupItem(item)) return GroupBossTraps;
            foreach (var g in CargoMaterialGroupExtensions.All)
            {
                if (g.Contains(item)) return g.ToString();
            }
            return "Other";
        }

        internal static bool IsSignalTrapItem(InventoryItemType item)
        {
            if (item == null) return false;
            return item.GetComponent<SignalTrapItem>() != null
                || item.itemBuilder is SignalTrapBuilder
                || item.TryGetState<SignalTrapState>(out _);
        }

        internal static bool IsBossTrapGroupItem(InventoryItemType item)
        {
            if (item == null || item.missionItem) return false;
            return IsSignalTrapItem(item)
                || item.itemCategory == ItemCategory.BossSignal
                || item.itemCategory == ItemCategory.SignalFragment
                || item.GetComponent<BossCore>() != null;
        }

        internal static bool CanShipInGlobalDepot(InventoryItemType item)
        {
            if (item == null || item.missionItem) return false;
            return CargoRunEntry.CanShip(item) || IsSignalTrapItem(item);
        }

        private static string GetItemMatchKey(InventoryItemType item)
        {
            if (item == null) return string.Empty;
            if (item.TryGetState<SignalTrapState>(out var st))
            {
                return $"{item.identifier}|{st.bossId}|{st.levelOffset}";
            }
            return item.identifier ?? string.Empty;
        }

        private static bool CoversItem(
            InventoryItemType item,
            GlobalDepotRule rule,
            List<CargoMaterialGroup> parsedGroups,
            List<CargoMaterialGroup> parsedExcludedGroups)
        {
            if (!CanShipInGlobalDepot(item)) return false;

            bool hasBossTrapsGroup = ContainsIgnoreCase(rule.Groups, GroupBossTraps);
            bool excludesBossTrapsGroup = ContainsIgnoreCase(rule.ExcludedGroups, GroupBossTraps);

            if (MatchesItemIdList(item, rule.ItemIds))
            {
                return true;
            }

            if (MatchesItemIdList(item, rule.ExcludedItemIds)) return false;
            if (excludesBossTrapsGroup && IsBossTrapGroupItem(item)) return false;
            if (MaterialSelection.InAnyGroup(parsedExcludedGroups, item)) return false;

            bool hasAnyFilter = (rule.ItemIds != null && rule.ItemIds.Count > 0)
                || parsedGroups.Count > 0
                || hasBossTrapsGroup;

            if (hasAnyFilter)
            {
                if (hasBossTrapsGroup && IsBossTrapGroupItem(item)) return true;
                return MaterialSelection.InAnyGroup(parsedGroups, item);
            }

            return true;
        }

        private static bool MatchesItemIdList(InventoryItemType item, List<string> ids)
        {
            if (item == null || ids == null || ids.Count == 0) return false;
            if (!string.IsNullOrEmpty(item.identifier) && ids.Contains(item.identifier)) return true;
            if (item.itemBuilder != null && !string.IsNullOrEmpty(item.itemBuilder.name) && ids.Contains(item.itemBuilder.name)) return true;
            return false;
        }

        private static bool ContainsIgnoreCase(List<string> list, string target)
        {
            if (list == null || list.Count == 0) return false;
            for (int i = 0; i < list.Count; i++)
            {
                if (string.Equals(list[i], target, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        private static string TranslateIfNeeded(string text, string fallback)
        {
            if (string.IsNullOrEmpty(text)) return fallback ?? string.Empty;
            if (text.StartsWith("@", StringComparison.Ordinal))
            {
                try
                {
                    string translated = Translation.Translate(text);
                    if (!string.IsNullOrEmpty(translated)) return translated;
                }
                catch { }
            }
            return text;
        }
    }
}

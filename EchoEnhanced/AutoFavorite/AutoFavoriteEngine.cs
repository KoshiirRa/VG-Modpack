using System;
using System.Collections.Generic;
using System.IO;
using Behaviour.Equipment.Aspect;
using LightJson;
using Source.Item;
using Source.Util;

namespace EchoEnhanced.AutoFavorite
{
    public sealed class ScanResult
    {
        public int InventoriesScanned { get; set; }
        public int ItemsScanned { get; set; }
        public int AlreadyFavourited { get; set; }
        public int Matched { get; set; }
        public int Unfavourited { get; set; }
        public bool DryRun { get; set; }
    }

    public sealed class AutoFavoriteEvent
    {
        public string Timestamp { get; set; }
        public string DisplayName { get; set; }
        public string Rarity { get; set; }
        public int ItemLevel { get; set; }
        public string Category { get; set; }
        public string RuleName { get; set; }
        public bool DryRun { get; set; }
    }

    public sealed class AutoFavoriteEngine
    {
        private const int MaxRecentEvents = 50;

        private readonly EchoEnhancedConfig _config;
        private readonly string _rulesPath;
        private readonly object _lock = new object();
        private readonly List<AutoFavoriteEvent> _recentEvents = new List<AutoFavoriteEvent>();
        private List<AutoFavoriteRule> _rules = new List<AutoFavoriteRule>();
        private DateTime _lastWriteUtc = DateTime.MinValue;

        public string RulesPath => _rulesPath;
        public int RuleCount
        {
            get { lock (_lock) { return _rules.Count; } }
        }

        public AutoFavoriteEngine(EchoEnhancedConfig config, string bepInExConfigPath)
        {
            _config = config;
            string dir = Path.Combine(bepInExConfigPath, "EchoEnhanced");
            Directory.CreateDirectory(dir);
            _rulesPath = Path.Combine(dir, "auto_favorite_rules.json");

            EnsureDefaultRulesFile();
            ReloadRulesIfChanged(force: true);
        }

        public void ReloadRulesIfChanged(bool force = false)
        {
            try
            {
                if (!File.Exists(_rulesPath))
                {
                    EnsureDefaultRulesFile();
                }

                DateTime writeUtc = File.GetLastWriteTimeUtc(_rulesPath);
                if (!force && writeUtc == _lastWriteUtc) return;

                string json = File.ReadAllText(_rulesPath);
                var parsed = AutoFavoriteRule.ParseRulesJson(json);

                int enabledCount = 0;
                for (int i = 0; i < parsed.Count; i++)
                {
                    if (parsed[i].Enabled) enabledCount++;
                }

                lock (_lock)
                {
                    _rules = parsed;
                    _lastWriteUtc = writeUtc;
                }

                Plugin.Log?.LogInfo($"[AutoFavorite] Loaded {parsed.Count} rules ({enabledCount} enabled) from {_rulesPath}");
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogError($"[AutoFavorite] Failed to load rules from {_rulesPath}: {ex.Message}");
            }
        }

        public string GetRulesJson()
        {
            EnsureDefaultRulesFile();
            return File.ReadAllText(_rulesPath);
        }

        public string SaveRulesJson(string rawJson)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(rawJson))
                {
                    return new JsonObject { { "ok", false }, { "error", "Empty JSON payload." } }.ToString();
                }

                var parsed = AutoFavoriteRule.ParseRulesJson(rawJson);
                File.WriteAllText(_rulesPath, rawJson);
                ReloadRulesIfChanged(force: true);

                return new JsonObject
                {
                    { "ok", true },
                    { "ruleCount", parsed.Count }
                }.ToString();
            }
            catch (Exception ex)
            {
                return new JsonObject
                {
                    { "ok", false },
                    { "error", ex.Message }
                }.ToString();
            }
        }

        private bool HasAnyEnabledRule()
        {
            lock (_lock)
            {
                for (int i = 0; i < _rules.Count; i++)
                {
                    if (_rules[i].Enabled) return true;
                }
            }
            return false;
        }

        public bool MatchesAnyEnabledRule(ModuleSnapshot snap)
        {
            if (snap == null) return false;
            ReloadRulesIfChanged(force: false);

            List<AutoFavoriteRule> rules;
            lock (_lock)
            {
                rules = _rules;
            }

            for (int i = 0; i < rules.Count; i++)
            {
                if (rules[i].Matches(snap)) return true;
            }
            return false;
        }

        public JsonObject GetStatusObject()
        {
            ReloadRulesIfChanged(force: false);

            var eventsArr = new JsonArray();
            int ruleCount;
            int enabledCount = 0;

            lock (_lock)
            {
                ruleCount = _rules.Count;
                for (int i = 0; i < _rules.Count; i++)
                {
                    if (_rules[i].Enabled) enabledCount++;
                }

                for (int i = _recentEvents.Count - 1; i >= 0; i--)
                {
                    var ev = _recentEvents[i];
                    eventsArr.Add(new JsonObject
                    {
                        { "timestamp", ev.Timestamp },
                        { "displayName", ev.DisplayName },
                        { "rarity", ev.Rarity },
                        { "itemLevel", ev.ItemLevel },
                        { "category", ev.Category },
                        { "ruleName", ev.RuleName },
                        { "dryRun", ev.DryRun }
                    });
                }
            }

            return new JsonObject
            {
                { "enabled", _config.AutoFavoriteEnabled.Value },
                { "armoryOnly", _config.AutoFavoriteArmoryOnly.Value },
                { "dryRun", _config.AutoFavoriteDryRun.Value },
                { "scanOnLoad", _config.AutoFavoriteScanOnLoad.Value },
                { "verboseLog", _config.AutoFavoriteVerboseLog.Value },
                { "onlyMatching", _config.AutoFavoriteOnlyMatching.Value },
                { "ruleCount", ruleCount },
                { "enabledRuleCount", enabledCount },
                { "rulesPath", Redact.FileName(_rulesPath) },
                { "recentEvents", eventsArr }
            };
        }

        public string GetStatusJson(string pluginVersion)
        {
            return new JsonObject
            {
                { "installed", true },
                { "version", pluginVersion },
                { "autoFavorite", GetStatusObject() }
            }.ToString();
        }

        public string UpdateConfigJson(string rawJson)
        {
            try
            {
                var val = JsonValue.Parse(rawJson);
                if (!val.IsJsonObject)
                {
                    return new JsonObject { { "ok", false }, { "error", "Expected JSON object." } }.ToString();
                }

                var obj = val.AsJsonObject;
                if (obj["enabled"].IsBoolean) _config.AutoFavoriteEnabled.Value = obj["enabled"].AsBoolean;
                if (obj["armoryOnly"].IsBoolean) _config.AutoFavoriteArmoryOnly.Value = obj["armoryOnly"].AsBoolean;
                if (obj["dryRun"].IsBoolean) _config.AutoFavoriteDryRun.Value = obj["dryRun"].AsBoolean;
                if (obj["scanOnLoad"].IsBoolean) _config.AutoFavoriteScanOnLoad.Value = obj["scanOnLoad"].AsBoolean;
                if (obj["verboseLog"].IsBoolean) _config.AutoFavoriteVerboseLog.Value = obj["verboseLog"].AsBoolean;
                if (obj["onlyMatching"].IsBoolean) _config.AutoFavoriteOnlyMatching.Value = obj["onlyMatching"].AsBoolean;

                return new JsonObject { { "ok", true } }.ToString();
            }
            catch (Exception ex)
            {
                return new JsonObject { { "ok", false }, { "error", ex.Message } }.ToString();
            }
        }

        public bool EvaluateAndApply(Inventory inventory, Inventory.InventoryItem entry, bool allowWhenDisabled = false)
        {
            if (!_config.Enabled.Value) return false;
            if (!allowWhenDisabled && !_config.AutoFavoriteEnabled.Value) return false;
            if (inventory == null || entry == null || entry.item == null) return false;
            if (!entry.item.CanFavourite()) return false;
            if (entry.favourite)
            {
                if (!_config.AutoFavoriteOnlyMatching.Value) return false;
                if (_config.AutoFavoriteArmoryOnly.Value)
                {
                    if (!ModuleInspector.IsArmoryInventory(inventory)) return false;
                }
                else if (!ModuleInspector.IsPlayerInventory(inventory))
                {
                    return false;
                }
                ReloadRulesIfChanged(force: false);
                if (!HasAnyEnabledRule()) return false;
                var favSnap = ModuleInspector.Inspect(entry.item);
                if (!MatchesAnyEnabledRule(favSnap))
                {
                    bool favDryRun = _config.AutoFavoriteDryRun.Value || !_config.AutoFavoriteEnabled.Value;
                    if (!favDryRun)
                    {
                        entry.favourite = false;
                        inventory.MarkChanged();
                    }
                    RecordEvent(favSnap, "[Unfavorited] No matching rule", favDryRun);
                    string unfavPrefix = favDryRun ? "[AutoFavorite][DryRun] Would unfavourite" : "[AutoFavorite] Unfavourited";
                    Plugin.Log?.LogInfo(
                        $"{unfavPrefix} {favSnap.Rarity} {favSnap.DisplayName} (iLvl {favSnap.ItemLevel}, {favSnap.Category}) — no enabled rule matched");
                }
                return false;
            }
            if (_config.AutoFavoriteArmoryOnly.Value)
            {
                if (!ModuleInspector.IsArmoryInventory(inventory)) return false;
            }
            else if (!ModuleInspector.IsPlayerInventory(inventory))
            {
                return false;
            }

            ReloadRulesIfChanged(force: false);

            List<AutoFavoriteRule> rules;
            lock (_lock)
            {
                rules = _rules;
            }
            if (rules.Count == 0) return false;

            var snap = ModuleInspector.Inspect(entry.item);

            for (int i = 0; i < rules.Count; i++)
            {
                var rule = rules[i];
                if (!rule.Matches(snap)) continue;

                bool dryRun = _config.AutoFavoriteDryRun.Value || !_config.AutoFavoriteEnabled.Value;
                if (!dryRun)
                {
                    entry.favourite = true;
                    inventory.MarkChanged();
                }

                RecordEvent(snap, rule.Name, dryRun);

                string prefix = dryRun ? "[AutoFavorite][DryRun] Would favourite" : "[AutoFavorite] Favourited";
                Plugin.Log?.LogInfo(
                    $"{prefix} {snap.Rarity} {snap.DisplayName} (iLvl {snap.ItemLevel}, {snap.Category}) — matched rule '{rule.Name}'");
                return true;
            }

            if (_config.AutoFavoriteVerboseLog.Value && (ModuleInspector.IsEquipmentCategory(snap.Category) || ModuleInspector.IsGatherableCategory(snap.Category)))
            {
                Plugin.Log?.LogInfo(
                    $"[AutoFavorite][Skip] {snap.Rarity} {snap.DisplayName} (iLvl {snap.ItemLevel}, {snap.Category}, substats={snap.Substats.Count}, aspects={snap.Aspects.Count})");
            }

            return false;
        }

        public ScanResult ScanAllPlayerInventories(bool manual = false)
        {
            bool dryRun = _config.AutoFavoriteDryRun.Value;
            var res = new ScanResult { DryRun = dryRun };

            if (!_config.Enabled.Value) return res;
            bool allowDryRunTest = manual && dryRun;
            if (!_config.AutoFavoriteEnabled.Value && !allowDryRunTest) return res;

            ReloadRulesIfChanged(force: true);

            bool onlyMatching = _config.AutoFavoriteOnlyMatching.Value;
            bool hasEnabledRules = HasAnyEnabledRule();
            if (onlyMatching && !hasEnabledRules)
            {
                Plugin.Log?.LogWarning("[AutoFavorite] OnlyFavoriteMatching is enabled, but 0 rules are enabled — skipping un-favorite pass for safety.");
            }

            foreach (var inv in ModuleInspector.EnumeratePlayerInventories(_config.AutoFavoriteArmoryOnly.Value))
            {
                res.InventoriesScanned++;
                foreach (var entry in inv.items)
                {
                    if (entry == null || entry.item == null) continue;
                    res.ItemsScanned++;
                    if (entry.favourite)
                    {
                        res.AlreadyFavourited++;
                        if (onlyMatching && hasEnabledRules && entry.item.CanFavourite())
                        {
                            var favSnap = ModuleInspector.Inspect(entry.item);
                            if (!MatchesAnyEnabledRule(favSnap))
                            {
                                bool effectiveDryRun = dryRun || !_config.AutoFavoriteEnabled.Value;
                                if (!effectiveDryRun)
                                {
                                    entry.favourite = false;
                                    inv.MarkChanged();
                                }
                                res.Unfavourited++;
                                RecordEvent(favSnap, "[Unfavorited] No matching rule", effectiveDryRun);
                                string unfavPrefix = effectiveDryRun ? "[AutoFavorite][DryRun] Would unfavourite" : "[AutoFavorite] Unfavourited";
                                Plugin.Log?.LogInfo(
                                    $"{unfavPrefix} {favSnap.Rarity} {favSnap.DisplayName} (iLvl {favSnap.ItemLevel}, {favSnap.Category}) — no enabled rule matched");
                            }
                        }
                        continue;
                    }
                    if (EvaluateAndApply(inv, entry, allowWhenDisabled: allowDryRunTest))
                    {
                        res.Matched++;
                    }
                }
            }

            Plugin.Log?.LogInfo(
                $"[AutoFavorite] Inventory scan complete: {res.Matched} matched, {res.Unfavourited} unfavourited ({res.ItemsScanned} items across {res.InventoriesScanned} inventories, {res.AlreadyFavourited} already favourited){(res.DryRun ? " [DryRun]" : "")}.");
            return res;
        }

        public string GetCatalogJson()
        {
            var cats = new JsonArray
            {
                "Turret", "Module", "Booster", "DefensiveTurret",
                "Ore", "Crystal", "Salvage", "RefinedProduct", "TradeGoods",
                "Usable", "Blueprint", "Data", "BossSignal", "SignalFragment"
            };
            var rarities = new JsonArray { "Standard", "Enhanced", "HighGrade", "Exotic", "Legendary" };

            var statSet = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (EquipStat st in Enum.GetValues(typeof(EquipStat)))
                {
                    string name = st.GetDisplayName();
                    if (!string.IsNullOrWhiteSpace(name) && !name.StartsWith("@", StringComparison.Ordinal))
                    {
                        statSet.Add(name.Trim());
                    }
                }
            }
            catch { }

            var statsArr = new JsonArray();
            foreach (var s in statSet) statsArr.Add(s);

            var aspectSet = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (EquipAspect.all != null)
                {
                    foreach (var asp in EquipAspect.all)
                    {
                        if (asp == null) continue;
                        string name = ModuleInspector.TranslateIfNeeded(asp.displayName ?? asp.name ?? string.Empty);
                        if (!string.IsNullOrWhiteSpace(name))
                        {
                            aspectSet.Add(name.Trim());
                        }
                    }
                }
            }
            catch { }

            var aspectsArr = new JsonArray();
            foreach (var a in aspectSet) aspectsArr.Add(a);

            var gatherableMap = new SortedDictionary<string, JsonObject>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (Behaviour.Item.InventoryItemType.all != null)
                {
                    foreach (var item in Behaviour.Item.InventoryItemType.all)
                    {
                        if (item == null || !ModuleInspector.IsGatherableCategory(item.itemCategory)) continue;
                        string display = ModuleInspector.TranslateIfNeeded(
                            !string.IsNullOrEmpty(item.displayName) ? item.displayName : item.identifier);
                        if (string.IsNullOrWhiteSpace(display) || display.StartsWith("@", StringComparison.Ordinal)) continue;
                        display = display.Trim();
                        if (!gatherableMap.ContainsKey(display))
                        {
                            gatherableMap[display] = new JsonObject
                            {
                                { "name", display },
                                { "identifier", item.identifier ?? string.Empty },
                                { "category", item.itemCategory.ToString() }
                            };
                        }
                    }
                }
            }
            catch { }

            var gatherablesArr = new JsonArray();
            foreach (var kv in gatherableMap) gatherablesArr.Add(kv.Value);

            var moduleSet = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            var turretSet = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            var boosterSet = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (var builder in Behaviour.Equipment.Builder.EquipmentBuilder.availableBuilders)
                {
                    if (builder == null || builder.prefab == null) continue;
                    var cat = builder.prefab.itemCategory;
                    SortedSet<string> target = null;
                    if (cat == ItemCategory.Module) target = moduleSet;
                    else if (cat == ItemCategory.Turret) target = turretSet;
                    else if (cat == ItemCategory.Booster) target = boosterSet;
                    if (target == null) continue;

                    bool addedFromVisual = false;
                    var visuals = builder.GetComponentsInChildren<Behaviour.Equipment.Builder.EquipmentBuilderVisual>(true);
                    if (visuals != null)
                    {
                        foreach (var vis in visuals)
                        {
                            if (vis == null || string.IsNullOrWhiteSpace(vis.displayName)) continue;
                            string vName = ModuleInspector.TranslateIfNeeded(vis.displayName).Trim();
                            if (!string.IsNullOrWhiteSpace(vName)
                                && !vName.StartsWith("@", StringComparison.Ordinal)
                                && !vName.StartsWith("_", StringComparison.Ordinal))
                            {
                                target.Add(vName);
                                addedFromVisual = true;
                            }
                        }
                    }

                    if (!addedFromVisual)
                    {
                        string baseName = ModuleInspector.TranslateIfNeeded(
                            !string.IsNullOrEmpty(builder.prefab.displayName) ? builder.prefab.displayName : builder.identifier).Trim();
                        if (!string.IsNullOrWhiteSpace(baseName)
                            && !baseName.StartsWith("@", StringComparison.Ordinal)
                            && !baseName.StartsWith("_", StringComparison.Ordinal))
                        {
                            target.Add(baseName);
                        }
                    }
                }
            }
            catch { }

            var modulesArr = new JsonArray();
            foreach (var m in moduleSet) modulesArr.Add(m);

            var turretsArr = new JsonArray();
            foreach (var t in turretSet) turretsArr.Add(t);

            // Also include static booster InventoryItemType prefabs (e.g. Cargo Capacity I, Hazard Protection I, etc.)
            try
            {
                if (Behaviour.Item.InventoryItemType.all != null)
                {
                    foreach (var item in Behaviour.Item.InventoryItemType.all)
                    {
                        if (item == null || item.itemCategory != ItemCategory.Booster) continue;
                        string display = ModuleInspector.TranslateIfNeeded(
                            !string.IsNullOrEmpty(item.displayName) ? item.displayName : item.identifier).Trim();
                        if (!string.IsNullOrWhiteSpace(display)
                            && !display.StartsWith("@", StringComparison.Ordinal)
                            && !display.StartsWith("_", StringComparison.Ordinal))
                        {
                            boosterSet.Add(display);
                        }
                    }
                }
            }
            catch { }

            var boostersArr = new JsonArray();
            foreach (var b in boosterSet) boostersArr.Add(b);

            return new JsonObject
            {
                { "categories", cats },
                { "rarities", rarities },
                { "substats", statsArr },
                { "aspects", aspectsArr },
                { "gatherables", gatherablesArr },
                { "modules", modulesArr },
                { "turrets", turretsArr },
                { "boosters", boostersArr }
            }.ToString();
        }

        public string PreviewRuleJson(string rawJson)
        {
            try
            {
                var root = JsonValue.Parse(rawJson);
                if (!root.IsJsonObject)
                {
                    return new JsonObject { { "ok", false }, { "error", "Expected JSON object." } }.ToString();
                }

                var obj = root.AsJsonObject;
                bool includeFav = !obj["includeFavourited"].IsBoolean || obj["includeFavourited"].AsBoolean;
                JsonObject ruleObj = obj["rule"].IsJsonObject ? obj["rule"].AsJsonObject : obj;

                var rule = AutoFavoriteRule.ParseSingleRule(ruleObj);
                rule.Enabled = true; // always evaluate during preview

                int invCount = 0;
                int itemCount = 0;
                var matches = new JsonArray();

                foreach (var inv in ModuleInspector.EnumeratePlayerInventories(_config.AutoFavoriteArmoryOnly.Value))
                {
                    invCount++;
                    foreach (var entry in inv.items)
                    {
                        if (entry == null || entry.item == null) continue;
                        itemCount++;
                        if (!includeFav && entry.favourite) continue;
                        if (!entry.item.CanFavourite()) continue;

                        var snap = ModuleInspector.Inspect(entry.item);
                        if (!rule.Matches(snap)) continue;

                        var subs = new JsonArray();
                        for (int i = 0; i < snap.Substats.Count; i++) subs.Add(snap.Substats[i]);

                        var asps = new JsonArray();
                        for (int i = 0; i < snap.Aspects.Count; i++) asps.Add(snap.Aspects[i].Name);

                        matches.Add(new JsonObject
                        {
                            { "displayName", snap.DisplayName },
                            { "rarity", snap.Rarity.ToString() },
                            { "itemLevel", snap.ItemLevel },
                            { "category", snap.Category.ToString() },
                            { "alreadyFavourited", entry.favourite },
                            { "substats", subs },
                            { "aspects", asps }
                        });
                    }
                }

                return new JsonObject
                {
                    { "ok", true },
                    { "inventoriesScanned", invCount },
                    { "itemsScanned", itemCount },
                    { "matches", matches }
                }.ToString();
            }
            catch (Exception ex)
            {
                return new JsonObject { { "ok", false }, { "error", ex.Message } }.ToString();
            }
        }

        private void RecordEvent(ModuleSnapshot snap, string ruleName, bool dryRun)
        {
            lock (_lock)
            {
                _recentEvents.Add(new AutoFavoriteEvent
                {
                    Timestamp = DateTime.Now.ToString("HH:mm:ss"),
                    DisplayName = snap.DisplayName,
                    Rarity = snap.Rarity.ToString(),
                    ItemLevel = snap.ItemLevel,
                    Category = snap.Category.ToString(),
                    RuleName = ruleName,
                    DryRun = dryRun
                });

                if (_recentEvents.Count > MaxRecentEvents)
                {
                    _recentEvents.RemoveAt(0);
                }
            }
        }

        private void EnsureDefaultRulesFile()
        {
            if (File.Exists(_rulesPath)) return;

            const string defaultJson = @"{
  ""rules"": [
    {
      ""name"": ""All Legendary Equipment"",
      ""enabled"": true,
      ""minRarity"": ""Legendary""
    },
    {
      ""name"": ""Wishlist: Exotic+ Missile/Swarm iLvl 90+"",
      ""enabled"": false,
      ""categories"": [""Turret""],
      ""nameContains"": [""Microcell Swarm"", ""Hailfire"", ""Missile Launcher""],
      ""minRarity"": ""Exotic"",
      ""minItemLevel"": 90
    },
    {
      ""name"": ""Workshop Reroll Candidate (2-of-4 Energy/Crit Substats)"",
      ""enabled"": false,
      ""categories"": [""Turret"", ""Module"", ""Booster""],
      ""minRarity"": ""Exotic"",
      ""minItemLevel"": 85,
      ""substats"": {
        ""minMatches"": 2,
        ""anyOf"": [
          ""Turret Rotation Speed"",
          ""Critical Damage"",
          ""Energy Damage"",
          ""Reload Speed""
        ]
      }
    }
  ]
}
";
            File.WriteAllText(_rulesPath, defaultJson);
        }
    }
}

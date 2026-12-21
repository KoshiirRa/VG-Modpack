using System;
using System.Collections.Generic;
using System.Linq;
using Behaviour.Crafting;
using Behaviour.Item;
using Behaviour.Mining;
using EchoEnhanced.GlobalDepots;
using Source.Galaxy;
using Source.Galaxy.POI;
using Source.Galaxy.Trade;
using Source.Item;
using Source.Mining;
using Source.Player;
using Source.Util;

namespace EchoEnhanced.CraftPlanner.Game
{
    /// <summary>An owned Forge outpost the planner can target.</summary>
    public sealed class CraftForgeInfo
    {
        public string Guid { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string SystemName { get; set; } = string.Empty;
        public string SectorName { get; set; } = string.Empty;
        public int Tier { get; set; }
        public bool Docked { get; set; }
        public bool Operational { get; set; } = true;
    }

    public sealed class CraftRecipeVariantInfo
    {
        public string Id { get; set; } = string.Empty;
        public string Rarity { get; set; } = string.Empty;
        public int RarityRank { get; set; }
        public int Level { get; set; }
        public bool Unlocked { get; set; }
        public bool Custom { get; set; }
    }

    public sealed class CraftRecipeGroupInfo
    {
        public string ParentId { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string Category { get; set; } = string.Empty;
        public List<CraftRecipeVariantInfo> Variants { get; set; } = new List<CraftRecipeVariantInfo>();
    }

    public sealed class CraftPlannerCatalog
    {
        public bool Ok { get; set; }
        public string Error { get; set; } = string.Empty;
        public List<CraftForgeInfo> Forges { get; set; } = new List<CraftForgeInfo>();
        public List<CraftRecipeGroupInfo> Recipes { get; set; } = new List<CraftRecipeGroupInfo>();
        public string DefaultForgeGuid { get; set; } = string.Empty;
    }

    /// <summary>
    /// Reads recipes, stock, sites and capacity from the live game and hands plain data to <see cref="CraftPlanCalculator"/>.
    /// Main thread only. It only reads: no jobs, routes, purchases, cancellations or saves. Freight quotes use a scratch
    /// <see cref="CargoRoute"/> that is never added to the player's routes, the same dry-run path Global Depots previews use.
    /// </summary>
    public sealed class CraftPlannerAdapter
    {
        private readonly EchoEnhancedConfig _config;

        public CraftPlannerAdapter(EchoEnhancedConfig config)
        {
            _config = config;
        }

        public static bool IsGameReady(out string reason)
        {
            if (GamePlayer.current == null || GalaxyMapData.current == null)
            {
                reason = "Not currently in game.";
                return false;
            }
            reason = string.Empty;
            return true;
        }

        public static bool IsOwnedForge(SpaceStation station)
            => station is PlayerStation ps && ps.stationType == PlayerStationType.Forge && ps.forge != null && ps.faction == Faction.player;

        public static List<PlayerStation> GetOwnedForges()
        {
            return PlayerStation.GetAllOwned()
                .Where(IsOwnedForge)
                .OrderBy(ps => Tr(ps.name, ps.guid), StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        // ------------------------------------------------------------------ catalog

        public CraftPlannerCatalog BuildCatalog()
        {
            using var perf = CraftPerf.Measure("planner.catalog");
            var cat = new CraftPlannerCatalog();
            if (!IsGameReady(out string reason))
            {
                cat.Error = reason;
                return cat;
            }

            var docked = MapPointOfInterest.current as SpaceStation;
            foreach (var ps in GetOwnedForges())
            {
                cat.Forges.Add(new CraftForgeInfo
                {
                    Guid = ps.guid ?? string.Empty,
                    Name = Tr(ps.name, ps.guid),
                    SystemName = ps.system != null ? Tr(ps.system.name, string.Empty) : string.Empty,
                    SectorName = ps.system?.sector != null ? Tr(ps.system.sector.name, string.Empty) : string.Empty,
                    Tier = ps.tier,
                    Docked = ReferenceEquals(docked, ps),
                    Operational = ps.productionPausedFor <= 0f
                });
            }
            cat.DefaultForgeGuid = cat.Forges.FirstOrDefault(f => f.Docked)?.Guid ?? (cat.Forges.Count == 1 ? cat.Forges[0].Guid : string.Empty);

            var unlocked = UnlockedRecipeIds(GetOwnedForges().FirstOrDefault());
            foreach (var parent in CraftingRecipe.all.Where(r => r != null).OrderBy(r => (int)r.category).ThenBy(r => Tr(r.displayName, r.identifier), StringComparer.OrdinalIgnoreCase))
            {
                var group = new CraftRecipeGroupInfo
                {
                    ParentId = parent.identifier ?? string.Empty,
                    Name = Tr(parent.displayName, parent.identifier),
                    Category = parent.category.ToString()
                };
                foreach (var v in Variants(parent))
                {
                    group.Variants.Add(new CraftRecipeVariantInfo
                    {
                        Id = v.identifier ?? string.Empty,
                        Rarity = v.craftingRarity.ToString(),
                        RarityRank = (int)v.craftingRarity,
                        Level = SafeLevel(v),
                        Unlocked = unlocked.Contains(v.identifier),
                        Custom = IsCustom(v)
                    });
                }
                if (group.Variants.Count > 0) cat.Recipes.Add(group);
            }
            cat.Ok = true;
            return cat;
        }

        private static IEnumerable<CraftingRecipe> Variants(CraftingRecipe parent)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            if (parent.subRecipes != null && parent.subRecipes.Count > 0)
            {
                foreach (var s in parent.subRecipes.Where(s => s != null).OrderBy(s => (int)s.craftingRarity))
                {
                    if (!string.IsNullOrEmpty(s.identifier) && seen.Add(s.identifier)) yield return s;
                }
            }
            if (!string.IsNullOrEmpty(parent.identifier) && seen.Add(parent.identifier)) yield return parent;
        }

        private static HashSet<string> UnlockedRecipeIds(SpaceStation forgeStation)
        {
            var set = new HashSet<string>(StringComparer.Ordinal);
            try
            {
                // The Forge's normal recipe list (starter, skill, blueprint, mission), which other mods may extend.
                IEnumerable<CraftingRecipe> list = forgeStation?.forge != null ? forgeStation.forge.recipes : CraftingRecipe.GetAvailable();
                foreach (var r in list)
                {
                    if (r != null && !string.IsNullOrEmpty(r.identifier)) set.Add(r.identifier);
                }
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"[CraftPlanner] Could not read the recipe list: {ex.Message}");
            }
            return set;
        }

        /// <summary>
        /// A recipe registered at runtime by another mod (e.g. CustomEquipment clones a template recipe into the scene),
        /// rather than loaded from the game's Resources. Detected without referencing the other mod.
        /// </summary>
        private static bool IsCustom(CraftingRecipe r)
        {
            try
            {
                var root = r.parentRecipe != null ? r.parentRecipe : r;
                return root.gameObject.scene.IsValid();
            }
            catch
            {
                return false;
            }
        }

        private static int SafeLevel(CraftingRecipe r)
        {
            try { return r.GetAdjustedOutputLevel(); } catch { return 0; }
        }

        // ------------------------------------------------------------------ plan input

        public CraftPlanLimitsSnapshot Limits()
        {
            return new CraftPlanLimitsSnapshot
            {
                MaxJumps = Math.Max(0, _config.CraftPlannerMaxJumps.Value),
                MaxFeePerLeg = Math.Max(0L, _config.CraftPlannerMaxFeePerLeg.Value),
                CreditReserve = Math.Max(0L, _config.CraftPlannerMinCreditReserve.Value),
                MaxDepth = Math.Max(1, Math.Min(32, _config.CraftPlannerMaxExpansionDepth.Value)),
                SplitMinJobSeconds = _config.CraftPlannerSplitJobs.Value ? 60.0 * Math.Max(1, Math.Min(240, _config.CraftPlannerSplitMinJobMinutes.Value)) : 0
            };
        }

        public CraftPlan Plan(string forgeGuid, string recipeId, int quantity)
        {
            using var perf = CraftPerf.Measure("planner.plan");
            if (!IsGameReady(out string reason)) return CraftPlan.Failure(reason);
            var forge = GetOwnedForges().FirstOrDefault(f => string.Equals(f.guid, forgeGuid, StringComparison.OrdinalIgnoreCase));
            if (forge == null) return CraftPlan.Failure(string.IsNullOrWhiteSpace(forgeGuid) ? "Pick one of your Forge outposts." : $"'{forgeGuid}' is not one of your Forge outposts.");
            if (string.IsNullOrWhiteSpace(recipeId) || !CraftingRecipe.TryGet(recipeId, out var target) || target == null)
                return CraftPlan.Failure($"Recipe '{recipeId}' was not found in the game's recipe lists.");

            var input = BuildInput(forge, target, quantity);
            return CraftPlanCalculator.Plan(input);
        }

        private CraftPlanInput BuildInput(PlayerStation forge, CraftingRecipe target, int quantity)
        {
            var gp = GamePlayer.current;
            var map = GalaxyMapData.current;
            var lim = Limits();
            var input = new CraftPlanInput
            {
                TargetRecipeId = target.identifier,
                Quantity = quantity,
                ForgeSiteId = forge.guid,
                Limits = new PlanLimits
                {
                    MaxJumps = lim.MaxJumps,
                    MaxFeePerLeg = lim.MaxFeePerLeg,
                    CreditReserve = lim.CreditReserve,
                    Credits = gp.credits,
                    MaxDepth = lim.MaxDepth,
                    SplitMinJobSeconds = lim.SplitMinJobSeconds
                }
            };

            var unlocked = UnlockedRecipeIds(forge);
            var itemTypes = new Dictionary<string, InventoryItemType>(StringComparer.Ordinal);
            var recipesAdded = new HashSet<string>(StringComparer.Ordinal);
            var oresAdded = new HashSet<string>(StringComparer.Ordinal);

            // Index every recipe variant by template output, and every ore by product.
            var byOutput = new Dictionary<string, List<CraftingRecipe>>(StringComparer.Ordinal);
            foreach (var parent in CraftingRecipe.all.Where(r => r != null))
            {
                foreach (var v in Variants(parent))
                {
                    foreach (var row in v.RawResults ?? Enumerable.Empty<CraftingRecipe.CraftingRecipeItemRow>())
                    {
                        var t = row?.item != null ? ItemDefinition.TemplateOf(row.item) : null;
                        if (t == null || string.IsNullOrEmpty(t.identifier)) continue;
                        if (!byOutput.TryGetValue(t.identifier, out var list)) byOutput[t.identifier] = list = new List<CraftingRecipe>();
                        if (!list.Contains(v)) list.Add(v);
                    }
                }
            }
            var oresByProduct = new Dictionary<string, List<OreItemData>>(StringComparer.Ordinal);
            foreach (var it in InventoryItemType.all)
            {
                var ore = it != null ? it.GetComponent<OreItemData>() : null;
                if (ore == null) continue;
                if (ore.contents != null)
                {
                    foreach (var c in ore.contents)
                    {
                        if (c == null) continue;
                        var can = c.product.GetCanisterItem();
                        if (can == null) continue;
                        if (!oresByProduct.TryGetValue(can.identifier, out var l)) oresByProduct[can.identifier] = l = new List<OreItemData>();
                        if (!l.Contains(ore)) l.Add(ore);
                    }
                }
                if (ore.refinesIntoItem && ore.refinedItemType != null)
                {
                    string key = ore.refinedItemType.identifier;
                    if (!oresByProduct.TryGetValue(key, out var l)) oresByProduct[key] = l = new List<OreItemData>();
                    if (!l.Contains(ore)) l.Add(ore);
                }
            }

            // Walk only the part of the catalogue reachable from the target (bounded by the expansion depth).
            var frontier = new List<(string Id, int Depth)>();
            void AddItem(InventoryItemType t, int depth)
            {
                if (t == null || string.IsNullOrEmpty(t.identifier)) return;
                if (itemTypes.ContainsKey(t.identifier)) return;
                itemTypes[t.identifier] = t;
                frontier.Add((t.identifier, depth));
            }

            input.Recipes.Add(ToPlanRecipe(target, unlocked, AddItem, 1));
            recipesAdded.Add(target.identifier);
            for (int i = 0; i < frontier.Count; i++)
            {
                var (id, depth) = frontier[i];
                if (depth > lim.MaxDepth + 1) continue;
                if (byOutput.TryGetValue(id, out var producers))
                {
                    foreach (var r in producers)
                    {
                        if (recipesAdded.Add(r.identifier)) input.Recipes.Add(ToPlanRecipe(r, unlocked, AddItem, depth + 1));
                    }
                }
                if (oresByProduct.TryGetValue(id, out var ores))
                {
                    foreach (var ore in ores)
                    {
                        var oreItem = ore.item;
                        if (oreItem == null || !oresAdded.Add(oreItem.identifier)) continue;
                        AddItem(oreItem, depth + 1);
                        var po = new PlanOre
                        {
                            ItemId = oreItem.identifier,
                            Name = Tr(oreItem.displayName, oreItem.identifier),
                            RefineSeconds = SafeFloat(() => ore.refinementTime),
                            RefineCost = SafeInt(() => ore.refinementCost),
                            RefinesIntoItemId = ore.refinesIntoItem && ore.refinedItemType != null ? ore.refinedItemType.identifier : string.Empty
                        };
                        if (ore.refinesIntoItem) AddItem(ore.refinedItemType, depth + 1);
                        foreach (var c in ore.contents ?? new List<OreRefinementProduct>())
                        {
                            var can = c?.product.GetCanisterItem();
                            if (can == null) continue;
                            AddItem(can, depth + 1);
                            po.Products.Add(new PlanOreProduct(can.identifier, c.yield));
                        }
                        input.Ores.Add(po);
                    }
                }
            }

            foreach (var kv in itemTypes)
            {
                var t = kv.Value;
                input.Items[kv.Key] = new PlanItem
                {
                    Id = kv.Key,
                    Name = Tr(!string.IsNullOrEmpty(t.displayName) ? t.displayName : t.identifier, t.identifier),
                    M3 = t.m3,
                    IsCanister = RefinedMaterialExtensions.IsCanister(t),
                    Shippable = GlobalDepotsEngine.CanShipInGlobalDepot(t),
                    LandsInArmory = SafeBool(() => t.CanGoInArmory())
                };
            }

            BuildSitesAndStock(input, forge, itemTypes, map, gp);
            return input;
        }

        private PlanRecipe ToPlanRecipe(CraftingRecipe r, HashSet<string> unlocked, Action<InventoryItemType, int> addItem, int depth)
        {
            var pr = new PlanRecipe
            {
                Id = r.identifier,
                ParentId = r.parentRecipe != null ? r.parentRecipe.identifier : r.identifier,
                Name = Tr(r.displayName, r.identifier),
                ResultName = Tr(r.displayName, r.identifier),
                Rarity = r.craftingRarity.ToString(),
                Level = SafeLevel(r),
                Category = r.category.ToString(),
                Unlocked = unlocked.Contains(r.identifier),
                Custom = IsCustom(r),
                CraftSeconds = r.craftingTime,
                CraftCost = SafeInt(() => r.craftingCost)
            };
            foreach (var row in r.RawResults ?? Enumerable.Empty<CraftingRecipe.CraftingRecipeItemRow>())
            {
                var t = row?.item != null ? ItemDefinition.TemplateOf(row.item) : null;
                if (t == null) continue; // rolled equipment: not an ingredient for anything
                addItem(t, depth);
                pr.Outputs.Add(new PlanItemQty(t.identifier, row.count));
            }
            // Level 0 = the recipe's adjusted output level, exactly what ConsumeIngredientsForCrafting uses.
            foreach (var (item, count) in r.GetIngredientItems())
            {
                if (item == null) continue;
                addItem(item, depth);
                pr.ItemInputs.Add(new PlanItemQty(item.identifier, count));
            }
            foreach (var (material, amount) in r.GetIngredientMaterials())
            {
                var can = material.GetCanisterItem();
                if (can == null || amount <= 0f) continue;
                addItem(can, depth);
                pr.MaterialInputs.Add(new PlanMaterialInput(can.identifier, amount));
            }
            return pr;
        }

        // ------------------------------------------------------------------ sites, stock and freight

        private void BuildSitesAndStock(CraftPlanInput input, PlayerStation forge, Dictionary<string, InventoryItemType> items, GalaxyMapData map, GamePlayer gp)
        {
            var stations = new Dictionary<string, SpaceStation>(StringComparer.Ordinal);
            var docked = MapPointOfInterest.current as SpaceStation;
            bool dockedAtForge = ReferenceEquals(docked, forge);

            // Selected Forge: everything Forge.CountForgeItems sees (own storage, docked holds, data inventory; not the Armory).
            input.Sites.Add(ForgeSite(forge, PlanSiteKind.SelectedForge));
            stations[forge.guid] = forge;
            foreach (var kv in items)
            {
                var t = kv.Value;
                int own = forge.materialStorage != null ? forge.materialStorage.GetCount(t) : 0;
                int local = SafeInt(() => forge.CountLocalItems(t));
                int data = SafeInt(() => gp.CountInDataInventory(t));
                if (own > 0) input.Stock.Add(new PlanStockLot { SiteId = forge.guid, ItemId = kv.Key, Count = own, Kind = PlanStockKind.AtForge, Location = "Station storage" });
                if (local - own > 0) input.Stock.Add(new PlanStockLot { SiteId = forge.guid, ItemId = kv.Key, Count = local - own, Kind = PlanStockKind.AtForge, Location = "Docked hold" });
                if (data > 0) input.Stock.Add(new PlanStockLot { SiteId = forge.guid, ItemId = kv.Key, Count = data, Kind = PlanStockKind.AtForge, Location = "Data inventory" });

                // Not usable by the Forge and not movable by Global Depots.
                int armory = SafeInt(() => gp.CountInArmory(t));
                if (armory > 0) input.Stock.Add(new PlanStockLot { SiteId = "armory", ItemId = kv.Key, Count = armory, Kind = PlanStockKind.NotShippable, Location = "Armory", Reason = "the Forge can't use Armory stock" });
                if (!dockedAtForge && gp.currentSpaceShip?.cargo != null)
                {
                    int hold = gp.currentSpaceShip.cargo.GetCount(t);
                    if (hold > 0)
                    {
                        string where = docked != null ? (docked.guid ?? "ship") : "ship";
                        input.Stock.Add(new PlanStockLot { SiteId = where, ItemId = kv.Key, Count = hold, Kind = PlanStockKind.NotShippable, Location = "Your ship's hold", Reason = "cargo in a ship's hold" });
                    }
                }
            }
            input.Sites.Add(new PlanSite { Id = "armory", Name = "Armory", Kind = PlanSiteKind.Outpost, Operational = false });
            input.Sites.Add(new PlanSite { Id = "ship", Name = "Your ship", Kind = PlanSiteKind.Outpost, Operational = false });

            // The Forge's drawable supply-network depot: vanilla pulls from it at job start, no freight fee.
            ConquestStation depot = null;
            try { depot = SupplyNetwork.GetDrawableDepot(forge); } catch { }
            if (depot != null && depot.materialStorage != null && !string.IsNullOrEmpty(depot.guid))
            {
                stations[depot.guid] = depot;
                input.Sites.Add(new PlanSite { Id = depot.guid, Name = Tr(depot.name, depot.guid) + " (supply depot)", SystemName = SysName(depot), Kind = PlanSiteKind.Depot });
                double ready = 0;
                var q = Quote(stations, depot.guid, forge.guid, 0, map, 0, out _);
                if (q.Ok) ready = q.Seconds;
                foreach (var kv in items)
                {
                    int n = depot.materialStorage.GetCount(kv.Value);
                    if (n > 0) input.Stock.Add(new PlanStockLot { SiteId = depot.guid, ItemId = kv.Key, Count = n, Kind = PlanStockKind.SupplyDepot, Location = "Supply depot", ReadySeconds = ready });
                }
            }

            // Everything else Global Depots could source from (the AllUsableStations view): owned outposts, depots, NPC stations.
            foreach (var st in CollectAllUsableStations(gp, map))
            {
                if (st == null || ReferenceEquals(st, forge) || ReferenceEquals(st, depot) || string.IsNullOrEmpty(st.guid) || stations.ContainsKey(st.guid)) continue;
                stations[st.guid] = st;
                var ps = st as PlayerStation;
                PlanSite site;
                if (IsOwnedForge(st)) site = ForgeSite(ps, PlanSiteKind.Forge);
                else if (ps != null && ps.stationType == PlayerStationType.Refinery && ps.refinery != null) site = RefinerySite(ps);
                else site = new PlanSite
                {
                    Id = st.guid,
                    Name = Tr(st.name, st.guid),
                    SystemName = SysName(st),
                    Kind = ps != null ? PlanSiteKind.Outpost : (IsAnyDepot(st) ? PlanSiteKind.Depot : PlanSiteKind.NpcStation)
                };
                input.Sites.Add(site);

                if (st.materialStorage?.items == null) continue;
                var counts = new Dictionary<string, int>(StringComparer.Ordinal);
                foreach (var entry in st.materialStorage.items)
                {
                    if (entry?.item == null || entry.count <= 0 || string.IsNullOrEmpty(entry.item.identifier)) continue;
                    if (!items.ContainsKey(entry.item.identifier)) continue;
                    counts.TryGetValue(entry.item.identifier, out int c);
                    counts[entry.item.identifier] = c + entry.count;
                }
                foreach (var kv in counts)
                {
                    var t = items[kv.Key];
                    if (!GlobalDepotsEngine.CanShipInGlobalDepot(t))
                    {
                        input.Stock.Add(new PlanStockLot { SiteId = st.guid, ItemId = kv.Key, Count = kv.Value, Kind = PlanStockKind.NotShippable, Location = "Station storage", Reason = "mission or unshippable item" });
                        continue;
                    }
                    int keep = 0;
                    if (ps != null)
                    {
                        keep = SafeInt(() => SupplyExport.GetKeepAmount(ps, t));
                        if (keep == int.MaxValue) keep = kv.Value;
                    }
                    int avail = Math.Max(0, kv.Value - keep);
                    int kept = kv.Value - avail;
                    if (avail > 0) input.Stock.Add(new PlanStockLot { SiteId = st.guid, ItemId = kv.Key, Count = avail, Kind = PlanStockKind.Remote, Location = "Station storage" });
                    if (kept > 0) input.Stock.Add(new PlanStockLot { SiteId = st.guid, ItemId = kv.Key, Count = kept, Kind = PlanStockKind.NotShippable, Location = "Station storage", Reason = "kept by the outpost's stock rules" });
                }
            }
            if (docked != null && !dockedAtForge && !string.IsNullOrEmpty(docked.guid) && !stations.ContainsKey(docked.guid))
            {
                input.Sites.Add(new PlanSite { Id = docked.guid, Name = Tr(docked.name, docked.guid), SystemName = SysName(docked), Kind = PlanSiteKind.NpcStation, Operational = false });
            }

            bool routesUnlocked = false;
            try { routesUnlocked = CommandTabUnlocks.AreTradeRoutesUnlocked(); } catch { }
            if (!routesUnlocked) input.Notes.Add("Player trade routes are not unlocked yet, so Global Depots can't quote or ship anything.");

            int maxJumps = input.Limits.MaxJumps > 0 ? Math.Min(200, input.Limits.MaxJumps) : 200;
            var jumpCache = new Dictionary<string, int>(StringComparer.Ordinal);
            input.Quote = (src, dst, m3) =>
            {
                if (!routesUnlocked) return PlanTransportQuote.Fail("trade routes are not unlocked");
                return Quote(stations, src, dst, m3, map, maxJumps, out _, jumpCache);
            };
            input.Notes.Add("Fees and transit times are dry-run Global Depots estimates (scratch CargoRoute); nothing was dispatched.");
        }

        private static PlanTransportQuote Quote(Dictionary<string, SpaceStation> stations, string src, string dst, double m3, GalaxyMapData map, int maxJumps, out int jumps, Dictionary<string, int> cache = null)
        {
            jumps = -1;
            if (!stations.TryGetValue(src ?? string.Empty, out var s) || !stations.TryGetValue(dst ?? string.Empty, out var d))
                return PlanTransportQuote.Fail("station not found");
            if (!PlayerRoutes.IsUsableEndpoint(s) || !PlayerRoutes.IsUsableEndpoint(d))
                return PlanTransportQuote.Fail("not a usable trade route endpoint");
            if (m3 > CargoRoute.MaxConvoyM3) return PlanTransportQuote.Fail($"over one convoy's {CargoRoute.MaxConvoyM3:N0} m³");
            int limit = maxJumps > 0 ? maxJumps : 200;
            string key = src + "|" + dst;
            if (cache == null || !cache.TryGetValue(key, out jumps))
            {
                jumps = s.system != null && d.system != null ? map.GetJumpDistance(s.system, d.system, limit) : -1;
                if (cache != null) cache[key] = jumps;
            }
            if (jumps < 0) return PlanTransportQuote.Fail($"unreachable within {limit} jumps");
            var scratch = CargoRoute.Create(new PlayerRoutes(), s, d, jumps);
            return new PlanTransportQuote
            {
                Ok = true,
                Jumps = jumps,
                Fee = (long)Math.Ceiling(scratch.PreviewTripFee((float)m3)),
                Seconds = scratch.PreviewTripTime((float)m3)
            };
        }

        private static PlanSite ForgeSite(PlayerStation ps, PlanSiteKind kind)
        {
            var f = ps.forge;
            int jobs = f.jobs?.Count ?? 0;
            double wait = 0;
            if (f.jobs != null)
            {
                var running = f.jobs.Where(j => j != null && !j.isWaiting && j.remainingAmount > 0)
                    .Select(j => Math.Max(0, (j.remainingAmount - j.jobProgress) * j.craftingTime))
                    .ToList();
                if (running.Count > 0) wait = running.Min();
            }
            return new PlanSite
            {
                Id = ps.guid,
                Name = Tr(ps.name, ps.guid),
                SystemName = SysName(ps),
                Kind = kind,
                Tier = ps.tier,
                Operational = ps.productionPausedFor <= 0f,
                NotOperationalReason = ps.productionPausedFor > 0f ? "recovering from a raid" : string.Empty,
                CraftSpeed = SafeFloat(() => f.craftingSpeed),
                FeeShare = PlayerStation.GetJobFeeShare(ps),
                FreeJobSlots = Math.Max(0, f.maxJobs - jobs),
                SlotWaitSeconds = wait
            };
        }

        private static PlanSite RefinerySite(PlayerStation ps)
        {
            var r = ps.refinery;
            int jobs = r.jobs?.Count ?? 0;
            double wait = 0;
            if (r.jobs != null)
            {
                var running = r.jobs.Where(j => j != null && j.remainingAmount > 0)
                    .Select(j => Math.Max(0, (j.remainingAmount - j.jobProgress) * j.effectiveRefineTime))
                    .ToList();
                if (running.Count > 0) wait = running.Min();
            }
            var site = new PlanSite
            {
                Id = ps.guid,
                Name = Tr(ps.name, ps.guid),
                SystemName = SysName(ps),
                Kind = PlanSiteKind.Refinery,
                Tier = ps.tier,
                Operational = ps.productionPausedFor <= 0f,
                NotOperationalReason = ps.productionPausedFor > 0f ? "recovering from a raid" : string.Empty,
                RefineSpeed = SafeFloat(() => r.jobSpeedMultiplier),
                RefineYield = PlayerStation.GetRefineryYieldMultiplier(ps),
                FeeShare = PlayerStation.GetJobFeeShare(ps),
                FreeJobSlots = Math.Max(0, r.maxJobs - jobs),
                SlotWaitSeconds = wait
            };
            foreach (RefinedMaterial m in Enum.GetValues(typeof(RefinedMaterial)))
            {
                var can = m.GetCanisterItem();
                if (can == null) continue;
                float pending = SafeFloat(() => r.GetPendingYield(m));
                if (pending > 0f) site.PendingYield[can.identifier] = pending;
            }
            return site;
        }

        internal static List<SpaceStation> CollectAllUsableStations(GamePlayer gp, GalaxyMapData map)
        {
            var seen = new HashSet<SpaceStation>();
            var list = new List<SpaceStation>();
            void TryAdd(SpaceStation st)
            {
                if (st != null && st.materialStorage != null && !string.IsNullOrEmpty(st.guid) && PlayerRoutes.IsUsableEndpoint(st) && seen.Add(st)) list.Add(st);
            }
            foreach (var ps in PlayerStation.GetAllOwned()) TryAdd(ps);
            if (map?.allSectors != null)
            {
                foreach (var sec in map.allSectors)
                {
                    if (sec == null) continue;
                    TryAdd(SupplyNetwork.GetActiveDepot(sec) ?? SupplyNetwork.GetDepot(sec));
                }
            }
            if (gp.homeStation != null) TryAdd(gp.homeStation);
            if (map?.allSystems != null)
            {
                foreach (var sys in map.allSystems)
                {
                    if (sys?.pointsOfInterest == null) continue;
                    foreach (var poi in sys.pointsOfInterest) if (poi is SpaceStation ss) TryAdd(ss);
                }
            }
            return list;
        }

        private static bool IsAnyDepot(SpaceStation st)
        {
            try
            {
                var sec = st?.system?.sector;
                return sec != null && ReferenceEquals(SupplyNetwork.GetDepot(sec), st);
            }
            catch
            {
                return false;
            }
        }

        private static string SysName(SpaceStation st) => st?.system != null ? Tr(st.system.name, string.Empty) : string.Empty;

        internal static string Tr(string text, string fallback)
        {
            if (string.IsNullOrEmpty(text)) return fallback ?? string.Empty;
            if (text.StartsWith("@", StringComparison.Ordinal))
            {
                try
                {
                    string t = Translation.Translate(text);
                    if (!string.IsNullOrEmpty(t)) return t;
                }
                catch { }
            }
            return text;
        }

        private static int SafeInt(Func<int> f) { try { return f(); } catch { return 0; } }
        private static int SafeInt(Func<long> f) { try { return (int)Math.Min(int.MaxValue, f()); } catch { return 0; } }
        private static float SafeFloat(Func<float> f) { try { return f(); } catch { return 0f; } }
        private static bool SafeBool(Func<bool> f) { try { return f(); } catch { return false; } }
    }

    public sealed class CraftPlanLimitsSnapshot
    {
        public int MaxJumps { get; set; }
        public long MaxFeePerLeg { get; set; }
        public long CreditReserve { get; set; }
        public int MaxDepth { get; set; }
        public double SplitMinJobSeconds { get; set; }
    }
}

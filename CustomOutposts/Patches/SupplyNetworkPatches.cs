using System;
using System.Collections.Generic;
using System.Linq;
using Behaviour.Item;
using Behaviour.Mining;
using Behaviour.UI.Refinery;
using CustomOutposts.Core;
using CustomOutposts.Depot;
using HarmonyLib;
using Source.Galaxy;
using Source.Galaxy.POI;
using Source.Galaxy.Trade;
using Source.Item;
using Source.Mining;
using Source.Personnel;
using Source.Player;
using Source.SpaceShip;
using Source.Spacestation;
using Source.Util;
using UnityEngine;

namespace CustomOutposts.Patches;

/// <summary>
/// Generalizes Vanguard Galaxy's <see cref="SupplyNetwork"/> and <see cref="StationBuildMaterials"/>
/// to support multiple active depots (ConquestStation depots + Depot Outposts),
/// nearest-first export/pull routing with automatic spillover, and cross-sector transitive relay clusters.
/// </summary>
[HarmonyPatch]
internal static class SupplyNetworkPatches
{
    private sealed class RepeatingWork
    {
        public readonly Dictionary<InventoryItemType, int> Cost = new();
        public float Seconds;
        public float InProgressSeconds;
        public bool Waiting;
    }

    // =========================================================================
    // 1. SupplyNetwork.HasAnyDepot & CountInDepot
    // =========================================================================

    [HarmonyPatch(typeof(SupplyNetwork), nameof(SupplyNetwork.HasAnyDepot))]
    [HarmonyPostfix]
    private static void SupplyNetwork_HasAnyDepot_Postfix(ref bool __result)
    {
        if (!__result && DepotOutpostService.GetActiveDepotOutposts().Count > 0)
        {
            __result = true;
        }
    }

    [HarmonyPatch(typeof(SupplyNetwork), nameof(SupplyNetwork.CountInDepot))]
    [HarmonyPrefix]
    private static bool SupplyNetwork_CountInDepot_Prefix(SpaceStation station, InventoryItemType item, ref int __result)
    {
        if (station is not PlayerStation ps || !ps.useDepot || ps.faction != Faction.player || item == null
            || LeasingExclusion.IsLeaseSuspended(ps))
        {
            __result = 0;
            return false;
        }

        var depots = DepotNetworkGraph.GetReachableDepotsNearestFirst(ps.system, excludeStation: ps);
        int total = 0;
        foreach (var depot in depots)
        {
            if (depot?.materialStorage != null)
                total += depot.materialStorage.GetCount(item);
        }

        __result = total;
        return false;
    }

    // =========================================================================
    // 2. SupplyNetwork.SyncExportRoutes (Nearest-First + Automatic Spillover)
    // =========================================================================

    [HarmonyPatch(typeof(SupplyNetwork), nameof(SupplyNetwork.SyncExportRoutes))]
    [HarmonyPrefix]
    private static bool SupplyNetwork_SyncExportRoutes_Prefix()
    {
        if (GamePlayer.current == null || GalaxyMapData.current == null)
            return false;

        var supplyRoutes = GamePlayer.current.supplyRoutes;
        if (supplyRoutes == null) return false;

        var wanted = new Dictionary<PlayerStation, SpaceStation>();
        foreach (var outpost in PlayerStation.GetAllOwned())
        {
            if (outpost == null || outpost.faction != Faction.player) continue;
            if (DepotOutpostService.IsDepotOutpost(outpost)) continue;
            if (!SupplyExport.IsExporter(outpost)) continue;
            if (LeasingExclusion.IsLeaseSuspended(outpost)) continue; // a suspended lease exports nothing

            var targetDepot = DepotNetworkGraph.SelectExportDepot(outpost);
            if (targetDepot != null)
            {
                wanted[outpost] = targetDepot;
            }
        }

        foreach (var route in supplyRoutes.routes.Where(r => r.supplyKind == SupplyRunKind.Export).ToList())
        {
            if (route.source is not PlayerStation ps || !wanted.TryGetValue(ps, out var desiredDepot))
            {
                RetireRoute(route);
                continue;
            }

            wanted.Remove(ps);
            route.isRepeating = true;
            route.dispatchInterval = SupplyNetwork.GetExportIntervalAtTier(ps.tier);

            // Re-point idle route if a closer or non-full depot is now preferred
            if (route.destination != desiredDepot && route.activeRun == null)
            {
                route.destination = desiredDepot;
                route.destinationGuid = desiredDepot.guid;
                int jumps = DepotNetworkGraph.GetJumpDistanceSafe(route.source?.system, desiredDepot.system);
                route.jumpDistance = Mathf.Max(0, jumps);
            }
        }

        foreach (var kv in wanted)
        {
            int jumps = Mathf.Max(0, DepotNetworkGraph.GetJumpDistanceSafe(kv.Key.system, kv.Value.system));
            var route = supplyRoutes.AddRoute(kv.Key, kv.Value, jumps);
            route.supplyKind = SupplyRunKind.Export;
            route.rules.Add(new CargoRouteRule(CargoKind.Material, new List<string>(), RuleMode.AllAvailable));
            route.dispatchInterval = SupplyNetwork.GetExportIntervalAtTier(kv.Key.tier);
            route.hasDispatchedBefore = true;
            route.dispatchTimer = SeededRandom.Global.RandomFloat() * route.dispatchInterval;
        }

        return false;
    }

    private static void RetireRoute(CargoRoute route)
    {
        if (route.activeRun == null)
        {
            route.owner.RemoveRoute(route);
        }
        else
        {
            route.isRepeating = false;
            route.keepWhenDone = false;
        }
    }

    // Re-sync export routes whenever a Depot Outpost finishes construction or completes an upgrade
    [HarmonyPatch(typeof(PendingStationConstruction), nameof(PendingStationConstruction.Complete))]
    [HarmonyPostfix]
    private static void PendingStationConstruction_Complete_Postfix(PendingStationConstruction __instance)
    {
        if (__instance != null && DepotOutpostService.IsDepotOutpost(__instance.stationType))
        {
            SupplyNetwork.SyncExportRoutes();
        }
    }

    // =========================================================================
    // 3. SupplyNetwork.PullForIdleOutposts (Nearest-First + Spillover Pulls)
    // =========================================================================

    [HarmonyPatch(typeof(SupplyNetwork), nameof(SupplyNetwork.PullForIdleOutposts))]
    [HarmonyPrefix]
    private static bool SupplyNetwork_PullForIdleOutposts_Prefix()
    {
        if (GamePlayer.current == null || GalaxyMapData.current == null)
            return false;

        var supplyRoutes = GamePlayer.current.supplyRoutes;
        if (supplyRoutes == null) return false;

        // Also opportunistically re-point export routes whose current destination depot is full
        RebalanceFullExportTargets(supplyRoutes);

        foreach (var outpost in PlayerStation.GetAllOwned())
        {
            if (outpost == null || outpost.faction != Faction.player || !outpost.useDepot)
                continue;
            if (DepotOutpostService.IsDepotOutpost(outpost))
                continue;
            if (LeasingExclusion.IsLeaseSuspended(outpost))
                continue; // a suspended lease draws nothing
            if (HasPullInFlight(supplyRoutes, outpost))
                continue;

            var depots = DepotNetworkGraph.GetReachableDepotsNearestFirst(outpost.system, excludeStation: outpost);
            if (depots.Count == 0)
                continue;

            DispatchNearestFirstPulls(outpost, depots);
        }

        return false;
    }

    private static void RebalanceFullExportTargets(SupplyRoutes supplyRoutes)
    {
        foreach (var route in supplyRoutes.routes)
        {
            if (route.supplyKind != SupplyRunKind.Export || route.activeRun != null)
                continue;
            if (route.source is not PlayerStation ps)
                continue;
            if (LeasingExclusion.IsLeaseSuspended(ps))
                continue;
            if (route.destination?.materialStorage != null && route.destination.materialStorage.GetSpaceAvailable() >= 100f)
                continue;

            var better = DepotNetworkGraph.SelectExportDepot(ps, minFreeM3: 100f);
            if (better != null && better != route.destination)
            {
                route.destination = better;
                route.destinationGuid = better.guid;
                int jumps = DepotNetworkGraph.GetJumpDistanceSafe(ps.system, better.system);
                route.jumpDistance = Mathf.Max(0, jumps);
            }
        }
    }

    private static bool HasPullInFlight(SupplyRoutes supplyRoutes, PlayerStation outpost)
    {
        return supplyRoutes.routes.Any(r =>
            r.supplyKind == SupplyRunKind.Supply &&
            r.supplyWaitKey == null &&
            r.destination == outpost &&
            r.activeRun != null);
    }

    private static void DispatchNearestFirstPulls(PlayerStation outpost, List<SpaceStation> depotsNearestFirst)
    {
        float remainingSpaceM3 = outpost.materialStorage.GetSpaceAvailable();
        if (remainingSpaceM3 <= 0f) return;

        // Track items already scheduled from nearer depots in this tick so further depots only fill remaining shortfall
        var scheduledCounts = new Dictionary<InventoryItemType, int>();

        foreach (var depot in depotsNearestFirst)
        {
            if (remainingSpaceM3 <= 1f) break;
            if (depot?.materialStorage == null || !depot.materialStorage.items.Any()) continue;

            var pull = ComputePullFromDepot(outpost, depot, scheduledCounts, remainingSpaceM3);
            if (pull.Count == 0) continue;

            SupplyNetwork.SendOneOff(SupplyRunKind.Supply, depot, outpost, pull);

            foreach (var entry in pull)
            {
                scheduledCounts[entry.item] = scheduledCounts.TryGetValue(entry.item, out var prev)
                    ? prev + entry.amount
                    : entry.amount;
                remainingSpaceM3 -= entry.amount * entry.item.m3;
            }
        }
    }

    private static List<CargoRunEntry> ComputePullFromDepot(
        PlayerStation outpost,
        SpaceStation depot,
        Dictionary<InventoryItemType, int> alreadyScheduled,
        float availableRoomM3)
    {
        var rules = new StockRuleSet(outpost);
        var typePull = CapToStockRules(outpost, rules, GetTypePull(outpost, depot, alreadyScheduled, availableRoomM3), alreadyScheduled);
        var rulePull = GetStockRulePull(outpost, depot, rules, alreadyScheduled);
        if (rulePull.Count == 0)
            return FitToRoom(typePull, availableRoomM3);

        return FitToRoom(MergeLargest(typePull, rulePull), availableRoomM3);
    }

    private static int EffectiveOutpostCount(PlayerStation outpost, InventoryItemType item, Dictionary<InventoryItemType, int> alreadyScheduled)
    {
        int count = outpost.materialStorage.GetCount(item);
        if (alreadyScheduled.TryGetValue(item, out var incoming))
            count += incoming;
        return count;
    }

    private static List<CargoRunEntry> GetTypePull(
        PlayerStation outpost,
        SpaceStation depot,
        Dictionary<InventoryItemType, int> alreadyScheduled,
        float availableRoomM3)
    {
        return outpost.stationType switch
        {
            PlayerStationType.Refinery => GetRefineryPull(outpost, depot, alreadyScheduled, availableRoomM3),
            PlayerStationType.Forge => GetForgePull(outpost, depot, alreadyScheduled, availableRoomM3),
            PlayerStationType.Production => GetProductionPull(outpost, depot, alreadyScheduled, availableRoomM3),
            PlayerStationType.Trading => GetTradingPull(outpost, depot, alreadyScheduled, availableRoomM3),
            _ => new List<CargoRunEntry>(),
        };
    }

    private static List<CargoRunEntry> GetRefineryPull(
        PlayerStation outpost,
        SpaceStation depot,
        Dictionary<InventoryItemType, int> alreadyScheduled,
        float availableRoomM3)
    {
        var list = new List<CargoRunEntry>();
        if (alreadyScheduled.Count > 0) return list; // One ore batch per pull tick

        Refinery refinery = outpost.refinery;
        if (refinery == null || !refinery.autoRefine) return list;

        var oreEntry = depot.materialStorage.items
            .Where(e => IsAutoRefinable(e.item))
            .OrderByDescending(e => e.count)
            .FirstOrDefault();

        if (oreEntry == null) return list;

        int maxByRoom = Mathf.FloorToInt(availableRoomM3 / oreEntry.item.m3);
        int amount = Mathf.Min(oreEntry.count, maxByRoom);
        if (amount <= 0) return list;

        float workSeconds = SecondsOfAutoRefineWork(outpost);
        bool needsOre = workSeconds <= 0f ||
            (SupplyNetwork.OrdersAheadAtTier(outpost.tier) &&
             workSeconds <= DeliverySeconds(depot, outpost, amount * oreEntry.item.m3));

        if (!needsOre) return list;

        list.Add(new CargoRunEntry(oreEntry.item, amount));
        return list;
    }

    private static List<CargoRunEntry> GetProductionPull(
        PlayerStation outpost,
        SpaceStation depot,
        Dictionary<InventoryItemType, int> alreadyScheduled,
        float availableRoomM3)
    {
        if (outpost.tradeGood == null) return new List<CargoRunEntry>();

        var work = new RepeatingWork
        {
            Seconds = outpost.GetEffectiveProductionInterval(),
            InProgressSeconds = 0f - outpost.productionTimer,
            Waiting = !ProductionRecipe.HasIngredients(outpost)
        };
        foreach (var kv in ProductionRecipe.GetCycleCost(outpost).materials)
        {
            AddNeed(work.Cost, kv.Key, kv.Value);
        }

        float reservedM3 = outpost.tradeGood.m3 * outpost.outputPerCycle;
        return GetRepeatingWorkPull(outpost, depot, new List<RepeatingWork> { work }, reservedM3, alreadyScheduled, availableRoomM3);
    }

    private static List<CargoRunEntry> GetForgePull(
        PlayerStation outpost,
        SpaceStation depot,
        Dictionary<InventoryItemType, int> alreadyScheduled,
        float availableRoomM3)
    {
        var works = outpost.forge?.jobs
            .Where(j => j.repeat && !j.paused)
            .Select(BuildForgeWork)
            .ToList();

        if (works == null || works.Count == 0) return new List<CargoRunEntry>();
        return GetRepeatingWorkPull(outpost, depot, works, 0f, alreadyScheduled, availableRoomM3);
    }

    private static RepeatingWork BuildForgeWork(ForgeJob order)
    {
        int batch = Mathf.Max(1, order.batchSize);
        var work = new RepeatingWork
        {
            Seconds = order.craftingTime * batch,
            Waiting = order.stalled
        };
        if (!order.isWaiting)
        {
            work.InProgressSeconds = Mathf.Max(0f, (order.remainingAmount - order.jobProgress) * order.craftingTime);
        }
        foreach (var (item, amount) in order.recipe.GetIngredientCanisters(order.craftedLevel, batch))
        {
            AddNeed(work.Cost, item, amount);
        }
        foreach (var (item, amount) in order.recipe.GetIngredientItems(order.craftedLevel))
        {
            if (item.CanGoInMaterials())
                AddNeed(work.Cost, item, amount * batch);
        }
        return work;
    }

    private static List<CargoRunEntry> GetRepeatingWorkPull(
        PlayerStation outpost,
        SpaceStation depot,
        List<RepeatingWork> works,
        float reservedM3,
        Dictionary<InventoryItemType, int> alreadyScheduled,
        float availableRoomM3)
    {
        works = works.Where(w => w.Cost.Count > 0 && w.Seconds > 0f).ToList();
        bool anyWaiting = works.Any(w => w.Waiting);
        if (works.Count == 0 || (!anyWaiting && !SupplyNetwork.OrdersAheadAtTier(outpost.tier)))
            return new List<CargoRunEntry>();

        float loadSec = SupplyNetwork.GetSupplyLoadSecondsAtTier(outpost.tier);
        float tripSec = DeliverySeconds(depot, outpost, M3Of(ShortfallFromDepot(outpost, depot, NeedsFor(works, loadSec), alreadyScheduled)));
        if (!anyWaiting && works.All(w => SecondsOfStock(outpost, w, alreadyScheduled) > tripSec))
            return new List<CargoRunEntry>();

        float horizon = tripSec + Mathf.Max(loadSec, tripSec * 2f);
        var shortfall = ShortfallFromDepot(outpost, depot, NeedsFor(works, horizon), alreadyScheduled);
        return FitToRoom(shortfall, availableRoomM3 - reservedM3);
    }

    private static List<CargoRunEntry> GetTradingPull(
        PlayerStation outpost,
        SpaceStation depot,
        Dictionary<InventoryItemType, int> alreadyScheduled,
        float availableRoomM3)
    {
        var list = new List<CargoRunEntry>();
        float targetStock = SupplyNetwork.GetTradeGoodsStockAtTier(outpost.tier);
        float existingTradeM3 = outpost.materialStorage.items
            .Where(e => IsTradeGood(e.item))
            .Sum(e => e.count * e.item.m3)
            + alreadyScheduled.Where(kv => IsTradeGood(kv.Key)).Sum(kv => kv.Value * kv.Key.m3);

        float room = Mathf.Min(targetStock - existingTradeM3, availableRoomM3);
        if (targetStock <= 0f || room < targetStock * SupplyNetwork.TradingRefillShare)
            return list;

        foreach (var entry in depot.materialStorage.items
            .Where(e => IsTradeGood(e.item))
            .OrderByDescending(e => e.count * e.item.m3))
        {
            int take = Mathf.Min(entry.count, Mathf.FloorToInt(room / entry.item.m3));
            if (take > 0)
            {
                list.Add(new CargoRunEntry(entry.item, take));
                room -= take * entry.item.m3;
            }
        }

        return list;
    }

    private static List<CargoRunEntry> GetStockRulePull(
        PlayerStation outpost,
        SpaceStation depot,
        StockRuleSet rules,
        Dictionary<InventoryItemType, int> alreadyScheduled)
    {
        if (outpost.stockRules.All(r => !r.min.HasValue))
            return new List<CargoRunEntry>();

        var matching = depot.materialStorage.items
            .Where(e => e.count > 0 && rules.GetMin(e.item).HasValue)
            .ToList();

        if (!matching.Any(e => EffectiveOutpostCount(outpost, e.item, alreadyScheduled) < rules.GetMin(e.item)))
            return new List<CargoRunEntry>();

        var result = new List<CargoRunEntry>();
        foreach (var entry in matching)
        {
            int want = Mathf.Min(rules.GetCap(entry.item) - EffectiveOutpostCount(outpost, entry.item, alreadyScheduled), entry.count);
            if (want > 0)
                result.Add(new CargoRunEntry(entry.item, want));
        }
        return result;
    }

    private static List<CargoRunEntry> CapToStockRules(
        PlayerStation outpost,
        StockRuleSet rules,
        List<CargoRunEntry> pull,
        Dictionary<InventoryItemType, int> alreadyScheduled)
    {
        var result = new List<CargoRunEntry>();
        foreach (var entry in pull)
        {
            int cap = rules.GetCap(entry.item);
            int maxAdd = cap == int.MaxValue ? entry.amount : cap - EffectiveOutpostCount(outpost, entry.item, alreadyScheduled);
            int amt = Mathf.Min(entry.amount, maxAdd);
            if (amt > 0)
                result.Add(new CargoRunEntry(entry.item, amt));
        }
        return result;
    }

    private static List<CargoRunEntry> ShortfallFromDepot(
        PlayerStation outpost,
        SpaceStation depot,
        Dictionary<InventoryItemType, int> needed,
        Dictionary<InventoryItemType, int> alreadyScheduled)
    {
        var result = new List<CargoRunEntry>();
        foreach (var kv in needed)
        {
            int shortAmt = kv.Value - EffectiveOutpostCount(outpost, kv.Key, alreadyScheduled);
            int avail = depot.materialStorage.GetCount(kv.Key);
            int take = Mathf.Min(shortAmt, avail);
            if (take > 0)
                result.Add(new CargoRunEntry(kv.Key, take));
        }
        return result;
    }

    private static float SecondsOfStock(PlayerStation outpost, RepeatingWork work, Dictionary<InventoryItemType, int> alreadyScheduled)
    {
        int cycles = work.Cost.Min(kv => EffectiveOutpostCount(outpost, kv.Key, alreadyScheduled) / kv.Value);
        return Mathf.Max(0f, cycles * work.Seconds + work.InProgressSeconds);
    }

    private static Dictionary<InventoryItemType, int> NeedsFor(List<RepeatingWork> works, float seconds)
    {
        var dict = new Dictionary<InventoryItemType, int>();
        foreach (var w in works)
        {
            int cycles = Mathf.Max(1, Mathf.CeilToInt(seconds / w.Seconds));
            foreach (var kv in w.Cost)
                AddNeed(dict, kv.Key, kv.Value * cycles);
        }
        return dict;
    }

    private static void AddNeed(Dictionary<InventoryItemType, int> needed, InventoryItemType item, int amount)
    {
        if (item != null && amount > 0)
            needed[item] = needed.TryGetValue(item, out var cur) ? cur + amount : amount;
    }

    private static List<CargoRunEntry> MergeLargest(List<CargoRunEntry> first, List<CargoRunEntry> second)
    {
        var dict = new Dictionary<InventoryItemType, int>();
        foreach (var entry in first.Concat(second))
        {
            dict[entry.item] = dict.TryGetValue(entry.item, out var cur) ? Mathf.Max(cur, entry.amount) : entry.amount;
        }
        return dict.Select(kv => new CargoRunEntry(kv.Key, kv.Value)).ToList();
    }

    private static List<CargoRunEntry> FitToRoom(List<CargoRunEntry> pull, float roomM3)
    {
        float total = M3Of(pull);
        if (total <= roomM3) return pull;
        if (roomM3 <= 0f) return new List<CargoRunEntry>();
        float share = roomM3 / total;
        return pull
            .Select(e => new CargoRunEntry(e.item, Mathf.FloorToInt(e.amount * share)))
            .Where(e => e.amount > 0)
            .ToList();
    }

    private static float M3Of(List<CargoRunEntry> goods)
        => goods.Sum(e => e.amount * e.item.m3);

    private static bool IsTradeGood(InventoryItemType item)
        => CargoMaterialGroup.TradeGoods.Contains(item) && CargoRunEntry.CanShip(item);

    private static bool IsAutoRefinable(InventoryItemType item)
    {
        if (!CargoMaterialGroup.Raw.Contains(item) || !CargoRunEntry.CanShip(item))
            return false;
        if (item.TryGetComponent<OreItemData>(out var ore) && ore != null && !ore.disableAutoRefine)
            return !RefinedMaterialExtensions.IsCanister(item);
        return false;
    }

    private static float SecondsOfAutoRefineWork(PlayerStation outpost)
    {
        Refinery refinery = outpost.refinery;
        var ores = refinery.GetAvailableItems(inlcudeRequiredForMissions: false, excludeFavourited: true)
            .Where(e => !e.Key.disableAutoRefine)
            .ToList();
        int totalUnits = ores.Sum(e => e.Value);
        if (totalUnits == 0) return 0f;
        return Mathf.Max(
            ores.Sum(e => e.Value * refinery.SecondsPerUnit(e.Key)) / Mathf.Max(1, refinery.maxJobs),
            totalUnits * refinery.autoRefineStartSeconds);
    }

    private static float DeliverySeconds(SpaceStation depot, PlayerStation outpost, float loadM3)
    {
        int jumps = Mathf.Max(0, DepotNetworkGraph.GetJumpDistanceSafe(depot.system, outpost.system));
        CargoRoute route = CargoRoute.Create(GamePlayer.current.supplyRoutes, depot, outpost, jumps);
        route.supplyKind = SupplyRunKind.Supply;
        return route.PreviewTripTime(loadM3);
    }

    // =========================================================================
    // 4. StationBuildMaterials (Build & Upgrade Draws Across Connected Depots)
    // =========================================================================

    private sealed class MultiDepotMaterialSources
    {
        private readonly List<SpaceStation> _localStations;
        private readonly List<SpaceStation> _remoteDepots;
        private readonly List<SpaceShipData> _ships;
        private readonly SpaceStation _destination;
        private readonly string _waitKey;

        public MultiDepotMaterialSources(
            List<SpaceStation> localStations,
            List<SpaceStation> remoteDepots,
            List<SpaceShipData> ships,
            SpaceStation destination,
            string waitKey)
        {
            _localStations = localStations;
            // With no station in the system to deliver to (the first outpost in a Subspace Frontier system), the depots'
            // stock is still counted and is taken straight from the depot instead of being sent by convoy.
            _remoteDepots = remoteDepots;
            _ships = ships;
            _destination = destination;
            _waitKey = waitKey;
        }

        public int Count(InventoryItemType item)
        {
            int total = 0;
            foreach (var st in _localStations) total += st.materialStorage?.GetCount(item) ?? 0;
            foreach (var dep in _remoteDepots) total += dep.materialStorage?.GetCount(item) ?? 0;
            foreach (var ship in _ships) total += ship.cargo.GetCount(item);
            return total;
        }

        public bool HasEnough(StationCost cost)
        {
            foreach (var kv in cost.materials)
            {
                if (Count(kv.Key) < kv.Value) return false;
            }
            return true;
        }

        public List<(string sourceName, int count)> GetCountsBySource(InventoryItemType item)
        {
            var list = new List<(string, int)>();
            foreach (var st in _localStations)
            {
                int c = st.materialStorage?.GetCount(item) ?? 0;
                if (c > 0) list.Add((st.name, c));
            }
            foreach (var dep in _remoteDepots)
            {
                int c = dep.materialStorage?.GetCount(item) ?? 0;
                if (c > 0) list.Add((dep.name, c));
            }
            foreach (var ship in _ships)
            {
                int c = ship.cargo.GetCount(item);
                if (c > 0) list.Add((ship.GetShipName(), c));
            }
            return list;
        }

        public void Consume(StationCost cost, string siteName)
        {
            var perDepotShipments = new Dictionary<SpaceStation, List<CargoRunEntry>>();

            foreach (var kv in cost.materials)
            {
                InventoryItemType item = kv.Key;
                int remaining = kv.Value;

                int have = Count(item);
                if (have < remaining)
                    throw new InvalidOperationException($"StationBuildMaterials: {item.identifier} short at {siteName} (need {remaining}, have {have}).");

                foreach (var st in _localStations)
                {
                    if (st.materialStorage != null)
                        remaining -= st.materialStorage.Remove(item, remaining);
                    if (remaining <= 0) break;
                }

                if (remaining > 0)
                {
                    foreach (var dep in _remoteDepots)
                    {
                        int avail = dep.materialStorage?.GetCount(item) ?? 0;
                        int take = Math.Min(remaining, avail);
                        if (take > 0 && _destination == null)
                        {
                            // Nowhere to send a convoy to: take it from the depot directly.
                            remaining -= dep.materialStorage.Remove(item, take);
                        }
                        else if (take > 0)
                        {
                            if (!perDepotShipments.TryGetValue(dep, out var batch))
                            {
                                batch = new List<CargoRunEntry>();
                                perDepotShipments[dep] = batch;
                            }
                            batch.Add(new CargoRunEntry(item, take));
                            remaining -= take;
                        }
                        if (remaining <= 0) break;
                    }
                }

                if (remaining > 0)
                {
                    foreach (var ship in _ships)
                    {
                        remaining -= ship.cargo.Remove(item, remaining);
                        if (remaining <= 0) break;
                    }
                }
            }

            foreach (var kv in perDepotShipments)
            {
                if (kv.Value.Count == 0) continue;
                foreach (var route in SupplyNetwork.SendOneOff(SupplyRunKind.Supply, kv.Key, _destination, kv.Value))
                {
                    route.supplyWaitKey = _waitKey;
                }
            }
        }
    }

    private static MultiDepotMaterialSources BuildSourcesForBuild(SystemMapData target, string waitKey)
    {
        var local = GetStationsInPayOrder(target);
        var localSet = new HashSet<SpaceStation>(local);
        var remote = DepotNetworkGraph.GetReachableDepotsNearestFirst(target)
            .Where(d => !localSet.Contains(d))
            .ToList();
        var destination = target.GetPointOfInterest<ConquestStation>() as SpaceStation ?? local.FirstOrDefault();
        return new MultiDepotMaterialSources(local, remote, GetShipsIn(target), destination, waitKey ?? Guid.NewGuid().ToString());
    }

    private static MultiDepotMaterialSources BuildSourcesForUpgrade(PlayerStation station)
    {
        var local = GetStationsInPayOrder(station.system);
        local.Remove(station);
        local.Insert(0, station);

        var localSet = new HashSet<SpaceStation>(local);
        var remote = station.useDepot
            ? DepotNetworkGraph.GetReachableDepotsNearestFirst(station.system, excludeStation: station)
                .Where(d => !localSet.Contains(d))
                .ToList()
            : new List<SpaceStation>();

        return new MultiDepotMaterialSources(local, remote, GetShipsIn(station.system), station, station.guid);
    }

    private static List<SpaceStation> GetStationsInPayOrder(SystemMapData system)
    {
        if (system == null) return new List<SpaceStation>();
        return system.GetPointsOfInterest<SpaceStation>()
            .OrderBy(st => st is PlayerStation ? 0 : 1)
            .ToList();
    }

    private static List<SpaceShipData> GetShipsIn(SystemMapData system)
    {
        var current = GamePlayer.current;
        var list = new List<SpaceShipData>();
        if (current?.currentSpaceShip == null || current.currentSystem != system)
            return list;
        list.Add(current.currentSpaceShip);
        list.AddRange(current.activeFleet.Where(s => s.commanderData is not Mercenary && !s.awayForRepairs));
        return list;
    }

    [HarmonyPatch(typeof(StationBuildMaterials), nameof(StationBuildMaterials.Count))]
    [HarmonyPrefix]
    private static bool StationBuildMaterials_Count_Prefix(SystemMapData target, InventoryItemType item, ref int __result)
    {
        __result = BuildSourcesForBuild(target, null).Count(item);
        return false;
    }

    [HarmonyPatch(typeof(StationBuildMaterials), nameof(StationBuildMaterials.HasEnough))]
    [HarmonyPrefix]
    private static bool StationBuildMaterials_HasEnough_Prefix(SystemMapData target, StationCost cost, ref bool __result)
    {
        __result = BuildSourcesForBuild(target, null).HasEnough(cost);
        return false;
    }

    [HarmonyPatch(typeof(StationBuildMaterials), nameof(StationBuildMaterials.Consume))]
    [HarmonyPrefix]
    private static bool StationBuildMaterials_Consume_Prefix(SystemMapData target, StationCost cost, string waitKey)
    {
        BuildSourcesForBuild(target, waitKey).Consume(cost, target.name);
        return false;
    }

    [HarmonyPatch(typeof(StationBuildMaterials), nameof(StationBuildMaterials.GetCountsBySource))]
    [HarmonyPrefix]
    private static bool StationBuildMaterials_GetCountsBySource_Prefix(SystemMapData target, InventoryItemType item, ref List<(string sourceName, int count)> __result)
    {
        __result = BuildSourcesForBuild(target, null).GetCountsBySource(item);
        return false;
    }

    [HarmonyPatch(typeof(StationBuildMaterials), nameof(StationBuildMaterials.CountForUpgrade))]
    [HarmonyPrefix]
    private static bool StationBuildMaterials_CountForUpgrade_Prefix(PlayerStation station, InventoryItemType item, ref int __result)
    {
        __result = BuildSourcesForUpgrade(station).Count(item);
        return false;
    }

    [HarmonyPatch(typeof(StationBuildMaterials), nameof(StationBuildMaterials.HasEnoughForUpgrade))]
    [HarmonyPrefix]
    private static bool StationBuildMaterials_HasEnoughForUpgrade_Prefix(PlayerStation station, StationCost cost, ref bool __result)
    {
        __result = BuildSourcesForUpgrade(station).HasEnough(cost);
        return false;
    }

    [HarmonyPatch(typeof(StationBuildMaterials), nameof(StationBuildMaterials.ConsumeForUpgrade))]
    [HarmonyPrefix]
    private static bool StationBuildMaterials_ConsumeForUpgrade_Prefix(PlayerStation station, StationCost cost)
    {
        BuildSourcesForUpgrade(station).Consume(cost, station.name);
        return false;
    }

    [HarmonyPatch(typeof(StationBuildMaterials), nameof(StationBuildMaterials.GetCountsBySourceForUpgrade))]
    [HarmonyPrefix]
    private static bool StationBuildMaterials_GetCountsBySourceForUpgrade_Prefix(PlayerStation station, InventoryItemType item, ref List<(string sourceName, int count)> __result)
    {
        __result = BuildSourcesForUpgrade(station).GetCountsBySource(item);
        return false;
    }

    // =========================================================================
    // 5. Manual Work Orders: SendForWork (ShipConstruction, Forge, Refinery),
    //    Refinery.GetAvailableItems, ForgeStockCap, RefineryMaterialBadge
    // =========================================================================

    [HarmonyPatch(typeof(SupplyNetwork), nameof(SupplyNetwork.SendForWork))]
    [HarmonyPrefix]
    private static bool SupplyNetwork_SendForWork_Prefix(
        ConquestStation depot,
        SpaceStation destination,
        string waitKey,
        List<CargoRunEntry> goods)
    {
        if (goods == null || goods.Count == 0 || destination == null)
            return false;
        if (destination is PlayerStation suspended && LeasingExclusion.IsLeaseSuspended(suspended))
            return false;

        var candidates = DepotNetworkGraph.GetReachableDepotsNearestFirst(destination.system, excludeStation: destination);
        if (depot != null && !candidates.Contains(depot))
            candidates.Add(depot);

        var perDepot = new Dictionary<SpaceStation, List<CargoRunEntry>>();
        foreach (var good in goods)
        {
            if (good.item == null || good.amount <= 0) continue;
            int remaining = good.amount;

            foreach (var src in candidates)
            {
                int avail = src?.materialStorage?.GetCount(good.item) ?? 0;
                int take = Math.Min(remaining, avail);
                if (take > 0)
                {
                    if (!perDepot.TryGetValue(src, out var list))
                    {
                        list = new List<CargoRunEntry>();
                        perDepot[src] = list;
                    }
                    list.Add(new CargoRunEntry(good.item, take));
                    remaining -= take;
                }
                if (remaining <= 0) break;
            }

            if (remaining > 0)
            {
                Plugin.Log?.LogWarning($"SupplyNetwork.SendForWork: short {remaining}x {good.item.identifier} for work '{waitKey}' at '{destination.name}'.");
            }
        }

        foreach (var kv in perDepot)
        {
            if (kv.Value.Count == 0) continue;
            foreach (var route in SupplyNetwork.SendOneOff(SupplyRunKind.Supply, kv.Key, destination, kv.Value))
            {
                route.supplyWaitKey = waitKey;
            }
        }

        return false;
    }

    [HarmonyPatch(typeof(Refinery), nameof(Refinery.GetAvailableItems))]
    [HarmonyPostfix]
    private static void Refinery_GetAvailableItems_Postfix(
        Refinery __instance,
        bool inlcudeRequiredForMissions,
        bool withDepot,
        ref IEnumerable<KeyValuePair<OreItemData, int>> __result)
    {
        if (!withDepot || __instance?.spaceStation == null) return;
        if (__instance.spaceStation is PlayerStation leased && LeasingExclusion.IsLeaseSuspended(leased)) return;

        ConquestStation vanillaDepot = SupplyNetwork.GetDrawableDepot(__instance.spaceStation);
        var extraDepots = DepotNetworkGraph.GetReachableDepotsNearestFirst(__instance.spaceStation.system, excludeStation: __instance.spaceStation)
            .Where(d => d != vanillaDepot)
            .ToList();

        if (extraDepots.Count == 0) return;

        __result = AppendExtraDepotOres(__result, extraDepots, inlcudeRequiredForMissions);
    }

    private static IEnumerable<KeyValuePair<OreItemData, int>> AppendExtraDepotOres(
        IEnumerable<KeyValuePair<OreItemData, int>> baseItems,
        List<SpaceStation> extraDepots,
        bool includeRequiredForMissions)
    {
        foreach (var kv in baseItems)
            yield return kv;

        foreach (var depot in extraDepots)
        {
            if (depot?.materialStorage == null) continue;
            foreach (var entry in depot.materialStorage.items)
            {
                if (entry?.item == null || entry.count <= 0) continue;
                var ore = entry.item.GetComponent<OreItemData>();
                if (ore == null || RefinedMaterialExtensions.IsCanister(entry.item)) continue;

                int reserved = includeRequiredForMissions ? 0 : GamePlayer.current.RequiredItemCountForMissions(entry.item);
                if (reserved < entry.count)
                {
                    yield return new KeyValuePair<OreItemData, int>(ore, entry.count - reserved);
                }
            }
        }
    }

    [HarmonyPatch(typeof(ForgeStockCap), nameof(ForgeStockCap.CountStock))]
    [HarmonyPostfix]
    private static void ForgeStockCap_CountStock_Postfix(Forge forge, Behaviour.Crafting.CraftingRecipe recipe, ref int __result)
    {
        if (forge?.spaceStation == null || recipe == null) return;
        if (forge.spaceStation is PlayerStation leased && LeasingExclusion.IsLeaseSuspended(leased)) return;

        InventoryItemType product = recipe.GetResultForTooltip();
        if (product == null || !product.CanGoInMaterials()) return;

        ConquestStation vanillaExportDepot = SupplyNetwork.GetExportDepot(forge.spaceStation);
        var extraDepots = DepotNetworkGraph.GetReachableDepotsNearestFirst(forge.spaceStation.system, excludeStation: forge.spaceStation)
            .Where(d => d != vanillaExportDepot);

        foreach (var depot in extraDepots)
        {
            if (depot?.materialStorage == null) continue;
            foreach (var entry in depot.materialStorage.items)
            {
                if (entry?.item == null || entry.count <= 0) continue;
                if (entry.item.rarity != product.rarity) continue;
                bool match = product.equipmentBuilder != null
                    ? entry.item.equipmentBuilder == product.equipmentBuilder
                    : entry.item.identifier == product.identifier;
                if (match) __result += entry.count;
            }
        }
    }

    [HarmonyPatch(typeof(RefineryMaterialBadge), nameof(RefineryMaterialBadge.GetTooltipText))]
    [HarmonyPrefix]
    private static bool RefineryMaterialBadge_GetTooltipText_Prefix(RefineryMaterialBadge __instance, ref string __result)
    {
        if (__instance == null) return true;

        var countStationField = AccessTools.Field(typeof(RefineryMaterialBadge), "countStation");
        var materialField = AccessTools.Field(typeof(RefineryMaterialBadge), "material");
        var countInDepotMethod = AccessTools.Method(typeof(RefineryMaterialBadge), "CountInDepot");
        if (materialField == null || countInDepotMethod == null) return true;

        SpaceStation st = (countStationField?.GetValue(__instance) as SpaceStation) ?? SpaceStation.current;
        if (SupplyNetwork.GetDrawableDepot(st) != null)
            return true; // Vanilla has a ConquestStation depot, no NRE risk

        int count = (int)countInDepotMethod.Invoke(__instance, null);
        if (count <= 0) return true;

        var material = (RefinedMaterial)materialField.GetValue(__instance);
        string text = Translation.TranslateOnly("@SSRefineryMaterialStock", material.GetDisplayName());
        var depots = DepotNetworkGraph.GetReachableDepotsNearestFirst(st?.system, excludeStation: st);
        string depotLabel = depots.Count == 1 ? depots[0].name : "Supply Network";
        text = text + "\n\n" + Translation.Translate("@SupplyDepotStockLine", GameMath.FormatNumber(count), depotLabel);

        float pending = Source.Mining.Refinery.current?.GetPendingYield(material) ?? 0f;
        if (pending > 0f)
        {
            text = text + "\n\n" + Translation.TranslateOnly("@RefineryPendingFraction", GameMath.FormatNumber(pending, 2));
        }

        __result = text;
        return false;
    }
}

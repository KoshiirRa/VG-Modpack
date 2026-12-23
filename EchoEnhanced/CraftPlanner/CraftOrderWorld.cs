using System;
using System.Collections.Generic;
using System.Linq;
using Behaviour.Crafting;
using Behaviour.Item;
using Behaviour.Mining;
using Source.Galaxy;
using Source.Galaxy.POI;
using Source.Galaxy.Trade;
using Source.Item;
using Source.Mining;
using Source.Player;
using UnityEngine;

namespace EchoEnhanced.CraftPlanner.Game
{
    /// <summary>
    /// The live game behind <see cref="ICraftOrderWorld"/>. Main thread only. Starts jobs only through the game's own
    /// <c>TryStartJob</c> calls and one-off routes the way Global Depots creates them, so the game charges each fee once.
    /// </summary>
    public sealed class CraftOrderWorld : ICraftOrderWorld
    {
        private readonly CraftOrderCancellations _cancelledKeys;
        private Dictionary<string, SpaceStation> _stations;

        public CraftOrderWorld(CraftOrderCancellations cancelledKeys)
        {
            _cancelledKeys = cancelledKeys ?? new CraftOrderCancellations();
        }

        public double Now => Time.time;
        public DateTime UtcNow => DateTime.UtcNow;
        public long Credits => GamePlayer.current?.credits ?? 0;

        /// <summary>Forget the station lookup so the next tick sees outposts built or lost since.</summary>
        public void Refresh() => _stations = null;

        // ------------------------------------------------------------------ status

        public CraftOrderJobStatus Status(CraftOrder order, CraftOrderTask task)
        {
            // Consumed once: the task becomes Cancelled, and a retry that reuses the key is a new job.
            bool cancelled = !string.IsNullOrEmpty(task.JobKey) && _cancelledKeys.TryConsume(task.JobKey);
            bool siteFound = true, jobPresent = false;
            if (!string.IsNullOrEmpty(task.JobKey) && !cancelled)
            {
                switch (task.Kind)
                {
                    case CraftOrderTaskKind.Craft:
                    case CraftOrderTaskKind.Final:
                    {
                        var st = Station(task.SiteId);
                        siteFound = st?.forge != null;
                        jobPresent = st?.forge?.jobs != null && st.forge.jobs.Any(j => j != null && j.supplyKey == task.JobKey);
                        break;
                    }
                    case CraftOrderTaskKind.Refine:
                    {
                        var st = Station(task.SiteId);
                        siteFound = st?.refinery != null;
                        jobPresent = st?.refinery?.jobs != null && st.refinery.jobs.Any(j => j != null && j.supplyKey == task.JobKey);
                        break;
                    }
                    default:
                        jobPresent = FindRoute(task.JobKey) != null;
                        break;
                }
            }
            return CraftOrderJobCheck.Classify(task, cancelled, siteFound, jobPresent);
        }

        /// <summary>One line for the UI about a started task: job progress, or the route's dispatch state.</summary>
        public string Progress(CraftOrder order, CraftOrderTask task)
        {
            try
            {
                var st = Station(task.SiteId);
                switch (task.Kind)
                {
                    case CraftOrderTaskKind.Craft:
                    case CraftOrderTaskKind.Final:
                    {
                        var job = st?.forge?.jobs?.FirstOrDefault(j => j != null && j.supplyKey == task.JobKey);
                        if (job == null) return string.Empty;
                        if (job.isAwaitingSupplies) return "waiting for the supply depot delivery";
                        return $"{job.initialAmount - job.remainingAmount}/{job.initialAmount} crafted";
                    }
                    case CraftOrderTaskKind.Refine:
                    {
                        var job = st?.refinery?.jobs?.FirstOrDefault(j => j != null && j.supplyKey == task.JobKey);
                        if (job == null) return string.Empty;
                        if (job.isAwaitingSupplies) return "waiting for the supply depot delivery";
                        return $"{job.initialAmount - job.remainingAmount}/{job.initialAmount} ore refined";
                    }
                    default:
                    {
                        var route = FindRoute(task.JobKey);
                        if (route == null) return string.Empty;
                        if (route.activeRun != null) return route.returning ? "returning to source" : "in transit";
                        switch (route.lastDispatchProblem)
                        {
                            case RouteDispatchProblem.NothingToShip: return "waiting: nothing to load at the source";
                            case RouteDispatchProblem.FeeNotPaid: return "waiting: not enough credits for the freight fee";
                            case RouteDispatchProblem.EndpointUnusable: return "waiting: an endpoint can't be used right now";
                            default: return "waiting to dispatch";
                        }
                    }
                }
            }
            catch (Exception)
            {
                return string.Empty;
            }
        }

        // ------------------------------------------------------------------ probe

        public CraftOrderProbe Probe(CraftOrder order, CraftOrderTask task)
        {
            var probe = new CraftOrderProbe();
            var gp = GamePlayer.current;
            if (gp == null)
            {
                probe.Hold = "not in game";
                return probe;
            }
            var st = Station(task.SiteId);
            if (st == null)
            {
                probe.SiteUsable = false;
                probe.SiteProblem = "the station no longer exists or can't be reached";
                return probe;
            }

            switch (task.Kind)
            {
                case CraftOrderTaskKind.Craft:
                case CraftOrderTaskKind.Final:
                    ProbeCraft(task, st, probe);
                    break;
                case CraftOrderTaskKind.Refine:
                    ProbeRefine(task, st, probe);
                    break;
                default:
                    ProbeShip(order, task, st, probe);
                    break;
            }
            return probe;
        }

        private static void ProbeCraft(CraftOrderTask task, SpaceStation st, CraftOrderProbe probe)
        {
            if (!(st is PlayerStation ps) || !PlayerStation.GetAllOwned().Contains(ps) || st.forge == null)
            {
                probe.SiteUsable = false;
                probe.SiteProblem = "it is no longer one of your Forge outposts";
                return;
            }
            if (!CraftingRecipe.TryGet(task.ProducerId, out var recipe) || recipe == null)
            {
                probe.Blocked = true;
                probe.BlockedReason = $"recipe '{task.ProducerId}' is no longer in the game (was a mod removed?).";
                return;
            }
            if (!st.forge.recipes.Contains(recipe))
            {
                probe.Blocked = true;
                probe.BlockedReason = "the recipe is not unlocked at this Forge any more.";
                return;
            }
            var forge = st.forge;
            probe.Fee = forge.GetFeePerUnit(recipe) * task.Amount;
            probe.Level = task.Kind == CraftOrderTaskKind.Final ? recipe.GetAdjustedOutputLevel() : 0;
            if (ps.productionPausedFor > 0f)
            {
                probe.Hold = "production paused while the outpost recovers from a raid";
                return;
            }
            probe.FreeSlots = Math.Max(0, forge.maxJobs - forge.jobs.Count);
            probe.SlotFree = probe.FreeSlots > 0;
            int can = recipe.CountAvailableForCrafting(forge, withDepot: true);
            probe.Ready = can >= task.Amount;
            if (!probe.Ready) probe.Waiting = MissingText(task.Inputs, id => CountForForge(st, id)) is string m && m.Length > 0 ? m : $"inputs for {can}/{task.Amount} crafts";
        }

        private static void ProbeRefine(CraftOrderTask task, SpaceStation st, CraftOrderProbe probe)
        {
            if (!(st is PlayerStation ps) || !PlayerStation.GetAllOwned().Contains(ps) || st.refinery == null)
            {
                probe.SiteUsable = false;
                probe.SiteProblem = "it is no longer one of your Refinery outposts";
                return;
            }
            var ore = Ore(task.ProducerId);
            if (ore == null)
            {
                probe.Blocked = true;
                probe.BlockedReason = $"ore '{task.ProducerId}' is no longer in the game.";
                return;
            }
            var refinery = st.refinery;
            probe.Fee = refinery.GetFeePerUnit(ore) * task.Amount;
            if (ps.productionPausedFor > 0f)
            {
                probe.Hold = "production paused while the outpost recovers from a raid";
                return;
            }
            probe.SlotFree = refinery.jobs.Count < refinery.maxJobs;
            int have = refinery.CountHere(ore) + refinery.CountInDepot(ore);
            bool room = refinery.HasRoomForOutput(ore);
            probe.Ready = have >= task.Amount && room;
            if (have < task.Amount) probe.Waiting = $"{Name(ore.item)} {have:N0}/{task.Amount:N0}";
            else if (!room) probe.Hold = "the refinery's output storage is full";
        }

        private void ProbeShip(CraftOrder order, CraftOrderTask task, SpaceStation src, CraftOrderProbe probe)
        {
            var dst = Station(task.DestinationId);
            if (dst == null)
            {
                probe.SiteUsable = false;
                probe.SiteProblem = "the destination no longer exists or can't be reached";
                return;
            }
            if (!CommandTabUnlocks.AreTradeRoutesUnlocked())
            {
                probe.Blocked = true;
                probe.BlockedReason = "trade routes are not unlocked yet, so Global Depots can't ship it. Move it manually, then resume.";
                return;
            }
            if (!PlayerRoutes.IsUsableEndpoint(src) || !PlayerRoutes.IsUsableEndpoint(dst))
            {
                probe.Hold = "one end of the route can't be used right now";
                return;
            }
            float m3 = 0f;
            var missing = new List<string>();
            foreach (var it in task.Items)
            {
                var type = InventoryItemType.Get(it.ItemId);
                if (type == null)
                {
                    probe.Blocked = true;
                    probe.BlockedReason = $"item '{it.ItemId}' is no longer in the game.";
                    return;
                }
                if (!CargoRunEntry.CanShip(type))
                {
                    probe.Blocked = true;
                    probe.BlockedReason = $"{Name(type)} can't be shipped by Global Depots. Move it to {task.DestinationName} manually, then resume.";
                    return;
                }
                m3 += type.m3 * it.Count;
                int have = src.materialStorage?.GetCount(type) ?? 0;
                if (have < it.Count) missing.Add($"{Name(type)} {have:N0}/{it.Count:N0} at {task.SiteName}");
            }
            int jumps = Jumps(src, dst);
            if (jumps < 0)
            {
                probe.Hold = "no jump route between the two stations right now";
                return;
            }
            var scratch = CargoRoute.Create(new PlayerRoutes(), src, dst, jumps);
            probe.Fee = (long)Math.Ceiling(scratch.PreviewTripFee(m3));
            probe.Ready = missing.Count == 0;
            probe.Waiting = string.Join(", ", missing);
            if (FindRoute(order.RouteNameFor(task)) != null)
            {
                // A route with this name already exists (e.g. created just before a crash): never create a second one.
                probe.Blocked = true;
                probe.BlockedReason = "a route for this shipment already exists. Remove it or let it finish, then resume.";
            }
        }

        // ------------------------------------------------------------------ start

        public CraftOrderStartResult Start(CraftOrder order, CraftOrderTask task)
        {
            var gp = GamePlayer.current;
            var st = Station(task.SiteId);
            if (gp == null || st == null) return CraftOrderStartResult.Fail("the game isn't ready");
            long before = gp.credits;
            try
            {
                switch (task.Kind)
                {
                    case CraftOrderTaskKind.Craft:
                    case CraftOrderTaskKind.Final:
                    {
                        if (!CraftingRecipe.TryGet(task.ProducerId, out var recipe) || recipe == null) return CraftOrderStartResult.Fail("recipe not found");
                        var known = new HashSet<string>(st.forge.jobs.Where(j => j != null).Select(j => j.supplyKey));
                        if (!st.forge.TryStartJob(recipe, task.Amount)) return CraftOrderStartResult.Fail("the Forge refused the job (slots, credits or inputs changed)");
                        var job = st.forge.jobs.LastOrDefault(j => j != null && j.recipe == recipe && !known.Contains(j.supplyKey));
                        if (job == null) return CraftOrderStartResult.Fail("the job started but could not be identified");
                        return new CraftOrderStartResult { Ok = true, Key = job.supplyKey, FeeCharged = Math.Max(0, before - gp.credits) };
                    }
                    case CraftOrderTaskKind.Refine:
                    {
                        var ore = Ore(task.ProducerId);
                        if (ore == null) return CraftOrderStartResult.Fail("ore not found");
                        var known = new HashSet<string>(st.refinery.jobs.Where(j => j != null).Select(j => j.supplyKey));
                        if (!st.refinery.TryStartJob(ore, task.Amount)) return CraftOrderStartResult.Fail("the Refinery refused the job (slots, storage, credits or ore changed)");
                        var job = st.refinery.jobs.LastOrDefault(j => j != null && j.ore == ore && !known.Contains(j.supplyKey));
                        if (job == null) return CraftOrderStartResult.Fail("the job started but could not be identified");
                        return new CraftOrderStartResult { Ok = true, Key = job.supplyKey, FeeCharged = Math.Max(0, before - gp.credits) };
                    }
                    default:
                        return StartShip(order, task, gp, st);
                }
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogError($"[CraftOrder] Starting '{task.Name}' failed: {ex}");
                return CraftOrderStartResult.Fail(ex.Message);
            }
        }

        private CraftOrderStartResult StartShip(CraftOrder order, CraftOrderTask task, GamePlayer gp, SpaceStation src)
        {
            var dst = Station(task.DestinationId);
            if (dst == null) return CraftOrderStartResult.Fail("destination not found");
            int jumps = Jumps(src, dst);
            if (jumps < 0) return CraftOrderStartResult.Fail("no jump route");
            float m3 = 0f;
            var rules = new List<CargoRouteRule>();
            foreach (var it in task.Items)
            {
                var type = InventoryItemType.Get(it.ItemId);
                if (type == null) return CraftOrderStartResult.Fail($"item '{it.ItemId}' not found");
                m3 += type.m3 * it.Count;
                rules.Add(new CargoRouteRule(CargoKind.Material, new List<string> { type.identifier }, RuleMode.FixedAmount, it.Count));
            }
            string name = order.RouteNameFor(task);
            // Same shape as a Global Depots one-off: fixed amounts, no repeat, removed once delivered.
            // The game charges the freight fee itself when the convoy dispatches.
            CargoRoute route = gp.routes.AddRoute(src, dst, jumps);
            route.rules.Clear();
            route.rules.AddRange(rules);
            route.isFastTransit = false;
            route.isRepeating = false;
            route.keepWhenDone = false;
            route.Rename(name);
            long estimate = (long)Math.Ceiling(route.PreviewTripFee(m3));
            return new CraftOrderStartResult { Ok = true, Key = name, FeeCharged = estimate };
        }

        // ------------------------------------------------------------------ helpers

        public SpaceStation Station(string guid)
        {
            if (string.IsNullOrEmpty(guid)) return null;
            if (_stations == null)
            {
                using var perf = CraftPerf.Measure("orders.stations");
                _stations = new Dictionary<string, SpaceStation>(StringComparer.OrdinalIgnoreCase);
                var gp = GamePlayer.current;
                var map = GalaxyMapData.current;
                if (gp != null && map != null)
                {
                    foreach (var s in CraftPlannerAdapter.CollectAllUsableStations(gp, map)) _stations[s.guid] = s;
                }
                foreach (var ps in PlayerStation.GetAllOwned()) if (ps != null && !string.IsNullOrEmpty(ps.guid)) _stations[ps.guid] = ps;
            }
            return _stations.TryGetValue(guid, out var st) ? st : null;
        }

        public static CargoRoute FindRoute(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            var routes = StationTrade.GetPlayerRoutes();
            return routes?.FirstOrDefault(r => r != null && string.Equals(r.customName, name, StringComparison.Ordinal));
        }

        private static int Jumps(SpaceStation a, SpaceStation b)
        {
            var map = GalaxyMapData.current;
            if (map == null || a?.system == null || b?.system == null) return -1;
            return map.GetJumpDistance(a.system, b.system, 200);
        }

        private static OreItemData Ore(string itemId)
        {
            var type = InventoryItemType.Get(itemId);
            return type != null ? type.GetComponent<OreItemData>() : null;
        }

        private static int CountForForge(SpaceStation st, string itemId)
        {
            var type = InventoryItemType.Get(itemId);
            if (type == null) return 0;
            int n = st.CountForgeItems(type);
            try
            {
                var depot = SupplyNetwork.GetDrawableDepot(st);
                if (depot?.materialStorage != null && !ReferenceEquals(depot, st)) n += depot.materialStorage.GetCount(type);
            }
            catch { }
            return n;
        }

        private static string MissingText(IEnumerable<PlanItemQty> needs, Func<string, int> have)
        {
            var parts = new List<string>();
            foreach (var n in needs)
            {
                int h = have(n.ItemId);
                if (h < n.Count) parts.Add($"{Name(InventoryItemType.Get(n.ItemId), n.ItemId)} {h:N0}/{n.Count:N0}");
            }
            return string.Join(", ", parts);
        }

        private static string Name(InventoryItemType t, string fallback = "")
            => t == null ? fallback : CraftPlannerAdapter.Tr(!string.IsNullOrEmpty(t.displayName) ? t.displayName : t.identifier, t.identifier);
    }
}

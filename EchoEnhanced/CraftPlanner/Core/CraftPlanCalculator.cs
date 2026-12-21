using System;
using System.Collections.Generic;
using System.Linq;

namespace EchoEnhanced.CraftPlanner
{
    /// <summary>
    /// Read-only backwards planner for one Forge order. It expands the chosen recipe into its ingredients, nets shared
    /// demand against stock once per physical inventory, rounds up craft cycles and refined canisters, carries surplus
    /// forward, quotes Global Depots pulls and reports shortages with their dependency path. It never touches the game.
    /// </summary>
    public static class CraftPlanCalculator
    {
        private const double Epsilon = 0.0001;

        /// <summary>Whole canisters a batch pays for a fractional amount (the game's RoundUpToCanisters).</summary>
        public static int RoundUpToCanisters(double amount) => Math.Max(0, (int)Math.Ceiling(amount - Epsilon));

        /// <summary>Whole canisters a refinery deposits from an accumulated amount (the game's CountWholeCanisters).</summary>
        public static int WholeCanisters(double amount) => Math.Max(0, (int)Math.Floor(amount + Epsilon));

        /// <summary>The game's per-unit job fee: cost times the site's fee share, rounded to the nearest credit.</summary>
        public static long FeePerUnit(long cost, double feeShare) => (long)Math.Round(cost * feeShare, MidpointRounding.AwayFromZero);

        public static CraftPlan Plan(CraftPlanInput input)
        {
            if (input == null) return CraftPlan.Failure("No planner input.");
            try
            {
                return WithSplitJobs(input, new Run(input, null).Execute());
            }
            catch (Exception ex)
            {
                return CraftPlan.Failure("The planner hit an unexpected error: " + ex.Message);
            }
        }

        /// <summary>
        /// Plans again with long craft steps split across the selected Forge's free slots (see <see cref="CraftJobSplitter"/>).
        /// The split plan is used only when it is still feasible, costs no more in fees or freight and finishes sooner.
        /// </summary>
        private static CraftPlan WithSplitJobs(CraftPlanInput input, CraftPlan plan)
        {
            double minJob = input.Limits?.SplitMinJobSeconds ?? 0;
            if (!plan.Ok || !plan.Feasible || minJob <= 0) return plan;
            var forge = input.Sites?.FirstOrDefault(s => s != null && s.Id == input.ForgeSiteId);
            var splits = CraftJobSplitter.Choose(plan, input.ForgeSiteId, forge?.FreeJobSlots ?? 0, minJob);
            if (splits.Count == 0) return plan;

            var split = new Run(input, splits).Execute();
            if (!split.Ok || !split.Feasible)
            {
                plan.Warnings.Add("Long steps were not split into parallel Forge jobs: each job rounds its canisters up on its own, and the extra canisters are not available.");
                return plan;
            }
            if (split.Totals.FreightFees > plan.Totals.FreightFees)
            {
                plan.Warnings.Add("Long steps were not split into parallel Forge jobs: the extra canisters each job rounds up to would need more Global Depots freight.");
                return plan;
            }
            if (split.Totals.TotalFees > plan.Totals.TotalFees)
            {
                plan.Warnings.Add($"Long steps were not split into parallel Forge jobs: making the extra canisters each job rounds up to would cost {split.Totals.TotalFees - plan.Totals.TotalFees:N0} cr more in fees.");
                return plan;
            }
            if (split.Totals.FinishSeconds >= plan.Totals.FinishSeconds - 1) return plan;
            split.Totals.UnsplitFinishSeconds = plan.Totals.FinishSeconds;
            return split;
        }

        // ------------------------------------------------------------------ internals

        private sealed class Producer
        {
            public string Kind = "recipe";
            public string Id = string.Empty;
            public string Name = string.Empty;
            public PlanRecipe Recipe;
            public PlanOre Ore;
            public bool Locked;
            public bool Custom;
            public bool Cyclic;
            public string Note = string.Empty;

            public IEnumerable<string> InputItemIds
            {
                get
                {
                    if (Recipe != null)
                    {
                        foreach (var i in Recipe.ItemInputs) if (i.Count > 0) yield return i.ItemId;
                        foreach (var m in Recipe.MaterialInputs) if (m.AmountPerUnit > 0) yield return m.CanisterItemId;
                    }
                    else if (Ore != null)
                    {
                        yield return Ore.ItemId;
                    }
                }
            }
        }

        private sealed class Node
        {
            public string ItemId = string.Empty;
            public string Name = string.Empty;
            public List<string> Path = new List<string>();
            public int Depth;
            public bool BoundHit;
            public string BoundReason = string.Empty;
            public List<Producer> Candidates = new List<Producer>();
            public Producer Producer;
            public readonly List<string> Children = new List<string>();
            /// <summary>Gross demand by destination site, in first-seen order.</summary>
            public readonly List<KeyValuePair<string, int>> Demand = new List<KeyValuePair<string, int>>();
            public PlanLine Line;
            public readonly HashSet<string> LegKeys = new HashSet<string>(StringComparer.Ordinal);
            public double DepotReady;
            public readonly HashSet<StepState> SourceSteps = new HashSet<StepState>();
        }

        private sealed class LotState
        {
            public PlanStockLot Lot;
            public int Remaining;
        }

        private sealed class LegState
        {
            public PlanPullLeg Leg;
            public readonly Dictionary<string, PlanPullItem> Items = new Dictionary<string, PlanPullItem>(StringComparer.Ordinal);
        }

        private sealed class StepState
        {
            public PlanStep Step;
            public Producer Producer;
            public PlanSite Site;
            public int Units;
            /// <summary>"craft:&lt;recipe&gt;" or "refine:&lt;ore&gt;"; matches <see cref="CraftJobSplitter.Key"/> for craft steps.</summary>
            public string Key = string.Empty;
            public readonly List<string> InputItems = new List<string>();
            public bool FinishComputed;
        }

        private sealed class Run
        {
            private readonly CraftPlanInput _in;
            private readonly PlanLimits _limits;
            private readonly CraftPlan _plan = new CraftPlan();
            private readonly Dictionary<string, PlanRecipe> _recipes = new Dictionary<string, PlanRecipe>(StringComparer.Ordinal);
            private readonly Dictionary<string, List<PlanRecipe>> _recipesByOutput = new Dictionary<string, List<PlanRecipe>>(StringComparer.Ordinal);
            private readonly Dictionary<string, List<PlanOre>> _oresByProduct = new Dictionary<string, List<PlanOre>>(StringComparer.Ordinal);
            private readonly Dictionary<string, PlanSite> _sites = new Dictionary<string, PlanSite>(StringComparer.Ordinal);
            private readonly List<LotState> _lots = new List<LotState>();
            private readonly Dictionary<string, Node> _nodes = new Dictionary<string, Node>(StringComparer.Ordinal);
            private readonly Dictionary<string, int> _color = new Dictionary<string, int>(StringComparer.Ordinal); // 1 = on stack, 2 = done
            private readonly List<string> _rootInputs = new List<string>();
            private readonly Dictionary<string, int> _surplus = new Dictionary<string, int>(StringComparer.Ordinal);
            private readonly Dictionary<string, StepState> _surplusSource = new Dictionary<string, StepState>(StringComparer.Ordinal);
            private readonly Dictionary<string, LegState> _legs = new Dictionary<string, LegState>(StringComparer.Ordinal);
            private readonly Dictionary<string, StepState> _steps = new Dictionary<string, StepState>(StringComparer.Ordinal);
            private readonly List<StepState> _stepOrder = new List<StepState>();
            private readonly Dictionary<string, int> _splits;
            private PlanSite _forge;
            private PlanRecipe _target;
            private long _freightFees;
            private int _nodeCount;

            public Run(CraftPlanInput input, Dictionary<string, int> splits)
            {
                _in = input;
                _limits = input.Limits ?? new PlanLimits();
                _splits = splits;
            }

            /// <summary>Jobs a craft step runs as in this run (1 = not split). Never more jobs than crafts.</summary>
            private int Parts(string key, int units)
                => _splits != null && _splits.TryGetValue(key, out int parts) ? Math.Max(1, Math.Min(parts, Math.Max(1, units))) : 1;

            private int StepCanisters(string key, double amountPerUnit, int units)
                => CraftJobSplitter.Canisters(amountPerUnit, units, Parts(key, units));

            public CraftPlan Execute()
            {
                string failure = Index();
                if (failure != null) return CraftPlan.Failure(failure);

                int qty = _in.Quantity;
                _plan.Ok = true;
                _plan.Target = new PlanTarget
                {
                    RecipeId = _target.Id,
                    Name = _target.Name,
                    ResultName = string.IsNullOrEmpty(_target.ResultName) ? _target.Name : _target.ResultName,
                    Rarity = _target.Rarity,
                    Level = _target.Level,
                    Category = _target.Category,
                    Quantity = qty,
                    Unlocked = _target.Unlocked,
                    Custom = _target.Custom,
                    ForgeSiteId = _forge.Id,
                    ForgeName = _forge.Name,
                    ForgeSystem = _forge.SystemName
                };

                if (!_target.Unlocked)
                {
                    _plan.Shortages.Add(new PlanShortage
                    {
                        ItemId = _target.Id,
                        Name = DisplayTarget(),
                        Missing = qty,
                        Reason = ShortageReason.LockedRecipe,
                        Path = new List<string> { DisplayTarget() },
                        Detail = "This recipe variant is locked (no blueprint at this rarity). The planner does not buy blueprints or substitute another rarity."
                    });
                }
                if (_target.Custom)
                {
                    _plan.Warnings.Add($"'{_target.Name}' comes from another mod (e.g. CustomEquipment). Custom recipes are listed but not yet validated by the planner.");
                }
                if (!_forge.Operational)
                {
                    _plan.Warnings.Add($"{_forge.Name} is not operational right now ({Fallback(_forge.NotOperationalReason, "unavailable")}). Jobs there would not progress.");
                }

                BuildGraph();
                var order = TopologicalOrder();
                SeedFinalDemand(qty);
                foreach (var id in order) Net(_nodes[id]);
                ComputeTiming(order);
                Finish(order, qty);
                return _plan;
            }

            // -------------------------------------------------------------- indexing

            private string Index()
            {
                if (string.IsNullOrWhiteSpace(_in.ForgeSiteId)) return "Pick a Forge to plan at.";
                foreach (var s in _in.Sites ?? new List<PlanSite>())
                {
                    if (s != null && !string.IsNullOrEmpty(s.Id) && !_sites.ContainsKey(s.Id)) _sites[s.Id] = s;
                }
                if (!_sites.TryGetValue(_in.ForgeSiteId, out _forge)) return $"Forge '{_in.ForgeSiteId}' is not one of your outposts.";
                if (!_forge.HasForge) return $"{_forge.Name} has no Forge.";

                foreach (var r in _in.Recipes ?? new List<PlanRecipe>())
                {
                    if (r == null || string.IsNullOrEmpty(r.Id) || _recipes.ContainsKey(r.Id)) continue;
                    _recipes[r.Id] = r;
                    foreach (var o in r.Outputs)
                    {
                        if (o == null || o.Count <= 0 || string.IsNullOrEmpty(o.ItemId)) continue;
                        if (!_recipesByOutput.TryGetValue(o.ItemId, out var list)) _recipesByOutput[o.ItemId] = list = new List<PlanRecipe>();
                        list.Add(r);
                    }
                }
                foreach (var ore in _in.Ores ?? new List<PlanOre>())
                {
                    if (ore == null || string.IsNullOrEmpty(ore.ItemId)) continue;
                    foreach (var p in ore.Products)
                    {
                        if (p == null || p.YieldPerUnit <= 0 || string.IsNullOrEmpty(p.ItemId)) continue;
                        AddOreProducer(p.ItemId, ore);
                    }
                    if (!string.IsNullOrEmpty(ore.RefinesIntoItemId)) AddOreProducer(ore.RefinesIntoItemId, ore);
                }
                foreach (var lot in _in.Stock ?? new List<PlanStockLot>())
                {
                    if (lot == null || lot.Count <= 0 || string.IsNullOrEmpty(lot.ItemId)) continue;
                    _lots.Add(new LotState { Lot = lot, Remaining = lot.Count });
                }

                if (string.IsNullOrWhiteSpace(_in.TargetRecipeId)) return "Pick a recipe to plan.";
                if (!_recipes.TryGetValue(_in.TargetRecipeId, out _target))
                    return $"Recipe '{_in.TargetRecipeId}' was not found in the game's recipe lists.";
                if (_in.Quantity < 1) return "Quantity must be at least 1.";
                int maxQty = Math.Max(1, _limits.MaxQuantity);
                if (_in.Quantity > maxQty) return $"Quantity {_in.Quantity} is above the planner's limit of {maxQty}.";
                return null;
            }

            private void AddOreProducer(string itemId, PlanOre ore)
            {
                if (!_oresByProduct.TryGetValue(itemId, out var list)) _oresByProduct[itemId] = list = new List<PlanOre>();
                if (!list.Contains(ore)) list.Add(ore);
            }

            // -------------------------------------------------------------- graph

            private void BuildGraph()
            {
                var rootPath = new List<string> { DisplayTarget() };
                foreach (var id in TargetInputs())
                {
                    if (!_rootInputs.Contains(id)) _rootInputs.Add(id);
                }
                foreach (var id in _rootInputs) Visit(id, rootPath, 1);
            }

            private IEnumerable<string> TargetInputs()
            {
                foreach (var i in _target.ItemInputs) if (i != null && i.Count > 0) yield return i.ItemId;
                foreach (var m in _target.MaterialInputs) if (m != null && m.AmountPerUnit > 0) yield return m.CanisterItemId;
            }

            private void Visit(string itemId, List<string> parentPath, int depth)
            {
                if (_color.ContainsKey(itemId)) return;
                var node = new Node { ItemId = itemId, Name = ItemName(itemId), Depth = depth };
                node.Path = new List<string>(parentPath) { node.Name };
                _nodes[itemId] = node;
                _color[itemId] = 1;
                _nodeCount++;

                node.Candidates = ProducersFor(itemId);
                if (node.Candidates.Count > 0)
                {
                    if (_nodeCount > Math.Max(1, _limits.MaxNodes))
                    {
                        node.BoundHit = true;
                        node.BoundReason = $"more than {_limits.MaxNodes} distinct items in the chain";
                    }
                    else if (depth > Math.Max(1, _limits.MaxDepth))
                    {
                        node.BoundHit = true;
                        node.BoundReason = $"deeper than {_limits.MaxDepth} levels";
                    }
                }

                if (!node.BoundHit)
                {
                    foreach (var c in node.Candidates)
                    {
                        foreach (var inp in c.InputItemIds)
                        {
                            if (inp == itemId || (_color.TryGetValue(inp, out int col) && col == 1))
                            {
                                c.Cyclic = true;
                                c.Note = $"needs {ItemName(inp)}, which is already on this path";
                                break;
                            }
                        }
                    }
                    node.Producer = node.Candidates.FirstOrDefault(c => !c.Locked && !c.Cyclic);
                    if (node.Producer != null)
                    {
                        foreach (var inp in node.Producer.InputItemIds)
                        {
                            if (!node.Children.Contains(inp)) node.Children.Add(inp);
                            Visit(inp, node.Path, depth + 1);
                        }
                    }
                }
                _color[itemId] = 2;
            }

            private List<Producer> ProducersFor(string itemId)
            {
                var result = new List<Producer>();
                if (_recipesByOutput.TryGetValue(itemId, out var recipes))
                {
                    foreach (var r in recipes
                        .OrderBy(r => r.Unlocked ? 0 : 1)
                        .ThenBy(r => r.Custom ? 1 : 0)
                        .ThenByDescending(r => OutputCount(r, itemId))
                        .ThenBy(r => r.Id, StringComparer.Ordinal))
                    {
                        result.Add(new Producer
                        {
                            Kind = "recipe",
                            Id = r.Id,
                            Name = Fallback(r.Name, r.Id) + (string.IsNullOrEmpty(r.Rarity) ? string.Empty : $" ({r.Rarity})"),
                            Recipe = r,
                            Locked = !r.Unlocked,
                            Custom = r.Custom,
                            Note = r.Unlocked ? string.Empty : "locked (no blueprint)"
                        });
                    }
                }
                if (_oresByProduct.TryGetValue(itemId, out var ores))
                {
                    foreach (var o in ores
                        .OrderByDescending(o => UsableStock(o.ItemId))
                        .ThenByDescending(o => OreYield(o, itemId))
                        .ThenBy(o => o.ItemId, StringComparer.Ordinal))
                    {
                        result.Add(new Producer
                        {
                            Kind = "ore",
                            Id = o.ItemId,
                            Name = "Refine " + Fallback(o.Name, ItemName(o.ItemId)),
                            Ore = o
                        });
                    }
                }
                return result;
            }

            private List<string> TopologicalOrder()
            {
                var indegree = new Dictionary<string, int>(StringComparer.Ordinal);
                foreach (var n in _nodes.Values) indegree[n.ItemId] = 0;
                foreach (var n in _nodes.Values)
                {
                    foreach (var c in n.Children) if (indegree.ContainsKey(c)) indegree[c]++;
                }
                var queue = new List<string>();
                foreach (var id in _rootInputs) if (indegree.TryGetValue(id, out int d) && d == 0) queue.Add(id);
                var order = new List<string>();
                var seen = new HashSet<string>(StringComparer.Ordinal);
                int head = 0;
                while (head < queue.Count)
                {
                    string id = queue[head++];
                    if (!seen.Add(id)) continue;
                    order.Add(id);
                    foreach (var c in _nodes[id].Children)
                    {
                        if (!indegree.ContainsKey(c)) continue;
                        indegree[c]--;
                        if (indegree[c] == 0) queue.Add(c);
                    }
                }
                // Defensive: anything left (should not happen, the graph is acyclic by construction).
                foreach (var id in _nodes.Keys) if (!seen.Contains(id)) order.Add(id);
                return order;
            }

            // -------------------------------------------------------------- demand

            private void SeedFinalDemand(int qty)
            {
                foreach (var i in _target.ItemInputs)
                {
                    if (i != null && i.Count > 0) AddDemand(i.ItemId, _forge.Id, i.Count * qty);
                }
                foreach (var m in _target.MaterialInputs)
                {
                    if (m != null && m.AmountPerUnit > 0) AddDemand(m.CanisterItemId, _forge.Id, StepCanisters(CraftJobSplitter.FinalKey, m.AmountPerUnit, qty));
                }
            }

            private void AddDemand(string itemId, string siteId, int count)
            {
                if (count <= 0 || !_nodes.TryGetValue(itemId, out var node)) return;
                for (int i = 0; i < node.Demand.Count; i++)
                {
                    if (node.Demand[i].Key == siteId)
                    {
                        node.Demand[i] = new KeyValuePair<string, int>(siteId, node.Demand[i].Value + count);
                        return;
                    }
                }
                node.Demand.Add(new KeyValuePair<string, int>(siteId, count));
            }

            private void Net(Node node)
            {
                var line = new PlanLine
                {
                    ItemId = node.ItemId,
                    Name = node.Name,
                    Path = node.Path,
                    Depth = node.Depth,
                    ProducerId = node.Producer?.Id ?? string.Empty,
                    ProducerName = node.Producer?.Name ?? string.Empty
                };
                node.Line = line;

                foreach (var lot in _lots)
                {
                    if (lot.Lot.ItemId == node.ItemId && lot.Lot.Kind == PlanStockKind.NotShippable && lot.Lot.SiteId != _forge.Id)
                    {
                        line.NotShippableElsewhere += lot.Lot.Count;
                    }
                }

                var rejected = new List<PlanRejectedSource>();
                foreach (var demand in node.Demand)
                {
                    string dest = demand.Key;
                    int need = demand.Value;
                    line.Required += need;

                    int got = TakeSurplus(node, need);
                    line.FromSurplus += got;
                    need -= got;

                    if (need > 0 && dest == _forge.Id)
                    {
                        got = TakeLots(node, need, l => l.Kind == PlanStockKind.AtForge);
                        line.FromForgeStock += got;
                        need -= got;
                        if (need > 0)
                        {
                            got = TakeLots(node, need, l => l.Kind == PlanStockKind.SupplyDepot);
                            line.FromSupplyDepot += got;
                            need -= got;
                        }
                    }
                    else if (need > 0)
                    {
                        got = TakeLots(node, need, l => l.Kind == PlanStockKind.Remote && l.SiteId == dest);
                        line.FromSiteStock += got;
                        need -= got;
                    }

                    if (need > 0)
                    {
                        got = PullViaGlobalDepots(node, need, dest, rejected);
                        line.FromGlobalDepots += got;
                        need -= got;
                    }

                    if (need > 0) need -= Produce(node, need, dest);

                    if (need > 0)
                    {
                        line.Missing += need;
                        AddShortage(node, need, rejected);
                    }
                }
                _plan.RejectedSources.AddRange(rejected);
                _plan.Lines.Add(line);
            }

            private int TakeSurplus(Node node, int need)
            {
                if (!_surplus.TryGetValue(node.ItemId, out int have) || have <= 0) return 0;
                int take = Math.Min(have, need);
                _surplus[node.ItemId] = have - take;
                if (take > 0 && _surplusSource.TryGetValue(node.ItemId, out var src)) node.SourceSteps.Add(src);
                return take;
            }

            private int TakeLots(Node node, int need, Func<PlanStockLot, bool> filter)
            {
                int taken = 0;
                foreach (var lot in _lots)
                {
                    if (taken >= need) break;
                    if (lot.Remaining <= 0 || lot.Lot.ItemId != node.ItemId || !filter(lot.Lot)) continue;
                    int take = Math.Min(lot.Remaining, need - taken);
                    lot.Remaining -= take;
                    taken += take;
                    if (lot.Lot.Kind == PlanStockKind.SupplyDepot) node.DepotReady = Math.Max(node.DepotReady, lot.Lot.ReadySeconds);
                }
                return taken;
            }

            // -------------------------------------------------------------- Global Depots (quote only)

            private int PullViaGlobalDepots(Node node, int need, string dest, List<PlanRejectedSource> rejected)
            {
                var item = Item(node.ItemId);
                if (!item.Shippable) return 0;

                var candidates = new List<(LotState Lot, PlanTransportQuote Probe)>();
                foreach (var lot in _lots)
                {
                    if (lot.Remaining <= 0 || lot.Lot.ItemId != node.ItemId || lot.Lot.Kind != PlanStockKind.Remote) continue;
                    if (lot.Lot.SiteId == dest) continue;
                    candidates.Add((lot, Quote(lot.Lot.SiteId, dest, LegM3(lot.Lot.SiteId, dest) + UnitM3(item))));
                }
                candidates.Sort((a, b) =>
                {
                    int okA = a.Probe.Ok ? 0 : 1, okB = b.Probe.Ok ? 0 : 1;
                    if (okA != okB) return okA.CompareTo(okB);
                    int c = a.Probe.Jumps.CompareTo(b.Probe.Jumps);
                    if (c != 0) return c;
                    c = a.Probe.Fee.CompareTo(b.Probe.Fee);
                    return c != 0 ? c : string.CompareOrdinal(a.Lot.Lot.SiteId, b.Lot.Lot.SiteId);
                });

                int pulled = 0;
                foreach (var (lot, _) in candidates)
                {
                    if (pulled >= need) break;
                    int want = Math.Min(lot.Remaining, need - pulled);
                    int accepted = TryAddToLeg(lot.Lot.SiteId, dest, item, want, out string reason);
                    if (accepted > 0)
                    {
                        lot.Remaining -= accepted;
                        pulled += accepted;
                        node.LegKeys.Add(LegKey(lot.Lot.SiteId, dest));
                    }
                    if (accepted < want)
                    {
                        rejected.Add(new PlanRejectedSource
                        {
                            ItemId = item.Id,
                            Name = item.Name,
                            SourceSiteId = lot.Lot.SiteId,
                            SourceName = SiteName(lot.Lot.SiteId),
                            Count = want - accepted,
                            Reason = reason
                        });
                    }
                }
                return pulled;
            }

            /// <summary>Adds up to <paramref name="want"/> units to the source-to-destination leg within the limits.</summary>
            private int TryAddToLeg(string src, string dest, PlanItem item, int want, out string reason)
            {
                reason = string.Empty;
                if (want <= 0) return 0;
                double baseM3 = LegM3(src, dest);
                long oldFee = _legs.TryGetValue(LegKey(src, dest), out var existing) ? existing.Leg.Fee : 0L;

                PlanTransportQuote Check(int count, out string why)
                {
                    var q = Quote(src, dest, baseM3 + count * UnitM3(item));
                    why = LimitViolation(q, q.Fee - oldFee);
                    return q;
                }

                var full = Check(want, out reason);
                int accepted = 0;
                PlanTransportQuote best = null;
                if (string.IsNullOrEmpty(reason))
                {
                    accepted = want;
                    best = full;
                }
                else if (full.Ok && (_limits.MaxJumps <= 0 || full.Jumps <= _limits.MaxJumps))
                {
                    // Fee or budget limit: find the largest part that still fits.
                    int lo = 0, hi = want - 1;
                    while (lo < hi)
                    {
                        int mid = (lo + hi + 1) / 2;
                        Check(mid, out string w);
                        if (string.IsNullOrEmpty(w)) lo = mid; else hi = mid - 1;
                    }
                    if (lo > 0)
                    {
                        accepted = lo;
                        best = Check(lo, out _);
                    }
                }

                if (accepted <= 0 || best == null) return 0;

                if (existing == null)
                {
                    var srcSite = Site(src);
                    var dstSite = Site(dest);
                    existing = new LegState
                    {
                        Leg = new PlanPullLeg
                        {
                            SourceSiteId = src,
                            SourceName = srcSite?.Name ?? src,
                            SourceSystem = srcSite?.SystemName ?? string.Empty,
                            SourceKind = srcSite != null ? KindLabel(srcSite.Kind) : string.Empty,
                            DestinationSiteId = dest,
                            DestinationName = dstSite?.Name ?? dest
                        }
                    };
                    _legs[LegKey(src, dest)] = existing;
                    _plan.Pulls.Add(existing.Leg);
                }
                if (!existing.Items.TryGetValue(item.Id, out var pi))
                {
                    pi = new PlanPullItem { ItemId = item.Id, Name = item.Name };
                    existing.Items[item.Id] = pi;
                    existing.Leg.Items.Add(pi);
                }
                pi.Count += accepted;
                pi.M3 = pi.Count * UnitM3(item);
                existing.Leg.M3 = baseM3 + accepted * UnitM3(item);
                _freightFees += best.Fee - existing.Leg.Fee;
                existing.Leg.Fee = best.Fee;
                existing.Leg.Jumps = best.Jumps;
                existing.Leg.TransitSeconds = best.Seconds;
                return accepted;
            }

            /// <summary>Why a quote breaks the limits, or empty when it fits. <paramref name="addedFee"/> is the fee increase.</summary>
            private string LimitViolation(PlanTransportQuote q, long addedFee)
            {
                if (q == null || !q.Ok) return Fallback(q?.Reason, "No Global Depots route");
                if (_limits.MaxJumps > 0 && q.Jumps > _limits.MaxJumps) return $"{q.Jumps} jumps is over the {_limits.MaxJumps}-jump limit";
                if (_limits.MaxFeePerLeg > 0 && q.Fee > _limits.MaxFeePerLeg) return $"fee {q.Fee:N0} cr is over the {_limits.MaxFeePerLeg:N0} cr per-leg cap";
                long budget = _limits.Credits - _limits.CreditReserve - _freightFees;
                if (addedFee > budget) return $"would take credits below the {_limits.CreditReserve:N0} cr reserve";
                return string.Empty;
            }

            private double LegM3(string src, string dest) => _legs.TryGetValue(LegKey(src, dest), out var l) ? l.Leg.M3 : 0.0;

            private static string LegKey(string src, string dest) => src + "\u2192" + dest;

            // -------------------------------------------------------------- production

            private int Produce(Node node, int need, string dest)
            {
                var p = node.Producer;
                if (p == null || node.BoundHit) return 0;
                if (p.Recipe != null) return ProduceByRecipe(node, need, p);
                if (p.Ore != null) return ProduceByOre(node, need, p);
                return 0;
            }

            private int ProduceByRecipe(Node node, int need, Producer p)
            {
                var r = p.Recipe;
                int perCycle = OutputCount(r, node.ItemId);
                if (perCycle <= 0) return 0;

                var step = GetCraftStep(p);
                int delta = (need + perCycle - 1) / perCycle;
                int oldCycles = step.Units;
                step.Units += delta;

                foreach (var o in r.Outputs)
                {
                    if (o.Count > 0) AddSurplus(o.ItemId, delta * o.Count, step);
                }
                int got = TakeSurplus(node, need);
                node.SourceSteps.Add(step);
                node.Line.Produced += got;

                foreach (var i in r.ItemInputs)
                {
                    if (i.Count > 0) AddDemand(i.ItemId, step.Site.Id, delta * i.Count);
                }
                foreach (var m in r.MaterialInputs)
                {
                    if (m.AmountPerUnit <= 0) continue;
                    int extra = StepCanisters(step.Key, m.AmountPerUnit, step.Units) - StepCanisters(step.Key, m.AmountPerUnit, oldCycles);
                    AddDemand(m.CanisterItemId, step.Site.Id, Math.Max(0, extra));
                }
                return got;
            }

            private int ProduceByOre(Node node, int need, Producer p)
            {
                var ore = p.Ore;
                var step = GetRefineStep(p, node, need);
                if (step == null) return 0;

                double mult = Math.Max(0.0001, step.Site.RefineYield);
                int oldUnits = step.Units;
                int before = ProducedUnits(ore, node.ItemId, step.Site, oldUnits, mult);
                int targetTotal = before + need;
                double rate = ProductRate(ore, node.ItemId) * mult;
                int units;
                if (ore.RefinesIntoItemId == node.ItemId && rate <= 0)
                {
                    units = oldUnits + need;
                }
                else
                {
                    if (rate <= 0 && ore.RefinesIntoItemId != node.ItemId) return 0;
                    double pending = Pending(step.Site, node.ItemId);
                    units = Math.Max(oldUnits + 1, (int)Math.Ceiling((targetTotal - pending - Epsilon) / rate));
                    int guard = 0;
                    while (ProducedUnits(ore, node.ItemId, step.Site, units, mult) < targetTotal && guard++ < 1000) units++;
                }
                int delta = units - oldUnits;
                step.Units = units;

                if (!string.IsNullOrEmpty(ore.RefinesIntoItemId)) AddSurplus(ore.RefinesIntoItemId, delta, step);
                foreach (var prod in ore.Products)
                {
                    if (prod.YieldPerUnit <= 0) continue;
                    int extra = ProducedUnits(ore, prod.ItemId, step.Site, units, mult) - ProducedUnits(ore, prod.ItemId, step.Site, oldUnits, mult);
                    AddSurplus(prod.ItemId, extra, step);
                }
                int got = TakeSurplus(node, need);
                node.SourceSteps.Add(step);
                node.Line.Produced += got;
                AddDemand(ore.ItemId, step.Site.Id, delta);
                return got;
            }

            /// <summary>Whole units of <paramref name="itemId"/> a refinery deposits from <paramref name="units"/> ore, including pending fractions.</summary>
            private int ProducedUnits(PlanOre ore, string itemId, PlanSite site, int units, double mult)
            {
                if (units <= 0) return 0;
                int total = 0;
                if (ore.RefinesIntoItemId == itemId) total += units;
                double rate = ProductRate(ore, itemId);
                if (rate > 0) total += WholeCanisters(Pending(site, itemId) + units * rate * mult);
                return total;
            }

            private static double ProductRate(PlanOre ore, string itemId)
            {
                double rate = 0;
                foreach (var p in ore.Products) if (p.ItemId == itemId && p.YieldPerUnit > 0) rate += p.YieldPerUnit;
                return rate;
            }

            private static double OreYield(PlanOre ore, string itemId) => ore.RefinesIntoItemId == itemId ? 1.0 : ProductRate(ore, itemId);

            private static double Pending(PlanSite site, string itemId)
                => site?.PendingYield != null && site.PendingYield.TryGetValue(itemId, out double v) ? Math.Max(0, v) : 0.0;

            private void AddSurplus(string itemId, int count, StepState source)
            {
                if (count <= 0) return;
                _surplus.TryGetValue(itemId, out int have);
                _surplus[itemId] = have + count;
                _surplusSource[itemId] = source;
                if (!source.Step.Outputs.Any(o => o.ItemId == itemId)) source.Step.Outputs.Add(new PlanItemQty(itemId, 0));
                source.Step.Outputs.First(o => o.ItemId == itemId).Count += count;
            }

            private StepState GetCraftStep(Producer p)
            {
                if (_steps.TryGetValue("craft:" + p.Id, out var existing)) return existing;
                var step = NewStep(PlanStepKind.Craft, p, _forge, "craft:" + p.Id);
                step.Step.Local = true;
                foreach (var id in p.InputItemIds) if (!step.InputItems.Contains(id)) step.InputItems.Add(id);
                if (p.Custom) _plan.Warnings.Add($"'{p.Name}' comes from another mod. Custom recipes are listed but not yet validated by the planner.");
                return step;
            }

            private StepState GetRefineStep(Producer p, Node node, int need)
            {
                string key = "refine:" + p.Id;
                if (_steps.TryGetValue(key, out var existing)) return existing;

                var ore = p.Ore;
                double rate = OreYield(ore, node.ItemId);
                var options = new List<(PlanSite Site, PlanSiteOption Option, bool Eligible)>();
                foreach (var site in _sites.Values)
                {
                    if (!site.HasRefinery) continue;
                    var opt = new PlanSiteOption { SiteId = site.Id, SiteName = site.Name, SystemName = site.SystemName };
                    if (!site.Operational)
                    {
                        opt.Note = "not operational: " + Fallback(site.NotOperationalReason, "unavailable");
                        options.Add((site, opt, false));
                        continue;
                    }
                    double mult = Math.Max(0.0001, site.RefineYield);
                    int estUnits = ore.RefinesIntoItemId == node.ItemId ? need : (int)Math.Ceiling(need / Math.Max(Epsilon, rate * mult));
                    int inPlace = _lots.Where(l => l.Remaining > 0 && l.Lot.ItemId == ore.ItemId && l.Lot.Kind == PlanStockKind.Remote && l.Lot.SiteId == site.Id).Sum(l => l.Remaining);
                    opt.Local = inPlace >= estUnits && estUnits > 0;
                    double inputWait = 0;
                    if (!opt.Local)
                    {
                        foreach (var l in _lots)
                        {
                            if (l.Remaining <= 0 || l.Lot.ItemId != ore.ItemId || l.Lot.Kind != PlanStockKind.Remote || l.Lot.SiteId == site.Id) continue;
                            var q = Quote(l.Lot.SiteId, site.Id, UnitM3(Item(ore.ItemId)) * Math.Min(l.Remaining, estUnits));
                            if (q.Ok) inputWait = inputWait <= 0 ? q.Seconds : Math.Min(inputWait, q.Seconds);
                        }
                    }
                    double duration = estUnits * ore.RefineSeconds / site.RefineSpeed;
                    double wait = site.FreeJobSlots > 0 ? 0 : Math.Max(0, site.SlotWaitSeconds);
                    var back = Quote(site.Id, _forge.Id, need * UnitM3(Item(node.ItemId)));
                    string violation = LimitViolation(back, back.Ok ? back.Fee : 0);
                    opt.Fee = FeePerUnit(ore.RefineCost, site.FeeShare) * estUnits + (back.Ok ? back.Fee : 0);
                    opt.FinishSeconds = inputWait + wait + duration + (back.Ok ? back.Seconds : 0);
                    if (!string.IsNullOrEmpty(violation))
                    {
                        opt.Note = "output can't reach the Forge: " + violation;
                        options.Add((site, opt, false));
                        continue;
                    }
                    opt.Note = opt.Local ? "holds the ore" : (inPlace > 0 ? $"holds {inPlace:N0} of {estUnits:N0} ore" : "ore must be shipped in");
                    options.Add((site, opt, true));
                }

                var eligible = options.Where(o => o.Eligible)
                    .OrderBy(o => o.Option.Local ? 0 : 1)
                    .ThenBy(o => o.Option.FinishSeconds)
                    .ThenBy(o => o.Site.Id, StringComparer.Ordinal)
                    .ToList();
                if (eligible.Count == 0)
                {
                    _pendingNoSite[node.ItemId] = options.Count == 0
                        ? "no owned Refinery outpost to refine " + Fallback(ore.Name, ore.ItemId)
                        : "no owned Refinery can take it: " + string.Join("; ", options.Select(o => $"{o.Site.Name} ({o.Option.Note})"));
                    return null;
                }

                var chosen = eligible[0];
                chosen.Option.Default = true;
                var state = NewStep(PlanStepKind.Refine, p, chosen.Site, key);
                state.Step.Local = false;
                state.InputItems.Add(ore.ItemId);
                foreach (var o in options.OrderBy(o => o.Option.Default ? 0 : 1).ThenBy(o => o.Option.FinishSeconds)) state.Step.SiteOptions.Add(o.Option);
                return state;
            }

            private readonly Dictionary<string, string> _pendingNoSite = new Dictionary<string, string>(StringComparer.Ordinal);

            private StepState NewStep(PlanStepKind kind, Producer p, PlanSite site, string key)
            {
                var step = new StepState
                {
                    Producer = p,
                    Site = site,
                    Key = key,
                    Step = new PlanStep
                    {
                        Kind = kind,
                        ProducerId = p.Id,
                        Name = p.Name,
                        SiteId = site.Id,
                        SiteName = site.Name,
                        SystemName = site.SystemName
                    }
                };
                _steps[key] = step;
                _stepOrder.Add(step);
                return step;
            }

            private void AddShortage(Node node, int missing, List<PlanRejectedSource> rejected)
            {
                var s = new PlanShortage { ItemId = node.ItemId, Name = node.Name, Missing = missing, Path = node.Path };
                var unlockedProducers = node.Candidates.Where(c => !c.Locked).ToList();
                if (node.BoundHit)
                {
                    s.Reason = ShortageReason.ExpansionBound;
                    s.Detail = $"Not expanded: the chain is {node.BoundReason}. Raise CraftPlanner MaxExpansionDepth to look further.";
                }
                else if (_pendingNoSite.TryGetValue(node.ItemId, out string noSite))
                {
                    s.Reason = ShortageReason.NoSite;
                    s.Detail = "Needs refining, but " + noSite + ".";
                }
                else if (node.Candidates.Count > 0 && unlockedProducers.Count == 0)
                {
                    s.Reason = ShortageReason.LockedRecipe;
                    s.Detail = "Only locked recipes make it: " + string.Join(", ", node.Candidates.Select(c => c.Name)) + ". Blueprints are not bought.";
                }
                else if (node.Candidates.Count > 0 && unlockedProducers.All(c => c.Cyclic))
                {
                    s.Reason = ShortageReason.Cycle;
                    s.Detail = "Every recipe for it is circular: " + string.Join("; ", unlockedProducers.Select(c => $"{c.Name} {c.Note}")) + ".";
                }
                else if (rejected.Any(r => r.ItemId == node.ItemId))
                {
                    s.Reason = ShortageReason.Unreachable;
                    s.Detail = "Stock exists but is outside the Global Depots limits: "
                        + string.Join("; ", rejected.Where(r => r.ItemId == node.ItemId).Select(r => $"{r.Count:N0} at {r.SourceName} ({r.Reason})")) + ".";
                }
                else if (node.Producer != null)
                {
                    s.Reason = ShortageReason.RawInputUnavailable;
                    s.Detail = $"{node.Producer.Name} could not cover it.";
                }
                else
                {
                    s.Reason = ShortageReason.RawInputUnavailable;
                    s.Detail = "No recipe or refinery makes it and no reachable stock covers it. Mining, buying and recycling are out of scope.";
                }
                if (node.Line.NotShippableElsewhere > 0)
                {
                    s.Detail += $" {node.Line.NotShippableElsewhere:N0} more are present but not shippable (move manually).";
                }
                _plan.Shortages.Add(s);
            }

            // -------------------------------------------------------------- timing

            private void ComputeTiming(List<string> order)
            {
                for (int i = order.Count - 1; i >= 0; i--) NodeReady(_nodes[order[i]]);
            }

            private readonly HashSet<string> _readyDone = new HashSet<string>(StringComparer.Ordinal);
            private readonly HashSet<string> _readyBusy = new HashSet<string>(StringComparer.Ordinal);

            /// <summary>Seconds until all planned supply for the item is at its destination (memoised, cycle-safe).</summary>
            private double NodeReady(Node node)
            {
                if (node.Line == null) return 0;
                if (_readyDone.Contains(node.ItemId) || !_readyBusy.Add(node.ItemId)) return node.Line.ReadySeconds;
                double ready = node.DepotReady;
                foreach (var key in node.LegKeys)
                {
                    if (_legs.TryGetValue(key, out var leg)) ready = Math.Max(ready, leg.Leg.TransitSeconds);
                }
                foreach (var step in node.SourceSteps) ready = Math.Max(ready, StepFinish(step));
                node.Line.ReadySeconds = ready;
                _readyBusy.Remove(node.ItemId);
                _readyDone.Add(node.ItemId);
                return ready;
            }

            private double StepFinish(StepState s)
            {
                if (s.FinishComputed) return s.Step.FinishSeconds;
                s.FinishComputed = true;
                double start = 0;
                foreach (var id in s.InputItems)
                {
                    if (_nodes.TryGetValue(id, out var n)) start = Math.Max(start, NodeReady(n));
                }
                var st = s.Step;
                st.Cycles = s.Units;
                st.StartSeconds = start;
                st.WaitSeconds = s.Site.FreeJobSlots > 0 ? 0 : Math.Max(0, s.Site.SlotWaitSeconds);
                if (s.Producer.Recipe != null)
                {
                    int parts = Parts(s.Key, s.Units);
                    double perUnit = s.Producer.Recipe.CraftSeconds / Math.Max(0.0001, s.Site.CraftSpeed);
                    st.DurationSeconds = CraftJobSplitter.LargestJob(s.Units, parts) * perUnit;
                    st.UnsplitSeconds = parts > 1 ? s.Units * perUnit : 0;
                    st.Fee = FeePerUnit(s.Producer.Recipe.CraftCost, s.Site.FeeShare) * s.Units;
                }
                else if (s.Producer.Ore != null)
                {
                    st.DurationSeconds = s.Units * s.Producer.Ore.RefineSeconds / Math.Max(0.0001, s.Site.RefineSpeed);
                    st.Fee = FeePerUnit(s.Producer.Ore.RefineCost, s.Site.FeeShare) * s.Units;
                }
                if (s.Site.Id != _forge.Id)
                {
                    double m3 = st.Outputs.Sum(o => o.Count * UnitM3(Item(o.ItemId)));
                    var back = Quote(s.Site.Id, _forge.Id, m3);
                    if (back.Ok)
                    {
                        st.TransportSeconds = back.Seconds;
                        st.TransportFee = back.Fee;
                    }
                    else
                    {
                        st.Notes.Add("No freight quote back to the Forge: " + Fallback(back.Reason, "unknown"));
                    }
                }
                st.FinishSeconds = st.StartSeconds + st.WaitSeconds + st.DurationSeconds + st.TransportSeconds;
                return st.FinishSeconds;
            }

            // -------------------------------------------------------------- final assembly

            private void Finish(List<string> order, int qty)
            {
                // Craft-site alternatives: local Forge is the default; other owned Forges are listed, never chosen.
                foreach (var s in _stepOrder.Where(s => s.Step.Kind == PlanStepKind.Craft))
                {
                    var st = s.Step;
                    st.SiteOptions.Add(new PlanSiteOption
                    {
                        SiteId = _forge.Id,
                        SiteName = _forge.Name,
                        SystemName = _forge.SystemName,
                        Local = true,
                        Default = true,
                        FinishSeconds = st.FinishSeconds,
                        Fee = st.Fee,
                        Note = "selected Forge"
                    });
                    foreach (var site in _sites.Values.Where(x => x.Id != _forge.Id && x.HasForge && x.Kind != PlanSiteKind.NpcStation).OrderBy(x => x.Id, StringComparer.Ordinal))
                    {
                        var opt = new PlanSiteOption { SiteId = site.Id, SiteName = site.Name, SystemName = site.SystemName };
                        if (!site.Operational)
                        {
                            opt.Note = "not operational: " + Fallback(site.NotOperationalReason, "unavailable");
                        }
                        else
                        {
                            double m3 = st.Outputs.Sum(o => o.Count * UnitM3(Item(o.ItemId)));
                            var back = Quote(site.Id, _forge.Id, m3);
                            double wait = site.FreeJobSlots > 0 ? 0 : Math.Max(0, site.SlotWaitSeconds);
                            opt.FinishSeconds = st.StartSeconds + wait + s.Units * s.Producer.Recipe.CraftSeconds / Math.Max(0.0001, site.CraftSpeed) + (back.Ok ? back.Seconds : 0);
                            opt.Fee = FeePerUnit(s.Producer.Recipe.CraftCost, site.FeeShare) * s.Units + (back.Ok ? back.Fee : 0);
                            string v = LimitViolation(back, back.Ok ? back.Fee : 0);
                            opt.Note = string.IsNullOrEmpty(v) ? "inputs would have to be shipped there first" : "output can't reach the Forge: " + v;
                        }
                        st.SiteOptions.Add(opt);
                    }
                }

                // Final step at the selected Forge.
                double start = 0;
                foreach (var id in _rootInputs) if (_nodes.TryGetValue(id, out var n) && n.Line != null) start = Math.Max(start, n.Line.ReadySeconds);
                var final = new PlanStep
                {
                    Kind = PlanStepKind.Final,
                    ProducerId = _target.Id,
                    Name = DisplayTarget(),
                    Cycles = qty,
                    SiteId = _forge.Id,
                    SiteName = _forge.Name,
                    SystemName = _forge.SystemName,
                    Local = true,
                    StartSeconds = start,
                    WaitSeconds = _forge.FreeJobSlots > 0 ? 0 : Math.Max(0, _forge.SlotWaitSeconds),
                    Fee = FeePerUnit(_target.CraftCost, _forge.FeeShare) * qty
                };
                int finalParts = Parts(CraftJobSplitter.FinalKey, qty);
                double finalPerUnit = _target.CraftSeconds / Math.Max(0.0001, _forge.CraftSpeed);
                final.DurationSeconds = CraftJobSplitter.LargestJob(qty, finalParts) * finalPerUnit;
                final.UnsplitSeconds = finalParts > 1 ? qty * finalPerUnit : 0;
                final.Outputs.Add(new PlanItemQty(_target.Id, qty));
                foreach (var i in _target.ItemInputs) if (i.Count > 0) final.Inputs.Add(new PlanItemQty(i.ItemId, i.Count * qty));
                foreach (var m in _target.MaterialInputs) if (m.AmountPerUnit > 0) final.Inputs.Add(new PlanItemQty(m.CanisterItemId, StepCanisters(CraftJobSplitter.FinalKey, m.AmountPerUnit, qty)));
                AddParts(final, _target, finalParts, perCraftOutputs: new[] { new PlanItemQty(_target.Id, 1) }, feePerUnit: FeePerUnit(_target.CraftCost, _forge.FeeShare));
                final.FinishSeconds = final.StartSeconds + final.WaitSeconds + final.DurationSeconds;
                final.SiteOptions.Add(new PlanSiteOption { SiteId = _forge.Id, SiteName = _forge.Name, SystemName = _forge.SystemName, Local = true, Default = true, FinishSeconds = final.FinishSeconds, Fee = final.Fee, Note = "final assembly stays at the selected Forge" });

                // Step inputs (for display) and ordering: deepest first, final last.
                foreach (var s in _stepOrder)
                {
                    var st = s.Step;
                    st.Cycles = s.Units;
                    if (s.Producer.Recipe != null)
                    {
                        var r = s.Producer.Recipe;
                        foreach (var i in r.ItemInputs) if (i.Count > 0) st.Inputs.Add(new PlanItemQty(i.ItemId, i.Count * s.Units));
                        foreach (var m in r.MaterialInputs) if (m.AmountPerUnit > 0) st.Inputs.Add(new PlanItemQty(m.CanisterItemId, StepCanisters(s.Key, m.AmountPerUnit, s.Units)));
                        AddParts(st, r, Parts(s.Key, s.Units), r.Outputs.Where(o => o.Count > 0), FeePerUnit(r.CraftCost, s.Site.FeeShare));
                    }
                    else if (s.Producer.Ore != null)
                    {
                        st.Inputs.Add(new PlanItemQty(s.Producer.Ore.ItemId, s.Units));
                    }
                }
                foreach (var s in _stepOrder.Where(s => s.Units > 0)) StepFinish(s);
                _plan.Steps.AddRange(_stepOrder
                    .Where(s => s.Units > 0)
                    .Select((s, i) => (s, i))
                    .OrderBy(x => x.s.Step.FinishSeconds)
                    .ThenByDescending(x => x.i)
                    .Select(x => x.s.Step));
                _plan.Steps.Add(final);
                for (int i = 0; i < _plan.Steps.Count; i++) _plan.Steps[i].Index = i + 1;

                // Leftovers (rounding, co-products) and present-but-not-shippable stock.
                foreach (var kv in _surplus.Where(kv => kv.Value > 0).OrderBy(kv => kv.Key, StringComparer.Ordinal))
                {
                    var line = _plan.Lines.FirstOrDefault(l => l.ItemId == kv.Key);
                    if (line != null)
                    {
                        line.Leftover += kv.Value;
                    }
                    else
                    {
                        var src = _surplusSource.TryGetValue(kv.Key, out var ss) ? ss.Step.Name : string.Empty;
                        _plan.Lines.Add(new PlanLine
                        {
                            ItemId = kv.Key,
                            Name = ItemName(kv.Key),
                            Path = new List<string> { DisplayTarget(), src, ItemName(kv.Key) },
                            Leftover = kv.Value,
                            ProducerName = src
                        });
                    }
                }
                foreach (var lot in _lots.Where(l => l.Lot.Kind == PlanStockKind.NotShippable && l.Lot.SiteId != _forge.Id && _nodes.ContainsKey(l.Lot.ItemId)))
                {
                    _plan.NotShippable.Add(new PlanNotShippable
                    {
                        ItemId = lot.Lot.ItemId,
                        Name = ItemName(lot.Lot.ItemId),
                        SiteId = lot.Lot.SiteId,
                        SiteName = SiteName(lot.Lot.SiteId),
                        Location = lot.Lot.Location,
                        Count = lot.Lot.Count,
                        Reason = lot.Lot.Reason
                    });
                }

                // Ambiguous producers: listed with a marked default, only where the plan actually produced the item.
                foreach (var id in order)
                {
                    var node = _nodes[id];
                    if (node.Line.Produced <= 0 || node.Candidates.Count < 2) continue;
                    var amb = new PlanAmbiguity { ItemId = node.ItemId, Name = node.Name, Path = node.Path };
                    foreach (var c in node.Candidates)
                    {
                        amb.Candidates.Add(new PlanProducerOption
                        {
                            Id = c.Id,
                            Name = c.Name,
                            Kind = c.Kind,
                            Locked = c.Locked,
                            Custom = c.Custom,
                            Cyclic = c.Cyclic,
                            Default = ReferenceEquals(c, node.Producer),
                            Note = c.Note
                        });
                    }
                    _plan.Ambiguities.Add(amb);
                }

                // Unknowns the static data can't settle.
                foreach (var s in _stepOrder.Where(s => s.Units > 0))
                {
                    if (s.Site.Id != _forge.Id)
                    {
                        _plan.Unknowns.Add($"{s.Step.Name} at {s.Site.Name}: the freight quote assumes the output lands in station storage and is shipped to {_forge.Name}. Outputs delivered to docked cargo or the Armory, or moved by the supply network instead, change this.");
                    }
                    foreach (var o in s.Step.Outputs)
                    {
                        var it = Item(o.ItemId);
                        if (it.LandsInArmory)
                        {
                            _plan.Warnings.Add($"Crafted {it.Name} goes to the Armory, which the Forge can't use. Move it to station storage by hand before the next step.");
                        }
                    }
                }
                if (_stepOrder.Any(s => s.Units > 0 && s.Step.Kind == PlanStepKind.Craft))
                {
                    _plan.Unknowns.Add($"Intermediates crafted at {_forge.Name} are assumed usable by the next step there (station storage or your docked hold). Check this in game for each intermediate.");
                }
                foreach (var st in _plan.Steps.Where(x => x.Jobs > 1))
                {
                    st.Notes.Add($"Split into {st.Jobs} jobs of {string.Join(" / ", st.Parts.Select(x => x.Cycles.ToString("N0", System.Globalization.CultureInfo.InvariantCulture)))} crafts that run at the same time in {_forge.Name}'s slots: "
                        + $"~{CraftPlanText.Duration(st.DurationSeconds)} of crafting instead of ~{CraftPlanText.Duration(st.UnsplitSeconds)}. Same fee; canisters are rounded up per job.");
                }
                int localSteps = _stepOrder.Count(s => s.Units > 0 && s.Site.Id == _forge.Id) + 1;
                if (localSteps > Math.Max(0, _forge.FreeJobSlots))
                {
                    _plan.Warnings.Add($"{localSteps} jobs are planned at {_forge.Name} but only {Math.Max(0, _forge.FreeJobSlots)} Forge slot(s) are free now; later jobs wait for a slot.");
                }
                _plan.Unknowns.Add("Bonus crafts and critical refines are never assumed; actual output can be higher.");
                foreach (var n in _in.Notes ?? new List<string>()) if (!string.IsNullOrWhiteSpace(n)) _plan.Unknowns.Add(n);

                // Totals.
                var t = _plan.Totals;
                t.CraftFees = _plan.Steps.Where(s => s.Kind != PlanStepKind.Refine).Sum(s => s.Fee);
                t.RefineFees = _plan.Steps.Where(s => s.Kind == PlanStepKind.Refine).Sum(s => s.Fee);
                t.FreightFees = _plan.Pulls.Sum(p => p.Fee) + _plan.Steps.Sum(s => s.TransportFee);
                t.Credits = _limits.Credits;
                t.CreditReserve = _limits.CreditReserve;
                t.FinishSeconds = final.FinishSeconds;
                t.SplitSteps = _plan.Steps.Count(s => s.Jobs > 1);
                t.CraftSteps = _plan.Steps.Count(s => s.Kind != PlanStepKind.Refine);
                t.RefineSteps = _plan.Steps.Count(s => s.Kind == PlanStepKind.Refine);
                t.PullLegs = _plan.Pulls.Count;
                t.ShortageCount = _plan.Shortages.Count;
                t.MissingUnits = _plan.Shortages.Sum(s => s.Missing);
                if (!t.WithinReserve)
                {
                    _plan.Warnings.Add($"Estimated fees ({t.TotalFees:N0} cr) would take credits below the {t.CreditReserve:N0} cr reserve.");
                }

                _plan.Warnings = _plan.Warnings.Distinct().ToList();
                _plan.Unknowns = _plan.Unknowns.Distinct().ToList();
                _plan.Feasible = _plan.Shortages.Count == 0;
                _plan.Message = _plan.Feasible
                    ? $"Plan ready: {qty:N0}x {DisplayTarget()} at {_forge.Name}."
                    : $"{_plan.Shortages.Count} shortage(s): {string.Join(", ", _plan.Shortages.Take(3).Select(s => $"{s.Missing:N0}x {s.Name}"))}{(_plan.Shortages.Count > 3 ? ", ..." : string.Empty)}.";
            }

            /// <summary>Fills <see cref="PlanStep.Parts"/> for a step that runs as several jobs.</summary>
            private static void AddParts(PlanStep step, PlanRecipe r, int parts, IEnumerable<PlanItemQty> perCraftOutputs, long feePerUnit)
            {
                step.Parts.Clear();
                if (parts < 2) return;
                var outs = perCraftOutputs.ToList();
                foreach (int units in CraftJobSplitter.SplitUnits(step.Cycles, parts))
                {
                    var part = new PlanStepPart { Cycles = units, Fee = feePerUnit * units };
                    foreach (var i in r.ItemInputs) if (i.Count > 0) part.Inputs.Add(new PlanItemQty(i.ItemId, i.Count * units));
                    foreach (var m in r.MaterialInputs) if (m.AmountPerUnit > 0) part.Inputs.Add(new PlanItemQty(m.CanisterItemId, RoundUpToCanisters(m.AmountPerUnit * units)));
                    foreach (var o in outs) part.Outputs.Add(new PlanItemQty(o.ItemId, o.Count * units));
                    step.Parts.Add(part);
                }
            }

            // -------------------------------------------------------------- helpers

            private PlanTransportQuote Quote(string src, string dest, double m3)
            {
                if (src == dest) return new PlanTransportQuote { Ok = true, Jumps = 0 };
                if (_in.Quote == null) return PlanTransportQuote.Fail("no freight quote available");
                try
                {
                    return _in.Quote(src, dest, Math.Max(0, m3)) ?? PlanTransportQuote.Fail("no route");
                }
                catch (Exception ex)
                {
                    return PlanTransportQuote.Fail("quote failed: " + ex.Message);
                }
            }

            private int UsableStock(string itemId)
                => _lots.Where(l => l.Lot.ItemId == itemId && l.Lot.Kind != PlanStockKind.NotShippable).Sum(l => l.Remaining);

            private static int OutputCount(PlanRecipe r, string itemId)
            {
                int n = 0;
                foreach (var o in r.Outputs) if (o.ItemId == itemId && o.Count > 0) n += o.Count;
                return n;
            }

            private PlanItem Item(string id)
            {
                if (id != null && _in.Items != null && _in.Items.TryGetValue(id, out var it) && it != null) return it;
                return new PlanItem { Id = id ?? string.Empty, Name = id ?? string.Empty, Shippable = false };
            }

            private static double UnitM3(PlanItem item) => item.M3 > 0 ? item.M3 : 0.01;

            private string ItemName(string id) => Fallback(Item(id).Name, id);

            private PlanSite Site(string id) => id != null && _sites.TryGetValue(id, out var s) ? s : null;

            private string SiteName(string id) => Site(id)?.Name ?? id ?? string.Empty;

            private string DisplayTarget()
            {
                string name = Fallback(_target.ResultName, _target.Name);
                var bits = new List<string>();
                if (!string.IsNullOrEmpty(_target.Rarity)) bits.Add(_target.Rarity);
                if (_target.Level > 0) bits.Add("L" + _target.Level);
                return bits.Count > 0 ? $"{name} ({string.Join(", ", bits)})" : name;
            }

            private static string Fallback(string s, string fallback) => string.IsNullOrWhiteSpace(s) ? (fallback ?? string.Empty) : s;
        }

        public static string KindLabel(PlanSiteKind kind)
        {
            switch (kind)
            {
                case PlanSiteKind.SelectedForge: return "selected Forge";
                case PlanSiteKind.Forge: return "owned Forge";
                case PlanSiteKind.Refinery: return "owned Refinery";
                case PlanSiteKind.Outpost: return "owned outpost";
                case PlanSiteKind.Depot: return "depot";
                case PlanSiteKind.NpcStation: return "NPC station";
                default: return kind.ToString();
            }
        }
    }
}

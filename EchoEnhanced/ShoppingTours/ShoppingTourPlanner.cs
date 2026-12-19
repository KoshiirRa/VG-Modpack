using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using EchoEnhanced.AutoFavorite;
using LightJson;

namespace EchoEnhanced.ShoppingTours
{
    /// <summary>One credit-priced shop entry at a reachable station (a plain-data copy of the game's shop entry).</summary>
    public sealed class TourOffer
    {
        public string ItemId { get; set; } = string.Empty;
        public ModuleSnapshot Snapshot { get; set; } = new ModuleSnapshot();
        public long UnitCost { get; set; }
        public int Available { get; set; }
        public bool KnownBlueprint { get; set; }
    }

    public sealed class TourStation
    {
        public string Id { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string SystemId { get; set; } = string.Empty;
        public string SystemName { get; set; } = string.Empty;
        public int JumpsFromStart { get; set; }
        /// <summary>True when the shop is due to restock, so its stock can change before the tour arrives.</summary>
        public bool StockMayRefresh { get; set; }
        public List<TourOffer> Offers { get; set; } = new List<TourOffer>();
    }

    /// <summary>Plain-data snapshot of every shop the tour could visit, built on the game's main thread.</summary>
    public sealed class TourCatalog
    {
        public string StartSystemId { get; set; } = string.Empty;
        public string StartSystemName { get; set; } = string.Empty;
        /// <summary>Station the player is currently at (docked or in range), or empty.</summary>
        public string CurrentStationId { get; set; } = string.Empty;
        public long Credits { get; set; }
        public List<TourStation> Stations { get; set; } = new List<TourStation>();
        /// <summary>Jumps between two systems (by id); int.MaxValue when unreachable.</summary>
        public Func<string, string, int> Hops { get; set; } = (a, b) => string.Equals(a, b, StringComparison.Ordinal) ? 0 : int.MaxValue;
    }

    public sealed class PlannedPurchase
    {
        public int LineIndex { get; set; }
        public string Label { get; set; } = string.Empty;
        public string ItemId { get; set; } = string.Empty;
        public string DisplayName { get; set; } = string.Empty;
        public string Rarity { get; set; } = string.Empty;
        public int ItemLevel { get; set; }
        public long UnitCost { get; set; }
        public int Quantity { get; set; }
        public long Total => UnitCost * Quantity;
    }

    public sealed class PlannedStop
    {
        public TourStation Station { get; set; }
        public int LegJumps { get; set; }
        public List<PlannedPurchase> Purchases { get; set; } = new List<PlannedPurchase>();
        public long Subtotal
        {
            get
            {
                long t = 0L;
                for (int i = 0; i < Purchases.Count; i++) t += Purchases[i].Total;
                return t;
            }
        }
    }

    public sealed class PlannedLine
    {
        public int Index { get; set; }
        public string Label { get; set; } = string.Empty;
        public int Requested { get; set; }
        public int Planned { get; set; }
        public bool LimitedByCap { get; set; }
        public int Shortfall => Math.Max(0, Requested - Planned);
    }

    public sealed class TourPlan
    {
        public long CreditCap { get; set; }
        public int MaxJumps { get; set; }
        public List<PlannedStop> Stops { get; set; } = new List<PlannedStop>();
        public List<PlannedLine> Lines { get; set; } = new List<PlannedLine>();
        public List<string> Warnings { get; set; } = new List<string>();

        public long TotalCost
        {
            get
            {
                long t = 0L;
                for (int i = 0; i < Stops.Count; i++) t += Stops[i].Subtotal;
                return t;
            }
        }

        public int TotalJumps
        {
            get
            {
                int t = 0;
                for (int i = 0; i < Stops.Count; i++) t += Stops[i].LegJumps;
                return t;
            }
        }

        public int TotalUnits
        {
            get
            {
                int t = 0;
                foreach (var s in Stops) foreach (var p in s.Purchases) t += p.Quantity;
                return t;
            }
        }

        /// <summary>
        /// Identifies exactly what will be bought where and for how much. The confirm step re-plans from live shop
        /// data and refuses to start when this changed, so a confirmed tour is always the tour that was previewed.
        /// </summary>
        public string Fingerprint
        {
            get
            {
                var sb = new StringBuilder();
                sb.Append("cap=").Append(CreditCap.ToString(CultureInfo.InvariantCulture));
                foreach (var stop in Stops)
                {
                    sb.Append("|stop=").Append(stop.Station?.Id).Append('@').Append(stop.LegJumps.ToString(CultureInfo.InvariantCulture));
                    foreach (var p in stop.Purchases)
                    {
                        sb.Append(';').Append(p.LineIndex.ToString(CultureInfo.InvariantCulture))
                          .Append(':').Append(p.ItemId)
                          .Append(':').Append(p.DisplayName)
                          .Append(':').Append(p.Rarity)
                          .Append(':').Append(p.ItemLevel.ToString(CultureInfo.InvariantCulture))
                          .Append('x').Append(p.Quantity.ToString(CultureInfo.InvariantCulture))
                          .Append('@').Append(p.UnitCost.ToString(CultureInfo.InvariantCulture));
                    }
                }
                return sb.ToString();
            }
        }
    }

    /// <summary>
    /// Deterministic planner: checks the validated spec against the live catalog (known items and stations only),
    /// then builds a nearest-first route whose total cost never exceeds the credit cap. The LLM only describes what
    /// to buy; it never chooses stations, prices or quantities that are not in the catalog.
    /// </summary>
    public static class ShoppingTourPlanner
    {
        public static TourPlan Plan(ShoppingTourSpec spec, TourCatalog catalog, List<string> errors)
        {
            if (spec == null) throw new ArgumentNullException(nameof(spec));
            if (catalog == null) throw new ArgumentNullException(nameof(catalog));
            if (errors == null) throw new ArgumentNullException(nameof(errors));

            var stations = SelectStations(spec, catalog, errors);
            ValidateKnownItems(spec, stations, errors);
            if (errors.Count > 0) return null;

            var plan = new TourPlan { CreditCap = spec.CreditCap, MaxJumps = spec.MaxJumps };
            plan.Warnings.AddRange(spec.Warnings);

            var remaining = new int[spec.Lines.Count];
            var limitedByCap = new bool[spec.Lines.Count];
            for (int i = 0; i < spec.Lines.Count; i++) remaining[i] = spec.Lines[i].Quantity;

            // Units already allocated per offer, so two lines never both plan the same physical stock.
            var used = new Dictionary<TourOffer, int>();
            var visited = new HashSet<TourStation>();
            string position = catalog.StartSystemId;
            long total = 0L;

            while (true)
            {
                TourStation next = null;
                int nextHops = int.MaxValue;
                int nextUnits = 0;

                foreach (var st in stations)
                {
                    if (visited.Contains(st)) continue;
                    int hops = catalog.Hops(position, st.SystemId);
                    if (hops == int.MaxValue) continue;
                    int units = CountCoverableUnits(spec, st, remaining, used, spec.CreditCap - total);
                    if (units <= 0) continue;

                    // Nearest first; then the station we are already at; then the one covering more units; then by id.
                    if (next == null || CompareCandidates(hops, st, units, nextHops, next, nextUnits, catalog) < 0)
                    {
                        next = st;
                        nextHops = hops;
                        nextUnits = units;
                    }
                }

                if (next == null) break;
                visited.Add(next);

                var stop = new PlannedStop { Station = next, LegJumps = nextHops };
                for (int li = 0; li < spec.Lines.Count; li++)
                {
                    if (remaining[li] <= 0) continue;
                    var line = spec.Lines[li];
                    foreach (var offer in MatchingOffers(line, next))
                    {
                        if (remaining[li] <= 0) break;
                        used.TryGetValue(offer, out int u);
                        int free = offer.Available - u;
                        if (free <= 0) continue;

                        long budget = spec.CreditCap - total;
                        int affordable = offer.UnitCost > 0L ? (int)Math.Min(int.MaxValue, budget / offer.UnitCost) : 0;
                        int qty = Math.Min(Math.Min(remaining[li], free), affordable);
                        if (qty <= 0)
                        {
                            if (affordable <= 0) limitedByCap[li] = true;
                            continue;
                        }
                        if (qty < Math.Min(remaining[li], free)) limitedByCap[li] = true;

                        used[offer] = u + qty;
                        remaining[li] -= qty;
                        total += offer.UnitCost * qty;
                        stop.Purchases.Add(new PlannedPurchase
                        {
                            LineIndex = li,
                            Label = line.Label,
                            ItemId = offer.ItemId,
                            DisplayName = offer.Snapshot.DisplayName,
                            Rarity = offer.Snapshot.Rarity.ToString(),
                            ItemLevel = offer.Snapshot.ItemLevel,
                            UnitCost = offer.UnitCost,
                            Quantity = qty
                        });
                    }
                }

                if (stop.Purchases.Count == 0) continue;
                plan.Stops.Add(stop);
                position = next.SystemId;
                if (next.StockMayRefresh)
                {
                    plan.Warnings.Add($"{next.Name} is due to restock; items there may be gone or repriced on arrival (they are then skipped, never overpaid).");
                }
            }

            for (int i = 0; i < spec.Lines.Count; i++)
            {
                var line = spec.Lines[i];
                var pl = new PlannedLine
                {
                    Index = i,
                    Label = line.Label,
                    Requested = line.Quantity,
                    Planned = line.Quantity - remaining[i],
                    LimitedByCap = limitedByCap[i] && remaining[i] > 0
                };
                plan.Lines.Add(pl);
                if (pl.Shortfall > 0)
                {
                    plan.Warnings.Add(pl.LimitedByCap
                        ? $"'{line.Label}': only {pl.Planned}/{pl.Requested} fit under the {ShoppingTourSpecParser.Fmt(spec.CreditCap)} cap."
                        : $"'{line.Label}': only {pl.Planned}/{pl.Requested} are in stock within {spec.MaxJumps} jumps.");
                }
            }

            if (plan.Stops.Count == 0)
            {
                errors.Add($"Nothing on the list can be bought within {spec.MaxJumps} jumps under the {ShoppingTourSpecParser.Fmt(spec.CreditCap)} cap.");
                return null;
            }

            if (plan.TotalCost > spec.CreditCap)
            {
                // Defensive: the loop above never exceeds the cap; fail closed if that ever changes.
                errors.Add("Planned cost exceeds the credit cap.");
                return null;
            }

            if (catalog.Credits < plan.TotalCost)
            {
                plan.Warnings.Add($"You have {ShoppingTourSpecParser.Fmt(catalog.Credits)}, less than the planned {ShoppingTourSpecParser.Fmt(plan.TotalCost)}; purchases stop when credits run out.");
            }

            return plan;
        }

        private static int CompareCandidates(int hopsA, TourStation a, int unitsA, int hopsB, TourStation b, int unitsB, TourCatalog catalog)
        {
            int c = hopsA.CompareTo(hopsB);
            if (c != 0) return c;
            c = (IsCurrent(a, catalog) ? 0 : 1).CompareTo(IsCurrent(b, catalog) ? 0 : 1);
            if (c != 0) return c;
            c = unitsB.CompareTo(unitsA);
            if (c != 0) return c;
            return string.CompareOrdinal(a.Id, b.Id);
        }

        private static bool IsCurrent(TourStation st, TourCatalog catalog)
            => !string.IsNullOrEmpty(catalog.CurrentStationId) && string.Equals(st.Id, catalog.CurrentStationId, StringComparison.Ordinal);

        private static List<TourStation> SelectStations(ShoppingTourSpec spec, TourCatalog catalog, List<string> errors)
        {
            var inRange = new List<TourStation>();
            foreach (var st in catalog.Stations)
            {
                if (st != null && st.JumpsFromStart >= 0 && st.JumpsFromStart <= spec.MaxJumps) inRange.Add(st);
            }

            if (spec.Stations.Count == 0) return inRange;

            var chosen = new List<TourStation>();
            foreach (string wanted in spec.Stations)
            {
                TourStation match = null;
                foreach (var st in catalog.Stations)
                {
                    if (string.Equals(st.Name, wanted, StringComparison.OrdinalIgnoreCase)) { match = st; break; }
                }
                if (match == null)
                {
                    errors.Add($"Unknown station '{wanted}': it is not a friendly shop ECHO can reach.");
                    continue;
                }
                if (match.JumpsFromStart > spec.MaxJumps)
                {
                    errors.Add($"Station '{match.Name}' is {match.JumpsFromStart} jumps away, beyond the {spec.MaxJumps}-jump limit.");
                    continue;
                }
                if (!chosen.Contains(match)) chosen.Add(match);
            }
            return chosen;
        }

        /// <summary>Every item name the LLM used must exist in a reachable shop, and every line must match some stock.</summary>
        private static void ValidateKnownItems(ShoppingTourSpec spec, List<TourStation> stations, List<string> errors)
        {
            foreach (var line in spec.Lines)
            {
                bool unknownTerm = false;
                foreach (string term in line.NameContains)
                {
                    bool known = false;
                    foreach (var st in stations)
                    {
                        foreach (var offer in st.Offers)
                        {
                            if (Contains(offer.Snapshot.DisplayName, term) || Contains(offer.Snapshot.Identifier, term)) { known = true; break; }
                        }
                        if (known) break;
                    }
                    if (!known)
                    {
                        unknownTerm = true;
                        errors.Add($"'{line.Label}': no reachable shop sells an item named like '{term}'.");
                    }
                }
                if (unknownTerm) continue;

                bool anyMatch = false;
                foreach (var st in stations)
                {
                    foreach (var _ in MatchingOffers(line, st)) { anyMatch = true; break; }
                    if (anyMatch) break;
                }
                if (!anyMatch)
                {
                    errors.Add(line.NameContains.Count == 0
                        ? $"'{line.Label}': no reachable shop stocks a matching item."
                        : $"'{line.Label}': the named item is stocked, but none match the other filters (category, rarity, level, price).");
                }
            }
        }

        private static IEnumerable<TourOffer> MatchingOffers(ShoppingTourLine line, TourStation st)
        {
            var list = new List<TourOffer>();
            foreach (var offer in st.Offers)
            {
                if (offer == null || offer.Available <= 0 || offer.UnitCost <= 0L) continue;
                if (line.Rule.Matches(offer.Snapshot, offer.UnitCost, offer.KnownBlueprint)) list.Add(offer);
            }
            list.Sort((a, b) =>
            {
                int c = a.UnitCost.CompareTo(b.UnitCost);
                return c != 0 ? c : string.CompareOrdinal(a.ItemId, b.ItemId);
            });
            return list;
        }

        private static int CountCoverableUnits(ShoppingTourSpec spec, TourStation st, int[] remaining, Dictionary<TourOffer, int> used, long budget)
        {
            int units = 0;
            for (int li = 0; li < spec.Lines.Count; li++)
            {
                if (remaining[li] <= 0) continue;
                foreach (var offer in MatchingOffers(spec.Lines[li], st))
                {
                    if (offer.UnitCost > budget) continue;
                    used.TryGetValue(offer, out int u);
                    if (offer.Available - u > 0)
                    {
                        units += Math.Min(remaining[li], offer.Available - u);
                        break;
                    }
                }
            }
            return units;
        }

        private static bool Contains(string source, string value)
            => !string.IsNullOrEmpty(source) && !string.IsNullOrEmpty(value) && source.IndexOf(value, StringComparison.OrdinalIgnoreCase) >= 0;

        // ------------------------------------------------------------------ preview JSON

        public static JsonObject ToJson(TourPlan plan)
        {
            var stops = new JsonArray();
            foreach (var stop in plan.Stops)
            {
                var buys = new JsonArray();
                foreach (var p in stop.Purchases)
                {
                    buys.Add(new JsonObject
                    {
                        { "label", p.Label },
                        { "displayName", p.DisplayName },
                        { "rarity", p.Rarity },
                        { "itemLevel", p.ItemLevel },
                        { "quantity", p.Quantity },
                        { "unitCost", (double)p.UnitCost },
                        { "total", (double)p.Total }
                    });
                }
                stops.Add(new JsonObject
                {
                    { "stationId", stop.Station.Id },
                    { "stationName", stop.Station.Name },
                    { "systemName", stop.Station.SystemName },
                    { "legJumps", stop.LegJumps },
                    { "stockMayRefresh", stop.Station.StockMayRefresh },
                    { "subtotal", (double)stop.Subtotal },
                    { "purchases", buys }
                });
            }

            var lines = new JsonArray();
            foreach (var l in plan.Lines)
            {
                lines.Add(new JsonObject
                {
                    { "label", l.Label },
                    { "requested", l.Requested },
                    { "planned", l.Planned },
                    { "shortfall", l.Shortfall },
                    { "limitedByCap", l.LimitedByCap }
                });
            }

            var warnings = new JsonArray();
            foreach (var w in plan.Warnings) warnings.Add(w);

            return new JsonObject
            {
                { "creditCap", (double)plan.CreditCap },
                { "maxJumps", plan.MaxJumps },
                { "totalCost", (double)plan.TotalCost },
                { "totalJumps", plan.TotalJumps },
                { "totalUnits", plan.TotalUnits },
                { "stops", stops },
                { "lines", lines },
                { "warnings", warnings }
            };
        }
    }
}

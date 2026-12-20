using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using EchoEnhanced.AutoFavorite;
using LightJson;
using Source.Item;
using Source.SpaceShip;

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
        /// <summary>Which of the station's shops sells it (GeneralShop, MiningShop, ...).</summary>
        public string Facility { get; set; } = string.Empty;
    }

    /// <summary>A logged listing a tour can never buy (other currency, reputation, level), kept to explain misses.</summary>
    public sealed class TourExcludedOffer
    {
        public TourOffer Offer { get; set; } = new TourOffer();
        public string Reason { get; set; } = string.Empty;
    }

    /// <summary>An item ECHO saw in a station's shop on some earlier visit (its stock may have rotated since).</summary>
    public sealed class TourSighting
    {
        public ItemCategory Category { get; set; }
        public string DisplayName { get; set; } = string.Empty;
        public string Identifier { get; set; } = string.Empty;
    }

    public sealed class TourStation
    {
        public string Id { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string SystemId { get; set; } = string.Empty;
        public string SystemName { get; set; } = string.Empty;
        public int JumpsFromStart { get; set; }
        /// <summary>True when the logged stock restocks soon, so it can change before the tour arrives.</summary>
        public bool StockMayRefresh { get; set; }
        /// <summary>
        /// True when ECHO docked here during the shop's current restock period, so <see cref="Offers"/> is stock it has
        /// actually seen. False for a scouting candidate: its stock is unknown and <see cref="Offers"/> is empty.
        /// </summary>
        public bool Logged { get; set; } = true;
        /// <summary>A general, mining or salvage shop here can sell blueprints for credits (needs a forge or the Trading Guild).</summary>
        public bool CanSellCreditBlueprints { get; set; } = true;
        /// <summary>Ship blueprint pieces are only ever stocked by Trading Guild general shops.</summary>
        public bool CanSellShipBlueprintPieces { get; set; }
        public List<TourOffer> Offers { get; set; } = new List<TourOffer>();
        /// <summary>Logged listings excluded before planning, with the reason (shown when a line finds nothing).</summary>
        public List<TourExcludedOffer> Excluded { get; set; } = new List<TourExcludedOffer>();
        /// <summary>Items seen here on earlier visits; used only to rank scouting candidates.</summary>
        public List<TourSighting> Sightings { get; set; } = new List<TourSighting>();

        // Shop profile: what the game's shop generator can stock here. Scouting skips stations that could never sell a line.
        /// <summary>True when the fields below were filled from the live station; false means "unknown, assume anything".</summary>
        public bool ProfileKnown { get; set; }
        /// <summary>Station level: shop equipment rolls at this level, plus or minus one.</summary>
        public int Level { get; set; }
        /// <summary>Owning guild when it changes the stock: bounty, police, trading, mercenary; empty otherwise.</summary>
        public string Guild { get; set; } = string.Empty;
        public bool HasGeneralShop { get; set; }
        public bool HasMiningShop { get; set; }
        public bool HasSalvageShop { get; set; }
    }

    /// <summary>
    /// Where the game's shop generator can stock one item kind: an equipment builder, or a fixed shop item such as warp fuel.
    /// Captured on the main thread so planning (on the request thread) can rule out stations without touching Unity.
    /// </summary>
    public sealed class TourItemProfile
    {
        public string Name { get; set; } = string.Empty;
        public string Identifier { get; set; } = string.Empty;
        /// <summary>
        /// Rolled equipment: picked from the builders available at the station level and filtered by guild (bounty: hardpoints
        /// only; police: no hardpoints). False for items every matching shop adds outright (warp fuel, boosters).
        /// </summary>
        public bool Rolled { get; set; }
        public bool Hardpoint { get; set; }
        public ModuleSize? Size { get; set; }
        public bool GeneralShop { get; set; }
        public bool MiningShop { get; set; }
        public bool SalvageShop { get; set; }
        /// <summary>Builder level window (0 = open). Shops only stock builders available at the station level.</summary>
        public int MinLevel { get; set; }
        public int MaxLevel { get; set; }
        /// <summary>Only this guild's stations stock it (trading, mercenary); empty for any.</summary>
        public string RequiredGuild { get; set; } = string.Empty;
        /// <summary>Lowest station level that stocks it (0 = any).</summary>
        public int MinStationLevel { get; set; }

        public bool AvailableForLevel(int level) => level >= MinLevel && (MaxLevel <= 0 || level <= MaxLevel);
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
        /// <summary>Which shops can stock which items; empty means unknown (every station is plausible).</summary>
        public List<TourItemProfile> ItemProfiles { get; set; } = new List<TourItemProfile>();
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
        public string Facility { get; set; } = string.Empty;
        public long Total => UnitCost * Quantity;
    }

    public sealed class PlannedStop
    {
        public TourStation Station { get; set; }
        public int LegJumps { get; set; }
        public List<PlannedPurchase> Purchases { get; set; } = new List<PlannedPurchase>();
        /// <summary>A scouting stop: stock unknown, so ECHO docks, logs the shop and buys what matches the open lines.</summary>
        public bool IsScout { get; set; }
        /// <summary>Lines a scouting stop could fill.</summary>
        public List<int> ScoutLines { get; set; } = new List<int>();
        /// <summary>ECHO has seen a matching item at this station before (a stronger lead than an unvisited shop).</summary>
        public bool SeenBefore { get; set; }
        /// <summary>
        /// A scouting stop on the way to a planned stop (no extra jumps). ECHO buys there only at or below
        /// <see cref="MaxUnitPrice"/>, and later planned stops buy only what is still missing.
        /// </summary>
        public bool EnRoute { get; set; }
        /// <summary>For an en-route stop: per line, the lowest unit price planned for that line further along the route.</summary>
        public Dictionary<int, long> MaxUnitPrice { get; set; } = new Dictionary<int, long>();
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

        public int ScoutStopCount
        {
            get
            {
                int n = 0;
                foreach (var s in Stops) if (s.IsScout) n++;
                return n;
            }
        }

        /// <summary>Scouting stops on the way to a planned stop; they never spend more than the planned purchases they replace.</summary>
        public int EnRouteStopCount
        {
            get
            {
                int n = 0;
                foreach (var s in Stops) if (s.IsScout && s.EnRoute) n++;
                return n;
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
        public string Fingerprint => "cap=" + CreditCap.ToString(CultureInfo.InvariantCulture) + RouteFingerprint;

        /// <summary>
        /// The route and purchases without the cap. With no budget named the cap follows your live credits, which tick
        /// between preview and confirm; the confirm step then compares only this.
        /// </summary>
        public string RouteFingerprint
        {
            get
            {
                var sb = new StringBuilder();
                foreach (var stop in Stops)
                {
                    sb.Append(stop.IsScout ? (stop.EnRoute ? "|enroute=" : "|scout=") : "|stop=").Append(stop.Station?.Id).Append('@').Append(stop.LegJumps.ToString(CultureInfo.InvariantCulture));
                    foreach (var kv in stop.MaxUnitPrice)
                    {
                        sb.Append(";max").Append(kv.Key.ToString(CultureInfo.InvariantCulture)).Append('<').Append(kv.Value.ToString(CultureInfo.InvariantCulture));
                    }
                    foreach (var p in stop.Purchases)
                    {
                        sb.Append(';').Append(p.LineIndex.ToString(CultureInfo.InvariantCulture))
                          .Append(':').Append(p.Facility)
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
        public const int DefaultMaxScoutStops = 8;

        public static TourPlan Plan(ShoppingTourSpec spec, TourCatalog catalog, List<string> errors, int maxScoutStops = DefaultMaxScoutStops)
        {
            if (spec == null) throw new ArgumentNullException(nameof(spec));
            if (catalog == null) throw new ArgumentNullException(nameof(catalog));
            if (errors == null) throw new ArgumentNullException(nameof(errors));

            var stations = SelectStations(spec, catalog, errors);
            var validationWarnings = new List<string>();
            ValidateKnownItems(spec, stations, errors, validationWarnings, maxScoutStops > 0, catalog.ItemProfiles);
            if (errors.Count > 0) return null;

            var plan = new TourPlan { CreditCap = spec.CreditCap, MaxJumps = spec.MaxJumps };
            plan.Warnings.AddRange(spec.Warnings);
            plan.Warnings.AddRange(validationWarnings);
            foreach (var line in spec.Lines)
            {
                if (stations.Exists(st => st.Logged && MatchingOffers(line, st).GetEnumerator().MoveNext())) continue;
                string why = ExplainNearMisses(line, stations);
                if (why != null) plan.Warnings.Add(why);
            }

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
                            Quantity = qty,
                            Facility = offer.Facility
                        });
                    }
                }

                if (stop.Purchases.Count == 0) continue;
                plan.Stops.Add(stop);
                position = next.SystemId;
                if (next.StockMayRefresh)
                {
                    plan.Warnings.Add($"{next.Name} restocks soon. If it restocks before ECHO arrives, the previewed items may be gone; ECHO then buys matching replacements there under the cap, or none.");
                }
            }

            // A line whose logged matches exist but cost more than the budget left is limited by the cap, not missing:
            // say so (with the cheapest price) instead of scouting for something ECHO already found.
            var overCapPrice = new long[spec.Lines.Count];
            var overCapWhere = new string[spec.Lines.Count];
            for (int li = 0; li < spec.Lines.Count; li++)
            {
                if (remaining[li] <= 0 || limitedByCap[li]) continue;
                foreach (var st in stations)
                {
                    if (!st.Logged) continue;
                    foreach (var offer in MatchingOffers(spec.Lines[li], st))
                    {
                        used.TryGetValue(offer, out int u);
                        if (offer.Available - u <= 0) continue;
                        if (overCapPrice[li] == 0L || offer.UnitCost < overCapPrice[li])
                        {
                            overCapPrice[li] = offer.UnitCost;
                            overCapWhere[li] = $"{offer.Snapshot.DisplayName} at {st.Name}";
                        }
                    }
                }
                if (overCapPrice[li] > 0L) limitedByCap[li] = true;
            }

            // Lines the logged shops cannot fill: scout unlogged stations that could plausibly sell them.
            var scoutLines = new List<int>();
            for (int i = 0; i < spec.Lines.Count; i++)
            {
                if (remaining[i] > 0 && !limitedByCap[i]) scoutLines.Add(i);
            }
            if (scoutLines.Count > 0 && maxScoutStops > 0 && total < spec.CreditCap)
            {
                AddScoutStops(spec, catalog, stations, scoutLines, position, maxScoutStops, plan);
            }
            if (maxScoutStops > plan.ScoutStopCount)
            {
                AddEnRouteScouts(spec, catalog, stations, plan, maxScoutStops - plan.ScoutStopCount);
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
                if (pl.Shortfall > 0 && !pl.LimitedByCap && plan.ScoutStopCount > 0 && IsScouted(plan, i))
                {
                    plan.Warnings.Add($"'{line.Label}': {pl.Planned}/{pl.Requested} found in logged shops; ECHO scouts for the rest.");
                }
                else if (pl.Shortfall > 0)
                {
                    plan.Warnings.Add(pl.LimitedByCap
                        ? (overCapPrice[i] > 0L
                            ? $"'{line.Label}': only {pl.Planned}/{pl.Requested} fit under {CapText(spec)}; the cheapest logged match, {overCapWhere[i]}, costs {ShoppingTourSpecParser.Fmt(overCapPrice[i])}.{(spec.CapIsImplicit ? string.Empty : " Raise the cap to buy it.")}"
                            : $"'{line.Label}': only {pl.Planned}/{pl.Requested} fit under {CapText(spec)}.")
                        : $"'{line.Label}': only {pl.Planned}/{pl.Requested} are in logged stock within {spec.MaxJumps} jumps, and no unlogged station in range could sell it.");
                }
            }

            if (plan.Stops.Count == 0)
            {
                for (int i = 0; i < spec.Lines.Count; i++)
                {
                    if (overCapPrice[i] > 0L)
                        errors.Add(spec.CapIsImplicit
                            ? $"'{spec.Lines[i].Label}': {overCapWhere[i]} costs {ShoppingTourSpecParser.Fmt(overCapPrice[i])}, more than {CapText(spec)}."
                            : $"'{spec.Lines[i].Label}': {overCapWhere[i]} costs {ShoppingTourSpecParser.Fmt(overCapPrice[i])}, over {CapText(spec)}. Ask again with a higher cap (for example \"max {ShoppingTourSpecParser.Fmt(overCapPrice[i])}\").");
                }
                if (errors.Count > 0) return null;
                errors.Add($"Nothing on the list is in a shop ECHO has logged this restock, and no unlogged station within {spec.MaxJumps} jumps could sell it under {CapText(spec)}.");
                return null;
            }

            if (plan.EnRouteStopCount > 0)
            {
                plan.Warnings.Add($"{plan.EnRouteStopCount} check(s) on the way: ECHO docks at unlogged stations it passes, buys there only at or below the previewed price, and skips planned stops it no longer needs.");
            }
            if (plan.ScoutStopCount > plan.EnRouteStopCount && !spec.CapIsImplicit)
            {
                plan.Warnings.Add($"{plan.ScoutStopCount - plan.EnRouteStopCount} scouting stop(s): ECHO has not seen their current stock, so it docks, logs the shop and buys matching items at the shop's price, within your filters and the {ShoppingTourSpecParser.Fmt(spec.CreditCap)} cap. Remaining scouting stops are skipped once the list is filled.");
            }

            if (plan.TotalCost > spec.CreditCap)
            {
                // Defensive: the loop above never exceeds the cap; fail closed if that ever changes.
                errors.Add("Planned cost exceeds the credit cap.");
                return null;
            }

            if (!spec.CapIsImplicit && catalog.Credits < plan.TotalCost)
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

        /// <summary>
        /// Every item name the LLM used must be known: in logged stock, or seen at a reachable station before. A name
        /// ECHO has never seen is only allowed when an unlogged station could still sell it (the tour then scouts).
        /// </summary>
        private static void ValidateKnownItems(ShoppingTourSpec spec, List<TourStation> stations, List<string> errors, List<string> warnings, bool scoutingAllowed, List<TourItemProfile> profiles)
        {
            foreach (var line in spec.Lines)
            {
                bool scoutable = scoutingAllowed && stations.Exists(st => !st.Logged && Plausible(line, st, profiles));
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
                        if (!known)
                        {
                            foreach (var seen in st.Sightings)
                            {
                                if (Contains(seen.DisplayName, term) || Contains(seen.Identifier, term)) { known = true; break; }
                            }
                        }
                        if (known) break;
                    }
                    if (known) continue;
                    if (scoutable)
                    {
                        warnings.Add($"'{line.Label}': ECHO has never seen an item named like '{term}' in a shop; it scouts for one, and buys nothing if none turns up.");
                        continue;
                    }
                    unknownTerm = true;
                    errors.Add($"'{line.Label}': no shop ECHO has logged sells an item named like '{term}', and no unlogged station in range could.");
                }
                if (unknownTerm) continue;

                bool anyMatch = false;
                foreach (var st in stations)
                {
                    foreach (var _ in MatchingOffers(line, st)) { anyMatch = true; break; }
                    if (anyMatch) break;
                }
                if (!anyMatch && !scoutable)
                {
                    errors.Add(line.NameContains.Count == 0
                        ? $"'{line.Label}': no logged shop stocks a matching item, and no unlogged station in range could."
                        : $"'{line.Label}': the named item is in logged stock, but none match the other filters (category, rarity, level, price), and no unlogged station in range could sell one.");
                }
            }
        }

        /// <summary>"the 2M cap", or "your 40M of spendable credits" when no budget was named.</summary>
        internal static string CapText(ShoppingTourSpec spec)
            => spec.CapIsImplicit
                ? $"your {ShoppingTourSpecParser.Fmt(spec.CreditCap)} of spendable credits"
                : $"the {ShoppingTourSpecParser.Fmt(spec.CreditCap)} cap";

        // ------------------------------------------------------------------ near-miss explanations

        /// <summary>
        /// For a line with no match in logged stock: the closest logged listings (same name or category) and the first
        /// filter or rule that ruled each one out, so a preview never silently falls back to scouting.
        /// </summary>
        internal static string ExplainNearMisses(ShoppingTourLine line, List<TourStation> stations)
        {
            var notes = new List<string>();
            foreach (var st in stations)
            {
                if (!st.Logged) continue;
                foreach (var offer in st.Offers)
                {
                    if (notes.Count >= 3) break;
                    if (!NameOrCategoryMatches(line, offer.Snapshot)) continue;
                    notes.Add($"{Describe(offer)} at {st.Name}: {ExplainMismatch(line, offer)}");
                }
                foreach (var ex in st.Excluded)
                {
                    if (notes.Count >= 3) break;
                    if (!NameOrCategoryMatches(line, ex.Offer.Snapshot)) continue;
                    notes.Add($"{Describe(ex.Offer)} at {st.Name}: {ex.Reason}");
                }
            }
            if (notes.Count == 0) return null;
            return $"'{line.Label}': nothing in logged stock qualifies. Closest: " + string.Join("; ", notes) + ".";
        }

        private static bool NameOrCategoryMatches(ShoppingTourLine line, ModuleSnapshot snap)
        {
            if (line.NameContains.Count > 0)
            {
                foreach (var t in line.NameContains)
                {
                    if (Contains(snap.DisplayName, t) || Contains(snap.Identifier, t)) return true;
                }
                return false;
            }
            var cats = line.Rule?.BaseRule?.Categories;
            return cats != null && cats.Contains(snap.Category);
        }

        private static string Describe(TourOffer o)
        {
            var s = o.Snapshot;
            string size = s.Size.HasValue ? " " + s.Size.Value : string.Empty;
            return $"{s.DisplayName} [{s.Rarity}{size}, L{s.ItemLevel}]";
        }

        /// <summary>The first rule check that fails, in the same order the matcher applies them.</summary>
        internal static string ExplainMismatch(ShoppingTourLine line, TourOffer offer)
        {
            var r = line.Rule?.BaseRule;
            var s = offer.Snapshot;
            if (r == null) return "no rule";
            if (r.Categories.Count > 0 && !r.Categories.Contains(s.Category)) return $"category {s.Category} is not {string.Join("/", r.Categories)}";
            if (r.Categories.Count == 0 && !r.AnyCategoryWhenUnset && !ModuleInspector.IsEquipmentCategory(s.Category)) return $"category {s.Category} needs an explicit category filter";
            if (r.Sizes.Count > 0 && (!s.Size.HasValue || !r.Sizes.Contains(s.Size.Value)))
                return $"size {(s.Size.HasValue ? s.Size.Value.ToString() : "none")} is not {string.Join("/", r.Sizes)}";
            if (r.MinRarity.HasValue && s.Rarity < r.MinRarity.Value) return $"rarity below {r.MinRarity.Value}";
            if (r.MaxRarity.HasValue && s.Rarity > r.MaxRarity.Value) return $"rarity above {r.MaxRarity.Value}";
            if (r.MinItemLevel.HasValue && s.ItemLevel < r.MinItemLevel.Value) return $"level below {r.MinItemLevel.Value}";
            if (r.MaxItemLevel.HasValue && s.ItemLevel > r.MaxItemLevel.Value) return $"level above {r.MaxItemLevel.Value}";
            foreach (var x in r.NameExcludes)
            {
                if (Contains(s.DisplayName, x) || Contains(s.Identifier, x)) return $"name contains excluded '{x}'";
            }
            if (line.Rule.MaxPrice.HasValue && offer.UnitCost > line.Rule.MaxPrice.Value)
                return $"price {offer.UnitCost:N0} cr is over {line.Rule.MaxPrice.Value:N0} cr";
            if (s.Category == ItemCategory.Blueprint && line.Rule.OnlyUnknownBlueprints && offer.KnownBlueprint) return "blueprint already known";
            if (offer.Available <= 0) return "out of stock";
            return "another filter (aspects or substats)";
        }

        // ------------------------------------------------------------------ scouting

        private static readonly int AllCategoryCount = Enum.GetValues(typeof(ItemCategory)).Length;

        /// <summary>
        /// The categories the request named. A line without categories gets every category filled in for the matcher
        /// (so named consumables match); that is "any", not a request for each one.
        /// </summary>
        private static List<ItemCategory> ExplicitCategories(ShoppingTourLine line)
        {
            var cats = line.Rule?.BaseRule?.Categories;
            if (cats == null || cats.Count == 0 || cats.Count >= AllCategoryCount) return new List<ItemCategory>();
            return cats;
        }

        private static bool WantsBlueprint(ShoppingTourLine line)
        {
            if (ExplicitCategories(line).Contains(ItemCategory.Blueprint)) return true;
            foreach (var t in line.NameContains) if (Contains(t, "blueprint")) return true;
            return false;
        }

        private static bool WantsShipBlueprintPiece(ShoppingTourLine line)
        {
            foreach (var t in line.NameContains)
            {
                if (Contains(t, "ship blueprint") || Contains(t, "blueprint piece")) return true;
            }
            return false;
        }

        /// <summary>Could this unlogged station's shops sell the line at all, from what is known about its facilities?</summary>
        internal static bool Plausible(ShoppingTourLine line, TourStation st) => Plausible(line, st, null);

        /// <summary>
        /// Could this unlogged station's shops sell the line at all? Mirrors the game's shop generator: blueprint and ship
        /// piece rules, then (with a known profile) which shops it has, its level and its guild against the builders the
        /// line names. Anything the profile does not cover stays plausible, so an unknown item is still scouted for.
        /// </summary>
        public static bool Plausible(ShoppingTourLine line, TourStation st, List<TourItemProfile> profiles)
        {
            if (WantsShipBlueprintPiece(line)) return st.CanSellShipBlueprintPieces;
            if (WantsBlueprint(line)) return st.CanSellCreditBlueprints;
            if (!st.ProfileKnown) return true;

            var r = line.Rule?.BaseRule;
            // A rolled item is at most one level above the station (the player's level cap can only lower it).
            if (r?.MinItemLevel != null && r.MinItemLevel.Value > st.Level + 1 && WantsEquipmentOnly(line)) return false;

            var matched = MatchProfiles(line, profiles);
            if (matched.Count == 0)
            {
                // No named builder known: equipment-only lines still need a shop that rolls equipment.
                return !WantsEquipmentOnly(line) || st.HasGeneralShop || st.HasMiningShop || st.HasSalvageShop;
            }
            foreach (var p in matched)
            {
                if (r != null && r.Sizes.Count > 0 && p.Size.HasValue && !r.Sizes.Contains(p.Size.Value)) continue;
                if (p.Rolled && r?.MinItemLevel != null && r.MinItemLevel.Value > st.Level + 1) continue;
                if (CanStock(p, st)) return true;
            }
            return false;
        }

        private static bool WantsEquipmentOnly(ShoppingTourLine line)
        {
            var r = line.Rule?.BaseRule;
            if (r == null) return false;
            var cats = ExplicitCategories(line);
            if (cats.Count == 0) return r.Categories.Count == 0 && !r.AnyCategoryWhenUnset;
            foreach (var c in cats) if (!ModuleInspector.IsEquipmentCategory(c)) return false;
            return true;
        }

        /// <summary>Profiles the line's item names refer to: names containing a term, else the longest names a term contains.</summary>
        internal static List<TourItemProfile> MatchProfiles(ShoppingTourLine line, List<TourItemProfile> profiles)
        {
            var result = new List<TourItemProfile>();
            if (profiles == null || profiles.Count == 0) return result;
            foreach (string term in line.NameContains)
            {
                if (string.IsNullOrWhiteSpace(term)) continue;
                bool direct = false;
                foreach (var p in profiles)
                {
                    if (Contains(p.Name, term) || Contains(p.Identifier, term))
                    {
                        direct = true;
                        if (!result.Contains(p)) result.Add(p);
                    }
                }
                if (direct) continue;
                // "Medium Missile Launcher Mk.XX" names a builder called "Medium Missile Launcher".
                int best = 0;
                foreach (var p in profiles)
                {
                    if (p.Name.Length > best && Contains(term, p.Name)) best = p.Name.Length;
                }
                if (best < 4) continue;
                foreach (var p in profiles)
                {
                    if (p.Name.Length == best && Contains(term, p.Name) && !result.Contains(p)) result.Add(p);
                }
            }
            return result;
        }

        /// <summary>Can this station's shop generator stock the profiled item (ignoring the random roll)?</summary>
        internal static bool CanStock(TourItemProfile p, TourStation st)
        {
            if (!string.IsNullOrEmpty(p.RequiredGuild) && !string.Equals(p.RequiredGuild, st.Guild, StringComparison.OrdinalIgnoreCase)) return false;
            if (p.MinStationLevel > 0 && st.Level < p.MinStationLevel) return false;
            bool shop = (p.GeneralShop && st.HasGeneralShop) || (p.MiningShop && st.HasMiningShop) || (p.SalvageShop && st.HasSalvageShop);
            if (!p.Rolled) return shop;

            // Rolled equipment: bounty guild shops keep only hardpoints, police guild shops drop them.
            if (st.Guild == "bounty" && !p.Hardpoint) return false;
            if (st.Guild == "police" && p.Hardpoint) return false;
            if (!p.AvailableForLevel(st.Level)) return false;
            if (shop) return true;
            // Salvage shops also roll a few blank general-shop items from level 15.
            return p.GeneralShop && st.HasSalvageShop && st.Level >= 15;
        }

        /// <summary>ECHO saw an item at this station on an earlier visit that this line would want.</summary>
        internal static bool SeenBefore(ShoppingTourLine line, TourStation st)
        {
            var cats = line.Rule?.BaseRule?.Categories;
            var excludes = line.Rule?.BaseRule?.NameExcludes;
            foreach (var seen in st.Sightings)
            {
                if (cats != null && cats.Count > 0 && !cats.Contains(seen.Category)) continue;
                bool named = line.NameContains.Count == 0;
                foreach (var t in line.NameContains)
                {
                    if (Contains(seen.DisplayName, t) || Contains(seen.Identifier, t)) { named = true; break; }
                }
                if (!named) continue;
                bool excluded = false;
                if (excludes != null)
                {
                    foreach (var x in excludes) if (Contains(seen.DisplayName, x)) { excluded = true; break; }
                }
                if (!excluded) return true;
            }
            return false;
        }

        private static void AddScoutStops(ShoppingTourSpec spec, TourCatalog catalog, List<TourStation> stations, List<int> lines,
            string position, int maxStops, TourPlan plan)
        {
            var candidates = new List<(TourStation St, bool Seen, List<int> Lines)>();
            foreach (var st in stations)
            {
                if (st.Logged) continue;
                if (catalog.Hops(catalog.StartSystemId, st.SystemId) == int.MaxValue) continue;
                var fits = new List<int>();
                bool seen = false;
                foreach (int li in lines)
                {
                    if (!Plausible(spec.Lines[li], st, catalog.ItemProfiles)) continue;
                    fits.Add(li);
                    if (SeenBefore(spec.Lines[li], st)) seen = true;
                }
                if (fits.Count > 0) candidates.Add((st, seen, fits));
            }
            if (candidates.Count == 0) return;

            // Best leads first: seen a matching item here before, then nearest to the start, then by id.
            candidates.Sort((a, b) =>
            {
                int c = (a.Seen ? 0 : 1).CompareTo(b.Seen ? 0 : 1);
                if (c != 0) return c;
                c = a.St.JumpsFromStart.CompareTo(b.St.JumpsFromStart);
                return c != 0 ? c : string.CompareOrdinal(a.St.Id, b.St.Id);
            });
            if (candidates.Count > maxStops) candidates.RemoveRange(maxStops, candidates.Count - maxStops);

            var order = OrderRoute(position, candidates.ConvertAll(c => c.St), catalog.Hops);
            string at = position;
            foreach (var st in order)
            {
                var c = candidates.Find(x => ReferenceEquals(x.St, st));
                plan.Stops.Add(new PlannedStop
                {
                    Station = st,
                    LegJumps = catalog.Hops(at, st.SystemId),
                    IsScout = true,
                    ScoutLines = c.Lines,
                    SeenBefore = c.Seen
                });
                at = st.SystemId;
            }
        }

        public const int MaxEnRoutePerLeg = 3;

        /// <summary>
        /// Before each planned stop that needs travel, adds unlogged stations that lie on a shortest path there (no extra
        /// jumps) and could sell a line still planned further along. ECHO checks them on the way; anything they sell at
        /// or below the planned price saves the later purchase, and a planned stop with nothing left to buy is skipped.
        /// </summary>
        private static void AddEnRouteScouts(ShoppingTourSpec spec, TourCatalog catalog, List<TourStation> stations, TourPlan plan, int budget)
        {
            if (budget <= 0 || plan.Stops.Count == 0) return;
            var taken = new HashSet<TourStation>();
            foreach (var s in plan.Stops) taken.Add(s.Station);

            var result = new List<PlannedStop>();
            string prev = catalog.StartSystemId;
            for (int i = 0; i < plan.Stops.Count; i++)
            {
                var stop = plan.Stops[i];
                int leg = stop.Station == null ? int.MaxValue : catalog.Hops(prev, stop.Station.SystemId);
                if (!stop.IsScout && budget > 0 && leg > 0 && leg != int.MaxValue)
                {
                    // Lowest planned unit price per line from here on: an en-route buy must not cost more than what it replaces.
                    var maxPrice = new Dictionary<int, long>();
                    for (int j = i; j < plan.Stops.Count; j++)
                    {
                        if (plan.Stops[j].IsScout) continue;
                        foreach (var p in plan.Stops[j].Purchases)
                        {
                            if (!maxPrice.TryGetValue(p.LineIndex, out long cur) || p.UnitCost < cur) maxPrice[p.LineIndex] = p.UnitCost;
                        }
                    }

                    var candidates = new List<(TourStation St, int FromPrev, bool Seen, List<int> Lines)>();
                    foreach (var st in stations)
                    {
                        if (st.Logged || taken.Contains(st)) continue;
                        int a = catalog.Hops(prev, st.SystemId);
                        int b = catalog.Hops(st.SystemId, stop.Station.SystemId);
                        if (a == int.MaxValue || b == int.MaxValue || b == 0 || a + b > leg) continue;
                        var fits = new List<int>();
                        bool seen = false;
                        foreach (int li in maxPrice.Keys)
                        {
                            if (!Plausible(spec.Lines[li], st, catalog.ItemProfiles)) continue;
                            fits.Add(li);
                            if (SeenBefore(spec.Lines[li], st)) seen = true;
                        }
                        if (fits.Count > 0)
                        {
                            fits.Sort();
                            candidates.Add((st, a, seen, fits));
                        }
                    }
                    // Best leads first, then nearest; keep a few per leg, then visit them in path order.
                    candidates.Sort((x, y) =>
                    {
                        int c = (x.Seen ? 0 : 1).CompareTo(y.Seen ? 0 : 1);
                        if (c != 0) return c;
                        c = x.FromPrev.CompareTo(y.FromPrev);
                        return c != 0 ? c : string.CompareOrdinal(x.St.Id, y.St.Id);
                    });
                    int keep = Math.Min(Math.Min(MaxEnRoutePerLeg, budget), candidates.Count);
                    candidates.RemoveRange(keep, candidates.Count - keep);
                    candidates.Sort((x, y) =>
                    {
                        int c = x.FromPrev.CompareTo(y.FromPrev);
                        return c != 0 ? c : string.CompareOrdinal(x.St.Id, y.St.Id);
                    });
                    foreach (var c in candidates)
                    {
                        var prices = new Dictionary<int, long>();
                        foreach (int li in c.Lines) prices[li] = maxPrice[li];
                        result.Add(new PlannedStop
                        {
                            Station = c.St,
                            IsScout = true,
                            EnRoute = true,
                            ScoutLines = c.Lines,
                            SeenBefore = c.Seen,
                            MaxUnitPrice = prices
                        });
                        taken.Add(c.St);
                        budget--;
                    }
                }
                result.Add(stop);
                if (stop.Station != null) prev = stop.Station.SystemId;
            }

            string at = catalog.StartSystemId;
            foreach (var s in result)
            {
                s.LegJumps = catalog.Hops(at, s.Station.SystemId);
                at = s.Station.SystemId;
            }
            plan.Stops.Clear();
            plan.Stops.AddRange(result);
        }

        /// <summary>
        /// Short open route from <paramref name="start"/> through every station, by jump count: nearest-neighbour, then
        /// 2-opt until no segment reversal shortens it. Not guaranteed optimal, but close for the handful of stops a
        /// tour visits, and O(n^2) per pass instead of the factorial cost of an exact travelling-salesman search.
        /// </summary>
        public static List<TourStation> OrderRoute(string start, List<TourStation> stops, Func<string, string, int> hops)
        {
            var left = new List<TourStation>(stops);
            var route = new List<TourStation>();
            string at = start;
            while (left.Count > 0)
            {
                TourStation best = null;
                long bestCost = long.MaxValue;
                foreach (var st in left)
                {
                    long c = Cost(hops, at, st.SystemId);
                    if (best == null || c < bestCost || (c == bestCost && string.CompareOrdinal(st.Id, best.Id) < 0))
                    {
                        best = st;
                        bestCost = c;
                    }
                }
                route.Add(best);
                left.Remove(best);
                at = best.SystemId;
            }

            for (int pass = 0; pass < 50; pass++)
            {
                bool improved = false;
                for (int i = 0; i < route.Count - 1; i++)
                {
                    for (int j = i + 1; j < route.Count; j++)
                    {
                        string before = i == 0 ? start : route[i - 1].SystemId;
                        string after = j + 1 < route.Count ? route[j + 1].SystemId : null;
                        long oldCost = Cost(hops, before, route[i].SystemId) + (after == null ? 0 : Cost(hops, route[j].SystemId, after));
                        long newCost = Cost(hops, before, route[j].SystemId) + (after == null ? 0 : Cost(hops, route[i].SystemId, after));
                        if (newCost < oldCost)
                        {
                            route.Reverse(i, j - i + 1);
                            improved = true;
                        }
                    }
                }
                if (!improved) break;
            }
            return route;
        }

        private static long Cost(Func<string, string, int> hops, string a, string b)
        {
            int h = hops(a, b);
            return h == int.MaxValue ? 1_000_000L : h;
        }

        private static bool IsScouted(TourPlan plan, int lineIndex)
        {
            foreach (var s in plan.Stops) if (s.IsScout && !s.EnRoute && s.ScoutLines.Contains(lineIndex)) return true;
            return false;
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
            => !string.IsNullOrEmpty(source) && !string.IsNullOrEmpty(value) && AutoFavoriteRule.LooseContains(source, value);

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
                    { "scout", stop.IsScout },
                    { "seenBefore", stop.SeenBefore },
                    { "enRoute", stop.EnRoute },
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
                { "scoutStops", plan.ScoutStopCount },
                { "enRouteStops", plan.EnRouteStopCount },
                { "stops", stops },
                { "lines", lines },
                { "warnings", warnings }
            };
        }
    }
}

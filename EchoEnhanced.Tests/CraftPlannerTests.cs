using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using EchoEnhanced.CraftPlanner;
using Xunit;

namespace EchoEnhanced.Tests;

public sealed class CraftPlannerTests
{
    // ------------------------------------------------------------------ fixtures

    private const string Forge = "forge";
    private const string Refinery = "refinery";
    private const string Refinery2 = "refinery2";
    private const string Outpost = "outpost";
    private const string Npc = "npc";

    /// <summary>Jumps from each site to every other site (symmetric, fixture only).</summary>
    private static readonly IReadOnlyDictionary<string, int> JumpsFromForge = new Dictionary<string, int>
    {
        [Forge] = 0, [Refinery] = 1, [Refinery2] = 3, [Outpost] = 2, [Npc] = 4, ["forge2"] = 1
    };

    private static PlanTransportQuote FixtureQuote(string src, string dst, double m3)
    {
        if (!JumpsFromForge.TryGetValue(src, out int a) || !JumpsFromForge.TryGetValue(dst, out int b))
            return PlanTransportQuote.Fail("unreachable");
        int jumps = Math.Abs(a - b);
        // Same shape as the game's CargoRoute fee/time: base + per jump + per m³.
        return new PlanTransportQuote
        {
            Ok = true,
            Jumps = jumps,
            Fee = (long)Math.Ceiling(500 + 500 * jumps + 0.4 * m3),
            Seconds = 60 + 60 * jumps + 0.03 * m3
        };
    }

    private static PlanSite Site(string id, PlanSiteKind kind, double craft = 0, double refine = 0, int freeSlots = 2)
        => new PlanSite { Id = id, Name = id.ToUpperInvariant(), SystemName = "Sys-" + id, Kind = kind, CraftSpeed = craft, RefineSpeed = refine, RefineYield = 1.25, FeeShare = 0.5, FreeJobSlots = freeSlots };

    private static CraftPlanInput Input(string target, int qty = 1)
    {
        var input = new CraftPlanInput
        {
            TargetRecipeId = target,
            Quantity = qty,
            ForgeSiteId = Forge,
            Quote = FixtureQuote,
            Limits = new PlanLimits { Credits = 10_000_000, CreditReserve = 100_000, MaxDepth = 8, MaxNodes = 200 }
        };
        input.Sites.Add(Site(Forge, PlanSiteKind.SelectedForge, craft: 1.0));
        input.Sites.Add(Site(Outpost, PlanSiteKind.Outpost));
        input.Sites.Add(Site(Npc, PlanSiteKind.NpcStation));
        foreach (var id in new[] { "T", "B1", "B2", "P", "Q", "A", "B", "CanTi", "CanSi", "OreX", "OreY", "Gadget" })
        {
            input.Items[id] = new PlanItem { Id = id, Name = id, M3 = 1.0, IsCanister = id.StartsWith("Can", StringComparison.Ordinal) };
        }
        return input;
    }

    private static PlanRecipe Recipe(string id, string output = null, int outCount = 1, bool unlocked = true,
        (string Id, int Count)[] items = null, (string Id, double Amount)[] mats = null, double seconds = 10, long cost = 100)
    {
        var r = new PlanRecipe
        {
            Id = id, ParentId = id, Name = id, ResultName = id, Rarity = "Standard", Level = 10,
            Unlocked = unlocked, CraftSeconds = seconds, CraftCost = cost
        };
        if (output != null) r.Outputs.Add(new PlanItemQty(output, outCount));
        foreach (var (iid, c) in items ?? Array.Empty<(string, int)>()) r.ItemInputs.Add(new PlanItemQty(iid, c));
        foreach (var (mid, a) in mats ?? Array.Empty<(string, double)>()) r.MaterialInputs.Add(new PlanMaterialInput(mid, a));
        return r;
    }

    private static PlanStockLot Lot(string site, string item, int count, PlanStockKind kind = PlanStockKind.AtForge, string location = "Station storage", string reason = "")
        => new PlanStockLot { SiteId = site, ItemId = item, Count = count, Kind = kind, Location = location, Reason = reason };

    private static PlanLine Line(CraftPlan plan, string item) => plan.Lines.Single(l => l.ItemId == item);

    /// <summary>
    /// The issue's hypothetical: two branches need three and two of the same part. One part is in stock and each craft
    /// yields three. Two cycles run, five parts are used and two are left over.
    /// </summary>
    private static CraftPlanInput SharedPartFixture(int qty = 1)
    {
        var input = Input("Target", qty);
        input.Recipes.Add(Recipe("Target", items: new[] { ("B1", 1), ("B2", 1) }, seconds: 60, cost: 1000));
        input.Recipes.Add(Recipe("RB1", "B1", items: new[] { ("P", 3) }));
        input.Recipes.Add(Recipe("RB2", "B2", items: new[] { ("P", 2) }));
        input.Recipes.Add(Recipe("RP", "P", outCount: 3));
        input.Stock.Add(Lot(Forge, "P", 1));
        return input;
    }

    // ------------------------------------------------------------------ shared inputs, rounding, surplus

    [Fact]
    public void SharedInputs_AreCombinedBeforeRounding()
    {
        var plan = CraftPlanCalculator.Plan(SharedPartFixture());

        Assert.True(plan.Ok, plan.Message);
        Assert.True(plan.Feasible, plan.Message);
        var p = Line(plan, "P");
        Assert.Equal(5, p.Required);
        Assert.Equal(1, p.FromForgeStock);
        Assert.Equal(4, p.Produced);
        Assert.Equal(2, p.Leftover);
        var step = plan.Steps.Single(s => s.ProducerId == "RP");
        Assert.Equal(2, step.Cycles); // one combined job, not one per branch
        Assert.Equal(6, step.Outputs.Single(o => o.ItemId == "P").Count);
    }

    [Fact]
    public void QuantityN_ScalesSharedDemandAndCycleRounding()
    {
        var plan = CraftPlanCalculator.Plan(SharedPartFixture(qty: 3));

        Assert.True(plan.Feasible, plan.Message);
        Assert.Equal(3, plan.Target.Quantity);
        var p = Line(plan, "P");
        Assert.Equal(15, p.Required);
        Assert.Equal(14, p.Produced);
        Assert.Equal(5, plan.Steps.Single(s => s.ProducerId == "RP").Cycles); // ceil(14 / 3)
        Assert.Equal(1, p.Leftover);
        Assert.Equal(3, plan.Steps.Single(s => s.ProducerId == "RB1").Cycles);
        var final = plan.Steps.Last();
        Assert.Equal(PlanStepKind.Final, final.Kind);
        Assert.Equal(3, final.Cycles);
        Assert.Equal(CraftPlanCalculator.FeePerUnit(1000, 0.5) * 3, final.Fee);
    }

    [Fact]
    public void Canisters_RoundUpPerBatch_NotPerCraft()
    {
        var input = Input("Target", qty: 3);
        input.Recipes.Add(Recipe("Target", mats: new[] { ("CanTi", 0.4) }));
        input.Stock.Add(Lot(Forge, "CanTi", 10));

        var plan = CraftPlanCalculator.Plan(input);

        Assert.True(plan.Feasible, plan.Message);
        Assert.Equal(2, Line(plan, "CanTi").Required); // ceil(0.4 * 3) = 2, not 3 x ceil(0.4)
        Assert.Equal(2, plan.Steps.Last().Inputs.Single(i => i.ItemId == "CanTi").Count);
    }

    [Fact]
    public void OreYield_UsesSiteBonusPendingFractionsAndWholeCanisters()
    {
        var input = Input("Target");
        input.Recipes.Add(Recipe("Target", mats: new[] { ("CanTi", 2.0) }));
        var refinery = Site(Refinery, PlanSiteKind.Refinery, refine: 2.0);
        refinery.PendingYield["CanTi"] = 0.2;
        input.Sites.Add(refinery);
        input.Ores.Add(new PlanOre
        {
            ItemId = "OreX", Name = "OreX", RefineSeconds = 30, RefineCost = 40,
            Products = { new PlanOreProduct("CanTi", 0.6), new PlanOreProduct("CanSi", 0.5) }
        });
        input.Stock.Add(Lot(Refinery, "OreX", 50, PlanStockKind.Remote));

        var plan = CraftPlanCalculator.Plan(input);

        Assert.True(plan.Feasible, plan.Message);
        var refine = plan.Steps.Single(s => s.Kind == PlanStepKind.Refine);
        // 0.6 x 1.25 = 0.75 per ore; (2 - 0.2) / 0.75 = 2.4 -> 3 ore; floor(0.2 + 2.25) = 2 canisters.
        Assert.Equal(3, refine.Cycles);
        Assert.Equal(Refinery, refine.SiteId);
        Assert.Equal(3, Line(plan, "OreX").FromSiteStock); // ore already at the refinery: no freight for it
        Assert.Empty(plan.Pulls);
        Assert.Equal(2, Line(plan, "CanTi").Produced);
        // Co-product: floor(3 x 0.5 x 1.25) = 1 Silicon canister left over.
        Assert.Equal(1, plan.Lines.Single(l => l.ItemId == "CanSi").Leftover);
        Assert.Equal(90.0 / 2.0, refine.DurationSeconds, 3); // 3 ore x 30 s / speed 2
        Assert.True(refine.TransportSeconds > 0);
        Assert.Contains(plan.Unknowns, u => u.Contains("station storage", StringComparison.Ordinal));
    }

    [Fact]
    public void Surplus_FromCoProducts_CarriesForwardToOtherDemand()
    {
        var input = Input("Target");
        input.Recipes.Add(Recipe("Target", mats: new[] { ("CanTi", 3.0), ("CanSi", 1.0) }));
        input.Sites.Add(Site(Refinery, PlanSiteKind.Refinery, refine: 1.0));
        input.Ores.Add(new PlanOre
        {
            ItemId = "OreX", Name = "OreX", RefineSeconds = 10, RefineCost = 10,
            Products = { new PlanOreProduct("CanTi", 0.8), new PlanOreProduct("CanSi", 0.4) }
        });
        input.Stock.Add(Lot(Refinery, "OreX", 100, PlanStockKind.Remote));

        var plan = CraftPlanCalculator.Plan(input);

        Assert.True(plan.Feasible, plan.Message);
        var refine = plan.Steps.Single(s => s.Kind == PlanStepKind.Refine); // one shared refine job
        Assert.Equal(3, refine.Cycles); // 3 x 0.8 x 1.25 = 3 Ti; Si comes along as 3 x 0.4 x 1.25 = 1.5 -> 1
        var si = Line(plan, "CanSi");
        Assert.Equal(1, si.Required);
        Assert.Equal(1, si.FromSurplus + si.Produced);
        Assert.Equal(0, si.Missing);
    }

    // ------------------------------------------------------------------ cycles, bounds, locked, missing

    [Fact]
    public void Cycle_IsDetectedAndReportedWithPath()
    {
        var input = Input("Target");
        input.Recipes.Add(Recipe("Target", items: new[] { ("A", 1) }));
        input.Recipes.Add(Recipe("RA", "A", items: new[] { ("B", 1) }));
        input.Recipes.Add(Recipe("RB", "B", items: new[] { ("A", 1) }));

        var plan = CraftPlanCalculator.Plan(input);

        Assert.True(plan.Ok, plan.Message);
        Assert.False(plan.Feasible);
        var shortage = Assert.Single(plan.Shortages);
        Assert.Equal("B", shortage.ItemId);
        Assert.Equal(ShortageReason.Cycle, shortage.Reason);
        Assert.Equal(1, shortage.Missing);
        Assert.Equal(new[] { "Target (Standard, L10)", "A", "B" }, shortage.Path);
    }

    [Fact]
    public void ExpansionBound_StopsDeepChains()
    {
        var input = Input("Target");
        input.Limits.MaxDepth = 3;
        input.Recipes.Add(Recipe("Target", items: new[] { ("I1", 1) }));
        for (int i = 1; i <= 10; i++)
        {
            input.Items["I" + i] = new PlanItem { Id = "I" + i, Name = "I" + i, M3 = 1 };
            input.Recipes.Add(Recipe("R" + i, "I" + i, items: new[] { ("I" + (i + 1), 1) }));
        }
        input.Items["I11"] = new PlanItem { Id = "I11", Name = "I11", M3 = 1 };

        var plan = CraftPlanCalculator.Plan(input);

        Assert.True(plan.Ok, plan.Message);
        var shortage = Assert.Single(plan.Shortages);
        Assert.Equal(ShortageReason.ExpansionBound, shortage.Reason);
        Assert.Equal("I4", shortage.ItemId);
        Assert.Equal(5, shortage.Path.Count); // Target > I1 > I2 > I3 > I4
        Assert.Contains("MaxExpansionDepth", shortage.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void LockedRecipe_IsReportedNotBought()
    {
        var input = Input("Target");
        input.Recipes.Add(Recipe("Target", items: new[] { ("Q", 4) }));
        input.Recipes.Add(Recipe("RQ", "Q", unlocked: false));
        input.Stock.Add(Lot(Forge, "Q", 1));

        var plan = CraftPlanCalculator.Plan(input);

        var shortage = Assert.Single(plan.Shortages);
        Assert.Equal(ShortageReason.LockedRecipe, shortage.Reason);
        Assert.Equal(3, shortage.Missing);
        Assert.Equal(new[] { "Target (Standard, L10)", "Q" }, shortage.Path);
        Assert.DoesNotContain(plan.Steps, s => s.ProducerId == "RQ");
    }

    [Fact]
    public void LockedTargetVariant_IsAShortageNotARaritySubstitution()
    {
        var input = Input("Target");
        var locked = Recipe("Target", items: new[] { ("P", 1) }, unlocked: false);
        locked.Rarity = "Exotic";
        input.Recipes.Add(locked);
        var open = Recipe("Target_Std", items: new[] { ("P", 1) });
        open.ParentId = "Target";
        input.Recipes.Add(open);
        input.Stock.Add(Lot(Forge, "P", 5));

        var plan = CraftPlanCalculator.Plan(input);

        Assert.True(plan.Ok);
        Assert.False(plan.Feasible);
        Assert.Equal("Target", plan.Target.RecipeId);
        Assert.Equal("Exotic", plan.Target.Rarity);
        Assert.Equal(ShortageReason.LockedRecipe, Assert.Single(plan.Shortages).Reason);
    }

    [Fact]
    public void MissingRecipeOrForge_GivesReadableMessage()
    {
        var input = Input("NoSuchRecipe");
        var plan = CraftPlanCalculator.Plan(input);
        Assert.False(plan.Ok);
        Assert.Contains("NoSuchRecipe", plan.Message, StringComparison.Ordinal);
        Assert.Contains("not found", plan.Message, StringComparison.Ordinal);

        input = SharedPartFixture();
        input.ForgeSiteId = "elsewhere";
        plan = CraftPlanCalculator.Plan(input);
        Assert.False(plan.Ok);
        Assert.Contains("not one of your outposts", plan.Message, StringComparison.Ordinal);

        input = SharedPartFixture();
        input.Quantity = 0;
        Assert.False(CraftPlanCalculator.Plan(input).Ok);
        Assert.False(CraftPlanCalculator.Plan(null).Ok);
    }

    [Fact]
    public void RawInputWithoutProducer_IsAShortage()
    {
        var input = Input("Target");
        input.Recipes.Add(Recipe("Target", items: new[] { ("Gadget", 2) }));

        var plan = CraftPlanCalculator.Plan(input);

        var shortage = Assert.Single(plan.Shortages);
        Assert.Equal(ShortageReason.RawInputUnavailable, shortage.Reason);
        Assert.Equal(2, shortage.Missing);
        Assert.Contains("out of scope", shortage.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void OreStepWithoutOwnedRefinery_IsANoSiteShortage()
    {
        var input = Input("Target");
        input.Recipes.Add(Recipe("Target", mats: new[] { ("CanTi", 1.0) }));
        input.Ores.Add(new PlanOre { ItemId = "OreX", Name = "OreX", RefineSeconds = 10, Products = { new PlanOreProduct("CanTi", 1.0) } });

        var plan = CraftPlanCalculator.Plan(input);

        var shortage = Assert.Single(plan.Shortages);
        Assert.Equal(ShortageReason.NoSite, shortage.Reason);
        Assert.Equal("CanTi", shortage.ItemId);
    }

    // ------------------------------------------------------------------ ambiguity

    [Fact]
    public void AmbiguousProducers_ListAllCandidatesWithOneDefault()
    {
        var input = Input("Target");
        input.Recipes.Add(Recipe("Target", items: new[] { ("P", 2) }));
        input.Recipes.Add(Recipe("RP_b", "P", outCount: 1));
        input.Recipes.Add(Recipe("RP_a", "P", outCount: 2));
        input.Recipes.Add(Recipe("RP_locked", "P", outCount: 5, unlocked: false));

        var plan = CraftPlanCalculator.Plan(input);

        Assert.True(plan.Feasible, plan.Message);
        var amb = Assert.Single(plan.Ambiguities);
        Assert.Equal("P", amb.ItemId);
        Assert.Equal(3, amb.Candidates.Count);
        var def = Assert.Single(amb.Candidates, c => c.Default);
        Assert.Equal("RP_a", def.Id); // unlocked, then larger yield, then id
        Assert.True(amb.Candidates.Single(c => c.Id == "RP_locked").Locked);
    }

    [Fact]
    public void AmbiguousRefinerySites_PreferTheOneHoldingTheOre()
    {
        var input = Input("Target");
        input.Recipes.Add(Recipe("Target", mats: new[] { ("CanTi", 2.0) }));
        input.Sites.Add(Site(Refinery, PlanSiteKind.Refinery, refine: 4.0));   // nearer and faster, no ore
        input.Sites.Add(Site(Refinery2, PlanSiteKind.Refinery, refine: 1.0));  // holds the ore
        input.Ores.Add(new PlanOre { ItemId = "OreX", Name = "OreX", RefineSeconds = 10, Products = { new PlanOreProduct("CanTi", 1.0) } });
        input.Stock.Add(Lot(Refinery2, "OreX", 20, PlanStockKind.Remote));

        var plan = CraftPlanCalculator.Plan(input);

        var refine = plan.Steps.Single(s => s.Kind == PlanStepKind.Refine);
        Assert.Equal(Refinery2, refine.SiteId);
        Assert.Equal(2, refine.SiteOptions.Count);
        Assert.Single(refine.SiteOptions, o => o.Default);
        Assert.True(refine.SiteOptions.Single(o => o.Default).Local);
    }

    [Fact]
    public void CraftSteps_DefaultToTheSelectedForge_AndListOtherForges()
    {
        var input = SharedPartFixture();
        input.Sites.Add(Site("forge2", PlanSiteKind.Forge, craft: 3.0));

        var plan = CraftPlanCalculator.Plan(input);

        var step = plan.Steps.Single(s => s.ProducerId == "RP");
        Assert.Equal(Forge, step.SiteId);
        Assert.Equal(2, step.SiteOptions.Count);
        Assert.True(step.SiteOptions.Single(o => o.Default).Local);
        Assert.Contains(step.SiteOptions, o => o.SiteId == "forge2" && !o.Default);
    }

    // ------------------------------------------------------------------ stock, Global Depots quotes

    [Fact]
    public void StockIsCountedOncePerPhysicalInventory()
    {
        var input = Input("Target");
        input.Recipes.Add(Recipe("Target", items: new[] { ("B1", 1), ("B2", 1) }));
        input.Recipes.Add(Recipe("RB1", "B1", items: new[] { ("P", 3) }));
        input.Recipes.Add(Recipe("RB2", "B2", items: new[] { ("P", 3) }));
        input.Stock.Add(Lot(Forge, "P", 4)); // both branches see the same 4, not 4 each

        var plan = CraftPlanCalculator.Plan(input);

        var p = Line(plan, "P");
        Assert.Equal(6, p.Required);
        Assert.Equal(4, p.FromForgeStock);
        Assert.Equal(2, p.Missing);
    }

    [Fact]
    public void SupplyDepotStock_IsUsedWithoutFreight()
    {
        var input = Input("Target");
        input.Recipes.Add(Recipe("Target", items: new[] { ("P", 5) }));
        input.Stock.Add(Lot(Forge, "P", 2));
        input.Stock.Add(new PlanStockLot { SiteId = "depot", ItemId = "P", Count = 10, Kind = PlanStockKind.SupplyDepot, Location = "Supply depot", ReadySeconds = 120 });

        var plan = CraftPlanCalculator.Plan(input);

        var p = Line(plan, "P");
        Assert.Equal(2, p.FromForgeStock);
        Assert.Equal(3, p.FromSupplyDepot);
        Assert.Empty(plan.Pulls);
        Assert.Equal(120, p.ReadySeconds, 3);
    }

    [Fact]
    public void GlobalDepotsQuote_PullsNearestSourceFirstAndSumsFees()
    {
        var input = Input("Target");
        input.Recipes.Add(Recipe("Target", items: new[] { ("Gadget", 6) }));
        input.Stock.Add(Lot(Npc, "Gadget", 10, PlanStockKind.Remote));
        input.Stock.Add(Lot(Outpost, "Gadget", 4, PlanStockKind.Remote));

        var plan = CraftPlanCalculator.Plan(input);

        Assert.True(plan.Feasible, plan.Message);
        Assert.Equal(6, Line(plan, "Gadget").FromGlobalDepots);
        Assert.Equal(2, plan.Pulls.Count);
        var first = plan.Pulls.Single(p => p.SourceSiteId == Outpost);
        Assert.Equal(4, first.Items.Single().Count);
        Assert.Equal(2, first.Jumps);
        Assert.Equal(FixtureQuote(Outpost, Forge, 4).Fee, first.Fee);
        Assert.Equal(2, plan.Pulls.Single(p => p.SourceSiteId == Npc).Items.Single().Count);
        Assert.Equal("NPC station", plan.Pulls.Single(p => p.SourceSiteId == Npc).SourceKind);
        Assert.Equal(plan.Pulls.Sum(p => p.Fee), plan.Totals.FreightFees);
    }

    [Fact]
    public void GlobalDepotsLimits_RejectFarSourcesAsUnreachable()
    {
        var input = Input("Target");
        input.Limits.MaxJumps = 1;
        input.Recipes.Add(Recipe("Target", items: new[] { ("Gadget", 3) }));
        input.Stock.Add(Lot(Outpost, "Gadget", 10, PlanStockKind.Remote));

        var plan = CraftPlanCalculator.Plan(input);

        Assert.Empty(plan.Pulls);
        var shortage = Assert.Single(plan.Shortages);
        Assert.Equal(ShortageReason.Unreachable, shortage.Reason);
        Assert.Contains("jump", shortage.Detail, StringComparison.Ordinal);
        Assert.Single(plan.RejectedSources);
    }

    [Fact]
    public void GlobalDepotsLimits_FeeCapAndReserveCanTakePartOfAStack()
    {
        var input = Input("Target");
        input.Recipes.Add(Recipe("Target", items: new[] { ("Gadget", 5) }));
        input.Items["Gadget"].M3 = 10;
        input.Limits.MaxFeePerLeg = FixtureQuote(Outpost, Forge, 30).Fee; // fits exactly three 10 m³ units
        input.Stock.Add(Lot(Outpost, "Gadget", 10, PlanStockKind.Remote));

        var plan = CraftPlanCalculator.Plan(input);

        Assert.Equal(3, plan.Pulls.Single().Items.Single().Count);
        Assert.Equal(2, Assert.Single(plan.Shortages).Missing);

        input = Input("Target");
        input.Recipes.Add(Recipe("Target", items: new[] { ("Gadget", 2) }));
        input.Stock.Add(Lot(Outpost, "Gadget", 10, PlanStockKind.Remote));
        input.Limits.Credits = 100_500; // reserve 100,000 leaves 500: no leg fits
        plan = CraftPlanCalculator.Plan(input);
        Assert.Empty(plan.Pulls);
        Assert.Contains("reserve", Assert.Single(plan.Shortages).Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void PresentButNotShippable_IsListedButOnlyCountedAtTheForge()
    {
        var input = Input("Target");
        input.Recipes.Add(Recipe("Target", items: new[] { ("Gadget", 5) }));
        input.Stock.Add(Lot(Forge, "Gadget", 2, PlanStockKind.AtForge, "Docked hold")); // at the Forge: counts
        input.Stock.Add(Lot(Outpost, "Gadget", 4, PlanStockKind.NotShippable, "Kept by stock rules", "kept by the outpost's keep rules"));
        input.Stock.Add(Lot(Npc, "Gadget", 7, PlanStockKind.NotShippable, "Docked hold", "cargo in a docked ship's hold"));

        var plan = CraftPlanCalculator.Plan(input);

        var line = Line(plan, "Gadget");
        Assert.Equal(2, line.FromForgeStock);
        Assert.Equal(0, line.FromGlobalDepots);
        Assert.Equal(11, line.NotShippableElsewhere);
        Assert.Empty(plan.Pulls); // never a Global Depots source
        Assert.Equal(2, plan.NotShippable.Count);
        var shortage = Assert.Single(plan.Shortages);
        Assert.Equal(3, shortage.Missing);
        Assert.Contains("not shippable (move manually)", shortage.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void UnshippableItem_IsNeverQuotedEvenAsRemoteStock()
    {
        var input = Input("Target");
        input.Items["Gadget"].Shippable = false;
        input.Recipes.Add(Recipe("Target", items: new[] { ("Gadget", 1) }));
        input.Stock.Add(Lot(Outpost, "Gadget", 3, PlanStockKind.Remote));

        var plan = CraftPlanCalculator.Plan(input);

        Assert.Empty(plan.Pulls);
        Assert.Single(plan.Shortages);
    }

    // ------------------------------------------------------------------ read-only guarantees and surfaces

    [Fact]
    public void Planning_DoesNotMutateInputStock()
    {
        var input = SharedPartFixture();
        input.Stock.Add(Lot(Outpost, "P", 9, PlanStockKind.Remote));
        var before = input.Stock.Select(l => l.Count).ToList();

        CraftPlanCalculator.Plan(input);
        CraftPlanCalculator.Plan(input);

        Assert.Equal(before, input.Stock.Select(l => l.Count).ToList());
    }

    [Fact]
    public void ThrowingQuote_IsReportedNotThrown()
    {
        var input = Input("Target");
        input.Recipes.Add(Recipe("Target", items: new[] { ("Gadget", 1) }));
        input.Stock.Add(Lot(Outpost, "Gadget", 3, PlanStockKind.Remote));
        input.Quote = (_, _, _) => throw new InvalidOperationException("boom");

        var plan = CraftPlanCalculator.Plan(input);

        Assert.True(plan.Ok);
        Assert.Contains("boom", Assert.Single(plan.Shortages).Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void Summary_HasHeadlineShortagesAndTotalsOnly()
    {
        var input = Input("Target");
        input.Recipes.Add(Recipe("Target", items: new[] { ("Gadget", 2), ("P", 1) }));
        input.Stock.Add(Lot(Forge, "P", 1));

        var plan = CraftPlanCalculator.Plan(input);
        var lines = CraftPlanText.SummaryLines(plan);

        Assert.StartsWith("1x Target (Standard, L10) at FORGE: 1 shortage(s)", lines[0], StringComparison.Ordinal);
        Assert.Contains(lines, l => l.StartsWith("- 2x Gadget (raw input unavailable)", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.StartsWith("Craft ", StringComparison.Ordinal));
        Assert.DoesNotContain(lines, l => l.Contains(" P ", StringComparison.Ordinal));
        Assert.Equal("1h 05m", CraftPlanText.Duration(3900));
    }

    [Fact]
    public void PlannerCore_ReferencesNoGameOrUnityTypes()
    {
        var asm = typeof(CraftPlanCalculator).Assembly;
        var offenders = new List<string>();
        var coreTypes = asm.GetTypes().Where(t => t.Namespace == "EchoEnhanced.CraftPlanner").ToList();
        Assert.Contains(typeof(CraftPlanCalculator), coreTypes);
        Assert.Contains(typeof(CraftPlanText), coreTypes);
        foreach (var type in coreTypes)
        {
            const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
            var used = new List<Type> { type.BaseType };
            used.AddRange(type.GetInterfaces());
            used.AddRange(type.GetFields(all).Select(f => f.FieldType));
            used.AddRange(type.GetProperties(all).Select(p => p.PropertyType));
            foreach (var m in type.GetMethods(all))
            {
                used.Add(m.ReturnType);
                used.AddRange(m.GetParameters().Select(p => p.ParameterType));
            }
            foreach (var t in used.Where(t => t != null).SelectMany(Flatten))
            {
                string a = t.Assembly.GetName().Name ?? string.Empty;
                if (a.StartsWith("Assembly-CSharp", StringComparison.Ordinal) || a.StartsWith("UnityEngine", StringComparison.Ordinal) || a == "EchoMonitor" || a.StartsWith("BepInEx", StringComparison.Ordinal))
                    offenders.Add($"{type.FullName} uses {t.FullName} ({a})");
            }
        }
        Assert.Empty(offenders);
    }

    private static IEnumerable<Type> Flatten(Type t)
    {
        yield return t;
        if (t.HasElementType) foreach (var e in Flatten(t.GetElementType())) yield return e;
        if (t.IsGenericType) foreach (var g in t.GetGenericArguments().SelectMany(Flatten)) yield return g;
    }
}

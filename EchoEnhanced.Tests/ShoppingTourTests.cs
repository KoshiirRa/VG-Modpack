using System;
using System.Collections.Generic;
using EchoEnhanced.AutoFavorite;
using EchoEnhanced.ShoppingTours;
using LightJson;
using Source.Item;
using Xunit;

namespace EchoEnhanced.Tests;

public sealed class ShoppingTourTests
{
    // ------------------------------------------------------------------ fixtures

    private static ShoppingTourLimits Limits(long? requestedCap = null, int maxJumps = 5) => new ShoppingTourLimits
    {
        MaxCreditCap = 10_000_000L,
        DefaultCreditCap = 1_000_000L,
        MaxJumps = maxJumps,
        RequestedCreditCap = requestedCap
    };

    private static JsonObject Obj(string json) => JsonValue.Parse(json).AsJsonObject;

    private static TourOffer Offer(string id, string name, ItemCategory cat, long cost, int count, Rarity rarity = Rarity.Standard, int level = 1)
        => new TourOffer
        {
            ItemId = id,
            UnitCost = cost,
            Available = count,
            Snapshot = new ModuleSnapshot { Identifier = id, DisplayName = name, Category = cat, Rarity = rarity, ItemLevel = level }
        };

    /// <summary>Linear galaxy: SysA -1- SysB -1- SysC. Hub (A, current), Outpost (B), Far (C).</summary>
    private static TourCatalog Catalog(long credits = 50_000_000L)
    {
        var hub = new TourStation { Id = "hub", Name = "Hub Prime", SystemId = "A", SystemName = "Alpha", JumpsFromStart = 0 };
        hub.Offers.Add(Offer("WarpFuelIon", "Ion Warp Fuel", ItemCategory.Usable, 1_000L, 5));
        hub.Offers.Add(Offer("RailgunL", "Large Railgun", ItemCategory.Turret, 400_000L, 1, Rarity.Exotic, 90));

        var outpost = new TourStation { Id = "outpost", Name = "Outpost Beta", SystemId = "B", SystemName = "Beta", JumpsFromStart = 1 };
        outpost.Offers.Add(Offer("WarpFuelIon", "Ion Warp Fuel", ItemCategory.Usable, 900L, 30));

        var far = new TourStation { Id = "far", Name = "Far Gamma", SystemId = "C", SystemName = "Gamma", JumpsFromStart = 2, StockMayRefresh = true };
        far.Offers.Add(Offer("RailgunL", "Large Railgun", ItemCategory.Turret, 350_000L, 2, Rarity.Exotic, 95));

        var pos = new Dictionary<string, int> { ["A"] = 0, ["B"] = 1, ["C"] = 2 };
        return new TourCatalog
        {
            StartSystemId = "A",
            StartSystemName = "Alpha",
            CurrentStationId = "hub",
            Credits = credits,
            Stations = { hub, outpost, far },
            Hops = (a, b) => pos.TryGetValue(a, out int x) && pos.TryGetValue(b, out int y) ? Math.Abs(x - y) : int.MaxValue
        };
    }

    private static ShoppingTourSpec ParseOk(string json, ShoppingTourLimits limits = null)
    {
        var errors = new List<string>();
        var spec = ShoppingTourSpecParser.Parse(Obj(json), limits ?? Limits(), errors);
        Assert.True(spec != null, string.Join(" | ", errors));
        Assert.Empty(errors);
        return spec;
    }

    private static List<string> ParseErrors(string json, ShoppingTourLimits limits = null)
    {
        var errors = new List<string>();
        var spec = ShoppingTourSpecParser.Parse(Obj(json), limits ?? Limits(), errors);
        Assert.Null(spec);
        Assert.NotEmpty(errors);
        return errors;
    }

    // ------------------------------------------------------------------ strict schema

    [Fact]
    public void Parse_AcceptsWellFormedTour()
    {
        var spec = ParseOk(@"{""summary"":""Fuel run"",""creditCap"":50000,""items"":[{""label"":""Fuel"",""quantity"":20,""nameContains"":[""Warp Fuel""]}]}");
        Assert.Equal(50_000L, spec.CreditCap);
        Assert.Equal(5, spec.MaxJumps);
        Assert.Single(spec.Lines);
        Assert.Equal(20, spec.Lines[0].Quantity);
    }

    [Theory]
    [InlineData(@"{""summary"":""x"",""items"":[{""label"":""a"",""quantity"":1,""nameContains"":[""Fuel""]}],""travelTo"":""Earth""}")] // unknown root key
    [InlineData(@"{""summary"":""x"",""items"":[{""label"":""a"",""quantity"":1,""nameContains"":[""Fuel""],""price"":5}]}")] // unknown item key
    [InlineData(@"{""summary"":""x"",""items"":[{""label"":""a"",""quantity"":1.5,""nameContains"":[""Fuel""]}]}")] // fractional quantity
    [InlineData(@"{""summary"":""x"",""items"":[{""label"":""a"",""quantity"":0,""nameContains"":[""Fuel""]}]}")] // zero quantity
    [InlineData(@"{""summary"":""x"",""items"":[{""label"":""a"",""quantity"":""5"",""nameContains"":[""Fuel""]}]}")] // quantity as string
    [InlineData(@"{""summary"":""x"",""items"":[{""label"":""a"",""nameContains"":[""Fuel""]}]}")] // missing quantity
    [InlineData(@"{""summary"":""x"",""items"":[{""label"":""a"",""quantity"":1}]}")] // no name or category
    [InlineData(@"{""summary"":""x"",""items"":[{""label"":""a"",""quantity"":1,""categories"":[""Spaceship""]}]}")] // unknown category
    [InlineData(@"{""summary"":""x"",""items"":[{""label"":""a"",""quantity"":1,""categories"":[""3""]}]}")] // numeric enum string
    [InlineData(@"{""summary"":""x"",""items"":[{""label"":""a"",""quantity"":1,""nameContains"":[""Rail""],""minRarity"":""Mythic""}]}")] // unknown rarity
    [InlineData(@"{""summary"":""x"",""items"":[]}")] // empty list
    [InlineData(@"{""items"":[{""label"":""a"",""quantity"":1,""nameContains"":[""Fuel""]}]}")] // missing summary
    [InlineData(@"{""summary"":""x"",""creditCap"":-5,""items"":[{""label"":""a"",""quantity"":1,""nameContains"":[""Fuel""]}]}")] // negative cap
    public void Parse_FailsClosedOnSchemaViolations(string json)
    {
        ParseErrors(json);
    }

    [Fact]
    public void Parse_RejectsLlmCapAboveUserCap()
    {
        var errors = ParseErrors(@"{""summary"":""x"",""creditCap"":900000,""items"":[{""label"":""a"",""quantity"":1,""nameContains"":[""Fuel""]}]}", Limits(requestedCap: 100_000L));
        Assert.Contains(errors, e => e.Contains("above the", StringComparison.Ordinal));
    }

    [Fact]
    public void Parse_RejectsCapAboveConfiguredCeiling()
    {
        ParseErrors(@"{""summary"":""x"",""creditCap"":99000000,""items"":[{""label"":""a"",""quantity"":1,""nameContains"":[""Fuel""]}]}");
        ParseErrors(@"{""summary"":""x"",""items"":[{""label"":""a"",""quantity"":1,""nameContains"":[""Fuel""]}]}", Limits(requestedCap: 99_000_000L));
    }

    [Fact]
    public void Parse_UsesLowerOfUserAndLlmCap_AndDefaultWhenAbsent()
    {
        var lower = ParseOk(@"{""summary"":""x"",""creditCap"":50000,""items"":[{""label"":""a"",""quantity"":1,""nameContains"":[""Fuel""]}]}", Limits(requestedCap: 100_000L));
        Assert.Equal(50_000L, lower.CreditCap);

        var fallback = ParseOk(@"{""summary"":""x"",""items"":[{""label"":""a"",""quantity"":1,""nameContains"":[""Fuel""]}]}");
        Assert.Equal(1_000_000L, fallback.CreditCap);
        Assert.NotEmpty(fallback.Warnings);
    }

    [Fact]
    public void Parse_ClampsJumpsToConfiguredMaximum()
    {
        var spec = ParseOk(@"{""summary"":""x"",""maxJumps"":40,""items"":[{""label"":""a"",""quantity"":1,""nameContains"":[""Fuel""]}]}", Limits(maxJumps: 3));
        Assert.Equal(3, spec.MaxJumps);
    }

    // ------------------------------------------------------------------ known items / stations

    [Fact]
    public void Plan_RejectsUnknownItemName()
    {
        var spec = ParseOk(@"{""summary"":""x"",""items"":[{""label"":""Unobtainium"",""quantity"":1,""nameContains"":[""Unobtainium""]}]}");
        var errors = new List<string>();
        Assert.Null(ShoppingTourPlanner.Plan(spec, Catalog(), errors));
        Assert.Contains(errors, e => e.Contains("Unobtainium", StringComparison.Ordinal));
    }

    [Fact]
    public void Plan_RejectsUnknownStation()
    {
        var spec = ParseOk(@"{""summary"":""x"",""stations"":[""Atlantis""],""items"":[{""label"":""Fuel"",""quantity"":1,""nameContains"":[""Warp Fuel""]}]}");
        var errors = new List<string>();
        Assert.Null(ShoppingTourPlanner.Plan(spec, Catalog(), errors));
        Assert.Contains(errors, e => e.Contains("Atlantis", StringComparison.Ordinal));
    }

    [Fact]
    public void Plan_RejectsItemsOnlyBeyondJumpLimit()
    {
        // The Exotic iLvl 95 railgun is only sold at Far Gamma (2 jumps).
        var spec = ParseOk(@"{""summary"":""x"",""maxJumps"":1,""items"":[{""label"":""Rail"",""quantity"":1,""nameContains"":[""Railgun""],""minItemLevel"":95}]}");
        var errors = new List<string>();
        Assert.Null(ShoppingTourPlanner.Plan(spec, Catalog(), errors));
    }

    // ------------------------------------------------------------------ route & cap

    [Fact]
    public void Plan_BuildsNearestFirstRouteAcrossStations()
    {
        var spec = ParseOk(@"{""summary"":""x"",""creditCap"":100000,""items"":[{""label"":""Fuel"",""quantity"":20,""nameContains"":[""Warp Fuel""]}]}");
        var errors = new List<string>();
        var plan = ShoppingTourPlanner.Plan(spec, Catalog(), errors);
        Assert.NotNull(plan);
        Assert.Equal(2, plan.Stops.Count);
        Assert.Equal("hub", plan.Stops[0].Station.Id);      // where we are: 5 units
        Assert.Equal(0, plan.Stops[0].LegJumps);
        Assert.Equal(5, plan.Stops[0].Purchases[0].Quantity);
        Assert.Equal("outpost", plan.Stops[1].Station.Id);  // next nearest: remaining 15
        Assert.Equal(1, plan.Stops[1].LegJumps);
        Assert.Equal(15, plan.Stops[1].Purchases[0].Quantity);
        Assert.Equal(5 * 1_000L + 15 * 900L, plan.TotalCost);
        Assert.Equal(20, plan.TotalUnits);
        Assert.Equal(0, plan.Lines[0].Shortfall);
    }

    [Fact]
    public void Plan_NeverExceedsCreditCap()
    {
        // 20 fuel would cost 18,500; cap of 10,000 allows 5 @1,000 + 5 @900 = 9,500.
        var spec = ParseOk(@"{""summary"":""x"",""creditCap"":10000,""items"":[{""label"":""Fuel"",""quantity"":20,""nameContains"":[""Warp Fuel""]}]}");
        var errors = new List<string>();
        var plan = ShoppingTourPlanner.Plan(spec, Catalog(), errors);
        Assert.NotNull(plan);
        Assert.True(plan.TotalCost <= 10_000L);
        Assert.Equal(9_500L, plan.TotalCost);
        Assert.True(plan.Lines[0].LimitedByCap);
        Assert.Equal(10, plan.Lines[0].Shortfall);
    }

    [Fact]
    public void Plan_FailsWhenNothingFitsUnderCap()
    {
        var spec = ParseOk(@"{""summary"":""x"",""creditCap"":1000,""items"":[{""label"":""Rail"",""quantity"":1,""nameContains"":[""Railgun""]}]}");
        var errors = new List<string>();
        Assert.Null(ShoppingTourPlanner.Plan(spec, Catalog(), errors));
        Assert.NotEmpty(errors);
    }

    [Fact]
    public void Plan_RespectsMaxUnitPriceAndRarityFilters()
    {
        var spec = ParseOk(@"{""summary"":""x"",""creditCap"":2000000,""items"":[{""label"":""Rail"",""quantity"":1,""nameContains"":[""Railgun""],""minRarity"":""Exotic"",""maxUnitPrice"":360000}]}");
        var errors = new List<string>();
        var plan = ShoppingTourPlanner.Plan(spec, Catalog(), errors);
        Assert.NotNull(plan);
        Assert.Single(plan.Stops);
        Assert.Equal("far", plan.Stops[0].Station.Id);
        Assert.Equal(350_000L, plan.Stops[0].Purchases[0].UnitCost);
        Assert.Contains(plan.Warnings, w => w.Contains("restock", StringComparison.Ordinal));
    }

    [Fact]
    public void Plan_ItemWithoutCategoryStillMatchesConsumables()
    {
        // The shared Auto-Favorite matcher defaults to equipment when categories are omitted; tours must not.
        var spec = ParseOk(@"{""summary"":""x"",""items"":[{""label"":""Fuel"",""quantity"":1,""nameContains"":[""Ion Warp""]}]}");
        var errors = new List<string>();
        Assert.NotNull(ShoppingTourPlanner.Plan(spec, Catalog(), errors));
    }

    [Fact]
    public void Plan_TwoLinesDoNotDoubleBookTheSameStock()
    {
        var spec = ParseOk(@"{""summary"":""x"",""creditCap"":100000,""maxJumps"":0,""items"":[{""label"":""A"",""quantity"":4,""nameContains"":[""Warp Fuel""]},{""label"":""B"",""quantity"":4,""nameContains"":[""Warp Fuel""]}]}");
        var errors = new List<string>();
        var plan = ShoppingTourPlanner.Plan(spec, Catalog(), errors);
        Assert.NotNull(plan);
        Assert.Equal(5, plan.TotalUnits); // only 5 in stock at the hub
        Assert.Equal(3, plan.Lines[1].Shortfall);
    }

    [Fact]
    public void Fingerprint_ChangesWhenPriceOrStockChanges()
    {
        var spec = ParseOk(@"{""summary"":""x"",""creditCap"":100000,""items"":[{""label"":""Fuel"",""quantity"":20,""nameContains"":[""Warp Fuel""]}]}");
        var a = ShoppingTourPlanner.Plan(spec, Catalog(), new List<string>());
        var b = ShoppingTourPlanner.Plan(spec, Catalog(), new List<string>());
        Assert.Equal(a.Fingerprint, b.Fingerprint);

        var repriced = Catalog();
        repriced.Stations[1].Offers[0].UnitCost = 950L;
        var c = ShoppingTourPlanner.Plan(spec, repriced, new List<string>());
        Assert.NotEqual(a.Fingerprint, c.Fingerprint);

        var restocked = Catalog();
        restocked.Stations[0].Offers[0].Available = 2;
        var d = ShoppingTourPlanner.Plan(spec, restocked, new List<string>());
        Assert.NotEqual(a.Fingerprint, d.Fingerprint);
    }
}

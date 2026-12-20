using System;
using System.Collections.Generic;
using EchoEnhanced.AutoFavorite;
using EchoEnhanced.ShoppingTours;
using LightJson;
using Source.Item;
using Source.SpaceShip;
using Xunit;

namespace EchoEnhanced.Tests;

public sealed class ShoppingTourTests
{
    // ------------------------------------------------------------------ fixtures

    private static ShoppingTourLimits Limits(long? requestedCap = null, int maxJumps = 5) => new ShoppingTourLimits
    {
        MaxCreditCap = 10_000_000L,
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
    [InlineData(@"{""summary"":""x"",""creditCap"":-5,""items"":[{""label"":""a"",""quantity"":1,""nameContains"":[""Fuel""]}]}")] // negative cap
    public void Parse_FailsClosedOnSchemaViolations(string json)
    {
        ParseErrors(json);
    }

    [Theory]
    [InlineData("Buy a small enhanced missile launcher over level 100", "\"nameContains\":[\"Armor Plating\"]", false)]
    [InlineData("Buy a small enhanced missile launcher over level 100", "\"categories\":[\"Module\"]", false)]
    [InlineData("Buy a small enhanced missile launcher over level 100", "\"nameContains\":[\"Missile Launcher\"]", true)]
    [InlineData("Buy 10 Explosive Mines", "\"nameContains\":[\"Explosive Mine\"]", true)]
    [InlineData("Buy any turrets", "\"categories\":[\"Turret\"]", true)]
    [InlineData("Buy a small enhanced missile launcher of over level 100", "\"nameContains\":[\"Missile Launcher Mk.XX\"]", true)]
    [InlineData("Buy a missile launcher", "\"nameContains\":[\"Armor Plating Mk.XX\"]", false)]
    [InlineData("Buy Missile Launcher Mk.XIX", "\"nameContains\":[\"Missile Launcher Mk.XX\"]", false)]
    [InlineData("Buy Missile Launcher Mk.XX", "\"nameContains\":[\"Missile Launcher Mk.XX\"]", true)]
    public void Parse_RequiresItemNamesOrCategoriesFromInstruction(string instruction, string filter, bool valid)
    {
        var json = Obj("{\"summary\":\"Shopping\",\"items\":[{\"label\":\"Item\",\"quantity\":1," + filter + "}]}");
        var errors = new List<string>();
        var spec = ShoppingTourSpecParser.Parse(json, Limits(), errors, instruction);
        if (valid)
        {
            Assert.NotNull(spec);
            Assert.Empty(errors);
        }
        else
        {
            Assert.Null(spec);
            Assert.Contains(errors, error => error.Contains("did not request", StringComparison.Ordinal));
        }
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

        // No budget named: the cap is resolved later from the plan (planned cost + scouting margin).
        var fallback = ParseOk(@"{""summary"":""x"",""items"":[{""label"":""a"",""quantity"":1,""nameContains"":[""Fuel""]}]}");
        Assert.True(fallback.CapIsImplicit);
        Assert.False(lower.CapIsImplicit);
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

    // ------------------------------------------------------------------ shop log + scouting

    private static TourCatalog CatalogWithUnlogged(params TourStation[] unlogged)
    {
        var c = Catalog();
        foreach (var st in unlogged)
        {
            st.Logged = false;
            c.Stations.Add(st);
        }
        return c;
    }

    [Fact]
    public void Scout_AddsUnloggedStationForShortfall()
    {
        var dark = new TourStation { Id = "dark", Name = "Dark Beta", SystemId = "B", SystemName = "Beta", JumpsFromStart = 1 };
        var spec = ParseOk(@"{""summary"":""Fuel"",""creditCap"":5000000,""items"":[{""label"":""Fuel"",""quantity"":40,""nameContains"":[""Warp Fuel""]}]}");
        var errors = new List<string>();
        var plan = ShoppingTourPlanner.Plan(spec, CatalogWithUnlogged(dark), errors);
        Assert.NotNull(plan);
        Assert.Empty(errors);
        Assert.Equal(35, plan.TotalUnits); // 5 at Hub + 30 at Outpost from logged stock
        var scout = Assert.Single(plan.Stops, s => s.IsScout);
        Assert.Equal("dark", scout.Station.Id);
        Assert.Empty(scout.Purchases);
        Assert.Contains("|scout=dark", plan.Fingerprint);
    }

    [Fact]
    public void Scout_NoneWhenLoggedStockCoversTheList()
    {
        var dark = new TourStation { Id = "dark", Name = "Dark Beta", SystemId = "B", SystemName = "Beta", JumpsFromStart = 1 };
        var spec = ParseOk(@"{""summary"":""Fuel"",""items"":[{""label"":""Fuel"",""quantity"":10,""nameContains"":[""Warp Fuel""]}]}");
        var plan = ShoppingTourPlanner.Plan(spec, CatalogWithUnlogged(dark), new List<string>());
        Assert.NotNull(plan);
        Assert.Equal(0, plan.ScoutStopCount);
    }

    [Fact]
    public void Scout_UnseenNameNeedsAPlausibleUnloggedStation()
    {
        var json = @"{""summary"":""Lance"",""items"":[{""label"":""Lance"",""quantity"":1,""nameContains"":[""Plasma Lance""]}]}";

        var noCandidates = new List<string>();
        Assert.Null(ShoppingTourPlanner.Plan(ParseOk(json), Catalog(), noCandidates));
        Assert.NotEmpty(noCandidates);

        var dark = new TourStation { Id = "dark", Name = "Dark Gamma", SystemId = "C", SystemName = "Gamma", JumpsFromStart = 2 };
        var errors = new List<string>();
        var plan = ShoppingTourPlanner.Plan(ParseOk(json), CatalogWithUnlogged(dark), errors);
        Assert.NotNull(plan);
        Assert.Empty(errors);
        Assert.True(Assert.Single(plan.Stops).IsScout);
        Assert.Contains(plan.Warnings, w => w.Contains("never seen", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Scout_DisabledWhenMaxScoutStopsIsZero()
    {
        var dark = new TourStation { Id = "dark", Name = "Dark Gamma", SystemId = "C", SystemName = "Gamma", JumpsFromStart = 2 };
        var json = @"{""summary"":""Lance"",""items"":[{""label"":""Lance"",""quantity"":1,""nameContains"":[""Plasma Lance""]}]}";
        var errors = new List<string>();
        Assert.Null(ShoppingTourPlanner.Plan(ParseOk(json), CatalogWithUnlogged(dark), errors, maxScoutStops: 0));
        Assert.NotEmpty(errors);
    }

    [Fact]
    public void Scout_ShipBlueprintPiecesOnlyAtTradingGuildGeneralShops()
    {
        var plain = new TourStation { Id = "plain", Name = "Plain Beta", SystemId = "B", SystemName = "Beta", JumpsFromStart = 1 };
        var guild = new TourStation { Id = "guild", Name = "Guild Gamma", SystemId = "C", SystemName = "Gamma", JumpsFromStart = 2, CanSellShipBlueprintPieces = true };
        var json = @"{""summary"":""Piece"",""items"":[{""label"":""Ship blueprint"",""quantity"":1,""nameContains"":[""Ship Blueprint""]}]}";
        var plan = ShoppingTourPlanner.Plan(ParseOk(json), CatalogWithUnlogged(plain, guild), new List<string>());
        Assert.NotNull(plan);
        Assert.Equal("guild", Assert.Single(plan.Stops).Station.Id);
    }

    [Fact]
    public void Scout_CreditBlueprintsNeedAForgeOrTradingGuild()
    {
        var noForge = new TourStation { Id = "noforge", Name = "No Forge", SystemId = "B", SystemName = "Beta", JumpsFromStart = 1, CanSellCreditBlueprints = false };
        var forge = new TourStation { Id = "forge", Name = "Forge Gamma", SystemId = "C", SystemName = "Gamma", JumpsFromStart = 2 };
        var json = @"{""summary"":""Bp"",""items"":[{""label"":""Railgun blueprint"",""quantity"":1,""nameContains"":[""Railgun Blueprint""]}]}";
        var plan = ShoppingTourPlanner.Plan(ParseOk(json), CatalogWithUnlogged(noForge, forge), new List<string>());
        Assert.NotNull(plan);
        Assert.Equal("forge", Assert.Single(plan.Stops).Station.Id);
    }

    [Fact]
    public void Scout_PrefersStationsWhereAMatchWasSeenBefore()
    {
        var near = new TourStation { Id = "near", Name = "Near Beta", SystemId = "B", SystemName = "Beta", JumpsFromStart = 1 };
        var seen = new TourStation { Id = "seen", Name = "Seen Gamma", SystemId = "C", SystemName = "Gamma", JumpsFromStart = 2 };
        seen.Sightings.Add(new TourSighting { Category = ItemCategory.Turret, DisplayName = "Plasma Lance Mk.III", Identifier = "PlasmaLance" });
        var json = @"{""summary"":""Lance"",""items"":[{""label"":""Lance"",""quantity"":1,""nameContains"":[""Plasma Lance""]}]}";
        var plan = ShoppingTourPlanner.Plan(ParseOk(json), CatalogWithUnlogged(near, seen), new List<string>(), maxScoutStops: 1);
        Assert.NotNull(plan);
        var stop = Assert.Single(plan.Stops);
        Assert.Equal("seen", stop.Station.Id);
        Assert.True(stop.SeenBefore);
        // A name seen before is known, so no "never seen" warning.
        Assert.DoesNotContain(plan.Warnings, w => w.Contains("never seen", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void OrderRoute_VisitsALineInOrderInsteadOfZigZagging()
    {
        var pos = new Dictionary<string, int> { ["S"] = 0, ["1"] = 1, ["2"] = 2, ["3"] = 3, ["4"] = 4 };
        Func<string, string, int> hops = (a, b) => Math.Abs(pos[a] - pos[b]);
        TourStation At(string sys) => new TourStation { Id = "st" + sys, SystemId = sys };
        var route = ShoppingTourPlanner.OrderRoute("S", new List<TourStation> { At("4"), At("2"), At("3"), At("1") }, hops);
        Assert.Equal(new[] { "1", "2", "3", "4" }, route.ConvertAll(r => r.SystemId));
    }

    [Fact]
    public void OrderRoute_TwoOptFixesANearestNeighbourDetour()
    {
        // Points on a ring of 8 positions, start at 0: nearest-neighbour from 0 can strand a far point; 2-opt must not be worse.
        Func<string, string, int> hops = (a, b) =>
        {
            int x = int.Parse(a), y = int.Parse(b), d = Math.Abs(x - y);
            return Math.Min(d, 8 - d);
        };
        var stops = new List<TourStation>();
        foreach (var p in new[] { "1", "7", "2", "6", "3" }) stops.Add(new TourStation { Id = "s" + p, SystemId = p });
        var route = ShoppingTourPlanner.OrderRoute("0", stops, hops);
        int total = 0;
        string at = "0";
        foreach (var r in route) { total += hops(at, r.SystemId); at = r.SystemId; }
        Assert.True(total <= 8, $"route length {total}");
        Assert.Equal(5, route.Count);
    }

    [Fact]
    public void ShopLog_CurrentOnlyWithinTheLoggedRestockEpoch()
    {
        var log = new ShopLog();
        Assert.True(log.Observe("st", "Station", 7200.0, 7300.0, new[] { new TourSighting { Category = ItemCategory.Turret, DisplayName = "Gun", Identifier = "Gun" } }));
        Assert.False(log.Observe("st", "Station", 7200.0, 7400.0, null)); // same epoch: not a fresh look

        Assert.True(log.IsCurrent("st", 7200.0, 9000.0, 3600.0));
        Assert.False(log.IsCurrent("st", 7200.0, 10801.0, 3600.0)); // epoch lapsed
        Assert.False(log.IsCurrent("st", 10800.0, 10900.0, 3600.0)); // station restocked since
        Assert.False(log.IsCurrent("st", -1.0, 7300.0, 3600.0)); // shop never generated
        Assert.False(log.IsCurrent("other", 7200.0, 7300.0, 3600.0));
    }

    [Fact]
    public void ShopLog_RoundTripsThroughSaveJsonAndKeepsOlderSightings()
    {
        var log = new ShopLog();
        log.Observe("st", "Station", 3600.0, 3700.0, new[] { new TourSighting { Category = ItemCategory.Turret, DisplayName = "Old Gun", Identifier = "OldGun" } });
        log.Observe("st", "Station", 7200.0, 7300.0, new[] { new TourSighting { Category = ItemCategory.Module, DisplayName = "New Plate", Identifier = "Plate" } });

        var restored = new ShopLog();
        restored.LoadJson(JsonValue.Parse(log.ToJson().ToString()));
        var e = restored.Get("st");
        Assert.NotNull(e);
        Assert.Equal(7200.0, e.Epoch);
        Assert.Equal(new[] { "New Plate", "Old Gun" }, e.Sightings.ConvertAll(x => x.DisplayName));

        restored.LoadJson(JsonValue.Null); // save made before the shop log
        Assert.Equal(0, restored.Count);
    }

    [Fact]
    public void NearMiss_ExplainsWhyALoggedListingDidNotQualify()
    {
        var c = Catalog();
        var hub = c.Stations[0];
        var small = Offer("MissileLauncherS", "Missile Launcher Mk.XX", ItemCategory.Turret, 2_000_000L, 1, Rarity.Enhanced, 101);
        small.Snapshot.Size = ModuleSize.Small;
        hub.Offers.Add(small);
        var marks = Offer("MissileLauncherM", "Missile Launcher Mk.XXI", ItemCategory.Turret, 0L, 1, Rarity.HighGrade, 110);
        marks.Snapshot.Size = ModuleSize.Medium;
        hub.Excluded.Add(new TourExcludedOffer { Offer = marks, Reason = "priced in Vanguard Mark (tours only spend credits)" });
        var dark = new TourStation { Id = "dark", Name = "Dark Beta", SystemId = "B", SystemName = "Beta", JumpsFromStart = 1, Logged = false };
        c.Stations.Add(dark);

        var spec = ParseOk(@"{""summary"":""ML"",""items"":[{""label"":""Missile launcher"",""quantity"":1,""nameContains"":[""Missile Launcher""],""sizes"":[""Medium""]}]}");
        var plan = ShoppingTourPlanner.Plan(spec, c, new List<string>());
        Assert.NotNull(plan);
        var note = Assert.Single(plan.Warnings, w => w.Contains("nothing in logged stock qualifies"));
        Assert.Contains("size Small is not Medium", note);
        Assert.Contains("priced in Vanguard Mark", note);
    }

    [Fact]
    public void OverCap_LoggedMatchIsReportedInsteadOfScouting()
    {
        var c = Catalog();
        var dark = new TourStation { Id = "dark", Name = "Dark Beta", SystemId = "B", SystemName = "Beta", JumpsFromStart = 1, Logged = false };
        c.Stations.Add(dark);
        // Large Railgun: 400k at Hub, 350k at Far. A 300k cap fits neither.
        var spec = ParseOk(@"{""summary"":""Rail"",""creditCap"":300000,""items"":[{""label"":""Railgun"",""quantity"":1,""nameContains"":[""Railgun""]}]}");
        var errors = new List<string>();
        var plan = ShoppingTourPlanner.Plan(spec, c, errors);
        Assert.Null(plan);
        var e = Assert.Single(errors);
        Assert.Contains("Large Railgun at Far Gamma", e);
        Assert.Contains("over the", e);
    }

    [Fact]
    public void Parse_NoCeilingWhenMaxCreditCapIsZero()
    {
        var limits = Limits();
        limits.MaxCreditCap = 0L;
        var spec = ParseOk(@"{""summary"":""x"",""creditCap"":99000000,""items"":[{""label"":""a"",""quantity"":1,""nameContains"":[""Fuel""]}]}", limits);
        Assert.Equal(99_000_000L, spec.CreditCap);
    }

    [Fact]
    public void ImplicitCap_OverWalletMatchSaysSpendableCredits()
    {
        var spec = ParseOk(@"{""summary"":""Rail"",""items"":[{""label"":""Railgun"",""quantity"":1,""nameContains"":[""Railgun""]}]}");
        spec.CreditCap = 300_000L; // what the engine sets: spendable credits
        var errors = new List<string>();
        Assert.Null(ShoppingTourPlanner.Plan(spec, Catalog(), errors));
        Assert.Contains("spendable credits", Assert.Single(errors));
    }

    [Fact]
    public void Parse_DerivesSummaryWhenMissing()
    {
        var spec = ParseOk(@"{""items"":[{""label"":""Medium missile launcher"",""quantity"":1,""nameContains"":[""Missile Launcher""]}]}");
        Assert.Equal("Buy 1 Medium missile launcher", spec.Summary);
    }

    [Fact]
    public void LooseNames_PlainEnglishMatchesBuilderIds()
    {
        var c = Catalog();
        var cell = Offer("", "Plasma Fuel Cell", ItemCategory.Usable, 500L, 3);
        cell.Snapshot.Identifier = "WarpFuel"; // builder name fallback for a generated item
        c.Stations[0].Offers.Clear();
        c.Stations[0].Offers.Add(cell);
        c.Stations.RemoveAt(2);
        c.Stations.RemoveAt(1);
        var spec = ParseOk(@"{""summary"":""Fuel"",""items"":[{""label"":""Warp Fuel"",""quantity"":2,""nameContains"":[""Warp Fuel""]}]}"); // no category: named lines match any category
        var errors = new List<string>();
        var plan = ShoppingTourPlanner.Plan(spec, c, errors);
        Assert.True(plan != null, string.Join(" | ", errors));
        Assert.Equal(2, plan.TotalUnits);
        Assert.Equal("Plasma Fuel Cell", plan.Stops[0].Purchases[0].DisplayName);
    }

    [Fact]
    public void RequestTerms_PaddedNameIsNarrowedToTheWordsRequested()
    {
        var errors = new List<string>();
        var spec = ShoppingTourSpecParser.Parse(Obj(@"{""items"":[{""label"":""Fuel"",""quantity"":3,""nameContains"":[""Warp Fuel Cell""]}]}"), Limits(), errors, "warp fuel x3");
        Assert.True(spec != null, string.Join(" | ", errors));
        Assert.Equal("Warp Fuel", Assert.Single(spec.Lines[0].NameContains));
    }

    [Theory]
    [InlineData("buy a missile launcher", "Armor Launcher")] // would collapse to the single word "Launcher"
    [InlineData("buy a missile launcher", "Armor Plating")]
    public void RequestTerms_UnrequestedNamesStillRejected(string instruction, string term)
    {
        var errors = new List<string>();
        var spec = ShoppingTourSpecParser.Parse(Obj(@"{""items"":[{""label"":""x"",""quantity"":1,""nameContains"":[""" + term + @"""]}]}"), Limits(), errors, instruction);
        Assert.Null(spec);
        Assert.Contains(errors, e => e.Contains("did not request"));
    }

    // ------------------------------------------------------------------ shop profile

    private static List<TourItemProfile> Profiles() => new List<TourItemProfile>
    {
        new TourItemProfile { Name = "Medium Missile Launcher", Identifier = "MissileLauncherM", Rolled = true, Hardpoint = true, Size = ModuleSize.Medium, GeneralShop = true, MinLevel = 5 },
        new TourItemProfile { Name = "Shield Booster", Identifier = "ShieldBooster", Rolled = true, GeneralShop = true },
        new TourItemProfile { Name = "Mining Laser", Identifier = "MiningLaser", Rolled = true, Hardpoint = true, MiningShop = true },
        new TourItemProfile { Name = "Plasma Fuel Cell", Identifier = "WarpFuel", GeneralShop = true },
        new TourItemProfile { Name = "Endgame Lance", Identifier = "EndgameLance", Rolled = true, Hardpoint = true, GeneralShop = true, MinLevel = 40 },
    };

    private static TourStation Profiled(string id, int level, string guild = "", bool general = true, bool mining = false, bool salvage = false)
        => new TourStation
        {
            Id = id, Name = id, SystemId = "B", SystemName = "Beta", JumpsFromStart = 1, Logged = false,
            ProfileKnown = true, Level = level, Guild = guild, HasGeneralShop = general, HasMiningShop = mining, HasSalvageShop = salvage
        };

    private static ShoppingTourLine Line(string name, string extra = "")
        => ParseOk(@"{""items"":[{""label"":""x"",""quantity"":1,""nameContains"":[""" + name + @"""]" + extra + "}]}").Lines[0];

    [Fact]
    public void Profile_GuildRulesForRolledEquipment()
    {
        var launcher = Line("Medium Missile Launcher");
        var booster = Line("Shield Booster");
        Assert.True(ShoppingTourPlanner.Plausible(launcher, Profiled("b", 20, "bounty"), Profiles()));
        Assert.False(ShoppingTourPlanner.Plausible(booster, Profiled("b", 20, "bounty"), Profiles()));
        Assert.False(ShoppingTourPlanner.Plausible(launcher, Profiled("p", 20, "police"), Profiles()));
        Assert.True(ShoppingTourPlanner.Plausible(booster, Profiled("p", 20, "police"), Profiles()));
    }

    [Fact]
    public void Profile_ShopTypeAndLevelWindow()
    {
        var launcher = Line("Medium Missile Launcher Mk.XX"); // a term longer than the builder name still finds it
        Assert.False(ShoppingTourPlanner.Plausible(launcher, Profiled("low", 3), Profiles()));            // builder minLevel 5
        Assert.True(ShoppingTourPlanner.Plausible(launcher, Profiled("ok", 10), Profiles()));
        Assert.False(ShoppingTourPlanner.Plausible(launcher, Profiled("mine", 10, general: false, mining: true), Profiles()));
        Assert.True(ShoppingTourPlanner.Plausible(Line("Mining Laser"), Profiled("mine", 10, general: false, mining: true), Profiles()));
        Assert.False(ShoppingTourPlanner.Plausible(Line("Mining Laser"), Profiled("gen", 10), Profiles()));
        // Salvage shops roll blank general items from level 15.
        Assert.False(ShoppingTourPlanner.Plausible(Line("Shield Booster"), Profiled("s", 14, general: false, salvage: true), Profiles()));
        Assert.True(ShoppingTourPlanner.Plausible(Line("Shield Booster"), Profiled("s", 15, general: false, salvage: true), Profiles()));
        // A requested item level more than one above the station level cannot roll there.
        Assert.False(ShoppingTourPlanner.Plausible(Line("Shield Booster", @",""minItemLevel"":30"), Profiled("l", 20), Profiles()));
        Assert.True(ShoppingTourPlanner.Plausible(Line("Shield Booster", @",""minItemLevel"":21"), Profiled("l", 20), Profiles()));
    }

    [Fact]
    public void Profile_FixedItemsAndUnknownNames()
    {
        Assert.True(ShoppingTourPlanner.Plausible(Line("warp fuel"), Profiled("g", 10), Profiles()));
        Assert.False(ShoppingTourPlanner.Plausible(Line("warp fuel"), Profiled("m", 10, general: false, mining: true), Profiles()));
        // No builder named like it: stay plausible so ECHO still scouts for it.
        Assert.True(ShoppingTourPlanner.Plausible(Line("Mystery Widget"), Profiled("m", 10, general: false, mining: true), Profiles()));
        // Unknown profile (old data): anything goes.
        var unknown = Profiled("u", 1, general: false);
        unknown.ProfileKnown = false;
        Assert.True(ShoppingTourPlanner.Plausible(Line("Endgame Lance"), unknown, Profiles()));
    }

    [Fact]
    public void Profile_ScoutingSkipsStationsThatCannotStockTheItem()
    {
        var c = Catalog();
        c.ItemProfiles = Profiles();
        var low = Profiled("low", 10); low.SystemId = "B";
        var high = Profiled("high", 45); high.SystemId = "C"; high.JumpsFromStart = 2;
        c.Stations.Add(low);
        c.Stations.Add(high);
        var errors = new List<string>();
        var plan = ShoppingTourPlanner.Plan(ParseOk(@"{""creditCap"":5000000,""items"":[{""label"":""Lance"",""quantity"":1,""nameContains"":[""Endgame Lance""]}]}"), c, errors);
        Assert.True(plan != null, string.Join(" | ", errors));
        Assert.Equal("high", Assert.Single(plan.Stops).Station.Id);
    }

    // ------------------------------------------------------------------ scout on the way

    [Fact]
    public void EnRoute_ChecksUnloggedStationsPassedOnTheWay()
    {
        // Hub (A) has 1 railgun, Far (C) has 2. Dock2 shares the start system, Mid sits in B between A and C.
        var dock2 = new TourStation { Id = "dock2", Name = "Dock Two", SystemId = "A", SystemName = "Alpha", JumpsFromStart = 0 };
        var mid = new TourStation { Id = "mid", Name = "Mid Beta", SystemId = "B", SystemName = "Beta", JumpsFromStart = 1 };
        var spec = ParseOk(@"{""creditCap"":5000000,""items"":[{""label"":""Railgun"",""quantity"":3,""nameContains"":[""Large Railgun""]}]}");
        var errors = new List<string>();
        var plan = ShoppingTourPlanner.Plan(spec, CatalogWithUnlogged(dock2, mid), errors);
        Assert.True(plan != null, string.Join(" | ", errors));

        Assert.Equal(new[] { "hub", "dock2", "mid", "far" }, plan.Stops.ConvertAll(s => s.Station.Id).ToArray());
        Assert.Equal(new[] { 0, 0, 1, 1 }, plan.Stops.ConvertAll(s => s.LegJumps).ToArray());
        Assert.Equal(2, plan.TotalJumps);
        Assert.Equal(2, plan.EnRouteStopCount);
        var m = plan.Stops[2];
        Assert.True(m.IsScout && m.EnRoute);
        Assert.Equal(350_000L, m.MaxUnitPrice[0]); // never more than the planned Far price it would replace
        Assert.Equal(3, plan.TotalUnits);
        Assert.Contains("|enroute=mid", plan.Fingerprint);
        Assert.Contains(plan.Warnings, w => w.Contains("on the way"));
    }

    [Fact]
    public void EnRoute_NoneWhenThePlannedStopIsHere()
    {
        var dock2 = new TourStation { Id = "dock2", Name = "Dock Two", SystemId = "A", SystemName = "Alpha", JumpsFromStart = 0 };
        var plan = ShoppingTourPlanner.Plan(ParseOk(@"{""items"":[{""label"":""Fuel"",""quantity"":5,""nameContains"":[""Warp Fuel""]}]}"), CatalogWithUnlogged(dock2), new List<string>());
        Assert.NotNull(plan);
        Assert.Equal("hub", Assert.Single(plan.Stops).Station.Id);
        Assert.Equal(0, plan.ScoutStopCount);
    }

    [Fact]
    public void EnRoute_SkipsStationsOffTheShortestPath()
    {
        // D hangs off A on a side branch: A-D is 1 jump, D-C is 3, so visiting it costs extra jumps.
        var pos = new Dictionary<string, int> { ["A"] = 0, ["B"] = 1, ["C"] = 2 };
        var c = CatalogWithUnlogged(new TourStation { Id = "side", Name = "Side Delta", SystemId = "D", SystemName = "Delta", JumpsFromStart = 1 });
        c.Hops = (a, b) =>
        {
            if (a == b) return 0;
            if (a == "D" || b == "D") { string o = a == "D" ? b : a; return o == "A" ? 1 : pos[o] + 1; }
            return Math.Abs(pos[a] - pos[b]);
        };
        var plan = ShoppingTourPlanner.Plan(ParseOk(@"{""creditCap"":5000000,""items"":[{""label"":""Railgun"",""quantity"":3,""nameContains"":[""Large Railgun""]}]}"), c, new List<string>());
        Assert.NotNull(plan);
        Assert.Equal(0, plan.EnRouteStopCount);
    }

    [Fact]
    public void Scout_UncategorizedLineIsNotTreatedAsABlueprint()
    {
        // A line without categories gets every category for the matcher; it must not inherit the blueprint forge rule.
        var noForge = new TourStation { Id = "noforge", Name = "No Forge", SystemId = "B", SystemName = "Beta", JumpsFromStart = 1, CanSellCreditBlueprints = false };
        var plan = ShoppingTourPlanner.Plan(ParseOk(@"{""creditCap"":5000000,""items"":[{""label"":""Fuel"",""quantity"":50,""nameContains"":[""Warp Fuel""]}]}"), CatalogWithUnlogged(noForge), new List<string>());
        Assert.NotNull(plan);
        Assert.Contains(plan.Stops, s => s.IsScout && s.Station.Id == "noforge");
    }

    [Fact]
    public void RouteFingerprint_IgnoresTheCap()
    {
        var plan = ShoppingTourPlanner.Plan(ParseOk(@"{""items"":[{""label"":""Fuel"",""quantity"":5,""nameContains"":[""Warp Fuel""]}]}"), Catalog(), new List<string>());
        Assert.NotNull(plan);
        string route = plan.RouteFingerprint, full = plan.Fingerprint;
        plan.CreditCap += 12_345L; // live credits ticked between preview and confirm
        Assert.Equal(route, plan.RouteFingerprint);
        Assert.NotEqual(full, plan.Fingerprint);
    }

    [Theory]
    [InlineData("buy a level 107 mining laser, 20 jump cap", 20)]
    [InlineData("search within 12 jumps for warp fuel", 12)]
    [InlineData("buy 3 warp fuel", null)]
    public void JumpsInInstruction_ReadsTypedRange(string instruction, int? expected)
        => Assert.Equal(expected, ShoppingTourEngine.JumpsInInstruction(instruction));

    [Fact]
    public void Parse_DefaultRangeWhenUnnamed_LimitWhenAsked()
    {
        var json = @"{""items"":[{""label"":""a"",""quantity"":1,""nameContains"":[""Fuel""]}]}";
        var limits = new ShoppingTourLimits { MaxJumps = 30, DefaultJumps = 5 };
        Assert.Equal(5, ParseOk(json, limits).MaxJumps);
        limits = new ShoppingTourLimits { MaxJumps = 30, DefaultJumps = 5, RequestedMaxJumps = 20 };
        Assert.Equal(20, ParseOk(json, limits).MaxJumps);
        limits = new ShoppingTourLimits { MaxJumps = 30, DefaultJumps = 5, RequestedMaxJumps = 50 };
        var spec = ParseOk(json, limits);
        Assert.Equal(30, spec.MaxJumps);
        Assert.Contains(spec.Warnings, w => w.Contains("MaxJumpsLimit"));
    }
}

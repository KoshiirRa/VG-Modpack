using System;
using System.Collections.Generic;
using System.Linq;
using CustomOutposts.AnomalyGenerator;
using CustomOutposts.SubspaceFrontier;
using LightJson;
using Xunit;

namespace CustomOutposts.Tests;

public class SubspaceFrontierLogicTests
{
    // ---------------------------------------------------------------- cost and time

    [Theory]
    [InlineData(0, 10_000_000L)]
    [InlineData(1, 15_000_000L)]
    [InlineData(2, 22_500_000L)]
    [InlineData(3, 33_750_000L)]
    [InlineData(11, 864_975_586L)]
    public void CreditCost_doubles_the_round_one_curve_from_10M(int owned, long expected)
    {
        Assert.Equal(expected, SubspaceFrontierRules.CreditCost(owned, 10_000_000L, 1.5));
    }

    [Fact]
    public void CreditCost_for_the_whole_frontier_is_about_2_57_billion()
    {
        long total = Enumerable.Range(0, 12).Sum(n => SubspaceFrontierRules.CreditCost(n, 10_000_000L, 1.5));
        Assert.InRange(total, 2_570_000_000L, 2_580_000_000L);
    }

    [Fact]
    public void CreditCost_is_safe_with_odd_config_values()
    {
        Assert.Equal(0L, SubspaceFrontierRules.CreditCost(3, 0L, 1.5));
        Assert.Equal(0L, SubspaceFrontierRules.CreditCost(3, -5L, 1.5));
        // A step below 1 or NaN never makes the cost shrink or blow up.
        Assert.Equal(10_000_000L, SubspaceFrontierRules.CreditCost(5, 10_000_000L, 0.5));
        Assert.Equal(10_000_000L, SubspaceFrontierRules.CreditCost(5, 10_000_000L, double.NaN));
        Assert.Equal(SubspaceFrontierRules.MaxCredits, SubspaceFrontierRules.CreditCost(500, 10_000_000L, 3.0));
        Assert.Equal(10_000_000L, SubspaceFrontierRules.CreditCost(-4, 10_000_000L, 1.5));
    }

    [Fact]
    public void PartsValue_follows_the_same_step_from_2_5M()
    {
        Assert.Equal(2_500_000f, SubspaceFrontierRules.PartsValue(0, 2_500_000f, 1.5), 1);
        Assert.Equal(3_750_000f, SubspaceFrontierRules.PartsValue(1, 2_500_000f, 1.5), 1);
        Assert.InRange(SubspaceFrontierRules.PartsValue(11, 2_500_000f, 1.5), 216_000_000f, 216_500_000f);
        Assert.Equal(0f, SubspaceFrontierRules.PartsValue(3, 0f, 1.5));
        Assert.Equal(0f, SubspaceFrontierRules.PartsValue(3, float.NaN, 1.5));
    }

    [Fact]
    public void ChartSeconds_is_6_hours_plus_2_per_system_already_charted()
    {
        Assert.Equal(6 * 3600.0, SubspaceFrontierRules.ChartSeconds(0, 6f, 2f));
        Assert.Equal(8 * 3600.0, SubspaceFrontierRules.ChartSeconds(1, 6f, 2f));
        Assert.Equal(28 * 3600.0, SubspaceFrontierRules.ChartSeconds(11, 6f, 2f));
        double total = Enumerable.Range(0, 12).Sum(n => SubspaceFrontierRules.ChartSeconds(n, 6f, 2f));
        Assert.Equal(204 * 3600.0, total);
        Assert.Equal(0.0, SubspaceFrontierRules.ChartSeconds(2, -3f, -1f));
    }

    [Fact]
    public void Parts_are_split_by_weight_and_unit_price()
    {
        var parts = AnomalyGeneratorRules.ParseParts(SubspaceFrontierConfig.DefaultPartsCsv);
        Assert.Equal(4, parts.Count);
        Assert.Equal(1.0f, parts.Sum(p => p.weight), 3);

        var unit = new Dictionary<string, float>
        {
            ["Signal Array"] = 3500f, ["Computing Unit"] = 5000f, ["Durable Alloy"] = 2500f, ["Conduit Cell"] = 2000f,
        };
        var counts = AnomalyGeneratorRules.MaterialCounts(2_500_000f, parts, id => unit[id]);
        Assert.Equal(214, counts["Signal Array"]);   // 2.5M * 0.3 / 3500
        Assert.Equal(150, counts["Computing Unit"]); // 2.5M * 0.3 / 5000
        Assert.Equal(200, counts["Durable Alloy"]);  // 2.5M * 0.2 / 2500
        Assert.Equal(250, counts["Conduit Cell"]);   // 2.5M * 0.2 / 2000
    }

    // ---------------------------------------------------------------- level

    [Fact]
    public void ResolveLevel_uses_the_chosen_base_plus_offset()
    {
        Assert.Equal(40, SubspaceFrontierRules.ResolveLevel(FrontierLevelBase.Host, 0, 40, 75, 20, 100));
        Assert.Equal(50, SubspaceFrontierRules.ResolveLevel(FrontierLevelBase.Host, 10, 40, 75, 20, 100));
        Assert.Equal(75, SubspaceFrontierRules.ResolveLevel(FrontierLevelBase.Commander, 0, 40, 75, 20, 100));
        Assert.Equal(80, SubspaceFrontierRules.ResolveLevel(FrontierLevelBase.Commander, 5, 40, 75, 20, 100));
        Assert.Equal(70, SubspaceFrontierRules.ResolveLevel(FrontierLevelBase.Commander, -5, 40, 75, 20, 100));
    }

    [Fact]
    public void ResolveLevel_clamps_offset_range_floor_and_ceiling()
    {
        Assert.Equal(60, SubspaceFrontierRules.ResolveLevel(FrontierLevelBase.Host, 999, 40, 75, 20, 100));
        Assert.Equal(20, SubspaceFrontierRules.ResolveLevel(FrontierLevelBase.Host, -999, 40, 75, 20, 100));
        Assert.Equal(1, SubspaceFrontierRules.ResolveLevel(FrontierLevelBase.Host, -20, 5, 75, 20, 100));
        Assert.Equal(100, SubspaceFrontierRules.ResolveLevel(FrontierLevelBase.Commander, 20, 40, 95, 20, 100));
        Assert.Equal(1, SubspaceFrontierRules.ResolveLevel(FrontierLevelBase.Host, 0, 0, 0, 20, 100));
        Assert.Equal(5, SubspaceFrontierRules.ClampOffset(5, 20));
        Assert.Equal(0, SubspaceFrontierRules.ClampOffset(5, 0));
    }

    [Fact]
    public void ResolveLevel_goes_past_100_with_the_default_cap()
    {
        int cap = SubspaceFrontierConfig.DefaultMaxSystemLevel;
        Assert.True(cap > 100);
        Assert.Equal(116, SubspaceFrontierRules.ResolveLevel(FrontierLevelBase.Host, 10, 106, 100, 20, cap));
        // Commander level with Vanguard levels (effective level above 100).
        Assert.Equal(125, SubspaceFrontierRules.ResolveLevel(FrontierLevelBase.Commander, 20, 80, 105, 20, cap));
    }

    [Fact]
    public void DescribeLevel_reads_naturally()
    {
        Assert.Equal("Host system level", SubspaceFrontierRules.DescribeLevel(FrontierLevelBase.Host, 0));
        Assert.Equal("Host system level +10", SubspaceFrontierRules.DescribeLevel(FrontierLevelBase.Host, 10));
        Assert.Equal("Commander level -2", SubspaceFrontierRules.DescribeLevel(FrontierLevelBase.Commander, -2));
    }

    // ---------------------------------------------------------------- chart check

    private static FrontierChartCheck Ready() => new()
    {
        Active = true, Tier = 5, RequiredTier = 5, AnchoredElsewhere = false, HostOwned = true,
        SystemsCharted = 0, MaxSystems = 12, ChartRunning = false, UnknownMaterial = false,
        Credits = 50_000_000L, Cost = 10_000_000L, MaterialsAvailable = true,
    };

    [Fact]
    public void CheckChart_allows_a_ready_chart()
    {
        Assert.Equal(FrontierRefusal.None, SubspaceFrontierRules.CheckChart(Ready()));
    }

    [Fact]
    public void CheckChart_refuses_in_priority_order()
    {
        var c = Ready(); c.Active = false;
        Assert.Equal(FrontierRefusal.Inactive, SubspaceFrontierRules.CheckChart(c));
        c = Ready(); c.Tier = 4;
        Assert.Equal(FrontierRefusal.NotMaxTier, SubspaceFrontierRules.CheckChart(c));
        c = Ready(); c.AnchoredElsewhere = true;
        Assert.Equal(FrontierRefusal.OtherAnchor, SubspaceFrontierRules.CheckChart(c));
        c = Ready(); c.HostOwned = false;
        Assert.Equal(FrontierRefusal.HostNotOwned, SubspaceFrontierRules.CheckChart(c));
        c = Ready(); c.SystemsCharted = 12;
        Assert.Equal(FrontierRefusal.CapReached, SubspaceFrontierRules.CheckChart(c));
        c = Ready(); c.ChartRunning = true;
        Assert.Equal(FrontierRefusal.ChartRunning, SubspaceFrontierRules.CheckChart(c));
        c = Ready(); c.UnknownMaterial = true;
        Assert.Equal(FrontierRefusal.UnknownMaterial, SubspaceFrontierRules.CheckChart(c));
        c = Ready(); c.Credits = 1;
        Assert.Equal(FrontierRefusal.NotEnoughCredits, SubspaceFrontierRules.CheckChart(c));
        c = Ready(); c.MaterialsAvailable = false;
        Assert.Equal(FrontierRefusal.NotEnoughMaterials, SubspaceFrontierRules.CheckChart(c));
    }

    [Fact]
    public void Lowering_the_cap_only_blocks_new_charts()
    {
        var c = Ready(); c.SystemsCharted = 8; c.MaxSystems = 6;
        Assert.Equal(FrontierRefusal.CapReached, SubspaceFrontierRules.CheckChart(c));
        c.MaxSystems = 9;
        Assert.Equal(FrontierRefusal.None, SubspaceFrontierRules.CheckChart(c));
    }

    [Fact]
    public void Every_refusal_has_text()
    {
        foreach (FrontierRefusal refusal in Enum.GetValues(typeof(FrontierRefusal)))
            Assert.False(string.IsNullOrWhiteSpace(SubspaceFrontierRules.Describe(refusal)));
        foreach (FrontierSpecialty specialty in Enum.GetValues(typeof(FrontierSpecialty)))
            Assert.False(string.IsNullOrWhiteSpace(SubspaceFrontierRules.Describe(specialty)));
    }

    // ---------------------------------------------------------------- links and placement

    [Fact]
    public void LinkFor_makes_system_one_the_hub()
    {
        Assert.Equal((0, 1), SubspaceFrontierRules.LinkFor(1));
        Assert.Equal((1, 2), SubspaceFrontierRules.LinkFor(2));
        Assert.Equal((1, 12), SubspaceFrontierRules.LinkFor(12));
        // Every system is at most two jumps from the host: host - 1 - n.
        for (int n = 2; n <= 12; n++) Assert.Equal(1, SubspaceFrontierRules.LinkFor(n).from);
    }

    [Fact]
    public void SystemPosition_puts_system_one_in_the_middle_and_the_rest_on_a_hex_lattice()
    {
        const float pitch = 28.83f;
        Assert.Equal((0f, 0f), SubspaceFrontierRules.SystemPosition(1, pitch));

        // The first ring is the six neighbours of system 1, all one pitch away.
        for (int n = 2; n <= 7; n++)
        {
            var (x, y) = SubspaceFrontierRules.SystemPosition(n, pitch);
            Assert.Equal(pitch, (float)Math.Sqrt(x * x + y * y), 2);
        }

        // No two systems share a spot, and no two are closer than one pitch.
        var all = Enumerable.Range(1, 19).Select(n => SubspaceFrontierRules.SystemPosition(n, pitch)).ToList();
        for (int i = 0; i < all.Count; i++)
        {
            for (int j = i + 1; j < all.Count; j++)
            {
                float dx = all[i].x - all[j].x, dy = all[i].y - all[j].y;
                Assert.True(Math.Sqrt(dx * dx + dy * dy) >= pitch - 0.01f, $"systems {i + 1} and {j + 1} are too close");
            }
        }
    }

    // ---------------------------------------------------------------- content

    [Fact]
    public void RollContent_matches_each_specialty()
    {
        Func<int, int, int> low = (min, max) => min;
        Func<int, int, int> high = (min, max) => max;

        var mining = SubspaceFrontierRules.RollContent(FrontierSpecialty.RichMining, high);
        Assert.Equal(5, mining.MiningFields);
        var salvage = SubspaceFrontierRules.RollContent(FrontierSpecialty.RichSalvage, high);
        Assert.Equal(5, salvage.SalvageSites);
        var combat = SubspaceFrontierRules.RollContent(FrontierSpecialty.HighLevelCombat, low);
        Assert.Equal(4, combat.CombatSites);

        var quiet = SubspaceFrontierRules.RollContent(FrontierSpecialty.QuietIndustrial, high);
        Assert.True(quiet.Quiet);
        Assert.Equal(0, quiet.CombatSites);
        Assert.True(quiet.MiningFields >= 1);

        foreach (FrontierSpecialty s in Enum.GetValues(typeof(FrontierSpecialty)))
            Assert.True(SubspaceFrontierRules.RollContent(s, null).MiningFields >= 0);
    }

    [Fact]
    public void ParseEnum_falls_back_for_unknown_text()
    {
        Assert.Equal(FrontierSpecialty.RichSalvage, SubspaceFrontierRules.ParseEnum("richsalvage", FrontierSpecialty.QuietIndustrial));
        Assert.Equal(FrontierSpecialty.QuietIndustrial, SubspaceFrontierRules.ParseEnum("nope", FrontierSpecialty.QuietIndustrial));
        Assert.Equal(FrontierSpecialty.QuietIndustrial, SubspaceFrontierRules.ParseEnum("99", FrontierSpecialty.QuietIndustrial));
        Assert.Equal(FrontierLevelBase.Host, SubspaceFrontierRules.ParseEnum(null, FrontierLevelBase.Host));
    }

    // ---------------------------------------------------------------- state json

    private static SubspaceFrontierState SampleState()
    {
        var state = new SubspaceFrontierState
        {
            AnchorStationGuid = "gen-1", HostSystemGuid = "sys-host", SectorGuid = "sector-1",
            TotalSystemsCharted = 2, TotalCreditsSpent = 25_000_000L, LastNote = "Charted Aldera.",
        };
        state.Systems.Add(new FrontierSystemRecord { Guid = "s1", Index = 1, Specialty = FrontierSpecialty.RichMining, LevelBase = FrontierLevelBase.Commander, LevelOffset = 3, Level = 78, ChartedAt = 100.5 });
        state.Systems.Add(new FrontierSystemRecord { Guid = "s2", Index = 2, Specialty = FrontierSpecialty.HighLevelCombat, LevelBase = FrontierLevelBase.Host, LevelOffset = 10, Level = 50, ChartedAt = 9000 });
        state.Links.Add(new FrontierLinkRecord { FromIndex = 0, ToIndex = 1, FromGateGuid = "g-host", ToGateGuid = "g-1a", FromX = 1.5f, FromY = -2f, ToX = 3f, ToY = 4f, HasPositions = true });
        state.Links.Add(new FrontierLinkRecord { FromIndex = 1, ToIndex = 2, FromGateGuid = "g-1b", ToGateGuid = "g-2" });
        state.Job = new FrontierChartJob { Index = 3, Specialty = FrontierSpecialty.QuietIndustrial, LevelBase = FrontierLevelBase.Host, LevelOffset = 0, Level = 40, StartedAt = 10, EndsAt = 36010 };
        return state;
    }

    [Fact]
    public void State_round_trips_through_json()
    {
        var sector = new JsonObject { { "guid", "sector-1" }, { "systems", new JsonArray() } };
        var json = SampleState().ToJson(sector).ToString();
        var back = SubspaceFrontierState.FromJson(JsonValue.Parse(json));

        Assert.NotNull(back);
        Assert.Equal("gen-1", back.AnchorStationGuid);
        Assert.Equal("sys-host", back.HostSystemGuid);
        Assert.Equal("sector-1", back.SectorGuid);
        Assert.True(back.HasFrontier);
        Assert.Equal(2, back.ChartedCount);
        Assert.Equal(25_000_000L, back.TotalCreditsSpent);
        Assert.Equal("Charted Aldera.", back.LastNote);

        var s1 = back.FindSystem("s1");
        Assert.Equal(FrontierSpecialty.RichMining, s1.Specialty);
        Assert.Equal(FrontierLevelBase.Commander, s1.LevelBase);
        Assert.Equal(3, s1.LevelOffset);
        Assert.Equal(78, s1.Level);
        Assert.Equal(2, back.FindSystem(2).Index);
        Assert.True(back.IsFrontierSystem("s2"));
        Assert.False(back.IsFrontierSystem("nope"));

        Assert.Equal(2, back.Links.Count);
        var link = back.Links[0];
        Assert.Equal((0, 1), (link.FromIndex, link.ToIndex));
        Assert.True(link.HasPositions);
        Assert.Equal(1.5f, link.FromX);
        Assert.Equal("g-1a", link.ToGateGuid);
        Assert.False(back.Links[1].HasPositions);

        Assert.NotNull(back.Job);
        Assert.Equal(3, back.Job.Index);
        Assert.Equal(36010, back.Job.EndsAt);
        Assert.True(back.SectorJson.IsJsonObject);
    }

    [Fact]
    public void State_round_trips_a_saved_location_and_no_job()
    {
        var state = SampleState();
        state.Job = null;
        state.SavedLocationSystemGuid = "s2";
        state.SavedLocationPoiGuid = "poi-9";
        var back = SubspaceFrontierState.FromJson(JsonValue.Parse(state.ToJson(JsonValue.Null).ToString()));
        Assert.Null(back.Job);
        Assert.Equal("s2", back.SavedLocationSystemGuid);
        Assert.Equal("poi-9", back.SavedLocationPoiGuid);
        Assert.True(back.SectorJson.IsNull);
    }

    [Fact]
    public void State_round_trips_a_home_station_and_omits_it_when_unset()
    {
        var state = SampleState();
        state.SavedHomeStationGuid = "outpost-7";
        var back = SubspaceFrontierState.FromJson(JsonValue.Parse(state.ToJson(JsonValue.Null).ToString()));
        Assert.Equal("outpost-7", back.SavedHomeStationGuid);

        state.SavedHomeStationGuid = string.Empty;
        var json = state.ToJson(JsonValue.Null);
        Assert.False(json.ContainsKey("home"));
        Assert.Equal(string.Empty, SubspaceFrontierState.FromJson(JsonValue.Parse(json.ToString())).SavedHomeStationGuid);
    }

    [Fact]
    public void State_round_trips_the_layout_version_and_treats_a_missing_one_as_old()
    {
        var state = SampleState();
        state.LayoutVersion = SubspaceFrontierState.CurrentLayoutVersion;
        var back = SubspaceFrontierState.FromJson(JsonValue.Parse(state.ToJson(JsonValue.Null).ToString()));
        Assert.Equal(SubspaceFrontierState.CurrentLayoutVersion, back.LayoutVersion);

        var json = state.ToJson(JsonValue.Null);
        json.Remove("layout");
        var old = SubspaceFrontierState.FromJson(JsonValue.Parse(json.ToString()));
        Assert.Equal(0, old.LayoutVersion);
        Assert.True(old.LayoutVersion < SubspaceFrontierState.CurrentLayoutVersion);
    }

    [Fact]
    public void State_FromJson_survives_garbage()
    {
        Assert.Null(SubspaceFrontierState.FromJson(JsonValue.Null));
        Assert.Null(SubspaceFrontierState.FromJson(JsonValue.Parse("[1,2]")));

        var back = SubspaceFrontierState.FromJson(JsonValue.Parse(@"{
            ""sectorGuid"": ""x"",
            ""systems"": [ 5, {""guid"": """"}, {""guid"":""a"",""index"":0}, {""guid"":""ok"",""index"":1,""specialty"":""Bogus""}, {""guid"":""dup"",""index"":1} ],
            ""links"": [ {""from"":0}, {""from"":2,""to"":2}, {""from"":-1,""to"":3}, {""from"":0,""to"":1,""fromX"":1} ],
            ""job"": {""index"":0}
        }"));
        Assert.NotNull(back);
        Assert.Single(back.Systems);
        Assert.Equal(FrontierSpecialty.QuietIndustrial, back.Systems[0].Specialty);
        Assert.Single(back.Links);
        Assert.False(back.Links[0].HasPositions);
        Assert.Null(back.Job);
    }

    [Fact]
    public void An_empty_state_has_no_frontier()
    {
        var state = new SubspaceFrontierState();
        Assert.False(state.HasFrontier);
        Assert.Equal(0, state.ChartedCount);
        Assert.Null(state.FindSystem("anything"));
        Assert.Null(state.FindSystem(1));
    }
}

public class SubspaceFrontierTelemetryTests
{
    [Fact]
    public void Idle_frontier_reports_counts_and_no_chart()
    {
        var counts = new Dictionary<string, int> { ["Rich Mining"] = 2, ["Quiet Industrial"] = 1 };
        var t = SubspaceFrontierTelemetryBridge.BuildTelemetry(true, true, 3, 12, counts, null, true, 500.0, "Charted Aldera.");

        Assert.Equal("Idle", t["status"]);
        Assert.Equal(3, t["systemsCharted"]);
        Assert.Equal(12, t["maxSystems"]);
        Assert.Equal("1 Quiet Industrial, 2 Rich Mining", t["specialties"]);
        Assert.Equal(true, t["linkOpen"]);
        Assert.Equal(0, t["chartIndex"]);
        Assert.Equal(-1.0, t["etaSeconds"]);
        Assert.Equal("Charted Aldera.", t["lastNote"]);
    }

    [Fact]
    public void A_running_chart_reports_progress_and_eta()
    {
        var job = new FrontierChartJob { Index = 4, Specialty = FrontierSpecialty.HighLevelCombat, Level = 55, StartedAt = 0, EndsAt = 1000 };
        var t = SubspaceFrontierTelemetryBridge.BuildTelemetry(true, true, 3, 12, null, job, true, 250.0, null);

        Assert.Equal("Charting", t["status"]);
        Assert.Equal(4, t["chartIndex"]);
        Assert.Equal("High-Level Combat", t["chartSpecialty"]);
        Assert.Equal(55, t["chartLevel"]);
        Assert.Equal(25.0, t["progressPct"]);
        Assert.Equal(750.0, t["etaSeconds"]);
        Assert.Equal(string.Empty, t["specialties"]);
        Assert.Equal(string.Empty, t["lastNote"]);
    }

    [Fact]
    public void A_chart_waits_while_the_host_is_not_operating()
    {
        var job = new FrontierChartJob { Index = 1, StartedAt = 0, EndsAt = 100 };
        var t = SubspaceFrontierTelemetryBridge.BuildTelemetry(true, false, 0, 12, null, job, false, 10.0, null);
        Assert.Equal("Paused", t["status"]);
        Assert.Equal(false, t["linkOpen"]);
    }

    [Fact]
    public void A_full_frontier_says_so()
    {
        var t = SubspaceFrontierTelemetryBridge.BuildTelemetry(true, true, 12, 12, null, null, true, 0.0, null);
        Assert.Equal("Full", t["status"]);
        var empty = SubspaceFrontierTelemetryBridge.BuildTelemetry(false, true, 0, 0, null, null, true, 0.0, null);
        Assert.Equal("Idle", empty["status"]);
    }
}

public class SubspaceFrontierSaveJsonTests
{
    private static JsonObject Map(params (string guid, int quadrant)[] sectors)
    {
        var sectorArray = new JsonArray();
        foreach (var (guid, quadrant) in sectors)
            sectorArray.Add(new JsonObject { { "guid", guid }, { "quadrant", quadrant }, { "systems", new JsonArray() } });
        return new JsonObject
        {
            { "sectors", sectorArray },
            { "quadrants", new JsonArray { new JsonObject { { "id", 0 } }, new JsonObject { { "id", 8 }, { "name", "Expeditions & Subspace Frontier" } } } },
        };
    }

    [Fact]
    public void ExtractSector_lifts_only_the_frontier_sector_and_keeps_order()
    {
        var map = Map(("a", 1), ("frontier", 8), ("b", 2));
        var found = SubspaceFrontierSaveJson.ExtractSector(map, "frontier");

        Assert.True(found.IsJsonObject);
        Assert.Equal("frontier", found["guid"].AsString);
        var left = map["sectors"].AsJsonArray.Select(s => s["guid"].AsString).ToList();
        Assert.Equal(new[] { "a", "b" }, left);
    }

    [Fact]
    public void ExtractSector_leaves_the_map_alone_when_the_sector_is_missing()
    {
        var map = Map(("a", 1), ("b", 2));
        Assert.True(SubspaceFrontierSaveJson.ExtractSector(map, "nope").IsNull);
        Assert.Equal(2, map["sectors"].AsJsonArray.Count);
        Assert.True(SubspaceFrontierSaveJson.ExtractSector(null, "x").IsNull);
        Assert.True(SubspaceFrontierSaveJson.ExtractSector(new JsonObject(), "x").IsNull);
    }

    [Fact]
    public void The_shared_quadrant_is_dropped_when_no_saved_sector_uses_it()
    {
        var map = Map(("a", 1), ("frontier", 8));
        SubspaceFrontierSaveJson.ExtractSector(map, "frontier");
        SubspaceFrontierSaveJson.StripQuadrantIfUnused(map, 8);

        var ids = map["quadrants"].AsJsonArray.Select(q => q["id"].AsInteger).ToList();
        Assert.Equal(new[] { 0 }, ids);
    }

    [Fact]
    public void The_shared_quadrant_stays_while_an_expedition_sector_is_saved_in_it()
    {
        var map = Map(("a", 1), ("frontier", 8), ("expedition", 8));
        SubspaceFrontierSaveJson.ExtractSector(map, "frontier");
        SubspaceFrontierSaveJson.StripQuadrantIfUnused(map, 8);

        Assert.Equal(2, map["quadrants"].AsJsonArray.Count);
        Assert.Equal(new[] { "a", "expedition" }, map["sectors"].AsJsonArray.Select(s => s["guid"].AsString).ToArray());
    }

    [Fact]
    public void A_stripped_save_has_nothing_of_the_frontier_left_in_the_vanilla_map()
    {
        var map = Map(("a", 1), ("frontier", 8));
        var sector = SubspaceFrontierSaveJson.ExtractSector(map, "frontier");
        SubspaceFrontierSaveJson.StripQuadrantIfUnused(map, 8);

        string vanilla = map.ToString();
        Assert.DoesNotContain("frontier", vanilla);
        Assert.DoesNotContain("Subspace", vanilla);

        // ...and the lifted sector round-trips through frontierData intact.
        var state = new SubspaceFrontierState { SectorGuid = "frontier" };
        var back = SubspaceFrontierState.FromJson(JsonValue.Parse(state.ToJson(sector).ToString()));
        Assert.Equal("frontier", back.SectorJson["guid"].AsString);
        Assert.Equal(8, back.SectorJson["quadrant"].AsInteger);
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using BepInEx.Configuration;
using CustomOutposts.AnomalyGenerator;
using CustomOutposts.Core;
using OutpostLeasing;
using Source.Galaxy.POI;
using Xunit;

namespace CustomOutposts.Tests;

public sealed class AnomalyGeneratorLogicTests
{
    private const int WormholeMinTier = 4;

    private static AnomalyGeneratorConfig NewConfig(out string path)
    {
        path = Path.Combine(Path.GetTempPath(), "anomaly-generator-tests-" + Guid.NewGuid().ToString("N") + ".cfg");
        return new AnomalyGeneratorConfig(new ConfigFile(path, saveOnInit: false));
    }

    private static AnomalyGeneratorConfig NewConfig()
    {
        var cfg = NewConfig(out string path);
        if (File.Exists(path)) File.Delete(path);
        return cfg;
    }

    // -----------------------------------------------------------------
    // Caps and cooldowns
    // -----------------------------------------------------------------

    [Fact]
    public void RiftCap_IsOnePerOutpost()
    {
        for (int tier = 1; tier <= 5; tier++)
        {
            Assert.Equal(1, AnomalyGeneratorRules.RiftCap(tier));
            Assert.Equal(AnomalyRefusal.None, AnomalyGeneratorRules.CheckSlot(AnomalyKind.Rift, tier, 0, 100.0, 0.0, WormholeMinTier));
            Assert.Equal(AnomalyRefusal.RiftAlreadyOpen, AnomalyGeneratorRules.CheckSlot(AnomalyKind.Rift, tier, 1, 100.0, 0.0, WormholeMinTier));
            Assert.Equal(AnomalyRefusal.RiftAlreadyOpen, AnomalyGeneratorRules.CheckSlot(AnomalyKind.Rift, tier, 2, 100.0, 0.0, WormholeMinTier));
        }
    }

    [Fact]
    public void WormholeCap_IsZeroBelowWormholeTierAndOneFromIt()
    {
        Assert.Equal(0, AnomalyGeneratorRules.WormholeCap(1, WormholeMinTier));
        Assert.Equal(0, AnomalyGeneratorRules.WormholeCap(3, WormholeMinTier));
        Assert.Equal(1, AnomalyGeneratorRules.WormholeCap(4, WormholeMinTier));
        Assert.Equal(1, AnomalyGeneratorRules.WormholeCap(5, WormholeMinTier));

        Assert.Equal(AnomalyRefusal.TierTooLow, AnomalyGeneratorRules.CheckSlot(AnomalyKind.Wormhole, 3, 0, 0.0, 0.0, WormholeMinTier));
        Assert.Equal(AnomalyRefusal.None, AnomalyGeneratorRules.CheckSlot(AnomalyKind.Wormhole, 4, 0, 0.0, 0.0, WormholeMinTier));
        Assert.Equal(AnomalyRefusal.WormholeAlreadyOpen, AnomalyGeneratorRules.CheckSlot(AnomalyKind.Wormhole, 5, 1, 0.0, 0.0, WormholeMinTier));
    }

    [Fact]
    public void RiftAndWormholeSlotsAreIndependent()
    {
        // An open Rift does not use the Wormhole slot and vice versa: each kind is checked with its own count.
        Assert.Equal(AnomalyRefusal.None, AnomalyGeneratorRules.CheckSlot(AnomalyKind.Wormhole, 5, 0, 0.0, 0.0, WormholeMinTier));
        Assert.Equal(AnomalyRefusal.None, AnomalyGeneratorRules.CheckSlot(AnomalyKind.Rift, 5, 0, 0.0, 0.0, WormholeMinTier));
    }

    [Fact]
    public void Cooldown_BlocksUntilItEnds()
    {
        double until = AnomalyGeneratorRules.CooldownEnd(1000.0, 15f);
        Assert.Equal(1000.0 + 15 * 60, until);
        Assert.Equal(AnomalyRefusal.OnCooldown, AnomalyGeneratorRules.CheckSlot(AnomalyKind.Rift, 5, 0, until - 1, until, WormholeMinTier));
        Assert.Equal(AnomalyRefusal.None, AnomalyGeneratorRules.CheckSlot(AnomalyKind.Rift, 5, 0, until, until, WormholeMinTier));
        // An open Rift is reported before the cooldown.
        Assert.Equal(AnomalyRefusal.RiftAlreadyOpen, AnomalyGeneratorRules.CheckSlot(AnomalyKind.Rift, 5, 1, 0, until, WormholeMinTier));
        Assert.Equal(1000.0, AnomalyGeneratorRules.CooldownEnd(1000.0, 0f));
        Assert.Equal(1000.0, AnomalyGeneratorRules.CooldownEnd(1000.0, float.NaN));
    }

    [Fact]
    public void ShouldCollapseRift_WaitsForFleetAndCacheGrace()
    {
        const double collapseAt = 5000.0;
        Assert.False(AnomalyGeneratorRules.ShouldCollapseRift(4999, collapseAt, inUse: false, cacheWaiting: false, 3600));
        Assert.True(AnomalyGeneratorRules.ShouldCollapseRift(5000, collapseAt, inUse: false, cacheWaiting: false, 3600));
        // Never while the fleet is inside or at the Rift, however late.
        Assert.False(AnomalyGeneratorRules.ShouldCollapseRift(99999, collapseAt, inUse: true, cacheWaiting: false, 3600));
        // An uncollected cache holds it open for the grace period only.
        Assert.False(AnomalyGeneratorRules.ShouldCollapseRift(5000 + 3599, collapseAt, inUse: false, cacheWaiting: true, 3600));
        Assert.True(AnomalyGeneratorRules.ShouldCollapseRift(5000 + 3600, collapseAt, inUse: false, cacheWaiting: true, 3600));
        Assert.True(AnomalyGeneratorRules.ShouldCollapseRift(5000, collapseAt, inUse: false, cacheWaiting: true, 0));
    }

    [Fact]
    public void CollapseAt_UsesMinutesWithAOneMinuteFloor()
    {
        Assert.Equal(100.0 + 30 * 60, AnomalyGeneratorRules.CollapseAt(100.0, 30f));
        Assert.Equal(160.0, AnomalyGeneratorRules.CollapseAt(100.0, 0f));
    }

    // -----------------------------------------------------------------
    // Save / load: closings noticed after a load still start the cooldown
    // -----------------------------------------------------------------

    [Fact]
    public void StateReconcile_StartsCooldownWhenTrackedRiftIsGone()
    {
        var state = new AnomalyGeneratorState();
        Assert.False(state.Reconcile(AnomalyKind.Rift, "rift-1", 100.0, 30f));
        Assert.Equal("rift-1", state.TrackedRiftGuid);
        Assert.Equal(0.0, state.RiftCooldownUntil);

        // Still open: nothing changes.
        Assert.False(state.Reconcile(AnomalyKind.Rift, "rift-1", 200.0, 30f));

        // Gone: cooldown starts now and the slot is free again.
        Assert.True(state.Reconcile(AnomalyKind.Rift, string.Empty, 300.0, 30f));
        Assert.Equal(300.0 + 30 * 60, state.RiftCooldownUntil);
        Assert.Equal(string.Empty, state.TrackedRiftGuid);

        // The Wormhole slot is untouched.
        Assert.Equal(0.0, state.WormholeCooldownUntil);
    }

    [Fact]
    public void StateReconcile_NeverShortensAnExistingCooldown()
    {
        var state = new AnomalyGeneratorState { TrackedWormholeGuid = "w", WormholeCooldownUntil = 99999.0 };
        Assert.True(state.Reconcile(AnomalyKind.Wormhole, string.Empty, 10.0, 1f));
        Assert.Equal(99999.0, state.WormholeCooldownUntil);
    }

    [Fact]
    public void State_RoundTripsThroughJson()
    {
        var state = new AnomalyGeneratorState
        {
            TrackedRiftGuid = "rift-guid",
            TrackedWormholeGuid = "wormhole-guid",
            RiftCooldownUntil = 1234.5,
            WormholeCooldownUntil = 6789.25,
            BoostSelected = true,
            TotalRiftsOpened = 7,
            TotalWormholesOpened = 2,
            TotalCreditsSpent = 5_000_000L,
        };

        var loaded = AnomalyGeneratorState.FromJson(state.ToJson());
        Assert.Equal("rift-guid", loaded.TrackedRiftGuid);
        Assert.Equal("wormhole-guid", loaded.TrackedWormholeGuid);
        Assert.Equal(1234.5, loaded.RiftCooldownUntil);
        Assert.Equal(6789.25, loaded.WormholeCooldownUntil);
        Assert.True(loaded.BoostSelected);
        Assert.Equal(7, loaded.TotalRiftsOpened);
        Assert.Equal(2, loaded.TotalWormholesOpened);
        Assert.Equal(5_000_000L, loaded.TotalCreditsSpent);

        var empty = AnomalyGeneratorState.FromJson(null);
        Assert.Equal(string.Empty, empty.TrackedRiftGuid);
        Assert.Equal(0.0, empty.RiftCooldownUntil);
    }

    [Fact]
    public void Tag_RoundTripsThroughJsonAndRejectsGarbage()
    {
        var tag = new AnomalyTag
        {
            StationGuid = "station-1",
            Kind = AnomalyKind.Rift,
            OpenedAt = 10.0,
            CollapseAt = 1810.0,
            LevelBoost = 4,
            RiftShips = 3,
            RiftMaxSize = 5,
        };
        var loaded = AnomalyTag.FromJson(tag.ToJson());
        Assert.NotNull(loaded);
        Assert.Equal("station-1", loaded.StationGuid);
        Assert.Equal(AnomalyKind.Rift, loaded.Kind);
        Assert.Equal(10.0, loaded.OpenedAt);
        Assert.Equal(1810.0, loaded.CollapseAt);
        Assert.Equal(4, loaded.LevelBoost);
        Assert.Equal(3, loaded.RiftShips);
        Assert.Equal(5, loaded.RiftMaxSize);

        var wormhole = AnomalyTag.FromJson(new AnomalyTag { StationGuid = "s", Kind = AnomalyKind.Wormhole, LevelBoost = 2 }.ToJson());
        Assert.Equal(AnomalyKind.Wormhole, wormhole.Kind);
        Assert.Equal(2, wormhole.LevelBoost);

        Assert.Null(AnomalyTag.FromJson(LightJson.JsonValue.Null));
        Assert.Null(AnomalyTag.FromJson(new LightJson.JsonObject { { "kind", "Rift" } }));
        Assert.Null(AnomalyTag.FromJson(new LightJson.JsonObject { { "stationGuid", "" } }));
    }

    // -----------------------------------------------------------------
    // Tier scaling (shipped defaults)
    // -----------------------------------------------------------------

    [Fact]
    public void Defaults_ScaleTheRightWayWithTier()
    {
        var cfg = NewConfig();
        for (int tier = 2; tier <= 5; tier++)
        {
            Assert.True(cfg.GetRiftCollapseMinutes(tier) > cfg.GetRiftCollapseMinutes(tier - 1), $"collapse should lengthen at T{tier}");
            Assert.True(cfg.GetRiftCooldownMinutes(tier) < cfg.GetRiftCooldownMinutes(tier - 1), $"cooldown should shorten at T{tier}");
            Assert.True(cfg.GetRiftMinShips(tier) >= cfg.GetRiftMinShips(tier - 1));
            Assert.True(cfg.GetRiftMinSize(tier) >= cfg.GetRiftMinSize(tier - 1));
            Assert.True(cfg.GetLevelBoost(tier) >= cfg.GetLevelBoost(tier - 1));
            Assert.True(cfg.GetStorageM3(tier) > cfg.GetStorageM3(tier - 1));
        }

        Assert.Equal(1, cfg.GetRiftMinShips(1));
        Assert.Equal(1, cfg.GetRiftMinSize(1));
        Assert.Equal(0, cfg.GetLevelBoost(1));
        Assert.Equal(0, cfg.GetLevelBoost(2));
        Assert.True(cfg.GetLevelBoost(5) > 0);

        Assert.False(AnomalyGeneratorRules.CanChooseRiftType(1, cfg.GetChooseTypeMinTier()));
        Assert.True(AnomalyGeneratorRules.CanChooseRiftType(2, cfg.GetChooseTypeMinTier()));
        Assert.True(AnomalyGeneratorRules.CanChooseRiftType(3, cfg.GetChooseTypeMinTier()));
        Assert.False(AnomalyGeneratorRules.CanOpenWormhole(3, cfg.GetWormholeMinTier()));
        Assert.True(AnomalyGeneratorRules.CanOpenWormhole(4, cfg.GetWormholeMinTier()));
        Assert.True(AnomalyGeneratorRules.CanOpenWormhole(5, cfg.GetWormholeMinTier()));

        // Wormhole settings are only meaningful from the wormhole tier.
        Assert.True(cfg.GetWormholeCredits(4) > 0);
        Assert.True(cfg.GetWormholeMaterialValue(5) > 0);
        Assert.True(cfg.GetWormholeCollapseMinutes(5) >= cfg.GetWormholeCollapseMinutes(4));
        Assert.True(cfg.GetWormholeCooldownMinutes(5) <= cfg.GetWormholeCooldownMinutes(4));
    }

    [Fact]
    public void Config_FallsBackToDefaultsOnMalformedValues()
    {
        var cfg = NewConfig();
        cfg.RiftCollapseMinutesByTier.Value = "bad";
        cfg.RiftParts.Value = "nonsense";
        cfg.BoostCostMultiplier.Value = 0.5f;
        Assert.Equal(AnomalyGeneratorConfig.DefaultRiftCollapseMinutesByTier[2], cfg.GetRiftCollapseMinutes(3));
        Assert.Equal(AnomalyGeneratorRules.ParseParts(AnomalyGeneratorConfig.DefaultRiftPartsCsv), cfg.GetRiftParts());
        Assert.Equal(1f, cfg.GetBoostCostMultiplier());
    }

    // -----------------------------------------------------------------
    // Level
    // -----------------------------------------------------------------

    [Fact]
    public void Level_MatchesSystemWithOptionalBoost()
    {
        Assert.Equal(52, AnomalyGeneratorRules.EffectiveLevel(52, 6, boostRequested: false));
        Assert.Equal(58, AnomalyGeneratorRules.EffectiveLevel(52, 6, boostRequested: true));
        Assert.Equal(52, AnomalyGeneratorRules.EffectiveLevel(52, 0, boostRequested: true));
        Assert.Equal(52, AnomalyGeneratorRules.EffectiveLevel(52, -3, boostRequested: true));
    }

    [Fact]
    public void Level_BoostIsCappedAtCommanderLevelButNeverBelowSystem()
    {
        // Commander 60, system 57, boost +6: only +3 applies.
        Assert.Equal(3, AnomalyGeneratorRules.AppliedBoost(57, 6, levelCap: 60));
        Assert.Equal(60, AnomalyGeneratorRules.EffectiveLevel(57, 6, boostRequested: true, levelCap: 60));
        // Commander below the system: no boost, and the Rift stays at the system level.
        Assert.Equal(0, AnomalyGeneratorRules.AppliedBoost(70, 6, levelCap: 65));
        Assert.Equal(70, AnomalyGeneratorRules.EffectiveLevel(70, 6, boostRequested: true, levelCap: 65));
        // No cap: the full boost.
        Assert.Equal(6, AnomalyGeneratorRules.AppliedBoost(70, 6, levelCap: 0));
        Assert.Equal(76, AnomalyGeneratorRules.WormholeLevel(70, AnomalyGeneratorRules.AppliedBoost(70, 6, 80)));
    }

    [Fact]
    public void Level_RiftsNeedLevel40AndBoostCanReachIt()
    {
        Assert.True(AnomalyGeneratorRules.IsRiftLevelTooLow(39));
        Assert.False(AnomalyGeneratorRules.IsRiftLevelTooLow(40));
        Assert.True(AnomalyGeneratorRules.IsRiftLevelTooLow(AnomalyGeneratorRules.EffectiveLevel(35, 4, false)));
        Assert.False(AnomalyGeneratorRules.IsRiftLevelTooLow(AnomalyGeneratorRules.EffectiveLevel(36, 4, true)));
    }

    [Fact]
    public void Level_WormholesKeepTheExpeditionFloor()
    {
        Assert.Equal(65, AnomalyGeneratorRules.WormholeLevel(50, 0));
        Assert.Equal(65, AnomalyGeneratorRules.WormholeLevel(55, 6));
        Assert.Equal(70, AnomalyGeneratorRules.WormholeLevel(70, 0));
        Assert.Equal(76, AnomalyGeneratorRules.WormholeLevel(70, 6));
    }

    // -----------------------------------------------------------------
    // Rift size
    // -----------------------------------------------------------------

    [Fact]
    public void SizeFloor_T1LeavesTheGameRollAlone()
    {
        var rolled = new RiftSize(2, 3);
        var result = AnomalyGeneratorRules.ApplySizeFloor(rolled, 1, 1, 4, 6, industry: false);
        Assert.Equal(2, result.Ships);
        Assert.Equal(3, result.MaxSize);
    }

    [Fact]
    public void SizeFloor_RaisesTheRollButStaysWithinLevelCaps()
    {
        // T5 floor (4 ships, Size 6) at a level that only allows 3 ships / Size 5.
        var result = AnomalyGeneratorRules.ApplySizeFloor(new RiftSize(1, 2), 4, 6, levelShipCap: 3, levelSizeCeiling: 5, industry: false);
        Assert.Equal(3, result.Ships);
        Assert.Equal(5, result.MaxSize);

        // Plenty of headroom: the floor applies in full.
        result = AnomalyGeneratorRules.ApplySizeFloor(new RiftSize(1, 1), 2, 3, 4, 6, industry: false);
        Assert.Equal(2, result.Ships);
        Assert.Equal(3, result.MaxSize);
    }

    [Fact]
    public void SizeFloor_NeverLowersTheRollAndNeverExceedsTheGameMaximum()
    {
        var result = AnomalyGeneratorRules.ApplySizeFloor(new RiftSize(4, 6), 2, 3, 4, 6, industry: false);
        Assert.Equal(4, result.Ships);
        Assert.Equal(6, result.MaxSize);

        // Bad config / caps above the game's limits are held to 4 ships, Size 6 (bigger Rifts are removed by the game).
        result = AnomalyGeneratorRules.ApplySizeFloor(new RiftSize(1, 1), 9, 9, 9, 9, industry: false);
        Assert.Equal(AnomalyGeneratorRules.MaxRiftShips, result.Ships);
        Assert.Equal(AnomalyGeneratorRules.MaxRiftSize, result.MaxSize);
    }

    [Fact]
    public void SizeFloor_KeepsIndustryFloors()
    {
        var result = AnomalyGeneratorRules.ApplySizeFloor(new RiftSize(1, 1), 1, 1, 4, 6, industry: true);
        Assert.Equal(2, result.Ships);
        Assert.Equal(2, result.MaxSize);

        // Heavy industry Rifts may be solo.
        result = AnomalyGeneratorRules.ApplySizeFloor(new RiftSize(1, 5), 1, 1, 4, 6, industry: true);
        Assert.Equal(1, result.Ships);
        Assert.Equal(5, result.MaxSize);
    }

    // -----------------------------------------------------------------
    // Costs
    // -----------------------------------------------------------------

    [Fact]
    public void Boost_RaisesCreditsAndPartsByTheMultiplier()
    {
        var basePrice = new AnomalyPrice(400_000L, 200_000f);
        var same = AnomalyGeneratorRules.ApplyBoost(basePrice, boosted: false, 1.25f);
        Assert.Equal(400_000L, same.Credits);
        Assert.Equal(200_000f, same.MaterialValue);

        var boosted = AnomalyGeneratorRules.ApplyBoost(basePrice, boosted: true, 1.25f);
        Assert.Equal(500_000L, boosted.Credits);
        Assert.Equal(250_000f, boosted.MaterialValue);

        // A multiplier below 1 never makes the boost cheaper.
        var floor = AnomalyGeneratorRules.ApplyBoost(basePrice, boosted: true, 0.5f);
        Assert.Equal(400_000L, floor.Credits);
    }

    [Fact]
    public void MaterialCounts_SplitsValueLikeVanillaOutpostCosts()
    {
        var parts = AnomalyGeneratorRules.ParseParts("Conduit Cell:0.4,Signal Array:0.35,Circuit Board:0.25");
        var unit = new Dictionary<string, float> { ["Conduit Cell"] = 2000f, ["Signal Array"] = 3500f, ["Circuit Board"] = 5000f };
        var counts = AnomalyGeneratorRules.MaterialCounts(200_000f, parts, id => unit[id]);

        Assert.Equal(40, counts["Conduit Cell"]);   // 200k * 0.4 / 2000
        Assert.Equal(20, counts["Signal Array"]);   // 200k * 0.35 / 3500
        Assert.Equal(10, counts["Circuit Board"]);  // 200k * 0.25 / 5000
    }

    [Fact]
    public void MaterialCounts_DropsZeroCountsAndUnknownParts()
    {
        var parts = new List<(string, float)> { ("Cheap", 1f), ("Pricey", 0.001f), ("Unknown", 1f) };
        var counts = AnomalyGeneratorRules.MaterialCounts(1000f, parts, id => id switch
        {
            "Cheap" => 100f,
            "Pricey" => 1_000_000f,
            _ => float.NaN,
        });
        Assert.Equal(10, counts["Cheap"]);
        Assert.False(counts.ContainsKey("Pricey"));
        Assert.False(counts.ContainsKey("Unknown"));
        Assert.Empty(AnomalyGeneratorRules.MaterialCounts(0f, parts, _ => 1f));
    }

    [Fact]
    public void ParseParts_SkipsMalformedEntriesAndFallsBack()
    {
        var parts = AnomalyGeneratorRules.ParseParts(" Signal Array : 0.5 , bad, :1, X:-1, Y:abc, Durable Alloy:0.5");
        Assert.Equal(2, parts.Count);
        Assert.Equal(("Signal Array", 0.5f), parts[0]);
        Assert.Equal(("Durable Alloy", 0.5f), parts[1]);

        var fallback = AnomalyGeneratorRules.ParseParts("", "A:1");
        Assert.Single(fallback);
        Assert.Equal("A", fallback[0].itemId);
    }

    [Fact]
    public void PlanDraw_TakesFromStorageFirstThenDepotsNearestFirst()
    {
        var required = new Dictionary<string, int> { ["A"] = 10, ["B"] = 5 };
        var storage = new Dictionary<string, int> { ["A"] = 4, ["B"] = 5 };
        var nearDepot = new Dictionary<string, int> { ["A"] = 3 };
        var farDepot = new Dictionary<string, int> { ["A"] = 100 };

        Assert.True(AnomalyGeneratorRules.TryPlanDraw(required, new IReadOnlyDictionary<string, int>[] { storage, nearDepot, farDepot }, out var plan, out var shortfall));
        Assert.Empty(shortfall);
        Assert.Equal(4, plan[0]["A"]);
        Assert.Equal(5, plan[0]["B"]);
        Assert.Equal(3, plan[1]["A"]);
        Assert.Equal(3, plan[2]["A"]);
        Assert.False(plan[2].ContainsKey("B"));
    }

    [Fact]
    public void PlanDraw_FailsCleanlyWithNothingPlannedWhenShort()
    {
        var required = new Dictionary<string, int> { ["A"] = 10, ["B"] = 5 };
        var storage = new Dictionary<string, int> { ["A"] = 10, ["B"] = 2 };
        var depot = new Dictionary<string, int> { ["B"] = 1 };

        Assert.False(AnomalyGeneratorRules.TryPlanDraw(required, new IReadOnlyDictionary<string, int>[] { storage, depot }, out var plan, out var shortfall));
        Assert.Empty(plan);
        Assert.Single(shortfall);
        Assert.Equal(2, shortfall["B"]);

        // No sources at all.
        Assert.False(AnomalyGeneratorRules.TryPlanDraw(required, Array.Empty<IReadOnlyDictionary<string, int>>(), out plan, out shortfall));
        Assert.Equal(2, shortfall.Count);

        // Nothing required always succeeds.
        Assert.True(AnomalyGeneratorRules.TryPlanDraw(new Dictionary<string, int>(), new IReadOnlyDictionary<string, int>[] { storage }, out plan, out shortfall));
    }

    // -----------------------------------------------------------------
    // EchoMonitor telemetry bridge
    // -----------------------------------------------------------------

    private static Dictionary<string, object> Slot(Dictionary<string, object> telemetry, string key)
        => Assert.IsType<Dictionary<string, object>>(telemetry[key]);

    [Fact]
    public void Telemetry_ReportsOpenRiftWithTimeLeftAndReadyWormhole()
    {
        var state = new AnomalyGeneratorState { TotalRiftsOpened = 3, TotalWormholesOpened = 1, BoostSelected = true };
        var rift = new AnomalyOpenInfo
        {
            Open = true, Label = "Combat Rift", Level = 58, Restriction = "2 ships up to Size 3",
            OpenedAt = 1000.0, CollapseAt = 1000.0 + 3600.0,
        };

        var t = AnomalyGeneratorTelemetryBridge.BuildTelemetry(state, active: true, tier: 5, systemLevel: 52, levelBoost: 6,
            wormholeAvailable: true, rift, default, now: 1900.0, riftCooldownMinutes: 15f, wormholeCooldownMinutes: 240f);

        Assert.Equal(true, t["active"]);
        Assert.Equal(52, t["systemLevel"]);
        Assert.Equal(6, t["levelBoost"]);
        Assert.Equal(true, t["boostSelected"]);
        Assert.Equal(3, t["totalRiftsOpened"]);
        Assert.Equal(1, t["totalWormholesOpened"]);

        var r = Slot(t, "rift");
        Assert.Equal("Open", r["status"]);
        Assert.Equal("Combat Rift", r["label"]);
        Assert.Equal(58, r["level"]);
        Assert.Equal("2 ships up to Size 3", r["restriction"]);
        Assert.Equal(25.0, (double)r["progressPct"], 1);
        Assert.Equal(2700.0, (double)r["etaSeconds"], 3);
        Assert.Equal(false, r["heldOpen"]);

        Assert.Equal("Ready", Slot(t, "wormhole")["status"]);
    }

    [Fact]
    public void Telemetry_ReportsCooldownProgressAndLockedWormhole()
    {
        // Rift closed at 1000 with a 30 min cooldown; 600 s in.
        var state = new AnomalyGeneratorState { RiftCooldownUntil = 1000.0 + 1800.0 };
        var t = AnomalyGeneratorTelemetryBridge.BuildTelemetry(state, active: true, tier: 3, systemLevel: 45, levelBoost: 2,
            wormholeAvailable: false, default, default, now: 1600.0, riftCooldownMinutes: 30f, wormholeCooldownMinutes: 0f);

        var r = Slot(t, "rift");
        Assert.Equal("Recharging", r["status"]);
        Assert.Equal(33.3, (double)r["progressPct"], 1);
        Assert.Equal(1200.0, (double)r["etaSeconds"], 3);
        Assert.Equal(string.Empty, r["label"]);

        var w = Slot(t, "wormhole");
        Assert.Equal("Locked", w["status"]);
        Assert.Equal(-1.0, (double)w["etaSeconds"]);
        Assert.Equal(false, t["boostSelected"]);
    }

    [Fact]
    public void Telemetry_HeldOpenRiftAndEnteredWormholeHaveNoEta()
    {
        var rift = new AnomalyOpenInfo { Open = true, Label = "Mining Rift", Level = 60, OpenedAt = 0, CollapseAt = 100, CacheWaiting = true };
        var wormhole = new AnomalyOpenInfo { Open = true, Label = "Expedition Wormhole", Level = 70, OpenedAt = 0, CollapseAt = 50, InUse = true, NoExpiry = true };

        var t = AnomalyGeneratorTelemetryBridge.BuildTelemetry(null, active: false, tier: 4, systemLevel: 60, levelBoost: 4,
            wormholeAvailable: true, rift, wormhole, now: 200.0, riftCooldownMinutes: 20f, wormholeCooldownMinutes: 360f);

        Assert.Equal(false, t["active"]);
        Assert.Equal(0, t["totalRiftsOpened"]);

        var r = Slot(t, "rift");
        Assert.Equal("Open", r["status"]);
        Assert.Equal(true, r["heldOpen"]);
        Assert.Equal(true, r["cacheWaiting"]);
        Assert.Equal(100.0, (double)r["progressPct"]);
        Assert.Equal(-1.0, (double)r["etaSeconds"]);

        var w = Slot(t, "wormhole");
        Assert.Equal("Open", w["status"]);
        Assert.Equal(true, w["inUse"]);
        Assert.Equal(false, w["heldOpen"]);
        Assert.Equal(-1.0, (double)w["etaSeconds"]);
    }

    [Fact]
    public void Telemetry_OpenWormholeShowsEvenIfTierDropsBelowTheGate()
    {
        var wormhole = new AnomalyOpenInfo { Open = true, Label = "Expedition Wormhole", Level = 65, OpenedAt = 0, CollapseAt = 7200 };
        var t = AnomalyGeneratorTelemetryBridge.BuildTelemetry(new AnomalyGeneratorState(), true, 3, 50, 2,
            wormholeAvailable: false, default, wormhole, now: 3600.0, 30f, 0f);
        var w = Slot(t, "wormhole");
        Assert.Equal("Open", w["status"]);
        Assert.Equal(50.0, (double)w["progressPct"], 1);
        Assert.Equal(3600.0, (double)w["etaSeconds"], 3);
    }

    [Fact]
    public void Telemetry_SpanProgressClampsAndHandlesEmptySpans()
    {
        Assert.Equal(0.0, AnomalyGeneratorTelemetryBridge.SpanProgressPct(-5, 0, 100));
        Assert.Equal(50.0, AnomalyGeneratorTelemetryBridge.SpanProgressPct(50, 0, 100));
        Assert.Equal(100.0, AnomalyGeneratorTelemetryBridge.SpanProgressPct(500, 0, 100));
        Assert.Equal(100.0, AnomalyGeneratorTelemetryBridge.SpanProgressPct(10, 10, 10));
        Assert.Equal(0.0, AnomalyGeneratorTelemetryBridge.SpanProgressPct(5, 10, 10));
    }

    // -----------------------------------------------------------------
    // Registration and leasing exclusion
    // -----------------------------------------------------------------

    [Fact]
    public void Definition_RegistersAsAnomalyGenerator()
    {
        var def = new AnomalyGeneratorDefinition(NewConfig());
        Assert.Equal("anomaly_generator", def.Id);
        Assert.Equal((PlayerStationType)104, def.StationType);
        Assert.Equal(PlayerStationType.ConstructionYard, def.VanillaSaveFallback);
        Assert.True(def.HasDedicatedOperationsSection);
        Assert.Equal(1, def.MaxPerSystem);

        CustomOutpostRegistry.Register(def);
        Assert.True(CustomOutpostRegistry.TryGetById("anomaly_generator", out var byId));
        Assert.Same(def, byId);
        Assert.True(CustomOutpostRegistry.IsCustom((PlayerStationType)104));
    }

    [Fact]
    public void LeasingExclusion_RegistersWithOutpostLeasing()
    {
        Assert.True(LeasingExclusion.TryRegisterDisallowedType(
            AnomalyGeneratorService.StationType,
            AnomalyGeneratorDefinition.LeasingRefusal,
            () => typeof(OutpostLeasingApi)));

        var field = typeof(OutpostLeasingApi).GetField("DisallowedTypes", BindingFlags.NonPublic | BindingFlags.Static);
        Assert.NotNull(field);
        var disallowed = (Dictionary<PlayerStationType, string>)field.GetValue(null);
        Assert.True(disallowed.ContainsKey(AnomalyGeneratorService.StationType));
        Assert.Equal(AnomalyGeneratorDefinition.LeasingRefusal, disallowed[AnomalyGeneratorService.StationType]);
    }

    [Fact]
    public void LeasingExclusion_FindsTheLoadedApiByName()
    {
        // Touch the type so its assembly is loaded, as BepInEx does when OutpostLeasing loads first.
        Assert.NotNull(typeof(OutpostLeasingApi).Assembly);
        Assert.Equal(typeof(OutpostLeasingApi), LeasingExclusion.FindApiType());
        Assert.Equal(LeasingExclusion.LeasingPluginGuid, OutpostLeasing.MyPluginInfo.PLUGIN_GUID);
    }

    [Fact]
    public void LeasingExclusion_IsANoOpWithoutOutpostLeasing()
    {
        Assert.False(LeasingExclusion.TryRegisterDisallowedType(AnomalyGeneratorService.StationType, "x", () => null));
        Assert.False(LeasingExclusion.TryRegisterDisallowedType(AnomalyGeneratorService.StationType, "x", () => typeof(string)));
        Assert.False(LeasingExclusion.TryRegisterDisallowedType(AnomalyGeneratorService.StationType, "x", () => throw new InvalidOperationException()));
    }
}

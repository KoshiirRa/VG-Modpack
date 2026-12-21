using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using BepInEx.Configuration;
using CustomOutposts.Recycler;
using LightJson;
using Source.Item;
using Xunit;

namespace CustomOutposts.Tests;

public sealed class RecyclerLogicTests
{
    // ---------------------------------------------------------------------
    // Item safety: equipped, favourite and locked items are never recycled
    // ---------------------------------------------------------------------

    private static RecyclerItemFacts Gear(Rarity rarity = Rarity.Standard, int level = 10) => new RecyclerItemFacts
    {
        Class = RecycleClass.Equipment,
        Rarity = rarity,
        Level = level,
    };

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(5)]
    public void EquippedFavouriteAndLockedItems_AreRefusedAtEveryTier(int tier)
    {
        var equipped = Gear(); equipped.IsEquipped = true;
        var favourite = Gear(); favourite.IsFavourite = true;
        var locked = Gear(); locked.IsLocked = true;

        Assert.Equal(RecycleRefusal.Equipped, RecyclerRules.EvaluateItem(equipped, tier));
        Assert.Equal(RecycleRefusal.Favourite, RecyclerRules.EvaluateItem(favourite, tier));
        Assert.Equal(RecycleRefusal.Locked, RecyclerRules.EvaluateItem(locked, tier));
        Assert.Equal(RecycleRefusal.None, RecyclerRules.EvaluateItem(Gear(), tier));
    }

    [Fact]
    public void SafetyGuards_ApplyToPartsAndSalvageToo()
    {
        foreach (var cls in new[] { RecycleClass.Part, RecycleClass.Salvage })
        {
            var fav = new RecyclerItemFacts { Class = cls, IsFavourite = true };
            var locked = new RecyclerItemFacts { Class = cls, IsLocked = true };
            Assert.Equal(RecycleRefusal.Favourite, RecyclerRules.EvaluateItem(fav, 5));
            Assert.Equal(RecycleRefusal.Locked, RecyclerRules.EvaluateItem(locked, 5));
            Assert.Equal(RecycleRefusal.None, RecyclerRules.EvaluateItem(new RecyclerItemFacts { Class = cls }, 1));
        }
    }

    [Fact]
    public void SafetyGuards_WinOverAutoRuleMatches()
    {
        // An item the gear rule would happily take is still refused when protected.
        var protectedGear = Gear(Rarity.Standard, 1);
        protectedGear.IsFavourite = true;
        Assert.True(RecyclerRules.MatchesGearRule(protectedGear, Rarity.Legendary, 0));
        Assert.NotEqual(RecycleRefusal.None, RecyclerRules.EvaluateItem(protectedGear, 5));
    }

    [Theory]
    [InlineData(ItemCategory.Turret, false, RecycleClass.Equipment)]
    [InlineData(ItemCategory.Module, false, RecycleClass.Equipment)]
    [InlineData(ItemCategory.Booster, false, RecycleClass.Equipment)]
    [InlineData(ItemCategory.DefensiveTurret, false, RecycleClass.Equipment)]
    [InlineData(ItemCategory.Salvage, false, RecycleClass.Salvage)]
    [InlineData(ItemCategory.Junk, false, RecycleClass.Salvage)]
    [InlineData(ItemCategory.RefinedProduct, false, RecycleClass.Part)]
    [InlineData(ItemCategory.RefinedProduct, true, RecycleClass.None)]
    [InlineData(ItemCategory.Ore, false, RecycleClass.None)]
    [InlineData(ItemCategory.Ammo, false, RecycleClass.None)]
    [InlineData(ItemCategory.Blueprint, false, RecycleClass.None)]
    [InlineData(ItemCategory.Currency, false, RecycleClass.None)]
    public void Classify_CoversGearPartsAndSalvageOnly(ItemCategory category, bool isCanister, RecycleClass expected)
    {
        Assert.Equal(expected, RecyclerRules.Classify(category, isCanister));
        if (expected == RecycleClass.None)
        {
            Assert.Equal(RecycleRefusal.NotRecyclable, RecyclerRules.EvaluateItem(new RecyclerItemFacts { Class = expected }, 5));
        }
    }

    // ---------------------------------------------------------------------
    // Ship safety: active fleet and assigned ships are never broken
    // ---------------------------------------------------------------------

    private static RecyclerShipFacts SpareShip() => new RecyclerShipFacts { IsOwned = true, CargoEmpty = true };

    [Fact]
    public void SpareHangarShip_IsBreakableFromShipbreakerTierOnly()
    {
        Assert.Equal(RecycleRefusal.TierTooLow, RecyclerRules.EvaluateShip(SpareShip(), 1, 3));
        Assert.Equal(RecycleRefusal.TierTooLow, RecyclerRules.EvaluateShip(SpareShip(), 2, 3));
        Assert.Equal(RecycleRefusal.None, RecyclerRules.EvaluateShip(SpareShip(), 3, 3));
        Assert.Equal(RecycleRefusal.None, RecyclerRules.EvaluateShip(SpareShip(), 5, 3));
    }

    [Fact]
    public void ActiveFleetAndAssignedShips_AreRefusedEvenAtTier5()
    {
        var current = SpareShip(); current.IsCurrentShip = true;
        var fleet = SpareShip(); fleet.InActiveFleet = true;
        var assigned = SpareShip(); assigned.IsAssigned = true;
        var repairs = SpareShip(); repairs.AwayForRepairs = true;
        var mission = SpareShip(); mission.OnMission = true;
        var captain = SpareShip(); captain.HasShipCaptain = true;
        var officers = SpareShip(); officers.HasOfficers = true;
        var fighters = SpareShip(); fighters.HasFighters = true;
        var cargo = SpareShip(); cargo.CargoEmpty = false;
        var dryDock = SpareShip(); dryDock.InDryDockRepair = true;
        var boarded = SpareShip(); boarded.BeingBoarded = true;
        var gone = SpareShip(); gone.IsOwned = false;

        Assert.Equal(RecycleRefusal.CurrentShip, RecyclerRules.EvaluateShip(current, 5, 3));
        Assert.Equal(RecycleRefusal.ActiveFleet, RecyclerRules.EvaluateShip(fleet, 5, 3));
        Assert.Equal(RecycleRefusal.Assigned, RecyclerRules.EvaluateShip(assigned, 5, 3));
        Assert.Equal(RecycleRefusal.AwayForRepairs, RecyclerRules.EvaluateShip(repairs, 5, 3));
        Assert.Equal(RecycleRefusal.OnMission, RecyclerRules.EvaluateShip(mission, 5, 3));
        Assert.Equal(RecycleRefusal.HasShipCaptain, RecyclerRules.EvaluateShip(captain, 5, 3));
        Assert.Equal(RecycleRefusal.HasOfficers, RecyclerRules.EvaluateShip(officers, 5, 3));
        Assert.Equal(RecycleRefusal.HasFighters, RecyclerRules.EvaluateShip(fighters, 5, 3));
        Assert.Equal(RecycleRefusal.CargoNotEmpty, RecyclerRules.EvaluateShip(cargo, 5, 3));
        Assert.Equal(RecycleRefusal.InDryDockRepair, RecyclerRules.EvaluateShip(dryDock, 5, 3));
        Assert.Equal(RecycleRefusal.BeingBoarded, RecyclerRules.EvaluateShip(boarded, 5, 3));
        Assert.Equal(RecycleRefusal.NotOwned, RecyclerRules.EvaluateShip(gone, 5, 3));
    }

    [Fact]
    public void FleetGuard_OutranksTierGate()
    {
        var fleet = SpareShip(); fleet.InActiveFleet = true;
        // Below the Shipbreaker tier the fleet reason is still reported first.
        Assert.Equal(RecycleRefusal.ActiveFleet, RecyclerRules.EvaluateShip(fleet, 1, 3));
    }

    [Fact]
    public void CapturedShip_FollowsDryDockSalvageButStillHonoursMissionsAndRepairs()
    {
        var captured = new RecyclerShipFacts { IsOwned = true, IsCaptured = true, CargoEmpty = false, HasOfficers = true };
        Assert.Equal(RecycleRefusal.None, RecyclerRules.EvaluateShip(captured, 3, 3));

        var captureMission = captured; captureMission.OnMission = true;
        Assert.Equal(RecycleRefusal.OnMission, RecyclerRules.EvaluateShip(captureMission, 5, 3));

        var inRepair = captured; inRepair.InDryDockRepair = true;
        Assert.Equal(RecycleRefusal.InDryDockRepair, RecyclerRules.EvaluateShip(inRepair, 5, 3));
    }

    // ---------------------------------------------------------------------
    // Yield: about 40% (T1) to 80% (T5) of recipe or hull value
    // ---------------------------------------------------------------------

    [Fact]
    public void DefaultYield_RisesFrom40To80Percent()
    {
        var expected = new[] { 0.40f, 0.50f, 0.60f, 0.70f, 0.80f };
        for (int tier = 1; tier <= 5; tier++)
        {
            float y = Academy.OfficerAcademyConfig.ParseFloatTier(RecyclerConfig.DefaultYieldCsv, tier, RecyclerConfig.DefaultYieldByTier);
            Assert.Equal(expected[tier - 1], y, 3);
            Assert.Equal(expected[tier - 1], RecyclerConfig.DefaultYieldByTier[tier - 1], 3);
        }
    }

    [Fact]
    public void BoundConfig_UsesDefaultsAndClampsBadValues()
    {
        string path = Path.Combine(Path.GetTempPath(), "recycler-test-" + Guid.NewGuid().ToString("N") + ".cfg");
        try
        {
            var cfg = new RecyclerConfig(new ConfigFile(path, false));
            Assert.Equal(0.40f, cfg.GetYield(1), 3);
            Assert.Equal(0.80f, cfg.GetYield(5), 3);
            Assert.Equal(0.80f, cfg.GetYield(9), 3);
            Assert.Equal(1, cfg.GetJobSlots(1));
            Assert.Equal(5, cfg.GetJobSlots(5));
            Assert.Equal(3, cfg.ShipbreakerMinTier.Value);
            Assert.Equal(0f, cfg.GetAspectChance(3));
            Assert.True(cfg.GetAspectChance(4) > 0f);
            Assert.True(cfg.GetAspectChance(5) > cfg.GetAspectChance(4));

            cfg.YieldByTier.Value = "2,-1,0.5,x,0.9";
            Assert.Equal(1f, cfg.GetYield(1), 3);
            Assert.Equal(0f, cfg.GetYield(2), 3);
            Assert.Equal(0.5f, cfg.GetYield(3), 3);
            Assert.Equal(0.70f, cfg.GetYield(4), 3);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void ApplyYield_ScalesWithTierYield()
    {
        var basis = new float[RecyclerRules.MaterialCount];
        basis[(int)RefinedMaterial.Titanium] = 10f;
        basis[(int)RefinedMaterial.Carbon] = 5f;

        var t1 = RecyclerRules.ApplyYield(basis, 1, 0.40f, new float[RecyclerRules.MaterialCount]);
        var t5 = RecyclerRules.ApplyYield(basis, 1, 0.80f, new float[RecyclerRules.MaterialCount]);

        Assert.Equal(4, t1[(int)RefinedMaterial.Titanium]);
        Assert.Equal(2, t1[(int)RefinedMaterial.Carbon]);
        Assert.Equal(8, t5[(int)RefinedMaterial.Titanium]);
        Assert.Equal(4, t5[(int)RefinedMaterial.Carbon]);
    }

    [Fact]
    public void ApplyYield_CarriesFractionsAcrossJobsWithoutLoss()
    {
        var basis = new float[RecyclerRules.MaterialCount];
        basis[(int)RefinedMaterial.Iridium] = 0.3f;
        var carry = new float[RecyclerRules.MaterialCount];

        int total = 0;
        for (int i = 0; i < 10; i++)
        {
            total += RecyclerRules.ApplyYield(basis, 1, 0.5f, carry)[(int)RefinedMaterial.Iridium];
        }
        // 10 × 0.3 × 0.5 = 1.5 → one whole canister paid, 0.5 still owed.
        Assert.Equal(1, total);
        Assert.Equal(0.5f, carry[(int)RefinedMaterial.Iridium], 3);
    }

    [Fact]
    public void ApplyYield_MultipliesByUnitsAndRejectsBadCarry()
    {
        var basis = new float[RecyclerRules.MaterialCount];
        basis[(int)RefinedMaterial.Oxide] = 2f;
        var whole = RecyclerRules.ApplyYield(basis, 25, 0.6f, new float[RecyclerRules.MaterialCount]);
        Assert.Equal(30, whole[(int)RefinedMaterial.Oxide]);
        Assert.Throws<ArgumentException>(() => RecyclerRules.ApplyYield(basis, 1, 0.5f, new float[2]));
    }

    [Fact]
    public void ValueToBasis_SplitsHullValueEvenlyAcrossBasketAndKeepsValue()
    {
        var basket = new List<RefinedMaterial> { RefinedMaterial.Titanium, RefinedMaterial.Carbon };
        Func<RefinedMaterial, float> price = m => m == RefinedMaterial.Titanium ? 160f : 60f;

        var basis = RecyclerRules.ValueToBasis(65000, basket, price);
        Assert.Equal(32500f / 160f, basis[(int)RefinedMaterial.Titanium], 2);
        Assert.Equal(32500f / 60f, basis[(int)RefinedMaterial.Carbon], 2);
        Assert.Equal(65000.0, RecyclerRules.BasisValue(basis, price), 0);

        // At T1 (40%) and T5 (80%) the paid value tracks the yield share.
        var t1 = RecyclerRules.ApplyYield(basis, 1, 0.4f, new float[RecyclerRules.MaterialCount]);
        var t5 = RecyclerRules.ApplyYield(basis, 1, 0.8f, new float[RecyclerRules.MaterialCount]);
        double v1 = t1[(int)RefinedMaterial.Titanium] * 160.0 + t1[(int)RefinedMaterial.Carbon] * 60.0;
        double v5 = t5[(int)RefinedMaterial.Titanium] * 160.0 + t5[(int)RefinedMaterial.Carbon] * 60.0;
        Assert.InRange(v1, 65000 * 0.4 - 220, 65000 * 0.4);
        Assert.InRange(v5, 65000 * 0.8 - 220, 65000 * 0.8);
    }

    [Fact]
    public void ValueToBasis_EmptyInputsYieldNothing()
    {
        Assert.All(RecyclerRules.ValueToBasis(0, new[] { RefinedMaterial.Carbon }, _ => 60f), v => Assert.Equal(0f, v));
        Assert.All(RecyclerRules.ValueToBasis(1000, Array.Empty<RefinedMaterial>(), _ => 60f), v => Assert.Equal(0f, v));
    }

    // ---------------------------------------------------------------------
    // Aspect recovery (T4-T5, high-rarity gear)
    // ---------------------------------------------------------------------

    [Fact]
    public void RollAspect_NeedsChanceAspectAndRarity()
    {
        var exotic = Gear(Rarity.Exotic); exotic.HasAspect = true;
        var enhanced = Gear(Rarity.Enhanced); enhanced.HasAspect = true;
        var noAspect = Gear(Rarity.Legendary);

        Assert.True(RecyclerRules.RollAspect(0.10f, 0.05, exotic, Rarity.Exotic));
        Assert.False(RecyclerRules.RollAspect(0.10f, 0.15, exotic, Rarity.Exotic));
        Assert.False(RecyclerRules.RollAspect(0f, 0.0, exotic, Rarity.Exotic));
        Assert.False(RecyclerRules.RollAspect(0.10f, 0.0, enhanced, Rarity.Exotic));
        Assert.False(RecyclerRules.RollAspect(1f, 0.0, noAspect, Rarity.Exotic));

        for (int tier = 1; tier <= 3; tier++)
        {
            float chance = Academy.OfficerAcademyConfig.ParseFloatTier(RecyclerConfig.DefaultAspectChanceCsv, tier, RecyclerConfig.DefaultAspectChanceByTier);
            Assert.False(RecyclerRules.RollAspect(chance, 0.0, exotic, Rarity.Exotic));
        }
    }

    // ---------------------------------------------------------------------
    // Auto-recycle rules: opt-in, off by default
    // ---------------------------------------------------------------------

    [Fact]
    public void AutoRules_AreOffByDefault()
    {
        var fresh = new RecyclerState();
        Assert.False(fresh.AutoGearEnabled);
        Assert.False(fresh.AutoSalvageEnabled);
        Assert.False(fresh.AutoPartsEnabled);
        Assert.False(fresh.AnyAutoRuleEnabled);

        var configured = RecyclerState.CreateDefault(Rarity.Enhanced, 30, 250);
        Assert.False(configured.AnyAutoRuleEnabled);
        Assert.Equal(Rarity.Enhanced, configured.AutoGearMaxRarity);
        Assert.Equal(30, configured.AutoGearMaxLevel);
        Assert.Equal(250, configured.AutoPartsFloor);

        // Older saves without rule keys load with every rule off.
        Assert.False(RecyclerState.FromJson(new JsonObject()).AnyAutoRuleEnabled);
        Assert.False(RecyclerState.FromJson(null).AnyAutoRuleEnabled);
    }

    [Fact]
    public void GearRule_FiltersByRarityLevelAndAspect()
    {
        Assert.True(RecyclerRules.MatchesGearRule(Gear(Rarity.Standard, 40), Rarity.Standard, 0));
        Assert.False(RecyclerRules.MatchesGearRule(Gear(Rarity.Enhanced, 40), Rarity.Standard, 0));
        Assert.True(RecyclerRules.MatchesGearRule(Gear(Rarity.Enhanced, 40), Rarity.HighGrade, 40));
        Assert.False(RecyclerRules.MatchesGearRule(Gear(Rarity.Enhanced, 41), Rarity.HighGrade, 40));

        var aspected = Gear(Rarity.Standard, 1); aspected.HasAspect = true;
        Assert.False(RecyclerRules.MatchesGearRule(aspected, Rarity.Legendary, 0));
        Assert.False(RecyclerRules.MatchesGearRule(new RecyclerItemFacts { Class = RecycleClass.Part }, Rarity.Legendary, 0));
    }

    [Theory]
    [InlineData(250, 100, 150)]
    [InlineData(100, 100, 0)]
    [InlineData(40, 100, 0)]
    [InlineData(10, 0, 10)]
    [InlineData(10, -5, 10)]
    public void SurplusAboveFloor_OnlyCountsUnitsOverTheFloor(int stock, int floor, int expected)
    {
        Assert.Equal(expected, RecyclerRules.SurplusAboveFloor(stock, floor));
    }

    // ---------------------------------------------------------------------
    // Persistence
    // ---------------------------------------------------------------------

    [Fact]
    public void State_RoundTripsJobsRulesCarryAndTotals()
    {
        var st = new RecyclerState
        {
            AutoGearEnabled = true,
            AutoGearMaxRarity = Rarity.HighGrade,
            AutoGearMaxLevel = 25,
            AutoPartsEnabled = true,
            AutoPartsFloor = 300,
            TotalItemsRecycled = 7,
            TotalShipsBroken = 2,
            TotalCanistersProduced = 91,
            TotalAspectsRecovered = 1,
        };
        st.Carry[(int)RefinedMaterial.Platinum] = 0.75f;
        st.Jobs.Add(new RecyclerJob
        {
            Class = RecycleClass.Part,
            Source = RecycleSource.Storage,
            Count = 40,
            Label = "40x Bulkhead",
            Duration = 120f,
            Elapsed = 30f,
            ItemData = new JsonObject { { "id", "Bulkhead" } },
        });
        st.Jobs.Add(new RecyclerJob
        {
            Class = RecycleClass.Ship,
            Source = RecycleSource.Hangar,
            ShipGuid = "ship-1",
            Label = "Old Hauler",
            Duration = 540f,
            FromAutoRule = false,
        });

        var back = RecyclerState.FromJson(st.ToJson());
        Assert.True(back.AutoGearEnabled);
        Assert.False(back.AutoSalvageEnabled);
        Assert.True(back.AutoPartsEnabled);
        Assert.Equal(Rarity.HighGrade, back.AutoGearMaxRarity);
        Assert.Equal(25, back.AutoGearMaxLevel);
        Assert.Equal(300, back.AutoPartsFloor);
        Assert.Equal(7, back.TotalItemsRecycled);
        Assert.Equal(2, back.TotalShipsBroken);
        Assert.Equal(91, back.TotalCanistersProduced);
        Assert.Equal(1, back.TotalAspectsRecovered);
        Assert.Equal(0.75f, back.Carry[(int)RefinedMaterial.Platinum], 3);

        Assert.Equal(2, back.Jobs.Count);
        var part = back.Jobs[0];
        Assert.Equal(RecycleClass.Part, part.Class);
        Assert.Equal(RecycleSource.Storage, part.Source);
        Assert.Equal(40, part.Count);
        Assert.Equal(30f, part.Elapsed, 3);
        Assert.Equal("Bulkhead", part.ItemData.AsJsonObject["id"].AsString);
        Assert.True(back.IsShipQueued("ship-1"));
        Assert.False(back.IsShipQueued("ship-2"));
    }

    [Fact]
    public void JobFromJson_DropsJobsThatHoldNothing()
    {
        Assert.Null(RecyclerJob.FromJson(new JsonObject { { "class", "Equipment" } }));
        Assert.Null(RecyclerJob.FromJson(new JsonObject { { "class", "Ship" } }));
        Assert.Null(RecyclerJob.FromJson(new JsonObject { { "class", "Bogus" }, { "shipGuid", "x" } }));
        Assert.NotNull(RecyclerJob.FromJson(new JsonObject { { "class", "Ship" }, { "shipGuid", "x" } }));
    }

    [Fact]
    public void JobDuration_ScalesByClassAndRespectsMinimum()
    {
        Assert.Equal(60f, RecyclerRules.BaseJobSeconds(RecycleClass.Equipment, 1, 0, 60f, 3f, 180f, 20f));
        Assert.Equal(300f, RecyclerRules.BaseJobSeconds(RecycleClass.Salvage, 100, 0, 60f, 3f, 180f, 20f));
        Assert.Equal(20f, RecyclerRules.BaseJobSeconds(RecycleClass.Part, 2, 0, 60f, 3f, 180f, 20f));
        Assert.Equal(900f, RecyclerRules.BaseJobSeconds(RecycleClass.Ship, 1, 5, 60f, 3f, 180f, 20f));
    }

    // ---------------------------------------------------------------------
    // EchoMonitor telemetry bridge
    // ---------------------------------------------------------------------

    [Fact]
    public void Telemetry_ReportsSlotsWaitingJobsEtaAndAutoRules()
    {
        var st = new RecyclerState { AutoGearEnabled = true, AutoPartsEnabled = true, PausedStorageFull = true, TotalCanistersProduced = 12 };
        st.Jobs.Add(new RecyclerJob { Class = RecycleClass.Equipment, Label = "Laser", Duration = 60f, Elapsed = 30f, ItemData = new JsonObject(), FromAutoRule = true });
        st.Jobs.Add(new RecyclerJob { Class = RecycleClass.Ship, Label = "Old Hauler", Duration = 540f, Elapsed = 540f, ShipGuid = "s1", WaitingForSpace = true });
        st.Jobs.Add(new RecyclerJob { Class = RecycleClass.Salvage, Label = "40x Scrap", Duration = 120f, ItemData = new JsonObject() });

        var t = RecyclerTelemetryBridge.BuildTelemetry(st, active: true, yieldFraction: 0.6f, slots: 2, speed: 1.5f, maxQueued: 30);

        Assert.Equal(60, t["yieldPct"]);
        Assert.Equal(3, t["queued"]);
        Assert.Equal(2, t["running"]);
        Assert.Equal(1, t["waiting"]);
        Assert.Equal(true, t["pausedStorageFull"]);
        Assert.Equal("Gear, Parts", t["autoRules"]);
        Assert.Equal(12, t["totalCanistersProduced"]);

        var jobs = Assert.IsType<List<Dictionary<string, object>>>(t["jobs"]);
        Assert.Equal(3, jobs.Count);
        Assert.Equal("Equipment", jobs[0]["kind"]);
        Assert.Equal(true, jobs[0]["running"]);
        Assert.Equal(true, jobs[0]["auto"]);
        Assert.Equal(50.0, (double)jobs[0]["progressPct"], 1);
        Assert.Equal(20.0, (double)jobs[0]["etaSeconds"], 3); // 30 s left at x1.5 speed
        Assert.Equal("Ship", jobs[1]["kind"]);
        Assert.Equal(-1.0, (double)jobs[1]["etaSeconds"]);    // waiting for room: no ETA
        Assert.Equal(false, jobs[2]["running"]);
        Assert.Equal(-1.0, (double)jobs[2]["etaSeconds"]);    // beyond the job slots
    }

    [Fact]
    public void Telemetry_EmptyStateIsIdleWithAutoRulesOff()
    {
        var t = RecyclerTelemetryBridge.BuildTelemetry(null, active: false, yieldFraction: 0.4f, slots: 0, speed: 0f, maxQueued: 30);
        Assert.Equal(40, t["yieldPct"]);
        Assert.Equal(1, t["jobSlots"]);
        Assert.Equal(0, t["queued"]);
        Assert.Equal(string.Empty, t["autoRules"]);
        Assert.Equal(false, t["active"]);
        Assert.Empty(Assert.IsType<List<Dictionary<string, object>>>(t["jobs"]));
    }

    // ---------------------------------------------------------------------
    // Workshop Credit stays exclusive to vanilla Salvage Workshops
    // ---------------------------------------------------------------------

    [Fact]
    public void RecyclerCode_NeverGrantsWorkshopCredit()
    {
        var asm = typeof(RecyclerService).Assembly;
        var recyclerTypes = asm.GetTypes()
            .Where(t => (t.Namespace == "CustomOutposts.Recycler")
                        || t.FullName.StartsWith("CustomOutposts.Patches.RecyclerPatches", StringComparison.Ordinal)
                        || t.FullName.StartsWith("CustomOutposts.UI.RecyclerOperationsSection", StringComparison.Ordinal))
            .ToList();
        Assert.Contains(recyclerTypes, t => t == typeof(RecyclerService));
        Assert.Contains(recyclerTypes, t => t.Name == "RecyclerPatches");

        var forbidden = new List<string>();
        foreach (var type in recyclerTypes)
        {
            const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
            foreach (var method in type.GetMethods(all).Cast<MethodBase>().Concat(type.GetConstructors(all)))
            {
                foreach (var called in CalledMethods(method))
                {
                    string owner = called.DeclaringType?.Name ?? string.Empty;
                    if (called.Name.IndexOf("SalvageShopCredit", StringComparison.OrdinalIgnoreCase) >= 0
                        || called.Name.IndexOf("WorkshopCredit", StringComparison.OrdinalIgnoreCase) >= 0
                        || owner == "SalvageWorkshop"
                        || owner == "WorkshopCredit")
                    {
                        forbidden.Add($"{type.Name}.{method.Name} -> {owner}.{called.Name}");
                    }
                }
            }

            foreach (var method in type.GetMethods(BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.DeclaredOnly))
            {
                foreach (var attr in method.CustomAttributes.Where(a => a.AttributeType.Name == "HarmonyPatch"))
                {
                    foreach (var arg in attr.ConstructorArguments)
                    {
                        if (arg.Value is Type target && (target.Name == "SalvageWorkshop" || target.Name == "WorkshopCredit"))
                            forbidden.Add($"{type.Name}.{method.Name} patches {target.Name}");
                    }
                }
            }
        }

        Assert.Empty(forbidden);

        // The scanner must be able to see GamePlayer calls, or the check above would pass vacuously.
        var aspectMethod = typeof(RecyclerService).GetMethod("TryRecoverAspect", BindingFlags.NonPublic | BindingFlags.Static);
        Assert.NotNull(aspectMethod);
        Assert.Contains(CalledMethods(aspectMethod), m => m.DeclaringType?.Name == "GamePlayer" && m.Name == "GrantItemToShipOrArmory");
    }

    private static IEnumerable<MethodBase> CalledMethods(MethodBase method)
    {
        byte[] il;
        try { il = method.GetMethodBody()?.GetILAsByteArray(); }
        catch { yield break; }
        if (il == null) yield break;

        for (int i = 0; i + 4 < il.Length; i++)
        {
            byte op = il[i];
            if (op != 0x28 && op != 0x6F && op != 0x73) continue; // call, callvirt, newobj
            int token = BitConverter.ToInt32(il, i + 1);
            int table = (token >> 24) & 0xFF;
            if (table != 0x06 && table != 0x0A && table != 0x2B) continue;

            MethodBase resolved = null;
            try
            {
                resolved = method.Module.ResolveMethod(token,
                    method.DeclaringType?.IsGenericType == true ? method.DeclaringType.GetGenericArguments() : null,
                    method.IsGenericMethod ? method.GetGenericArguments() : null);
            }
            catch
            {
                // Not a real call token at this offset, or a type that cannot load outside the game.
            }
            if (resolved != null) yield return resolved;
        }
    }
}

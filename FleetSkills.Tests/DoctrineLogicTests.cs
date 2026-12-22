using System;
using System.Linq;
using FleetSkills.Doctrine;
using LightJson;
using Xunit;

namespace FleetSkills.Tests;

public sealed class DoctrineLogicTests
{
    // ------------------------------------------------------------------ point pool

    [Theory]
    [InlineData(1, 2)]
    [InlineData(2, 4)]
    [InlineData(10, 20)]
    [InlineData(20, 40)]
    [InlineData(0, 2)]   // clamped to level 1
    [InlineData(25, 40)] // clamped to level 20
    public void TotalPoints_IsTwoPerEmpireLevel(int level, int expected)
    {
        Assert.Equal(expected, DoctrineMath.TotalPoints(level));
    }

    [Fact]
    public void NewState_HasAllPointsAvailable()
    {
        var state = new DoctrineState();
        Assert.Equal(0, state.SpentPoints);
        Assert.Equal(2, state.AvailablePoints(1));
        Assert.Equal(40, state.AvailablePoints(20));
    }

    [Fact]
    public void Buying_SpendsPoints_AndStopsWhenPoolIsEmpty()
    {
        var state = new DoctrineState();
        Assert.True(state.TryBuy(DoctrineCatalog.HomeTurf, 1, out _));
        Assert.True(state.TryBuy(DoctrineCatalog.HomeTurf, 1, out _));
        Assert.Equal(0, state.AvailablePoints(1));
        Assert.False(state.TryBuy(DoctrineCatalog.HomeTurf, 1, out string reason));
        Assert.Contains("unspent", reason);
        Assert.Equal(2, state.GetRank(DoctrineCatalog.HomeTurf));
    }

    [Fact]
    public void Buying_StopsAtMaxRank()
    {
        var state = new DoctrineState();
        for (int i = 0; i < 5; i++)
            Assert.True(state.TryBuy(DoctrineCatalog.StationHulls, 20, out _));
        Assert.False(state.TryBuy(DoctrineCatalog.StationHulls, 20, out string reason));
        Assert.Contains("max rank", reason);
        Assert.Equal(5, state.GetRank(DoctrineCatalog.StationHulls));
    }

    [Fact]
    public void Catalog_HasTwentyOnePointsPerBranch_AndSixtyThreeTotal()
    {
        foreach (DoctrineBranch branch in Enum.GetValues(typeof(DoctrineBranch)))
            Assert.Equal(21, DoctrineCatalog.MaxPointsInBranch(branch));
        Assert.Equal(63, DoctrineCatalog.All.Sum(n => n.MaxRanks));
        Assert.Equal(DoctrineCatalog.All.Count, DoctrineCatalog.All.Select(n => n.Id).Distinct().Count());
    }

    // ------------------------------------------------------------------ tier gating

    [Theory]
    [InlineData(DoctrineTier.Tier1, 0)]
    [InlineData(DoctrineTier.Tier2, 5)]
    [InlineData(DoctrineTier.Tier3, 10)]
    [InlineData(DoctrineTier.Keystone, 15)]
    public void TierRequirements_Match_Spec(DoctrineTier tier, int expected)
    {
        Assert.Equal(expected, DoctrineMath.TierRequirement(tier));
    }

    [Fact]
    public void Tiers_UnlockByPointsInTheirOwnBranch()
    {
        var state = new DoctrineState();

        Assert.False(state.CanBuy(DoctrineCatalog.Deterrence, 20, out string reason));
        Assert.Contains("needs 5 points in Bastion", reason);
        Assert.Contains("5 more", reason);

        // Points in another branch do not count.
        for (int i = 0; i < 5; i++) Assert.True(state.TryBuy(DoctrineCatalog.FleetBudget, 20, out _));
        Assert.False(state.CanBuy(DoctrineCatalog.Deterrence, 20, out _));

        for (int i = 0; i < 4; i++) Assert.True(state.TryBuy(DoctrineCatalog.HomeTurf, 20, out _));
        Assert.False(state.CanBuy(DoctrineCatalog.Deterrence, 20, out reason));
        Assert.Contains("(4/5, 1 more)", reason);

        Assert.True(state.TryBuy(DoctrineCatalog.StationHulls, 20, out _));
        Assert.True(state.IsTierUnlocked(DoctrineBranch.Bastion, DoctrineTier.Tier2));
        Assert.False(state.IsTierUnlocked(DoctrineBranch.Bastion, DoctrineTier.Tier3));
        Assert.True(state.CanBuy(DoctrineCatalog.Deterrence, 20, out _));
    }

    [Fact]
    public void Keystone_NeedsFifteenPointsInBranch()
    {
        var state = new DoctrineState();
        BuyAll(state, DoctrineCatalog.OfficerAcademy, 5);
        BuyAll(state, DoctrineCatalog.Logistics, 5);
        BuyAll(state, DoctrineCatalog.Spearhead, 4);
        Assert.Equal(14, state.PointsInBranch(DoctrineBranch.Admiralty));
        Assert.False(state.CanBuy(DoctrineCatalog.GrandAdmiral, 20, out _));
        BuyAll(state, DoctrineCatalog.Spearhead, 1);
        Assert.True(state.CanBuy(DoctrineCatalog.GrandAdmiral, 20, out _));
    }

    [Fact]
    public void ResetAll_RefundsEverything()
    {
        var state = new DoctrineState();
        BuyAll(state, DoctrineCatalog.HomeTurf, 5);
        BuyAll(state, DoctrineCatalog.Deterrence, 3);
        int version = state.Version;
        Assert.Equal(8, state.ResetAll());
        Assert.Equal(0, state.SpentPoints);
        Assert.Equal(40, state.AvailablePoints(20));
        Assert.NotEqual(version, state.Version);
    }

    // ------------------------------------------------------------------ respec cost and grace

    // GameMath.CostMultiplier(level) = 2^(PiecewiseDoublings(level, 100, 14, 25)): x19.5 at 60, x141 at 100.
    private const float Cm60 = 19.5f;

    [Fact]
    public void RespecCost_IsFreeWhileTenOrFewerPointsAreSpent()
    {
        for (int spent = 1; spent <= 10; spent++)
        {
            var cost = DoctrineMath.ComputeRespecCost(spent, 141f, Cm60, 1f);
            Assert.True(cost.IsFree);
            Assert.True(cost.IsGrace);
            Assert.Equal(0, cost.Credits);
            Assert.Equal(0, cost.Marks);
        }
    }

    [Fact]
    public void RespecCost_FullPriceAboveGrace()
    {
        var cost = DoctrineMath.ComputeRespecCost(11, Cm60, Cm60, 1f);
        Assert.False(cost.IsGrace);
        Assert.Equal(33_000_000, cost.Credits);
        Assert.Equal(550, cost.Marks);
    }

    [Fact]
    public void RespecCost_MatchesReferencePrices()
    {
        // 40 points at player level 60: 120M credits and 2,000 Marks.
        var at60 = DoctrineMath.ComputeRespecCost(40, Cm60, Cm60, 1f);
        Assert.Equal(120_000_000, at60.Credits);
        Assert.Equal(2_000, at60.Marks);

        // About 870M at level 100 (x141 / x19.5).
        var at100 = DoctrineMath.ComputeRespecCost(40, 141f, Cm60, 1f);
        Assert.InRange(at100.Credits, 860_000_000, 880_000_000);
        Assert.Equal(2_000, at100.Marks);
    }

    [Fact]
    public void RespecCost_ConfigMultiplierScalesCreditsOnly_AndZeroIsFree()
    {
        var doubled = DoctrineMath.ComputeRespecCost(40, Cm60, Cm60, 2f);
        Assert.Equal(240_000_000, doubled.Credits);
        Assert.Equal(2_000, doubled.Marks);

        var free = DoctrineMath.ComputeRespecCost(40, Cm60, Cm60, 0f);
        Assert.True(free.IsFree);
        Assert.True(free.IsFreeByConfig);
        Assert.Equal(0, free.Marks);
    }

    [Fact]
    public void RespecCost_NothingSpent_IsZero()
    {
        var cost = DoctrineMath.ComputeRespecCost(0, Cm60, Cm60, 1f);
        Assert.True(cost.IsFree);
        Assert.False(cost.IsGrace);
    }

    // ------------------------------------------------------------------ effects, scale and clamps

    [Fact]
    public void Effects_AtDefaultScale_MatchSpecMaxima()
    {
        var v = DoctrineEffects.Compute(MaxedState(), 1f);
        AssertClose(0.30f, v.HomeTurfBonus);
        AssertClose(1.50f, v.StationHullMultiplier);
        AssertClose(1.50f, v.DeterrenceMultiplier);
        AssertClose(0.70f, v.GarrisonDamageFactor);
        AssertClose(1.50f, v.RapidResponseSpeedMultiplier);
        Assert.Equal(15, v.RapidResponseExtraHops);
        AssertClose(0.25f, v.FleetBudgetBonus);
        AssertClose(0.75f, v.ShipyardCostFactor);
        Assert.Equal(2, v.ExtraFleetSlots);
        AssertClose(1.30f, v.YardSpeedMultiplier);
        AssertClose(0.50f, v.DeliveryTimeFactor);
        AssertClose(2f, v.CombinedArmsMultiplier);
        AssertClose(0.60f, v.PromoteCostFactor);
        Assert.Equal(5, v.ExtraShipCaptains);
        Assert.Equal(25, v.ExtraOrderHops);
        AssertClose(0.75f, v.UpkeepFactor);
        AssertClose(0.25f, v.SpearheadBonus);
        AssertClose(1.25f, v.SpoilsMultiplier);
        AssertClose(0.15f, v.GrandAdmiralBonus);
    }

    [Fact]
    public void Effects_ScaleWithGlobalMultiplier()
    {
        var half = DoctrineEffects.Compute(MaxedState(), 0.5f);
        AssertClose(0.15f, half.HomeTurfBonus);
        AssertClose(1.25f, half.StationHullMultiplier);
        AssertClose(0.075f, half.GrandAdmiralBonus);
        AssertClose(1.5f, half.CombinedArmsMultiplier);
        AssertClose(0.75f, half.DeliveryTimeFactor);
        Assert.Equal(1, half.ExtraFleetSlots);       // round(2 * 0.5)
        Assert.Equal(3, half.ExtraShipCaptains);     // round(2.5) away from zero
        Assert.Equal(13, half.ExtraOrderHops);       // round(12.5) away from zero
        Assert.Equal(8, half.RapidResponseExtraHops); // round(7.5)
    }

    [Fact]
    public void Effects_AtTripleScale_NeverReachZeroOrNegative()
    {
        var v = DoctrineEffects.Compute(MaxedState(), 3f);
        Assert.True(v.GarrisonDamageFactor > 0f);
        Assert.True(v.ShipyardCostFactor > 0f);
        Assert.True(v.UpkeepFactor > 0f);
        Assert.True(v.DeliveryTimeFactor > 0f);
        Assert.True(v.PromoteCostFactor >= 0f);

        // Rapid Deployment would be a 150% reduction at 3x; travel time clamps at 10% of vanilla.
        AssertClose(DoctrineEffects.MinDeliveryTimeFactor, v.DeliveryTimeFactor);
        // Officer Corps would be a 120% discount at 3x; the price clamps at 1 credit.
        Assert.Equal(1L, DoctrineEffects.ApplyCostFactor(2_500_000L, v.PromoteCostFactor));
        Assert.Equal(1L, DoctrineEffects.ApplyCostFactor(2L, 0f));
        Assert.True(DoctrineEffects.ApplyCostFactor(1_000_000L, v.UpkeepFactor) > 0);
        Assert.True(DoctrineEffects.ApplyCostFactor(50_000, v.ShipyardCostFactor) > 0);
    }

    [Fact]
    public void Scale_IsClampedToConfigRange()
    {
        Assert.Equal(DoctrineEffects.MinScale, DoctrineEffects.ClampScale(0f));
        Assert.Equal(DoctrineEffects.MaxScale, DoctrineEffects.ClampScale(10f));
        Assert.Equal(1f, DoctrineEffects.ClampScale(float.NaN));
    }

    [Fact]
    public void ScaledCount_GivesAtLeastOnePerInvestedNode()
    {
        Assert.Equal(0, DoctrineEffects.ScaledCount(0, 1f, 3f));
        Assert.Equal(1, DoctrineEffects.ScaledCount(1, 1f, 0.25f));
        Assert.Equal(6, DoctrineEffects.ScaledCount(2, 1f, 3f));
    }

    [Fact]
    public void ScaleCap_FloorsAndNeverDropsBelowBase()
    {
        Assert.Equal(31, DoctrineEffects.ScaleCap(25, 0.25f));
        Assert.Equal(2, DoctrineEffects.ScaleCap(2, 0.25f));
        Assert.Equal(5000, DoctrineEffects.ScaleCap(4000, 0.25f));
        Assert.Equal(0, DoctrineEffects.ScaleCap(0, 0.25f));
        Assert.Equal(25, DoctrineEffects.ScaleCap(25, 0f));
    }

    [Fact]
    public void EmptyState_HasNoEffect()
    {
        var v = DoctrineEffects.Compute(new DoctrineState(), 3f);
        Assert.Equal(0f, v.HomeTurfBonus);
        Assert.Equal(1f, v.StationHullMultiplier);
        Assert.Equal(1f, v.GarrisonDamageFactor);
        Assert.Equal(1f, v.ShipyardCostFactor);
        Assert.Equal(0, v.ExtraFleetSlots);
        Assert.Equal(0, v.ExtraShipCaptains);
        Assert.Equal(0, v.ExtraOrderHops);
        Assert.Equal(1f, v.DeliveryTimeFactor);
        Assert.Equal(1f, v.PromoteCostFactor);
        Assert.Equal(0f, v.GrandAdmiralBonus);
    }

    [Fact]
    public void CustomOutpostsStacking_SlotsAddAndDiscountsMultiply()
    {
        // CustomOutposts Officer Academy T5: +6 captain slots, 50% promotion discount.
        var v = DoctrineEffects.Compute(MaxedState(), 1f);
        Assert.Equal(11, 6 + v.ExtraShipCaptains);
        long price = 1_000_000L;
        long afterAcademy = (long)Math.Round(price * 0.5);
        long afterBoth = DoctrineEffects.ApplyCostFactor(afterAcademy, v.PromoteCostFactor);
        Assert.Equal(300_000L, afterBoth); // 70% off
    }

    [Fact]
    public void GrandAdmiral_TextHasNoCaptainXpLine()
    {
        Assert.True(DoctrineCatalog.TryGet(DoctrineCatalog.GrandAdmiral, out var node));
        string text = node.Describe(1, 1f);
        Assert.Contains("+15% battle strength", text);
        Assert.DoesNotContain("XP", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Captain", node.Name, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Descriptions_RenderForEveryRankAndScale()
    {
        foreach (var node in DoctrineCatalog.All)
            foreach (float scale in new[] { 0.25f, 1f, 3f })
                for (int r = 0; r <= node.MaxRanks; r++)
                    Assert.False(string.IsNullOrWhiteSpace(node.Describe(r, scale)));
    }

    // ------------------------------------------------------------------ JSON

    [Fact]
    public void Json_RoundTrips()
    {
        var state = new DoctrineState();
        BuyAll(state, DoctrineCatalog.HomeTurf, 3);
        BuyAll(state, DoctrineCatalog.FleetBudget, 2);

        JsonObject json = state.ToJson();
        Assert.Equal(1, json["version"].AsInteger);

        var empireLevel = new JsonObject { { "level", 4 }, { DoctrineState.JsonKey, json } };
        var restored = DoctrineState.FromEmpireLevelJson(empireLevel);
        Assert.Equal(3, restored.GetRank(DoctrineCatalog.HomeTurf));
        Assert.Equal(2, restored.GetRank(DoctrineCatalog.FleetBudget));
        Assert.Equal(5, restored.SpentPoints);

        // Survives a serialize/parse cycle through text, like a real save.
        string text = new JsonValue(empireLevel).ToString();
        var reparsed = DoctrineState.FromEmpireLevelJson(LightJson.Serialization.JsonReader.Parse(text));
        Assert.Equal(5, reparsed.SpentPoints);
    }

    [Fact]
    public void Json_MissingKey_YieldsEmptyState()
    {
        var vanillaEmpireLevel = new JsonObject { { "level", 7 }, { "experience", 12.5 } };
        var state = DoctrineState.FromEmpireLevelJson(vanillaEmpireLevel);
        Assert.Equal(0, state.SpentPoints);
        Assert.Empty(state.Ranks);

        Assert.Equal(0, DoctrineState.FromEmpireLevelJson(JsonValue.Null).SpentPoints);
    }

    [Fact]
    public void Json_Malformed_IsIgnoredAndClamped()
    {
        var ranks = new JsonObject
        {
            { DoctrineCatalog.HomeTurf, 99 },          // clamped to max 5
            { DoctrineCatalog.StationHulls, "three" }, // not a number
            { DoctrineCatalog.Deterrence, -2 },        // ignored
            { "future_node", 4 }                       // unknown: kept for round-trip, not counted
        };
        var state = DoctrineState.FromJson(new JsonObject { { "version", 1 }, { "ranks", ranks } });
        Assert.Equal(5, state.GetRank(DoctrineCatalog.HomeTurf));
        Assert.Equal(0, state.GetRank(DoctrineCatalog.StationHulls));
        Assert.Equal(0, state.GetRank(DoctrineCatalog.Deterrence));
        Assert.Equal(5, state.SpentPoints);
        Assert.Equal(4, state.ToJson()["ranks"]["future_node"].AsInteger);

        Assert.Equal(0, DoctrineState.FromJson(new JsonObject { { "ranks", "bad" } }).SpentPoints);
        Assert.Equal(0, DoctrineState.FromJson(new JsonValue("bad")).SpentPoints);
    }

    // ------------------------------------------------------------------ helpers

    private static void BuyAll(DoctrineState state, string nodeId, int ranks)
    {
        for (int i = 0; i < ranks; i++)
            Assert.True(state.TryBuy(nodeId, 99, out string reason), reason);
    }

    /// <summary>Every node at max rank (63 points; more than a real save can hold, fine for effect math).</summary>
    private static DoctrineState MaxedState()
    {
        var ranks = new JsonObject();
        foreach (var node in DoctrineCatalog.All)
            ranks[node.Id] = node.MaxRanks;
        return DoctrineState.FromJson(new JsonObject { { "version", 1 }, { "ranks", ranks } });
    }

    private static void AssertClose(float expected, float actual)
    {
        Assert.InRange(actual, expected - 0.0005f, expected + 0.0005f);
    }
}

/// <summary>Issue #44, M8: a doctrine block from a newer build is kept unchanged and its ranks are not used or changed.</summary>
public sealed class DoctrineSaveFormatTests
{
    [Fact]
    public void FutureVersion_RoundTripsUnchanged_AndCannotBeSpentOrReset()
    {
        var saved = LightJson.JsonValue.Parse("{\"version\":2,\"ranks\":{\"x\":3},\"newField\":{\"a\":1}}");
        var state = FleetSkills.Doctrine.DoctrineState.FromJson(saved);

        Assert.True(state.IsUnsupported);
        Assert.Equal(0, state.SpentPoints);
        Assert.Equal(saved.ToString(), state.ToJson().ToString());
        Assert.False(state.CanBuy("anything", 20, out string reason));
        Assert.Equal(FleetSkills.Doctrine.DoctrineState.UnsupportedReason, reason);
        Assert.Equal(0, state.ResetAll());
    }

    [Fact]
    public void CurrentVersion_KeepsUnknownTopLevelFields()
    {
        var state = FleetSkills.Doctrine.DoctrineState.FromJson(LightJson.JsonValue.Parse("{\"version\":1,\"ranks\":{},\"extra\":\"keep\"}"));
        Assert.False(state.IsUnsupported);
        var json = state.ToJson();
        Assert.Equal("keep", json["extra"].AsString);
        Assert.Equal(1, json["version"].AsInteger);
    }
}

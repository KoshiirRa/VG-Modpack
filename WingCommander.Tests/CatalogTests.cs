using System.Collections.Generic;
using System.Linq;
using WingCommander.Core;
using Xunit;

namespace WingCommander.Tests;

public sealed class CatalogTests
{
    private static Dictionary<string, int> Ranks(params (string id, int r)[] entries)
        => entries.ToDictionary(e => e.id, e => e.r);

    [Fact]
    public void Tree_Has11NodesAnd46Ranks()
    {
        Assert.Equal(11, WingCommanderCatalog.Nodes.Count);
        Assert.Equal(46, WingCommanderCatalog.TotalRanks);
        Assert.Equal(11, WingCommanderCatalog.Nodes.Select(n => n.Id).Distinct().Count());
        Assert.Equal(4, WingCommanderCatalog.Get(WingCommanderCatalog.ExpandedEscortWing).MaxRanks);
        Assert.Equal(5, WingCommanderCatalog.Get(WingCommanderCatalog.BoardingSupport).MaxRanks);
        Assert.All(WingCommanderCatalog.Nodes.Where(n => n.IsKeystone), n => Assert.Equal(1, n.MaxRanks));
        Assert.Equal(2, WingCommanderCatalog.Nodes.Count(n => n.IsKeystone));
    }

    [Fact]
    public void Layout_PositionsAreUniqueAndTiersSpan1To8()
    {
        Assert.Equal(WingCommanderCatalog.Nodes.Count, WingCommanderCatalog.Nodes.Select(n => (n.Tier, n.Row)).Distinct().Count());
        Assert.Equal(1, WingCommanderCatalog.Nodes.Min(n => n.Tier));
        Assert.Equal(8, WingCommanderCatalog.Nodes.Max(n => n.Tier));
        Assert.All(WingCommanderCatalog.Nodes, n => Assert.StartsWith(WingCommanderCatalog.TreeId, n.Identifier));
    }

    [Theory]
    [InlineData(1, 0)]
    [InlineData(2, 0)]
    [InlineData(3, 5)]
    [InlineData(4, 5)]
    [InlineData(5, 10)]
    [InlineData(6, 10)]
    [InlineData(7, 20)]
    [InlineData(8, 20)]
    public void TierGates_Are0_5_10_20(int tier, int required)
    {
        Assert.Equal(required, WingCommanderMath.RequiredPointsForTier(tier));
        Assert.All(WingCommanderCatalog.Nodes.Where(n => n.Tier == tier), n => Assert.Equal(required, n.RequiredPoints));
    }

    [Fact]
    public void CanInvest_EnforcesTierGatesAndRankCaps()
    {
        var empty = Ranks();
        Assert.True(WingCommanderCatalog.CanInvest(empty, WingCommanderCatalog.WingmanCommandBudget));
        Assert.True(WingCommanderCatalog.CanInvest(empty, WingCommanderCatalog.FormationDrives));
        Assert.False(WingCommanderCatalog.CanInvest(empty, WingCommanderCatalog.CoordinatedFire));

        var four = Ranks((WingCommanderCatalog.WingmanCommandBudget, 4));
        Assert.False(WingCommanderCatalog.CanInvest(four, WingCommanderCatalog.FieldLogistics));
        var five = Ranks((WingCommanderCatalog.WingmanCommandBudget, 5));
        Assert.True(WingCommanderCatalog.CanInvest(five, WingCommanderCatalog.FieldLogistics));
        Assert.False(WingCommanderCatalog.CanInvest(five, WingCommanderCatalog.WingmanCommandBudget)); // maxed
        Assert.False(WingCommanderCatalog.CanInvest(five, WingCommanderCatalog.FlagshipPresence));

        var nineteen = Ranks((WingCommanderCatalog.WingmanCommandBudget, 5), (WingCommanderCatalog.FormationDrives, 5),
            (WingCommanderCatalog.CoordinatedFire, 5), (WingCommanderCatalog.FlagshipPresence, 4));
        Assert.True(WingCommanderCatalog.CanInvest(nineteen, WingCommanderCatalog.BoardingSupport));
        Assert.False(WingCommanderCatalog.CanInvest(nineteen, WingCommanderCatalog.TaskForceDoctrine));
        nineteen[WingCommanderCatalog.FlagshipPresence] = 5;
        Assert.True(WingCommanderCatalog.CanInvest(nineteen, WingCommanderCatalog.TaskForceDoctrine));
        Assert.True(WingCommanderCatalog.CanInvest(nineteen, WingCommanderCatalog.CommandersOversight));
        Assert.False(WingCommanderCatalog.CanInvest(nineteen, "NotANode"));
    }

    [Fact]
    public void ClampToBudget_KeepsRanksThatFit()
    {
        var saved = Ranks((WingCommanderCatalog.WingmanCommandBudget, 5), (WingCommanderCatalog.CoordinatedFire, 3));
        var result = WingCommanderCatalog.ClampToBudget(saved, 20, out int refunded);
        Assert.Equal(0, refunded);
        Assert.Equal(5, result[WingCommanderCatalog.WingmanCommandBudget]);
        Assert.Equal(3, result[WingCommanderCatalog.CoordinatedFire]);
    }

    [Fact]
    public void ClampToBudget_TrimsHighestTierFirstAndNeverExceedsAvailable()
    {
        var saved = Ranks((WingCommanderCatalog.WingmanCommandBudget, 5), (WingCommanderCatalog.FormationDrives, 5),
            (WingCommanderCatalog.CoordinatedFire, 5), (WingCommanderCatalog.FlagshipPresence, 5),
            (WingCommanderCatalog.TaskForceDoctrine, 1));
        Assert.Equal(21, WingCommanderCatalog.TotalPoints(saved));

        var result = WingCommanderCatalog.ClampToBudget(saved, 18, out int refunded);
        Assert.Equal(3, refunded);
        Assert.Equal(18, WingCommanderCatalog.TotalPoints(result));
        Assert.False(result.ContainsKey(WingCommanderCatalog.TaskForceDoctrine));
        Assert.Equal(3, result[WingCommanderCatalog.FlagshipPresence]);
        Assert.Equal(5, result[WingCommanderCatalog.CoordinatedFire]);
    }

    [Fact]
    public void ClampToBudget_DropsNodesWhoseTierGateIsNoLongerMet()
    {
        // Only 7 points available: T5 needs 10 points below it, T3 needs 5.
        var saved = Ranks((WingCommanderCatalog.WingmanCommandBudget, 5), (WingCommanderCatalog.CoordinatedFire, 5),
            (WingCommanderCatalog.FlagshipPresence, 2));
        var result = WingCommanderCatalog.ClampToBudget(saved, 7, out int refunded);
        Assert.Equal(5, result[WingCommanderCatalog.WingmanCommandBudget]);
        Assert.Equal(2, result[WingCommanderCatalog.CoordinatedFire]);
        Assert.False(result.ContainsKey(WingCommanderCatalog.FlagshipPresence));
        Assert.Equal(5, refunded);

        // Gate broken by the save itself (keystone without 20 points below).
        var invalid = Ranks((WingCommanderCatalog.WingmanCommandBudget, 5), (WingCommanderCatalog.CommandersOversight, 1));
        var fixedUp = WingCommanderCatalog.ClampToBudget(invalid, 100, out int refundedGate);
        Assert.False(fixedUp.ContainsKey(WingCommanderCatalog.CommandersOversight));
        Assert.Equal(1, refundedGate);
    }

    [Fact]
    public void ClampToBudget_HandlesUnknownNodesOverMaxRanksAndNegativeBudget()
    {
        var saved = new Dictionary<string, int>
        {
            ["Bogus"] = 3,
            [WingCommanderCatalog.TreeId + WingCommanderCatalog.ExpandedEscortWing] = 9, // full identifier, over max
            [WingCommanderCatalog.FormationDrives] = -2,
        };
        var result = WingCommanderCatalog.ClampToBudget(saved, 50, out int refunded);
        Assert.Single(result);
        Assert.Equal(4, result[WingCommanderCatalog.ExpandedEscortWing]);
        Assert.Equal(8, refunded); // 12 positive points saved, 4 kept

        var none = WingCommanderCatalog.ClampToBudget(saved, -5, out int all);
        Assert.Empty(none);
        Assert.Equal(12, all);
        Assert.Empty(WingCommanderCatalog.ClampToBudget(null, 10, out int nothing));
        Assert.Equal(0, nothing);
    }
}

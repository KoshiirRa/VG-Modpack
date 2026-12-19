using WingCommander.Core;
using Xunit;

namespace WingCommander.Tests;

public sealed class MathTests
{
    [Theory]
    [InlineData(1f, 1f)]
    [InlineData(0.1f, 0.25f)]
    [InlineData(5f, 3f)]
    [InlineData(float.NaN, 1f)]
    [InlineData(float.PositiveInfinity, 1f)]
    public void ClampScale_StaysInRange(float input, float expected)
    {
        Assert.Equal(expected, WingCommanderMath.ClampScale(input));
    }

    [Fact]
    public void Pct_ScalesLinearlyAndIgnoresNonPositiveRanks()
    {
        Assert.Equal(0.25f, WingCommanderMath.Pct(5, 0.05f, 1f), 5);
        Assert.Equal(0.75f, WingCommanderMath.Pct(5, 0.05f, 3f), 5);
        Assert.Equal(0.0625f, WingCommanderMath.Pct(5, 0.05f, 0.25f), 5);
        Assert.Equal(0f, WingCommanderMath.Pct(0, 0.05f, 3f));
        Assert.Equal(0f, WingCommanderMath.Pct(-3, 0.05f, 3f));
    }

    [Fact]
    public void PersonalPoints_AddsBudgetRanksAndMasteryPassive()
    {
        Assert.Equal(40, WingCommanderMath.PersonalPoints(40, 0, 0, 1f));
        Assert.Equal(50, WingCommanderMath.PersonalPoints(40, 5, 0, 1f));      // +25%
        Assert.Equal(60, WingCommanderMath.PersonalPoints(40, 5, 100, 1f));    // +25% +25%
        Assert.Equal(1875, WingCommanderMath.PersonalPoints(1500, 5, 0, 1f));
        Assert.Equal(0, WingCommanderMath.PersonalPoints(0, 5, 100, 3f));      // still locked below Level 10
        Assert.Equal(100, WingCommanderMath.PersonalPoints(40, 5, 100, 3f));   // +150%
    }

    [Fact]
    public void PersonalShips_RoundsAndKeepsLockedCap()
    {
        Assert.Equal(6, WingCommanderMath.PersonalShips(2, 4, 1f));
        Assert.Equal(3, WingCommanderMath.PersonalShips(2, 1, 0.25f)); // rounds to 0, floored at 1
        Assert.Equal(14, WingCommanderMath.PersonalShips(2, 4, 3f));
        Assert.Equal(4, WingCommanderMath.PersonalShips(2, 1, 1.5f));  // 1.5 rounds away from zero
        Assert.Equal(0, WingCommanderMath.PersonalShips(0, 4, 1f));
        Assert.Equal(2, WingCommanderMath.PersonalShips(2, 0, 3f));
    }

    [Fact]
    public void MasteryBonus_IsQuarterPercentPerLevel()
    {
        Assert.Equal(0.25f, WingCommanderMath.MasteryBonus(100, 1f), 5);
        Assert.Equal(0.025f, WingCommanderMath.MasteryBonus(10, 1f), 5);
        Assert.Equal(0.25f, WingCommanderMath.MasteryBonus(250, 1f), 5); // capped at level 100
        Assert.Equal(0f, WingCommanderMath.MasteryBonus(0, 3f));
    }

    [Fact]
    public void FlagshipPresence_IsFlatWhileAnyEscortIsDeployed()
    {
        Assert.Equal(0f, WingCommanderMath.FlagshipPresence(5, false, 1f));   // nothing deployed, no aura
        Assert.Equal(0.02f, WingCommanderMath.FlagshipPresence(1, true, 1f), 5);
        Assert.Equal(0.10f, WingCommanderMath.FlagshipPresence(5, true, 1f), 5); // +10% at max rank
        Assert.Equal(0.30f, WingCommanderMath.FlagshipPresence(5, true, 3f), 5);
        Assert.Equal(0.025f, WingCommanderMath.FlagshipPresence(5, true, 0.25f), 5);
        Assert.Equal(0f, WingCommanderMath.FlagshipPresence(0, true, 1f));
    }

    [Fact]
    public void BoardingSupport_AddsPercentagePointsToTheVanillaChance()
    {
        Assert.Equal(0.29f, WingCommanderMath.ReinforcementChance(0.2f, 1, 1f), 5);
        Assert.Equal(0.65f, WingCommanderMath.ReinforcementChance(0.2f, 5, 1f), 5);   // 20% + 45 points
        Assert.Equal(0.75f, WingCommanderMath.ReinforcementChance(0.3f, 5, 1f), 5);   // 30% + 45 points
        Assert.Equal(0.3125f, WingCommanderMath.ReinforcementChance(0.2f, 5, 0.25f), 5);
        Assert.Equal(0.95f, WingCommanderMath.ReinforcementChance(0.2f, 5, 3f), 5);   // capped
        Assert.Equal(0.98f, WingCommanderMath.ReinforcementChance(0.98f, 5, 1f), 5);  // never lowered
        Assert.Equal(0.2f, WingCommanderMath.ReinforcementChance(0.2f, 0, 3f));
        Assert.Equal(0f, WingCommanderMath.ReinforcementChance(0f, 5, 1f));
    }

    [Fact]
    public void BoardingSupport_RaisesMarinesWithinLimits()
    {
        Assert.Equal(10, WingCommanderMath.ReinforcementMarines(8, 5, 1f, 50));   // 8 * 1.3 = 10.4
        Assert.Equal(4, WingCommanderMath.ReinforcementMarines(3, 5, 1f, 50));    // 3 * 1.3 = 3.9
        Assert.Equal(4, WingCommanderMath.ReinforcementMarines(3, 1, 1f, 50));    // at least 1 more
        Assert.Equal(15, WingCommanderMath.ReinforcementMarines(8, 5, 3f, 50));   // 8 * 1.9 = 15.2
        Assert.Equal(9, WingCommanderMath.ReinforcementMarines(8, 5, 1f, 9));     // limited by marines aboard
        Assert.Equal(8, WingCommanderMath.ReinforcementMarines(8, 5, 1f, 2));     // never below vanilla
        Assert.Equal(3, WingCommanderMath.ReinforcementMarines(3, 0, 1f, 50));
    }

    [Theory]
    [InlineData(0, 0.5f, 1f, 0)]
    [InlineData(1, 0.5f, 1f, 1)]   // ceil(0.5) = 1
    [InlineData(3, 0.5f, 1f, 2)]   // ceil(1.5) = 2
    [InlineData(4, 0.5f, 1f, 2)]
    [InlineData(5, 0.5f, 1f, 3)]
    [InlineData(5, 0.05f, 1f, 1)]  // minimum 1 rank
    [InlineData(5, 0.5f, 3f, 5)]   // share x scale capped at the full rank
    [InlineData(5, 0.5f, 0.25f, 1)]
    [InlineData(10, 1f, 1f, 10)]
    public void OversightRanks_RoundUpWithMinimumOneAndNeverExceedRank(int rank, float share, float scale, int expected)
    {
        Assert.Equal(expected, WingCommanderMath.OversightRanks(rank, share, scale));
    }

    [Fact]
    public void OversightMastery_SharesMasteryLevels()
    {
        Assert.Equal(0, WingCommanderMath.OversightMasteryStacks(0, 0.5f, 1f));
        Assert.Equal(50, WingCommanderMath.OversightMasteryStacks(100, 0.5f, 1f));
        Assert.Equal(38, WingCommanderMath.OversightMasteryStacks(75, 0.5f, 1f));
        Assert.Equal(100, WingCommanderMath.OversightMasteryStacks(100, 0.5f, 3f));
    }

    [Fact]
    public void AtMaximumScale_NothingReachesZeroOrGoesNegative()
    {
        const float s = 3f;
        foreach (var node in WingCommanderCatalog.Nodes)
        {
            for (int r = 1; r <= node.MaxRanks; r++)
                Assert.True(WingCommanderMath.Pct(r, node.PerRank, s) > 0f, node.Id);
        }
        Assert.True(WingCommanderMath.PersonalPoints(40, 5, 100, s) > 40);
        Assert.True(WingCommanderMath.PersonalShips(2, 4, s) > 2);
        Assert.True(WingCommanderMath.ReinforcementChance(0.3f, 5, s) is > 0.3f and <= 0.95f);
        Assert.True(WingCommanderMath.ReinforcementMarines(3, 5, s, 100) >= 3);
        Assert.True(1f + WingCommanderMath.FlagshipPresence(5, true, s) > 1f);
        Assert.True(WingCommanderMath.OversightRanks(1, 0.5f, s) >= 1);
        Assert.True(WingCommanderMath.ScaleCap(int.MaxValue - 1, 2f) > 0); // no overflow
    }

    [Fact]
    public void ClampShare_FallsBackOnInvalidValues()
    {
        Assert.Equal(0.5f, WingCommanderMath.ClampShare(float.NaN));
        Assert.Equal(1f, WingCommanderMath.ClampShare(4f));
        Assert.Equal(0f, WingCommanderMath.ClampShare(-1f));
    }
}

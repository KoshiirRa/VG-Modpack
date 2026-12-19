using System;
using WingCommander.Core;
using Xunit;

namespace WingCommander.Tests;

public sealed class StringsTests
{
    [Theory]
    [InlineData(1f)]
    [InlineData(0.25f)]
    [InlineData(3f)]
    public void EveryNodeHasNameAndADescriptionVanillaCanFormat(float scale)
    {
        var strings = WingCommanderStrings.Build(scale, 0.5f);
        Assert.Equal("Wing Commander", strings[WingCommanderStrings.TreeNameKey]);
        Assert.True(strings.ContainsKey(WingCommanderStrings.MasteryKey));
        foreach (var node in WingCommanderCatalog.Nodes)
        {
            Assert.Equal(node.Name, strings[node.Identifier + "Name"]);
            string description = strings[node.Identifier + "Description"];
            Assert.Contains("{0}", description);
            // Vanilla calls string.Format(description, value) with exactly one argument.
            string formatted = string.Format(description, "25%");
            Assert.DoesNotContain("{", formatted);
        }
    }

    [Fact]
    public void SecondaryValuesFollowTheScale()
    {
        Assert.Contains("+2%", "+" + WingCommanderStrings.FormatPct(0.02f));
        Assert.Contains("#6%# per rank", WingCommanderStrings.Describe(WingCommanderCatalog.CoordinatedFire, 3f, 0.5f));
        Assert.Contains("#10%# at max rank", WingCommanderStrings.Describe(WingCommanderCatalog.CoordinatedFire, 1f, 0.5f));
        Assert.Contains("#30%# at max rank", WingCommanderStrings.Describe(WingCommanderCatalog.BoardingSupport, 1f, 0.5f));
        Assert.Contains("#90%# at max rank", WingCommanderStrings.Describe(WingCommanderCatalog.BoardingSupport, 3f, 0.5f));
        Assert.Contains("base #20%#", WingCommanderStrings.Describe(WingCommanderCatalog.BoardingSupport, 1f, 0.5f));
        Assert.DoesNotContain("for each", WingCommanderStrings.Describe(WingCommanderCatalog.FlagshipPresence, 1f, 0.5f));
    }

    [Fact]
    public void TooltipValues_AreScaledPerRankValues()
    {
        var budget = WingCommanderCatalog.Get(WingCommanderCatalog.WingmanCommandBudget);
        Assert.Equal(0.10f, WingCommanderStrings.TooltipPerRank(budget, 2f, 0.5f), 5);
        var oversight = WingCommanderCatalog.Get(WingCommanderCatalog.CommandersOversight);
        Assert.Equal(0.5f, WingCommanderStrings.TooltipPerRank(oversight, 1f, 0.5f), 5);
        Assert.Equal(1f, WingCommanderStrings.TooltipPerRank(oversight, 3f, 0.5f), 5);
    }
}

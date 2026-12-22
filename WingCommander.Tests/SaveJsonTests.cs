using System.Collections.Generic;
using System.Linq;
using LightJson;
using WingCommander.Core;
using Xunit;

namespace WingCommander.Tests;

/// <summary>
/// Save safety (decision 1a): the tree must never stay in vanilla's <c>skillTrees</c> or
/// <c>loadouts[].skillTrees[]</c>, because vanilla dereferences an unknown tree name and throws on load.
/// </summary>
public sealed class SaveJsonTests
{
    private const string Wc = WingCommanderCatalog.TreeId;

    private static JsonObject Node(string skill, int points) => new JsonObject { { "skill", skill }, { "currentPoints", points } };

    private static JsonObject VanillaTree(string name, params JsonObject[] nodes)
    {
        var array = new JsonArray();
        foreach (var n in nodes) array.Add(n);
        return new JsonObject { { "skilltree", name }, { "skillNodes", array }, { "masteryXp", 12.5 }, { "masteryLevel", 3 }, { "locked", false } };
    }

    private static JsonObject LoadoutTree(string name, params JsonObject[] nodes)
    {
        var array = new JsonArray();
        foreach (var n in nodes) array.Add(n);
        return new JsonObject { ["skillTree"] = name, ["skillData"] = array };
    }

    /// <summary>A commander JSON as vanilla <c>CaptainData.ToJson</c> writes it while the tree is installed.</summary>
    private static JsonObject CaptainWithWingCommander()
    {
        var wcTree = new JsonObject
        {
            { "skilltree", Wc },
            { "skillNodes", new JsonArray(
                Node(Wc + WingCommanderCatalog.WingmanCommandBudget, 5),
                Node(Wc + WingCommanderCatalog.CoordinatedFire, 2),
                Node(Wc + "RemovedNode", 3),
                Node(Wc + WingCommanderCatalog.FormationDrives, 0)) },
            { "masteryXp", 1234.5 },
            { "masteryLevel", 42 },
            { "locked", false },
        };

        return new JsonObject
        {
            ["level"] = 30,
            ["bonusSkillPoints"] = 2,
            ["skillTrees"] = new JsonArray(
                VanillaTree("Mining", Node("MiningT1BasicScanning", 1)),
                wcTree,
                VanillaTree("Leadership")),
            ["loadouts"] = new JsonArray(
                new JsonObject
                {
                    ["name"] = "Combat",
                    ["skillTrees"] = new JsonArray(
                        LoadoutTree("Mining", Node("MiningT1BasicScanning", 1)),
                        LoadoutTree(Wc, Node(Wc + WingCommanderCatalog.FormationDrives, 4))),
                },
                new JsonObject
                {
                    ["name"] = "Mining",
                    ["skillTrees"] = new JsonArray(LoadoutTree("Mining")),
                },
                new JsonObject
                {
                    ["name"] = "Escort",
                    ["skillTrees"] = new JsonArray(LoadoutTree(Wc, Node(Wc + WingCommanderCatalog.ExpandedEscortWing, 2))),
                }),
        };
    }

    private static bool MentionsTree(JsonValue value)
    {
        if (value.IsString) return value.AsString == Wc;
        if (value.IsJsonArray) return value.AsJsonArray.Any(MentionsTree);
        if (value.IsJsonObject) return ((IEnumerable<KeyValuePair<string, JsonValue>>)value.AsJsonObject).Any(kv => kv.Key != WingCommanderCatalog.SaveKey && MentionsTree(kv.Value));
        return false;
    }

    [Fact]
    public void Strip_RemovesTreeFromSkillTreesAndEveryLoadout()
    {
        var captain = CaptainWithWingCommander();
        var data = WingCommanderSave.Strip(captain);

        Assert.NotNull(data);
        Assert.False(MentionsTree(captain));
        var trees = captain["skillTrees"].AsJsonArray;
        Assert.Equal(new[] { "Mining", "Leadership" }, trees.Select(t => t["skilltree"].AsString));
        var loadouts = captain["loadouts"].AsJsonArray;
        Assert.Single(loadouts[0]["skillTrees"].AsJsonArray);
        Assert.Single(loadouts[1]["skillTrees"].AsJsonArray);
        Assert.Empty(loadouts[2]["skillTrees"].AsJsonArray);

        Assert.Equal(42, data.MasteryLevel);
        Assert.Equal(1234.5, data.MasteryXp);
        Assert.False(data.Locked);
        Assert.Equal(2, data.Ranks.Count); // unknown and zero-rank nodes dropped
        Assert.Equal(5, data.Ranks[WingCommanderCatalog.WingmanCommandBudget]);
        Assert.Equal(2, data.Ranks[WingCommanderCatalog.CoordinatedFire]);

        Assert.Equal(2, data.Loadouts.Count);
        Assert.Equal("Combat", data.Loadouts[0].Name);
        Assert.Equal(0, data.Loadouts[0].Index);
        Assert.Equal(4, data.Loadouts[0].Ranks[WingCommanderCatalog.FormationDrives]);
        Assert.Equal("Escort", data.Loadouts[1].Name);
        Assert.Equal(2, data.Loadouts[1].Index);
        Assert.Equal(2, data.Loadouts[1].Ranks[WingCommanderCatalog.ExpandedEscortWing]);
    }

    [Fact]
    public void Strip_WithoutTree_ReturnsNullAndLeavesJsonUnchanged()
    {
        var captain = new JsonObject
        {
            ["skillTrees"] = new JsonArray(VanillaTree("Mining", Node("MiningT1BasicScanning", 2))),
            ["loadouts"] = new JsonArray(new JsonObject { ["name"] = "A", ["skillTrees"] = new JsonArray(LoadoutTree("Mining")) }),
        };
        string before = captain.ToString();
        Assert.Null(WingCommanderSave.Strip(captain));
        Assert.Equal(before, captain.ToString());

        Assert.Null(WingCommanderSave.Strip(new JsonObject()));
        Assert.Null(WingCommanderSave.Strip(null));
    }

    [Fact]
    public void Strip_LoadoutsOnly_StillCapturesThem()
    {
        var captain = new JsonObject
        {
            ["skillTrees"] = new JsonArray(VanillaTree("Mining")),
            ["loadouts"] = new JsonArray(new JsonObject
            {
                ["name"] = "A",
                ["skillTrees"] = new JsonArray(LoadoutTree(Wc, Node(Wc + WingCommanderCatalog.FieldLogistics, 1))),
            }),
        };
        var data = WingCommanderSave.Strip(captain);
        Assert.NotNull(data);
        Assert.Empty(data.Ranks);
        Assert.Single(data.Loadouts);
        Assert.False(MentionsTree(captain));
    }

    [Fact]
    public void NamespacedKey_RoundTripsThroughSaveText()
    {
        var captain = CaptainWithWingCommander();
        var data = WingCommanderSave.Strip(captain);
        captain[WingCommanderCatalog.SaveKey] = WingCommanderSave.ToJson(data);

        // Through the text form, as the GZip JSON save stores it.
        JsonValue reloaded = JsonValue.Parse(captain.ToString());
        Assert.Equal(1, reloaded[WingCommanderCatalog.SaveKey]["version"].AsInteger);
        var back = WingCommanderSave.FromJson(reloaded[WingCommanderCatalog.SaveKey]);

        Assert.Equal(data.MasteryLevel, back.MasteryLevel);
        Assert.Equal(data.MasteryXp, back.MasteryXp);
        Assert.Equal(data.Locked, back.Locked);
        Assert.Equal(data.Ranks.OrderBy(k => k.Key), back.Ranks.OrderBy(k => k.Key));
        Assert.Equal(data.Loadouts.Count, back.Loadouts.Count);
        for (int i = 0; i < data.Loadouts.Count; i++)
        {
            Assert.Equal(data.Loadouts[i].Name, back.Loadouts[i].Name);
            Assert.Equal(data.Loadouts[i].Index, back.Loadouts[i].Index);
            Assert.Equal(data.Loadouts[i].Ranks.OrderBy(k => k.Key), back.Loadouts[i].Ranks.OrderBy(k => k.Key));
        }
        // What vanilla reads from the same text holds no reference to the tree.
        Assert.False(MentionsTree(reloaded));
    }

    [Fact]
    public void FromJson_MissingOrMalformedKey()
    {
        Assert.Null(WingCommanderSave.FromJson(JsonValue.Null));
        Assert.Null(WingCommanderSave.FromJson(new JsonValue("nope")));
        Assert.Null(WingCommanderSave.FromJson(new JsonObject()["fleetSkillsWingCommander"]));

        var partial = WingCommanderSave.FromJson(new JsonObject
        {
            ["masteryLevel"] = 250,
            ["masteryXp"] = 99.0,
            ["ranks"] = new JsonObject { [WingCommanderCatalog.FormationDrives] = 3, ["Bogus"] = 2, [WingCommanderCatalog.CoordinatedFire] = "x" },
            ["loadouts"] = new JsonArray(new JsonObject { ["index"] = 1 }, new JsonValue(5)),
        });
        Assert.Equal(1, partial.Version);
        Assert.Equal(100, partial.MasteryLevel);
        Assert.Equal(0.0, partial.MasteryXp); // capped mastery carries no XP
        Assert.Single(partial.Ranks);
        Assert.Equal(3, partial.Ranks[WingCommanderCatalog.FormationDrives]);
        Assert.Empty(partial.Loadouts); // entries without a name are skipped
    }

    [Fact]
    public void ToVanillaTreeJson_MatchesSkillTreeDataShape()
    {
        var data = new WingCommanderSaveData { MasteryLevel = 7, MasteryXp = 10.0, Locked = true };
        var ranks = new Dictionary<string, int> { [WingCommanderCatalog.CommandersOversight] = 1, [WingCommanderCatalog.WingmanCommandBudget] = 5 };
        JsonObject tree = WingCommanderSave.ToVanillaTreeJson(data, ranks);

        Assert.Equal(Wc, tree["skilltree"].AsString);
        Assert.Equal(7, tree["masteryLevel"].AsInteger);
        Assert.Equal(10.0, tree["masteryXp"].AsNumber);
        Assert.True(tree["locked"].AsBoolean);
        var nodes = tree["skillNodes"].AsJsonArray;
        Assert.Equal(2, nodes.Count);
        // Catalog order, full vanilla identifiers ("WingCommander" + node GameObject name).
        Assert.Equal(Wc + WingCommanderCatalog.WingmanCommandBudget, nodes[0]["skill"].AsString);
        Assert.Equal(5, nodes[0]["currentPoints"].AsInteger);
        Assert.Equal(Wc + WingCommanderCatalog.CommandersOversight, nodes[1]["skill"].AsString);
    }

    [Fact]
    public void EmptyState_RoundTrips()
    {
        var empty = new WingCommanderSaveData { Locked = true };
        var back = WingCommanderSave.FromJson(JsonValue.Parse(WingCommanderSave.ToJson(empty).ToString()));
        Assert.True(back.Locked);
        Assert.Empty(back.Ranks);
        Assert.Empty(back.Loadouts);
        Assert.Equal(0, back.MasteryLevel);
    }
}

/// <summary>Issue #44, M8: a Wing Commander key from a newer build is recognised, so it is kept instead of rewritten.</summary>
public sealed class WingCommanderSaveFormatTests
{
    [Fact]
    public void NewerVersion_IsRecognised_AndWinsOnSave()
    {
        var newer = LightJson.JsonValue.Parse("{\"version\":2,\"ranks\":{\"futureNode\":4}}");
        Assert.True(WingCommander.Core.WingCommanderSave.IsNewerFormat(newer));
        Assert.False(WingCommander.Core.WingCommanderSave.IsNewerFormat(LightJson.JsonValue.Parse("{\"version\":1}")));
        Assert.False(WingCommander.Core.WingCommanderSave.IsNewerFormat(LightJson.JsonValue.Null));

        // While stashed (the load kept it), the raw key is what gets saved.
        var key = WingCommander.Core.WingCommanderSave.ChooseSavedKey(null, active: true, newer);
        Assert.Equal(newer.ToString(), key.ToString());
    }
}

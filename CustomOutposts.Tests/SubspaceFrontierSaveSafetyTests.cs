using System;
using System.Linq;
using CustomOutposts.SubspaceFrontier;
using LightJson;
using Xunit;

namespace CustomOutposts.Tests;

/// <summary>
/// Issue #44, H1: writing the Frontier into a save must never leave a save with no copy of the sector, whether
/// something throws after the sector is lifted out of the vanilla map or the live map lacks the sector.
/// These run the same all-or-nothing step <c>SubspaceFrontierService.WriteSave</c> uses, on a full player JSON.
/// </summary>
public sealed class SubspaceFrontierSaveSafetyTests
{
    private const string Key = SubspaceFrontierState.JsonKey;

    private static JsonObject PlayerSave(bool withFrontier = true)
    {
        var sectors = new JsonArray { new JsonObject { { "guid", "home" }, { "quadrant", 1 }, { "systems", new JsonArray() } } };
        if (withFrontier)
            sectors.Add(new JsonObject { { "guid", "frontier" }, { "quadrant", 8 }, { "systems", new JsonArray { new JsonObject { { "guid", "f-sys-1" }, { "outposts", 3 } } } } });
        return new JsonObject
        {
            { "map", new JsonObject
                {
                    { "sectors", sectors },
                    { "quadrants", new JsonArray { new JsonObject { { "id", 1 } }, new JsonObject { { "id", 8 }, { "name", "Expeditions & Subspace Frontier" } } } },
                }
            },
            { "currentSystem", "f-sys-1" },
            { "currentPointOfInterest", "f-poi" },
            { "waypoints", new JsonArray { "f-poi", "home-poi" } },
            { "credits", 1234 },
        };
    }

    private static SubspaceFrontierState State() => new SubspaceFrontierState { SectorGuid = "frontier", HostSystemGuid = "host" };

    private static string[] SectorGuids(JsonObject save)
        => save["map"]["sectors"].AsJsonArray.Select(s => s["guid"].AsString).ToArray();

    [Fact]
    public void Success_MovesTheSectorIntoTheFrontierPayload()
    {
        var save = PlayerSave();
        var state = State();

        var outcome = SubspaceFrontierSaveJson.MoveSectorToPayload(save, Key, "frontier", 8, JsonValue.Null,
            () => { save["currentSystem"] = "host"; save["waypoints"] = new JsonArray { "home-poi" }; },
            state.ToJson, out var error);

        Assert.Equal(SubspaceFrontierSaveJson.MoveOutcome.Moved, outcome);
        Assert.Null(error);
        Assert.Equal(new[] { "home" }, SectorGuids(save));
        Assert.Equal("host", save["currentSystem"].AsString);
        var back = SubspaceFrontierState.FromJson(JsonValue.Parse(save.ToString())[Key]);
        Assert.Equal("frontier", back.SectorJson["guid"].AsString);
    }

    [Fact]
    public void FailureAfterExtraction_RollsBack_SoTheSectorStaysInTheVanillaMap()
    {
        var save = PlayerSave();
        string before = save.ToString();
        var state = State();

        var outcome = SubspaceFrontierSaveJson.MoveSectorToPayload(save, Key, "frontier", 8, JsonValue.Null,
            () =>
            {
                save["currentSystem"] = "host";
                save["waypoints"] = new JsonArray();
                throw new NullReferenceException("location rewrite failed");
            },
            state.ToJson, out var error);

        Assert.Equal(SubspaceFrontierSaveJson.MoveOutcome.RolledBack, outcome);
        Assert.IsType<NullReferenceException>(error);
        Assert.Equal(new[] { "home", "frontier" }, SectorGuids(save));
        Assert.Equal("f-sys-1", save["currentSystem"].AsString);
        Assert.Equal(2, save["waypoints"].AsJsonArray.Count);
        Assert.Equal(2, save["map"]["quadrants"].AsJsonArray.Count);
        // The records are still written (without the sector) so the next load can adopt the in-map sector.
        Assert.True(save[Key].IsJsonObject);
        Assert.True(save[Key]["sector"].IsNull);
        save.Remove(Key);
        Assert.Equal(before, save.ToString());
    }

    [Fact]
    public void FailureWhileSerialising_RollsBack_AndLeavesNoHalfWrittenPayload()
    {
        var save = PlayerSave();
        string before = save.ToString();

        var outcome = SubspaceFrontierSaveJson.MoveSectorToPayload(save, Key, "frontier", 8, JsonValue.Null,
            () => save["currentSystem"] = "host",
            _ => throw new InvalidOperationException("serialisation failed"), out _);

        Assert.Equal(SubspaceFrontierSaveJson.MoveOutcome.RolledBack, outcome);
        Assert.Equal(before, save.ToString());
    }

    [Fact]
    public void MissingSector_SavesTheLastGoodCopy()
    {
        var save = PlayerSave(withFrontier: false);
        var lastGood = new JsonObject { { "guid", "frontier" }, { "quadrant", 8 }, { "systems", new JsonArray() } };

        var outcome = SubspaceFrontierSaveJson.MoveSectorToPayload(save, Key, "frontier", 8, lastGood, null, State().ToJson, out _);

        Assert.Equal(SubspaceFrontierSaveJson.MoveOutcome.SectorMissing, outcome);
        var back = SubspaceFrontierState.FromJson(JsonValue.Parse(save.ToString())[Key]);
        Assert.Equal("frontier", back.SectorJson["guid"].AsString);
        // The shared quadrant is left alone when nothing was lifted.
        Assert.Equal(2, save["map"]["quadrants"].AsJsonArray.Count);
    }

    [Fact]
    public void MissingSector_WithoutACopy_StillWritesTheRecords()
    {
        var save = PlayerSave(withFrontier: false);

        var outcome = SubspaceFrontierSaveJson.MoveSectorToPayload(save, Key, "frontier", 8, JsonValue.Null, null, State().ToJson, out _);

        Assert.Equal(SubspaceFrontierSaveJson.MoveOutcome.SectorMissing, outcome);
        Assert.Equal("frontier", save[Key]["sectorGuid"].AsString);
    }

    [Fact]
    public void ChartInProgressWithoutASector_TouchesNothingInTheMap()
    {
        var save = PlayerSave();
        var state = new SubspaceFrontierState { HostSystemGuid = "host" };

        var outcome = SubspaceFrontierSaveJson.MoveSectorToPayload(save, Key, null, 8, JsonValue.Null, null, state.ToJson, out _);

        Assert.Equal(SubspaceFrontierSaveJson.MoveOutcome.Moved, outcome);
        Assert.Equal(new[] { "home", "frontier" }, SectorGuids(save));
        Assert.True(save[Key].IsJsonObject);
    }
}

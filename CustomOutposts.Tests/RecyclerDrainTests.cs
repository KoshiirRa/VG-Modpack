using System;
using System.Collections.Generic;
using System.IO;
using BepInEx.Configuration;
using CustomOutposts.Recycler;
using LightJson;
using Xunit;

namespace CustomOutposts.Tests;

/// <summary>
/// Issue #44, B2: items held by Recycler jobs exist only in the mod's save data. Removing a Recycler,
/// draining a queue or preparing to uninstall must hand them back, and a failed return must keep the
/// saved item (identity, quantity and rolls) instead of deleting the job.
/// </summary>
public sealed class RecyclerDrainTests
{
    private static JsonObject ItemJson(string id, int roll) => new JsonObject
    {
        { "identifier", id },
        { "guid", "item-" + id },
        { "rolls", new JsonArray { roll, roll + 1 } },
        { "level", 42 },
    };

    private static RecyclerJob ItemJob(string id, int count = 1, RecycleSource source = RecycleSource.Armory) => new RecyclerJob
    {
        Class = RecycleClass.Equipment,
        Source = source,
        Count = count,
        Label = id,
        Duration = 60f,
        Elapsed = 12f,
        ItemData = ItemJson(id, count),
    };

    private static RecyclerJob ShipJob(string guid) => new RecyclerJob
    {
        Class = RecycleClass.Ship,
        Source = RecycleSource.Hangar,
        ShipGuid = guid,
        Label = guid,
    };

    [Fact]
    public void StationRemoval_FailedReturnMovesToRecovery_InsteadOfDeletingTheJob()
    {
        var jobs = new List<RecyclerJob> { ItemJob("ok"), ItemJob("broken", 7), ShipJob("ship-1") };
        var recovery = new List<RecyclerJob>();
        var returned = new List<string>();

        var (ret, kept) = RecyclerDrain.Drain(jobs, job =>
        {
            if (job.Label == "broken") return false;
            returned.Add(job.Label);
            return true;
        }, recovery);

        Assert.Equal(1, ret);
        Assert.Equal(1, kept);
        Assert.Empty(jobs);
        Assert.Equal(new[] { "ok" }, returned);
        var saved = Assert.Single(recovery);
        Assert.Equal("broken", saved.Label);
        Assert.Equal(7, saved.Count);
    }

    [Fact]
    public void ReturnAll_KeepsFailedJobsQueued_AndDropsShipJobs()
    {
        var jobs = new List<RecyclerJob> { ItemJob("a"), ItemJob("b"), ShipJob("ship-1") };

        var (ret, kept) = RecyclerDrain.Drain(jobs, job => job.Label != "b");

        Assert.Equal(1, ret);
        Assert.Equal(1, kept);
        Assert.Equal("b", Assert.Single(jobs).Label);
    }

    [Fact]
    public void AReturnThatThrowsIsTreatedAsFailed()
    {
        var jobs = new List<RecyclerJob> { ItemJob("a") };
        var recovery = new List<RecyclerJob>();

        var (ret, kept) = RecyclerDrain.Drain(jobs, _ => throw new InvalidOperationException("inventory gone"), recovery);

        Assert.Equal(0, ret);
        Assert.Equal(1, kept);
        Assert.Single(recovery);
    }

    [Fact]
    public void Recovery_RoundTripsThroughThePlayerSave_WithItemIdentityQuantityAndRolls()
    {
        var original = ItemJob("laser", 3, RecycleSource.Storage);
        var json = RecyclerDrain.ToJson(new[] { original, ShipJob("ship-1") });

        // Re-serialise as a save would, then read it back.
        var reparsed = JsonValue.Parse(json.ToString());
        var restored = RecyclerDrain.FromJson(reparsed);

        var job = Assert.Single(restored);
        Assert.Equal(original.Id, job.Id);
        Assert.Equal(3, job.Count);
        Assert.Equal(RecycleSource.Storage, job.Source);
        Assert.Equal(ItemJson("laser", 3).ToString(), job.ItemData.ToString());
    }

    [Fact]
    public void Recovery_FromMissingOrMalformedData_IsEmpty()
    {
        Assert.Empty(RecyclerDrain.FromJson(JsonValue.Null));
        Assert.Empty(RecyclerDrain.FromJson(new JsonObject()));
        Assert.Empty(RecyclerDrain.FromJson(new JsonArray { 1, "x", new JsonObject { { "class", "Equipment" } } }));
    }

    [Fact]
    public void QueuedJob_RoundTripsThroughStationSave_WithItemIdentityQuantityAndRolls()
    {
        var state = new RecyclerState();
        state.Jobs.Add(ItemJob("mod", 5, RecycleSource.Storage));

        var restored = RecyclerState.FromJson(JsonValue.Parse(state.ToJson().ToString()).AsJsonObject);

        var job = Assert.Single(restored.Jobs);
        Assert.Equal(5, job.Count);
        Assert.Equal(ItemJson("mod", 5).ToString(), job.ItemData.ToString());
        Assert.Equal(12f, job.Elapsed);
    }

    [Fact]
    public void PrepareForUninstall_IsOffByDefault()
    {
        string path = Path.Combine(Path.GetTempPath(), "recycler-drain-" + Guid.NewGuid().ToString("N") + ".cfg");
        try
        {
            var cfg = new RecyclerConfig(new ConfigFile(path, false));
            Assert.False(cfg.PrepareForUninstall.Value);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }
}

using System;
using System.Collections.Generic;
using EchoEnhanced.CraftPlanner;
using Xunit;

namespace EchoEnhanced.Tests;

/// <summary>
/// Issue #44, M2: a Forge job that disappeared without a seen delivery, a lost station or an unrecorded job key used to
/// count as finished, so a lost forge or a missed cancel could complete an order with no item. This world reports
/// what the game shows and lets <see cref="CraftOrderJobCheck"/> decide, as <c>CraftOrderWorld.Status</c> does.
/// </summary>
public sealed class CraftOrderDeliveryTests
{
    private sealed class World : ICraftOrderWorld
    {
        public double Now { get; set; }
        public DateTime UtcNow => new DateTime(2026, 1, 1).AddSeconds(Now);
        public long Credits { get; set; } = 1_000_000;
        public HashSet<string> Present { get; } = new();
        public HashSet<string> MissingSites { get; } = new();

        public CraftOrderJobStatus Status(CraftOrder order, CraftOrderTask task)
            => CraftOrderJobCheck.Classify(task, cancelled: false, siteFound: !MissingSites.Contains(task.SiteId), jobPresent: Present.Contains(task.JobKey));

        public CraftOrderProbe Probe(CraftOrder order, CraftOrderTask task) => new() { Ready = true, Fee = task.QuotedFee };

        public CraftOrderStartResult Start(CraftOrder order, CraftOrderTask task)
        {
            string key = "job-" + task.Id;
            Present.Add(key);
            return new CraftOrderStartResult { Ok = true, Key = key, FeeCharged = task.QuotedFee };
        }
    }

    private static readonly CraftOrderSettings Settings = new() { CreditReserve = 0 };

    private static (CraftOrder order, World world) StartedFinal()
    {
        var order = new CraftOrder { Id = "order-m2", State = CraftOrderState.Running, Quantity = 1, TargetLabel = "Gun" };
        order.Tasks.Add(new CraftOrderTask { Id = "f", Kind = CraftOrderTaskKind.Final, Name = "Gun", SiteId = "forge", SiteName = "Forge" });
        var world = new World();
        CraftOrderScheduler.Tick(order, world, Settings);
        Assert.Equal(CraftOrderTaskState.Started, order.Task("f").State);
        return (order, world);
    }

    [Fact]
    public void FinalJobGoneWithoutDelivery_PausesInsteadOfCompleting()
    {
        var (order, world) = StartedFinal();
        world.Present.Clear();

        CraftOrderScheduler.Tick(order, world, Settings);

        Assert.NotEqual(CraftOrderState.Completed, order.State);
        Assert.Equal(CraftOrderState.Paused, order.State);
        Assert.Equal(CraftOrderTaskState.Started, order.Task("f").State);
        Assert.Contains("no finished item", order.Message);
    }

    [Fact]
    public void FinalJobGoneAfterDelivery_Completes()
    {
        var (order, world) = StartedFinal();
        order.Task("f").Delivered = true; // what the ForgeJob delivery hook records
        world.Present.Clear();

        CraftOrderScheduler.Tick(order, world, Settings);

        Assert.Equal(CraftOrderState.Completed, order.State);
    }

    [Fact]
    public void MissingJob_ResumeCountsItAsDone()
    {
        var (order, world) = StartedFinal();
        world.Present.Clear();
        CraftOrderScheduler.Tick(order, world, Settings);

        Assert.True(CraftOrderScheduler.Resume(order, world.UtcNow, out _));
        CraftOrderScheduler.Tick(order, world, Settings);

        Assert.Equal(CraftOrderState.Completed, order.State);
    }

    [Fact]
    public void LostStation_PausesAndNeverCompletes_EvenAfterResume()
    {
        var (order, world) = StartedFinal();
        world.Present.Clear();
        world.MissingSites.Add("forge");

        CraftOrderScheduler.Tick(order, world, Settings);
        Assert.Equal(CraftOrderState.Paused, order.State);
        Assert.Contains("not in the loaded game", order.Message);

        CraftOrderScheduler.Resume(order, world.UtcNow, out _);
        CraftOrderScheduler.Tick(order, world, Settings);
        Assert.Equal(CraftOrderState.Paused, order.State);
    }

    [Theory]
    [InlineData(CraftOrderTaskKind.Final, "", false, true, false, false, CraftOrderJobStatus.Unavailable)]
    [InlineData(CraftOrderTaskKind.Final, "k", true, true, false, false, CraftOrderJobStatus.Cancelled)]
    [InlineData(CraftOrderTaskKind.Final, "k", false, true, true, false, CraftOrderJobStatus.Running)]
    [InlineData(CraftOrderTaskKind.Final, "k", false, false, false, true, CraftOrderJobStatus.Unavailable)]
    [InlineData(CraftOrderTaskKind.Craft, "k", false, true, false, false, CraftOrderJobStatus.Missing)]
    [InlineData(CraftOrderTaskKind.Craft, "k", false, true, false, true, CraftOrderJobStatus.Finished)]
    [InlineData(CraftOrderTaskKind.Refine, "k", false, true, false, false, CraftOrderJobStatus.Finished)]
    [InlineData(CraftOrderTaskKind.Refine, "k", false, false, false, false, CraftOrderJobStatus.Unavailable)]
    [InlineData(CraftOrderTaskKind.Ship, "k", false, true, false, false, CraftOrderJobStatus.Finished)]
    public void Classify(CraftOrderTaskKind kind, string key, bool cancelled, bool siteFound, bool present, bool delivered, CraftOrderJobStatus expected)
    {
        var task = new CraftOrderTask { Kind = kind, JobKey = key, Delivered = delivered };
        Assert.Equal(expected, CraftOrderJobCheck.Classify(task, cancelled, siteFound, present));
    }
}

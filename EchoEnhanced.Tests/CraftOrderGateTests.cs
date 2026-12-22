using System;
using System.Collections.Generic;
using System.Linq;
using EchoEnhanced.CraftPlanner;
using Xunit;

namespace EchoEnhanced.Tests;

/// <summary>
/// Issue #44, H5: with [CraftPlanner] Orders = false, plans are preview only. A saved or running order must start
/// nothing new (no fee is charged), keep tracking work that was already paid for, and stay on hold until the player
/// resumes it after turning orders back on.
/// </summary>
public sealed class CraftOrderGateTests
{
    private static CraftOrder TwoStepOrder()
    {
        var order = new CraftOrder { Id = "order-gate-1", State = CraftOrderState.Running, Quantity = 1, TargetLabel = "Gun" };
        order.Tasks.Add(new CraftOrderTask { Id = "a", Kind = CraftOrderTaskKind.Craft, Name = "Plate", SiteId = "forge", SiteName = "Forge", QuotedFee = 50 });
        order.Tasks.Add(new CraftOrderTask { Id = "b", Kind = CraftOrderTaskKind.Final, Name = "Gun", SiteId = "forge", SiteName = "Forge", QuotedFee = 50, DependsOn = new List<string> { "a" } });
        return order;
    }

    private sealed class World : ICraftOrderWorld
    {
        public double Now { get; set; }
        public DateTime UtcNow => new DateTime(2026, 1, 1).AddSeconds(Now);
        public long Credits { get; set; } = 1_000_000;
        public Dictionary<string, CraftOrderJobStatus> Jobs { get; } = new();
        public List<string> Started { get; } = new();

        public CraftOrderJobStatus Status(CraftOrder order, CraftOrderTask task)
            => Jobs.TryGetValue(task.JobKey, out var s) ? s : CraftOrderJobStatus.Finished;

        public CraftOrderProbe Probe(CraftOrder order, CraftOrderTask task) => new() { Ready = true, Fee = task.QuotedFee };

        public CraftOrderStartResult Start(CraftOrder order, CraftOrderTask task)
        {
            Started.Add(task.Id);
            string key = "job-" + task.Id;
            Jobs[key] = CraftOrderJobStatus.Running;
            Credits -= task.QuotedFee;
            return new CraftOrderStartResult { Ok = true, Key = key, FeeCharged = task.QuotedFee };
        }
    }

    private static readonly CraftOrderSettings On = new() { CreditReserve = 0 };
    private static readonly CraftOrderSettings Off = new() { CreditReserve = 0, AllowStarts = false, StartsBlockedReason = "Craft orders are turned off." };

    [Fact]
    public void OrdersOff_ARestoredRunningOrderStartsNothing_AndIsPutOnHold()
    {
        var order = TwoStepOrder();
        var world = new World();

        CraftOrderScheduler.Tick(order, world, Off);

        Assert.Empty(world.Started);
        Assert.Equal(1_000_000, world.Credits);
        Assert.Equal(CraftOrderState.Paused, order.State);
        Assert.Contains("turned off", order.Message);
    }

    [Fact]
    public void OrdersOff_PaidWorkIsStillTrackedToCompletion()
    {
        var order = TwoStepOrder();
        var world = new World();
        CraftOrderScheduler.Tick(order, world, On); // starts 'a'
        Assert.Equal(new[] { "a" }, world.Started);

        world.Jobs["job-a"] = CraftOrderJobStatus.Finished;
        CraftOrderScheduler.Tick(order, world, Off);

        Assert.Equal(CraftOrderTaskState.Done, order.Task("a").State);
        Assert.Equal(CraftOrderTaskState.Pending, order.Task("b").State);
        Assert.Equal(new[] { "a" }, world.Started);
        Assert.Equal(CraftOrderState.Paused, order.State);
    }

    [Fact]
    public void OrdersOff_WithOnlyPaidWorkLeft_TheOrderStillCompletes()
    {
        var order = TwoStepOrder();
        var world = new World();
        CraftOrderScheduler.Tick(order, world, On);
        world.Jobs["job-a"] = CraftOrderJobStatus.Finished;
        CraftOrderScheduler.Tick(order, world, On); // starts 'b'
        world.Jobs["job-b"] = CraftOrderJobStatus.Finished;

        CraftOrderScheduler.Tick(order, world, Off);

        Assert.Equal(CraftOrderState.Completed, order.State);
    }

    [Fact]
    public void TurningOrdersBackOn_DoesNotStartAnythingUntilResumed()
    {
        var order = TwoStepOrder();
        var world = new World();
        CraftOrderScheduler.Tick(order, world, Off);
        Assert.Equal(CraftOrderState.Paused, order.State);

        CraftOrderScheduler.Tick(order, world, On);
        Assert.Empty(world.Started);

        Assert.True(CraftOrderScheduler.Resume(order, world.UtcNow, out _));
        CraftOrderScheduler.Tick(order, world, On);
        Assert.Equal(new[] { "a" }, world.Started);
    }
}

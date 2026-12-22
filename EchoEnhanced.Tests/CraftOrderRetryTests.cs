using System;
using System.Collections.Generic;
using System.Linq;
using EchoEnhanced.CraftPlanner;
using Xunit;

namespace EchoEnhanced.Tests;

/// <summary>
/// Issue #44, H6: a shipment retried after the player cancelled it reuses its route name
/// (<see cref="CraftOrder.RouteNameFor"/>). The old cancellation must not be mistaken for the new convoy.
/// This world keys every job by the real naming rule and reports cancels the way <c>CraftOrderWorld.Status</c> does.
/// </summary>
public sealed class CraftOrderRetryTests
{
    private sealed class RouteWorld : ICraftOrderWorld
    {
        public readonly CraftOrderCancellations Cancellations = new();
        public readonly HashSet<string> Routes = new(StringComparer.Ordinal);
        public readonly List<string> Started = new();

        public double Now { get; set; }
        public DateTime UtcNow => new DateTime(2026, 1, 1).AddSeconds(Now);
        public long Credits { get; set; } = 1_000_000;

        // Same order of checks as CraftOrderWorld.Status: a recorded cancel first, then the live route.
        public CraftOrderJobStatus Status(CraftOrder order, CraftOrderTask task)
        {
            if (Cancellations.TryConsume(task.JobKey)) return CraftOrderJobStatus.Cancelled;
            return Routes.Contains(task.JobKey) ? CraftOrderJobStatus.Running : CraftOrderJobStatus.Finished;
        }

        public CraftOrderProbe Probe(CraftOrder order, CraftOrderTask task) => new() { Ready = true, Fee = task.QuotedFee };

        public CraftOrderStartResult Start(CraftOrder order, CraftOrderTask task)
        {
            string name = order.RouteNameFor(task);
            Routes.Add(name);
            Started.Add(name);
            return new CraftOrderStartResult { Ok = true, Key = name, FeeCharged = task.QuotedFee };
        }

        /// <summary>The player cancels the route in the game: it disappears and the engine's cancel hook records it.</summary>
        public void PlayerCancels(string routeName)
        {
            Routes.Remove(routeName);
            Cancellations.Add(routeName);
        }
    }

    private static CraftOrder ShipmentOrder()
    {
        var order = new CraftOrder { Id = "0123456789abcdef", State = CraftOrderState.Running, Quantity = 1, TargetLabel = "Gun" };
        order.Tasks.Add(new CraftOrderTask
        {
            Id = "t1", Kind = CraftOrderTaskKind.Ship, Name = "Ingot", SiteId = "outpost", SiteName = "Outpost",
            DestinationId = "forge", DestinationName = "Forge", QuotedFee = 600
        });
        order.Tasks.Add(new CraftOrderTask
        {
            Id = "t2", Kind = CraftOrderTaskKind.Final, Name = "Gun", SiteId = "forge", SiteName = "Forge",
            QuotedFee = 50, DependsOn = new List<string> { "t1" }
        });
        return order;
    }

    [Fact]
    public void ResumedShipment_WithTheSameRouteName_IsTrackedAsRunning_NotCancelledAgain()
    {
        var order = ShipmentOrder();
        var world = new RouteWorld();
        var settings = new CraftOrderSettings { CreditReserve = 0 };
        var ship = order.Task("t1");

        CraftOrderScheduler.Tick(order, world, settings);
        string firstKey = ship.JobKey;
        Assert.Equal(order.RouteNameFor(ship), firstKey);

        world.PlayerCancels(firstKey);
        CraftOrderScheduler.Tick(order, world, settings);
        Assert.Equal(CraftOrderState.Paused, order.State);
        Assert.Equal(CraftOrderTaskState.Cancelled, ship.State);

        Assert.True(CraftOrderScheduler.Resume(order, world.UtcNow, out _));
        CraftOrderScheduler.Tick(order, world, settings);   // restarts the shipment under the same name
        Assert.Equal(firstKey, ship.JobKey);
        Assert.Equal(2, world.Started.Count);

        CraftOrderScheduler.Tick(order, world, settings);   // the replacement convoy is still on its way
        Assert.Equal(CraftOrderTaskState.Started, ship.State);
        Assert.Equal(CraftOrderState.Running, order.State);
        Assert.Equal(0, world.Cancellations.Count);
    }

    [Fact]
    public void ACancelIsReportedOnce()
    {
        var c = new CraftOrderCancellations();
        c.Add("ECHO Craft 01234567.t1");
        Assert.True(c.TryConsume("ECHO Craft 01234567.t1"));
        Assert.False(c.TryConsume("ECHO Craft 01234567.t1"));
        Assert.False(c.TryConsume(null));
    }
}

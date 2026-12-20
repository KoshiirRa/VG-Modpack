using EchoEnhanced.CraftPlanner;
using Xunit;

namespace EchoEnhanced.Tests;

public sealed class CraftOrderQueueTests
{
    private static CraftPlan Plan(long fees = 500, long credits = 10_000, long reserve = 1_000, bool shortage = false)
    {
        var plan = new CraftPlan
        {
            Ok = true,
            Feasible = !shortage,
            Totals = new PlanTotals { CraftFees = fees, Credits = credits, CreditReserve = reserve }
        };
        if (shortage) plan.Shortages.Add(new PlanShortage { ItemId = "ore", Name = "Ore", Missing = 5 });
        return plan;
    }

    private static QueuedCraftOrder Q(string id, long preview = 500)
        => new QueuedCraftOrder { Id = id, TargetLabel = "Gun " + id, ForgeName = "Forge", Quantity = 1, PreviewFees = preview };

    [Fact]
    public void Gate_PassesAPlanWithinFeesAndReserve()
    {
        Assert.Equal(string.Empty, CraftOrderGate.Check(Plan(), maxFees: 500, checkReserve: true, out long live));
        Assert.Equal(-1, live);
    }

    [Fact]
    public void Gate_ReportsHigherFeesSoTheyCanBeAccepted()
    {
        string reason = CraftOrderGate.Check(Plan(fees: 800), maxFees: 500, checkReserve: true, out long live);
        Assert.Contains("Fees rose from 500 cr to 800 cr", reason);
        Assert.Equal(800, live);
    }

    [Fact]
    public void Gate_ShortagesAndReserveCannotBeAccepted()
    {
        Assert.Contains("shortages", CraftOrderGate.Check(Plan(shortage: true), 500, true, out long live1));
        Assert.Equal(-1, live1);

        // Higher fees AND below the reserve: the reserve wins, so Resume can't wave it through.
        Assert.Contains("below the reserve", CraftOrderGate.Check(Plan(fees: 9_500), 500, true, out long live2));
        Assert.Equal(-1, live2);

        // Queued orders are checked against the reserve when their turn comes, not when they are queued.
        Assert.Equal(string.Empty, CraftOrderGate.Check(Plan(fees: 9_500), 9_500, checkReserve: false, out _));
    }

    [Fact]
    public void Gate_FailedPlanReturnsItsMessage()
    {
        Assert.Equal("No Forge.", CraftOrderGate.Check(CraftPlan.Failure("No Forge."), 500, true, out _));
    }

    [Fact]
    public void Queue_AdvancesOnlyWhenNotHeld()
    {
        var queue = new CraftOrderQueue();
        Assert.False(queue.CanAdvance);
        queue.Items.Add(Q("a"));
        Assert.True(queue.CanAdvance);
        queue.HoldOn(CraftQueueHold.Stopped, "Paused by you.");
        Assert.False(queue.CanAdvance);
        Assert.True(queue.TryResume(out _));
        Assert.True(queue.CanAdvance);
        Assert.False(queue.TryResume(out string msg));
        Assert.Equal("The queue isn't paused.", msg);
    }

    [Fact]
    public void Resume_AfterFeeHold_AcceptsExactlyTheShownFeesForTheNextOrderOnly()
    {
        var queue = new CraftOrderQueue();
        queue.Items.Add(Q("a", preview: 500));
        queue.Items.Add(Q("b", preview: 500));
        queue.HoldOn(CraftQueueHold.Blocked, "Fees rose.", heldFees: 800);

        Assert.True(queue.TryResume(out _));
        Assert.Equal(800, queue.Items[0].FeeCap);
        Assert.Equal(500, queue.Items[1].FeeCap);
        Assert.Equal(string.Empty, CraftOrderGate.Check(Plan(fees: 800), queue.Items[0].FeeCap, true, out _));
        // A further rise holds again.
        Assert.NotEqual(string.Empty, CraftOrderGate.Check(Plan(fees: 900), queue.Items[0].FeeCap, true, out _));
    }

    [Fact]
    public void Resume_AfterStopOrShortage_DoesNotRaiseTheFeeCap()
    {
        var queue = new CraftOrderQueue();
        queue.Items.Add(Q("a", preview: 500));
        queue.HoldOn(CraftQueueHold.Blocked, "Shortages.");
        Assert.True(queue.TryResume(out _));
        Assert.Equal(500, queue.Items[0].FeeCap);

        queue.HoldOn(CraftQueueHold.Stopped, "Stopped.", heldFees: 900);
        Assert.True(queue.TryResume(out _));
        Assert.Equal(500, queue.Items[0].FeeCap);
    }

    [Fact]
    public void Remove_TheBlockedOrder_LetsTheRestContinue_ButAStopHoldStays()
    {
        var queue = new CraftOrderQueue();
        queue.Items.Add(Q("a"));
        queue.Items.Add(Q("b"));
        queue.Items.Add(Q("c"));

        queue.HoldOn(CraftQueueHold.Blocked, "a can't start.");
        Assert.True(queue.Remove("b", out _));
        Assert.True(queue.IsHeld); // removing another order doesn't skip the blocked one
        Assert.True(queue.Remove("A", out var removed));
        Assert.Equal("a", removed.Id);
        Assert.False(queue.IsHeld);
        Assert.Equal("c", queue.Next.Id);

        queue.HoldOn(CraftQueueHold.Stopped, "Stopped by you.");
        Assert.False(queue.Remove("zzz", out _));
        Assert.True(queue.IsHeld);
        Assert.True(queue.Remove("c", out _));
        Assert.False(queue.IsHeld); // nothing left to hold
    }
}

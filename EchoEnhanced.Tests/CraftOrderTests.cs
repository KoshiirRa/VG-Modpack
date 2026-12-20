using System;
using System.Collections.Generic;
using System.Linq;
using EchoEnhanced.CraftPlanner;
using Xunit;

namespace EchoEnhanced.Tests;

public sealed class CraftOrderTests
{
    // ------------------------------------------------------------------ fixtures

    private const string Forge = "forge";
    private const string Refinery = "refinery";
    private const string Outpost = "outpost";

    /// <summary>
    /// Final "Gun" at the Forge needs 2 Plate + 3 Canister. Plate is crafted at the Forge from 4 Ingot pulled from an
    /// outpost. Canisters are refined from ore at a remote refinery and shipped back.
    /// </summary>
    private static CraftPlan Plan(bool feasible = true)
    {
        var plan = new CraftPlan
        {
            Ok = true,
            Feasible = feasible,
            Target = new PlanTarget { RecipeId = "gun", Name = "Gun", Rarity = "Exotic", Level = 20, Quantity = 1, ForgeSiteId = Forge, ForgeName = "Forge One" },
            Totals = new PlanTotals { CraftFees = 100, RefineFees = 100, FreightFees = 1300 }
        };
        plan.Lines.Add(new PlanLine { ItemId = "ingot", Name = "Ingot" });
        plan.Lines.Add(new PlanLine { ItemId = "plate", Name = "Plate" });
        plan.Lines.Add(new PlanLine { ItemId = "can", Name = "Canister" });
        plan.Lines.Add(new PlanLine { ItemId = "ore", Name = "Ore" });
        plan.Pulls.Add(new PlanPullLeg
        {
            SourceSiteId = Outpost, SourceName = "Outpost", DestinationSiteId = Forge, DestinationName = "Forge One", Fee = 600,
            Items = { new PlanPullItem { ItemId = "ingot", Name = "Ingot", Count = 4 } }
        });
        plan.Steps.Add(new PlanStep
        {
            Kind = PlanStepKind.Refine, ProducerId = "ore", Name = "Refine Ore", Cycles = 5, SiteId = Refinery, SiteName = "Refinery", Fee = 100, TransportFee = 700,
            Inputs = { new PlanItemQty("ore", 5) }, Outputs = { new PlanItemQty("can", 3), new PlanItemQty("slag", 2) }
        });
        plan.Steps.Add(new PlanStep
        {
            Kind = PlanStepKind.Craft, ProducerId = "plate", Name = "Plate", Cycles = 2, SiteId = Forge, SiteName = "Forge One", Local = true, Fee = 50,
            Inputs = { new PlanItemQty("ingot", 4) }, Outputs = { new PlanItemQty("plate", 2) }
        });
        plan.Steps.Add(new PlanStep
        {
            Kind = PlanStepKind.Final, ProducerId = "gun", Name = "Gun", Cycles = 1, SiteId = Forge, SiteName = "Forge One", Local = true, Fee = 50,
            Inputs = { new PlanItemQty("plate", 2), new PlanItemQty("can", 3) }, Outputs = { new PlanItemQty("gun", 1) }
        });
        if (!feasible) plan.Shortages.Add(new PlanShortage { ItemId = "ore", Name = "Ore", Missing = 5 });
        return plan;
    }

    private static CraftOrder Order()
    {
        Assert.True(CraftOrderBuilder.TryBuild(Plan(), "order-1234567890", new DateTime(2026, 1, 1), out var order, out var error), error);
        return order;
    }

    private static CraftOrderTask T(CraftOrder o, CraftOrderTaskKind kind, string name)
        => o.Tasks.Single(t => t.Kind == kind && t.Name.Contains(name, StringComparison.Ordinal));

    /// <summary>A scriptable game: every task is ready unless told otherwise; jobs run until finished by the test.</summary>
    private sealed class FakeWorld : ICraftOrderWorld
    {
        public double Now { get; set; }
        public DateTime UtcNow => new DateTime(2026, 1, 1).AddSeconds(Now);
        public long Credits { get; set; } = 1_000_000;
        public HashSet<string> NotReady { get; } = new();
        public HashSet<string> NoSlot { get; } = new();
        public Dictionary<string, long> FeeOverride { get; } = new();
        public int Level { get; set; } = 20;
        public Dictionary<string, CraftOrderJobStatus> Jobs { get; } = new();
        public List<string> Started { get; } = new();
        public string FailStart { get; set; }
        public string Blocked { get; set; }

        public CraftOrderJobStatus Status(CraftOrder order, CraftOrderTask task)
            => Jobs.TryGetValue(task.JobKey, out var s) ? s : CraftOrderJobStatus.Finished;

        public CraftOrderProbe Probe(CraftOrder order, CraftOrderTask task) => new()
        {
            Ready = !NotReady.Contains(task.Id),
            Waiting = NotReady.Contains(task.Id) ? "inputs missing" : string.Empty,
            SlotFree = !NoSlot.Contains(task.Id),
            Fee = FeeOverride.TryGetValue(task.Id, out long f) ? f : task.QuotedFee,
            Level = task.Kind == CraftOrderTaskKind.Final ? Level : 0,
            Blocked = Blocked == task.Id,
            BlockedReason = Blocked == task.Id ? "trade routes are locked" : string.Empty
        };

        public CraftOrderStartResult Start(CraftOrder order, CraftOrderTask task)
        {
            if (FailStart == task.Id) return CraftOrderStartResult.Fail("no");
            string key = "job-" + task.Id + "-" + Started.Count;
            Started.Add(task.Id);
            Jobs[key] = CraftOrderJobStatus.Running;
            long fee = FeeOverride.TryGetValue(task.Id, out long f) ? f : task.QuotedFee;
            Credits -= fee;
            return new CraftOrderStartResult { Ok = true, Key = key, FeeCharged = fee };
        }

        public void Finish(CraftOrderTask task) => Jobs[task.JobKey] = CraftOrderJobStatus.Finished;
        public void Cancel(CraftOrderTask task) => Jobs[task.JobKey] = CraftOrderJobStatus.Cancelled;
    }

    private static readonly CraftOrderSettings Settings = new() { CreditReserve = 1000, StallSeconds = 100 };

    // ------------------------------------------------------------------ building

    [Fact]
    public void Build_CreatesPullsStepsAndRemoteOutputShipment()
    {
        var o = Order();
        Assert.Equal(5, o.Tasks.Count);
        var pull = T(o, CraftOrderTaskKind.Ship, "Ingot");
        var refine = T(o, CraftOrderTaskKind.Refine, "Refine");
        var back = T(o, CraftOrderTaskKind.Ship, "Canister");
        var plate = T(o, CraftOrderTaskKind.Craft, "Plate");
        var final = T(o, CraftOrderTaskKind.Final, "Gun");

        Assert.Equal((Outpost, Forge), (pull.SiteId, pull.DestinationId));
        Assert.Empty(pull.DependsOn);
        // Only the canister the Forge consumes is shipped back, not the slag co-product.
        Assert.Equal(new[] { ("can", 3) }, back.Items.Select(i => (i.ItemId, i.Count)));
        Assert.Equal((Refinery, Forge, 700L), (back.SiteId, back.DestinationId, back.QuotedFee));
        Assert.Equal(new[] { refine.Id }, back.DependsOn);
        Assert.Equal(new[] { pull.Id }, plate.DependsOn);
        Assert.Equal(new[] { back.Id, plate.Id }.OrderBy(x => x), final.DependsOn.OrderBy(x => x));
        Assert.Equal(20, final.QuotedLevel);
        Assert.True(o.RouteNameFor(back).Length <= 32);
        Assert.NotEqual(o.RouteNameFor(back), o.RouteNameFor(pull));
    }

    [Fact]
    public void Build_RefusesPlansWithShortages()
    {
        Assert.False(CraftOrderBuilder.TryBuild(Plan(feasible: false), "x", DateTime.UtcNow, out var order, out var error));
        Assert.Null(order);
        Assert.Contains("shortages", error);
        Assert.Contains("Ore", error);
    }

    // ------------------------------------------------------------------ running

    [Fact]
    public void Tick_StartsReadyTasksInDependencyOrder_AndCompletes()
    {
        var o = Order();
        var w = new FakeWorld();
        var pull = T(o, CraftOrderTaskKind.Ship, "Ingot");
        var refine = T(o, CraftOrderTaskKind.Refine, "Refine");
        var back = T(o, CraftOrderTaskKind.Ship, "Canister");
        var plate = T(o, CraftOrderTaskKind.Craft, "Plate");
        var final = T(o, CraftOrderTaskKind.Final, "Gun");

        CraftOrderScheduler.Tick(o, w, Settings);
        Assert.Equal(new[] { pull.Id, refine.Id }, w.Started);
        Assert.Equal(CraftOrderTaskState.Pending, plate.State);
        Assert.StartsWith("after ", plate.Waiting);

        w.Finish(pull);
        w.Finish(refine);
        CraftOrderScheduler.Tick(o, w, Settings);
        Assert.Equal(new[] { pull.Id, refine.Id, back.Id, plate.Id }, w.Started);
        Assert.Equal(CraftOrderTaskState.Pending, final.State);

        w.Finish(back);
        w.Finish(plate);
        CraftOrderScheduler.Tick(o, w, Settings);
        Assert.Equal(final.Id, w.Started.Last());

        w.Finish(final);
        CraftOrderScheduler.Tick(o, w, Settings);
        Assert.Equal(CraftOrderState.Completed, o.State);
        Assert.Equal(1500, o.FeesPaid);
        Assert.Equal(5, w.Started.Count);
    }

    [Fact]
    public void Tick_NeverStartsATaskTwice_EvenIfItsJobVanished()
    {
        var o = Order();
        var w = new FakeWorld();
        CraftOrderScheduler.Tick(o, w, Settings);
        var refine = T(o, CraftOrderTaskKind.Refine, "Refine");
        // After a reload the job may be gone (finished while saved): it counts as done, never restarted.
        w.Jobs.Remove(refine.JobKey);
        CraftOrderScheduler.Tick(o, w, Settings);
        CraftOrderScheduler.Tick(o, w, Settings);
        Assert.Equal(CraftOrderTaskState.Done, refine.State);
        Assert.Single(w.Started, refine.Id);
    }

    [Fact]
    public void Tick_WaitsForSlotsWithoutPausing()
    {
        var o = Order();
        var w = new FakeWorld();
        var refine = T(o, CraftOrderTaskKind.Refine, "Refine");
        w.NoSlot.Add(refine.Id);
        w.Now = 1000;
        CraftOrderScheduler.Tick(o, w, Settings);
        w.Now = 5000;
        CraftOrderScheduler.Tick(o, w, Settings);
        Assert.Equal(CraftOrderState.Running, o.State);
        Assert.Contains("slots", refine.Waiting);
        Assert.DoesNotContain(refine.Id, w.Started);
    }

    [Fact]
    public void Tick_PausesWhenInputsStayMissingAfterDependenciesFinish()
    {
        var o = Order();
        var w = new FakeWorld();
        var pull = T(o, CraftOrderTaskKind.Ship, "Ingot");
        var plate = T(o, CraftOrderTaskKind.Craft, "Plate");
        CraftOrderScheduler.Tick(o, w, Settings);
        w.Finish(pull);
        w.NotReady.Add(plate.Id);
        w.Now = 10;
        CraftOrderScheduler.Tick(o, w, Settings);
        Assert.Equal(CraftOrderState.Running, o.State);
        w.Now = 10 + Settings.StallSeconds;
        CraftOrderScheduler.Tick(o, w, Settings);
        Assert.Equal(CraftOrderState.Paused, o.State);
        Assert.Contains("stuck", o.Message);
        Assert.DoesNotContain(plate.Id, w.Started);
    }

    [Fact]
    public void Tick_PausesOnHigherFeeOrChangedLevel_AndResumeAcceptsThem()
    {
        var o = Order();
        var w = new FakeWorld();
        var pull = T(o, CraftOrderTaskKind.Ship, "Ingot");
        w.FeeOverride[pull.Id] = 900;
        CraftOrderScheduler.Tick(o, w, Settings);
        Assert.Equal(CraftOrderState.Paused, o.State);
        Assert.Contains("900", o.Message);
        Assert.Empty(w.Started);

        Assert.True(CraftOrderScheduler.Resume(o, w.UtcNow, out _));
        CraftOrderScheduler.Tick(o, w, Settings);
        Assert.Equal(CraftOrderState.Running, o.State);
        Assert.Contains(pull.Id, w.Started);
        Assert.Equal(900, pull.FeePaid);

        // Level drift on the final craft.
        foreach (var t in o.Tasks.Where(t => t.State == CraftOrderTaskState.Started)) w.Finish(t);
        CraftOrderScheduler.Tick(o, w, Settings);
        foreach (var t in o.Tasks.Where(t => t.State == CraftOrderTaskState.Started)) w.Finish(t);
        w.Level = 21;
        CraftOrderScheduler.Tick(o, w, Settings);
        Assert.Equal(CraftOrderState.Paused, o.State);
        Assert.Contains("level 21", o.Message);
    }

    [Fact]
    public void Tick_PausesBeforeBreakingTheCreditReserve()
    {
        var o = Order();
        var w = new FakeWorld { Credits = 1650 };
        CraftOrderScheduler.Tick(o, w, Settings);
        // The 600 cr pull fits (1650 - 600 >= 1000); the 100 cr refine would not after it (1050 - 100 < 1000).
        Assert.Single(w.Started);
        Assert.Equal(CraftOrderState.Paused, o.State);
        Assert.Contains("reserve", o.Message);
    }

    [Fact]
    public void Tick_PausesWhenSomethingOnlyThePlayerCanFixBlocksATask()
    {
        var o = Order();
        var w = new FakeWorld();
        var pull = T(o, CraftOrderTaskKind.Ship, "Ingot");
        w.Blocked = pull.Id;
        CraftOrderScheduler.Tick(o, w, Settings);
        Assert.Equal(CraftOrderState.Paused, o.State);
        Assert.Contains("trade routes are locked", o.Message);
    }

    [Fact]
    public void StartFailure_PausesInsteadOfRetrying()
    {
        var o = Order();
        var w = new FakeWorld();
        var pull = T(o, CraftOrderTaskKind.Ship, "Ingot");
        w.FailStart = pull.Id;
        CraftOrderScheduler.Tick(o, w, Settings);
        CraftOrderScheduler.Tick(o, w, Settings);
        Assert.Equal(CraftOrderState.Paused, o.State);
        Assert.Equal(CraftOrderTaskState.Pending, pull.State);
    }

    // ------------------------------------------------------------------ cancel, stop, resume

    [Fact]
    public void PlayerCancel_PausesAndIsNotRecreatedUntilResume()
    {
        var o = Order();
        var w = new FakeWorld();
        CraftOrderScheduler.Tick(o, w, Settings);
        var refine = T(o, CraftOrderTaskKind.Refine, "Refine");
        w.Cancel(refine);
        CraftOrderScheduler.Tick(o, w, Settings);
        CraftOrderScheduler.Tick(o, w, Settings);
        Assert.Equal(CraftOrderState.Paused, o.State);
        Assert.Equal(CraftOrderTaskState.Cancelled, refine.State);
        Assert.Single(w.Started, refine.Id);
        Assert.Contains("cancelled", o.Message);

        Assert.True(CraftOrderScheduler.Resume(o, w.UtcNow, out _));
        CraftOrderScheduler.Tick(o, w, Settings);
        Assert.Equal(2, w.Started.Count(id => id == refine.Id));
    }

    [Fact]
    public void Stop_DropsUnstartedTasks_AndLetsPaidWorkFinish()
    {
        var o = Order();
        var w = new FakeWorld();
        CraftOrderScheduler.Tick(o, w, Settings);
        var pull = T(o, CraftOrderTaskKind.Ship, "Ingot");
        var plate = T(o, CraftOrderTaskKind.Craft, "Plate");

        Assert.True(CraftOrderScheduler.Stop(o, w.UtcNow, out _));
        Assert.Equal(CraftOrderState.Stopped, o.State);
        Assert.Equal(CraftOrderTaskState.Skipped, plate.State);
        Assert.Equal(CraftOrderTaskState.Started, pull.State);
        Assert.Contains("still finishing", o.Message);

        w.Finish(pull);
        int before = w.Started.Count;
        CraftOrderScheduler.Tick(o, w, Settings);
        Assert.Equal(CraftOrderTaskState.Done, pull.State);
        Assert.Equal(before, w.Started.Count);
        Assert.False(CraftOrderScheduler.Resume(o, w.UtcNow, out _));
    }

    [Fact]
    public void PausedOrder_StillRecordsFinishedJobsButStartsNothing()
    {
        var o = Order();
        var w = new FakeWorld();
        CraftOrderScheduler.Tick(o, w, Settings);
        var pull = T(o, CraftOrderTaskKind.Ship, "Ingot");
        CraftOrderScheduler.Pause(o, w, "test");
        w.Finish(pull);
        int before = w.Started.Count;
        CraftOrderScheduler.Tick(o, w, Settings);
        Assert.Equal(CraftOrderTaskState.Done, pull.State);
        Assert.Equal(before, w.Started.Count);
    }
}

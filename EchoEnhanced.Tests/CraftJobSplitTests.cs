using System;
using System.Collections.Generic;
using System.Linq;
using EchoEnhanced.CraftPlanner;
using Xunit;

namespace EchoEnhanced.Tests;

/// <summary>Same-Forge job splitting: planning, order building and scheduling.</summary>
public sealed class CraftJobSplitTests
{
    // ------------------------------------------------------------------ fixtures

    private const string Forge = "forge";

    private static PlanRecipe Recipe(string id, string output = null, double seconds = 60, long cost = 100,
        (string Id, int Count)[] items = null, (string Id, double Amount)[] mats = null)
    {
        var r = new PlanRecipe { Id = id, ParentId = id, Name = id, ResultName = id, Rarity = "Standard", Level = 10, Unlocked = true, CraftSeconds = seconds, CraftCost = cost };
        if (output != null) r.Outputs.Add(new PlanItemQty(output, 1));
        foreach (var (iid, c) in items ?? Array.Empty<(string, int)>()) r.ItemInputs.Add(new PlanItemQty(iid, c));
        foreach (var (mid, a) in mats ?? Array.Empty<(string, double)>()) r.MaterialInputs.Add(new PlanMaterialInput(mid, a));
        return r;
    }

    /// <summary>
    /// Target needs 40 P. RP crafts one P per minute from 0.25 CanTi, so 40 crafts take 40 minutes and 10 canisters
    /// as one job, or 4 × 10 minutes and 4 × 3 = 12 canisters as four jobs.
    /// </summary>
    private static CraftPlanInput Input(int freeSlots = 4, double minJobSeconds = 600, int canisters = 100, int qty = 1, double targetSeconds = 60)
    {
        var input = new CraftPlanInput
        {
            TargetRecipeId = "Target",
            Quantity = qty,
            ForgeSiteId = Forge,
            Quote = (a, b, m3) => new PlanTransportQuote { Ok = true, Jumps = 1, Fee = 1000, Seconds = 120 },
            Limits = new PlanLimits { Credits = 10_000_000, CreditReserve = 0, SplitMinJobSeconds = minJobSeconds }
        };
        input.Sites.Add(new PlanSite { Id = Forge, Name = "Forge One", Kind = PlanSiteKind.SelectedForge, CraftSpeed = 1.0, FeeShare = 1.0, FreeJobSlots = freeSlots });
        foreach (var id in new[] { "P", "Q", "CanTi" }) input.Items[id] = new PlanItem { Id = id, Name = id, M3 = 1, IsCanister = id.StartsWith("Can", StringComparison.Ordinal) };
        input.Recipes.Add(Recipe("Target", seconds: targetSeconds, cost: 1000, items: new[] { ("P", 40) }));
        input.Recipes.Add(Recipe("RP", "P", mats: new[] { ("CanTi", 0.25) }));
        input.Stock.Add(new PlanStockLot { SiteId = Forge, ItemId = "CanTi", Count = canisters, Kind = PlanStockKind.AtForge, Location = "Station storage" });
        return input;
    }

    private static PlanStep Step(CraftPlan plan, string producer) => plan.Steps.Single(s => s.ProducerId == producer);

    // ------------------------------------------------------------------ helpers

    [Fact]
    public void SplitUnits_IsEvenWithLargerJobsFirst()
    {
        Assert.Equal(new[] { 4, 3, 3 }, CraftJobSplitter.SplitUnits(10, 3));
        Assert.Equal(new[] { 1, 1 }, CraftJobSplitter.SplitUnits(2, 5));
        Assert.Empty(CraftJobSplitter.SplitUnits(0, 3));
        Assert.Equal(4, CraftJobSplitter.LargestJob(10, 3));
    }

    [Fact]
    public void Canisters_AreRoundedUpPerJob()
    {
        Assert.Equal(10, CraftJobSplitter.Canisters(0.25, 40, 1));
        Assert.Equal(12, CraftJobSplitter.Canisters(0.25, 40, 4)); // 4 × ceil(2.5)
        Assert.Equal(12, CraftJobSplitter.Canisters(0.3, 40, 4));  // 4 × 3.0: no extra when each job is whole
    }

    // ------------------------------------------------------------------ planning

    [Fact]
    public void LongStep_IsSplitAcrossFreeSlots_WithPerJobCanisters()
    {
        var plan = CraftPlanCalculator.Plan(Input());

        Assert.True(plan.Feasible, plan.Message);
        var rp = Step(plan, "RP");
        Assert.Equal(40, rp.Cycles);
        Assert.Equal(4, rp.Jobs);
        Assert.All(rp.Parts, p => Assert.Equal(10, p.Cycles));
        Assert.Equal(600, rp.DurationSeconds, 3);
        Assert.Equal(2400, rp.UnsplitSeconds, 3);
        Assert.Equal(12, rp.Inputs.Single(i => i.ItemId == "CanTi").Count);
        Assert.All(rp.Parts, p => Assert.Equal(3, p.Inputs.Single(i => i.ItemId == "CanTi").Count));
        Assert.Equal(rp.Fee, rp.Parts.Sum(p => p.Fee));
        Assert.Equal(12, plan.Lines.Single(l => l.ItemId == "CanTi").Required);
        Assert.Equal(1, plan.Totals.SplitSteps);
        Assert.True(plan.Totals.UnsplitFinishSeconds - plan.Totals.FinishSeconds >= 1800 - 1);
        Assert.Contains("parallel jobs", CraftPlanText.StepLine(rp));
        Assert.Equal(1, plan.Steps.Single(s => s.Kind == PlanStepKind.Final).Jobs); // one craft can't be split
        Assert.NotEmpty(CraftPlanText.SplitLine(plan));
    }

    [Fact]
    public void Split_IsSkipped_WhenTheExtraCanistersAreMissing()
    {
        var plan = CraftPlanCalculator.Plan(Input(canisters: 10));

        Assert.True(plan.Feasible, plan.Message);
        var rp = Step(plan, "RP");
        Assert.Equal(1, rp.Jobs);
        Assert.Empty(rp.Parts);
        Assert.Equal(10, rp.Inputs.Single(i => i.ItemId == "CanTi").Count);
        Assert.Contains(plan.Warnings, w => w.Contains("not split", StringComparison.Ordinal));
        Assert.Equal(0, plan.Totals.UnsplitFinishSeconds);
    }

    [Fact]
    public void Split_IsSkipped_WhenTheExtraCanistersWouldCostFees()
    {
        // Ten canisters are in stock; the two extra ones for four jobs could only be crafted, for a fee.
        var input = Input(canisters: 10);
        input.Recipes.Add(Recipe("RCan", "CanTi", cost: 100));

        var plan = CraftPlanCalculator.Plan(input);

        Assert.True(plan.Feasible, plan.Message);
        Assert.Equal(1, Step(plan, "RP").Jobs);
        Assert.DoesNotContain(plan.Steps, s => s.ProducerId == "RCan");
        Assert.Contains(plan.Warnings, w => w.Contains("cr more in fees", StringComparison.Ordinal));
    }

    [Fact]
    public void MinimumJobLength_LimitsTheJobCount()
    {
        var rp = Step(CraftPlanCalculator.Plan(Input(minJobSeconds: 1000)), "RP");
        Assert.Equal(2, rp.Jobs); // 2400 s / 1000 s
    }

    [Fact]
    public void NoSplit_WhenTurnedOffOrNoSpareSlot()
    {
        Assert.Equal(1, Step(CraftPlanCalculator.Plan(Input(minJobSeconds: 0)), "RP").Jobs);
        Assert.Equal(1, Step(CraftPlanCalculator.Plan(Input(freeSlots: 1)), "RP").Jobs);
    }

    [Fact]
    public void StepsThatCanRunTogether_ShareTheFreeSlots()
    {
        var input = Input();
        input.Recipes[0] = Recipe("Target", cost: 1000, items: new[] { ("P", 40), ("Q", 40) });
        input.Recipes.Add(Recipe("RQ", "Q", mats: new[] { ("CanTi", 0.25) }));

        var plan = CraftPlanCalculator.Plan(input);

        Assert.True(plan.Feasible, plan.Message);
        Assert.Equal(2, Step(plan, "RP").Jobs);
        Assert.Equal(2, Step(plan, "RQ").Jobs);
    }

    [Fact]
    public void FinalCraft_CanBeSplitToo()
    {
        var plan = CraftPlanCalculator.Plan(Input(qty: 4, targetSeconds: 600, minJobSeconds: 600, canisters: 1000));

        Assert.True(plan.Feasible, plan.Message);
        var final = plan.Steps.Single(s => s.Kind == PlanStepKind.Final);
        Assert.Equal(4, final.Jobs);
        Assert.All(final.Parts, p => Assert.Equal(1, p.Outputs.Single(o => o.ItemId == "Target").Count));
        Assert.All(final.Parts, p => Assert.Equal(40, p.Inputs.Single(i => i.ItemId == "P").Count));
    }

    // ------------------------------------------------------------------ order building

    private static CraftOrder BuildOrder(CraftPlan plan)
    {
        Assert.True(CraftOrderBuilder.TryBuild(plan, "order-split-1", new DateTime(2026, 1, 1), out var order, out var error), error);
        return order;
    }

    [Fact]
    public void Order_HasOneTaskPerJob_AndTheNextStepWaitsForAll()
    {
        var order = BuildOrder(CraftPlanCalculator.Plan(Input()));

        var parts = order.Tasks.Where(t => t.ProducerId == "RP").ToList();
        Assert.Equal(4, parts.Count);
        Assert.Equal(new[] { 1, 2, 3, 4 }, parts.Select(p => p.Part));
        Assert.All(parts, p => Assert.Equal(4, p.Parts));
        Assert.All(parts, p => Assert.Equal(10, p.Amount));
        Assert.All(parts, p => Assert.Equal(3, p.Inputs.Single(i => i.ItemId == "CanTi").Count));
        Assert.All(parts, p => Assert.Empty(p.DependsOn));
        Assert.Equal("RP (Standard) (job 2/4)", parts[1].Label);

        var final = order.Tasks.Single(t => t.Kind == CraftOrderTaskKind.Final);
        Assert.Equal(parts.Select(p => p.Id).OrderBy(x => x), final.DependsOn.OrderBy(x => x));
        Assert.Equal(order.QuotedTotalFees, order.Tasks.Sum(t => t.QuotedFee));
    }

    // ------------------------------------------------------------------ scheduling

    /// <summary>One Forge with a fixed number of slots; a started job holds a slot until the test finishes it.</summary>
    private sealed class SlotWorld : ICraftOrderWorld
    {
        public int Slots { get; set; } = 4;
        public double Now { get; set; }
        public DateTime UtcNow => new DateTime(2026, 1, 1).AddSeconds(Now);
        public long Credits { get; set; } = 1_000_000;
        public HashSet<string> NotReady { get; } = new();
        public Dictionary<string, CraftOrderJobStatus> Jobs { get; } = new();
        public List<string> Started { get; } = new();

        private int Running => Jobs.Values.Count(s => s == CraftOrderJobStatus.Running);

        public CraftOrderJobStatus Status(CraftOrder order, CraftOrderTask task)
            => Jobs.TryGetValue(task.JobKey, out var s) ? s : CraftOrderJobStatus.Finished;

        public CraftOrderProbe Probe(CraftOrder order, CraftOrderTask task) => new()
        {
            Ready = !NotReady.Contains(task.Id),
            Waiting = NotReady.Contains(task.Id) ? "inputs missing" : string.Empty,
            FreeSlots = task.Kind == CraftOrderTaskKind.Ship ? -1 : Math.Max(0, Slots - Running),
            SlotFree = task.Kind == CraftOrderTaskKind.Ship || Slots - Running > 0,
            Fee = task.QuotedFee,
            Level = task.QuotedLevel
        };

        public CraftOrderStartResult Start(CraftOrder order, CraftOrderTask task)
        {
            string key = "job-" + task.Id;
            Started.Add(task.Id);
            Jobs[key] = CraftOrderJobStatus.Running;
            return new CraftOrderStartResult { Ok = true, Key = key, FeeCharged = task.QuotedFee };
        }

        public void Finish(CraftOrderTask task) => Jobs[task.JobKey] = CraftOrderJobStatus.Finished;
    }

    private static CraftOrderTask Job(string id, string producer, CraftOrderTaskKind kind = CraftOrderTaskKind.Craft, int part = 0, int parts = 0, params string[] deps)
        => new CraftOrderTask { Id = id, Kind = kind, Name = producer, ProducerId = producer, Amount = 1, SiteId = Forge, SiteName = "Forge One", Part = part, Parts = parts, DependsOn = deps.ToList() };

    private static CraftOrder ManualOrder(params CraftOrderTask[] tasks)
    {
        var o = new CraftOrder { Id = "order-manual", ForgeSiteId = Forge, ForgeName = "Forge One", Quantity = 1, TargetLabel = "Target" };
        o.Tasks.AddRange(tasks);
        return o;
    }

    [Fact]
    public void AllJobsOfASplitStep_StartTogether_AndTheNextStepNamesThemOnce()
    {
        var order = BuildOrder(CraftPlanCalculator.Plan(Input()));
        var world = new SlotWorld { Slots = 4 };

        CraftOrderScheduler.Tick(order, world, new CraftOrderSettings());

        Assert.Equal(4, world.Started.Count);
        var final = order.Tasks.Single(t => t.Kind == CraftOrderTaskKind.Final);
        Assert.Equal(CraftOrderTaskState.Pending, final.State);
        Assert.Equal("after RP (Standard) (4 jobs)", final.Waiting);
    }

    [Fact]
    public void Order_FinishesOnlyWhenEveryFinalJobIsDone()
    {
        var order = ManualOrder(
            Job("f1", "Target", CraftOrderTaskKind.Final, 1, 2),
            Job("f2", "Target", CraftOrderTaskKind.Final, 2, 2));
        var world = new SlotWorld();

        CraftOrderScheduler.Tick(order, world, new CraftOrderSettings());
        Assert.Equal(2, world.Started.Count);

        world.Finish(order.Task("f1"));
        CraftOrderScheduler.Tick(order, world, new CraftOrderSettings());
        Assert.Equal(CraftOrderState.Running, order.State);

        world.Finish(order.Task("f2"));
        CraftOrderScheduler.Tick(order, world, new CraftOrderSettings());
        Assert.Equal(CraftOrderState.Completed, order.State);
    }

    [Fact]
    public void ExtraJobs_LeaveASlotForAnotherStepThatCanRunNow()
    {
        // A is split in three; B could run alongside it but its inputs are not here yet. Three slots.
        var order = ManualOrder(
            Job("a1", "A", part: 1, parts: 3), Job("a2", "A", part: 2, parts: 3), Job("a3", "A", part: 3, parts: 3),
            Job("b", "B"),
            Job("fin", "Target", CraftOrderTaskKind.Final, 0, 0, "a1", "a2", "a3", "b"));
        var world = new SlotWorld { Slots = 3 };
        world.NotReady.Add("b");

        CraftOrderScheduler.Tick(order, world, new CraftOrderSettings());

        Assert.Equal(new[] { "a1", "a2" }, world.Started);
        Assert.StartsWith("leaving a slot at Forge One free for B", order.Task("a3").Waiting, StringComparison.Ordinal);

        world.NotReady.Remove("b");
        CraftOrderScheduler.Tick(order, world, new CraftOrderSettings());
        Assert.Equal(new[] { "a1", "a2", "b" }, world.Started);

        world.Finish(order.Task("a1"));
        CraftOrderScheduler.Tick(order, world, new CraftOrderSettings());
        Assert.Equal(new[] { "a1", "a2", "b", "a3" }, world.Started);
    }

    [Fact]
    public void OtherSteps_GetASlotBeforeExtraJobs()
    {
        // B comes after A in plan order, but A's second job must not take the only spare slot from it.
        var order = ManualOrder(
            Job("a1", "A", part: 1, parts: 2), Job("a2", "A", part: 2, parts: 2),
            Job("b", "B"),
            Job("fin", "Target", CraftOrderTaskKind.Final, 0, 0, "a1", "a2", "b"));
        var world = new SlotWorld { Slots = 2 };

        CraftOrderScheduler.Tick(order, world, new CraftOrderSettings());

        Assert.Equal(new[] { "a1", "b" }, world.Started);
        Assert.Equal("all job slots at Forge One are busy", order.Task("a2").Waiting);
    }

    [Fact]
    public void Resume_AcceptsTheNewFeeForEveryJobOfTheStep()
    {
        var order = ManualOrder(Job("a1", "A", part: 1, parts: 3), Job("a2", "A", part: 2, parts: 3), Job("a3", "A", part: 3, parts: 3));
        foreach (var t in order.Tasks) t.QuotedFee = 100;
        var world = new PricedWorld { Slots = 3, Fee = 150 };

        CraftOrderScheduler.Tick(order, world, new CraftOrderSettings());
        Assert.Equal(CraftOrderState.Paused, order.State);
        Assert.Contains("A (job 1/3)", order.Message, StringComparison.Ordinal);

        Assert.True(CraftOrderScheduler.Resume(order, world.UtcNow, out string error), error);
        CraftOrderScheduler.Tick(order, world, new CraftOrderSettings());

        Assert.Equal(CraftOrderState.Running, order.State);
        Assert.Equal(new[] { "a1", "a2", "a3" }, world.Started);
    }

    /// <summary>Like <see cref="SlotWorld"/>, but every job now costs <see cref="Fee"/>.</summary>
    private sealed class PricedWorld : ICraftOrderWorld
    {
        private readonly SlotWorld _inner = new();
        public int Slots { get => _inner.Slots; set => _inner.Slots = value; }
        public long Fee { get; set; }
        public List<string> Started => _inner.Started;
        public double Now => _inner.Now;
        public DateTime UtcNow => _inner.UtcNow;
        public long Credits => _inner.Credits;
        public CraftOrderJobStatus Status(CraftOrder order, CraftOrderTask task) => _inner.Status(order, task);
        public CraftOrderStartResult Start(CraftOrder order, CraftOrderTask task) => _inner.Start(order, task);

        public CraftOrderProbe Probe(CraftOrder order, CraftOrderTask task)
        {
            var p = _inner.Probe(order, task);
            p.Fee = Fee;
            return p;
        }
    }

    [Fact]
    public void StepsThatWaitForTheSplitStep_DoNotHoldASlot()
    {
        // B needs A's output, so A's jobs may use every slot.
        var order = ManualOrder(
            Job("a1", "A", part: 1, parts: 2), Job("a2", "A", part: 2, parts: 2),
            Job("b", "B", CraftOrderTaskKind.Craft, 0, 0, "a1", "a2"));
        var world = new SlotWorld { Slots = 2 };

        CraftOrderScheduler.Tick(order, world, new CraftOrderSettings());

        Assert.Equal(new[] { "a1", "a2" }, world.Started);
    }
}

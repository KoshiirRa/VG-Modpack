using System;
using System.Collections.Generic;
using System.Linq;

namespace EchoEnhanced.CraftPlanner
{
    public enum CraftOrderState
    {
        /// <summary>Starting tasks as their inputs become ready.</summary>
        Running,
        /// <summary>Started jobs and shipments keep going; nothing new starts until the player resumes.</summary>
        Paused,
        /// <summary>The player stopped the order. Paid work finishes; unstarted tasks are dropped.</summary>
        Stopped,
        /// <summary>The final craft finished.</summary>
        Completed
    }

    public enum CraftOrderTaskKind
    {
        Craft,
        Refine,
        Final,
        /// <summary>A one-off Global Depots shipment (a stock pull, or a remote step's output going to its consumer).</summary>
        Ship
    }

    public enum CraftOrderTaskState
    {
        Pending,
        /// <summary>The vanilla job or route exists and has been paid for. Never started twice.</summary>
        Started,
        Done,
        /// <summary>The player cancelled the job or route. Never recreated automatically.</summary>
        Cancelled,
        /// <summary>Dropped by Stop before it started.</summary>
        Skipped
    }

    /// <summary>One unit of work: a craft or refine job at one site, or one shipment.</summary>
    public sealed class CraftOrderTask
    {
        public string Id { get; set; } = string.Empty;
        public CraftOrderTaskKind Kind { get; set; }
        public string Name { get; set; } = string.Empty;
        /// <summary>Recipe id for Craft/Final, ore item id for Refine; empty for Ship.</summary>
        public string ProducerId { get; set; } = string.Empty;
        /// <summary>Crafts for Craft/Final, ore units for Refine; 0 for Ship (see <see cref="Items"/>).</summary>
        public int Amount { get; set; }
        /// <summary>Where the job runs (Craft/Refine/Final) or where the shipment loads (Ship).</summary>
        public string SiteId { get; set; } = string.Empty;
        public string SiteName { get; set; } = string.Empty;
        /// <summary>Ship only: where the shipment unloads.</summary>
        public string DestinationId { get; set; } = string.Empty;
        public string DestinationName { get; set; } = string.Empty;
        public List<PlanItemQty> Inputs { get; set; } = new List<PlanItemQty>();
        public List<PlanItemQty> Outputs { get; set; } = new List<PlanItemQty>();
        /// <summary>Ship only: what the route carries.</summary>
        public List<PlanItemQty> Items { get; set; } = new List<PlanItemQty>();
        public List<string> DependsOn { get; set; } = new List<string>();
        /// <summary>Fee quoted when the order was confirmed (job fee or freight). Starting above it pauses the order.</summary>
        public long QuotedFee { get; set; }
        /// <summary>Output level pinned at confirmation (Final only; 0 = not checked).</summary>
        public int QuotedLevel { get; set; }

        public CraftOrderTaskState State { get; set; } = CraftOrderTaskState.Pending;
        /// <summary>The vanilla job's supplyKey, or the shipment's route name. Persisted with the save.</summary>
        public string JobKey { get; set; } = string.Empty;
        public long FeePaid { get; set; }
        public DateTime StartedUtc { get; set; }
        public DateTime DoneUtc { get; set; }
        /// <summary>Why a pending task has not started yet (not persisted).</summary>
        public string Waiting { get; set; } = string.Empty;
        /// <summary>Game time when every dependency was first seen done (not persisted; used for stall detection).</summary>
        public double DepsDoneAt { get; set; } = -1;
        /// <summary>Set by Resume: this task's next start accepts the live fee and level instead of pausing again.</summary>
        public bool AcceptLive { get; set; }
        /// <summary>Forge jobs: a delivery from this job was seen (the positive sign that it finished). Persisted.</summary>
        public bool Delivered { get; set; }
        /// <summary>Set by Resume after a Missing pause: the player checked the forge and counts the job as done.</summary>
        public bool AcceptMissing { get; set; }

        /// <summary>When a plan step was split into several Forge jobs: this task's job number (1-based) and the job count.</summary>
        public int Part { get; set; }
        public int Parts { get; set; }

        public bool IsOpen => State == CraftOrderTaskState.Pending || State == CraftOrderTaskState.Started;

        /// <summary>Tasks of one split step share this key; empty when the step runs as one job.</summary>
        public string GroupKey => Parts > 1 ? Kind + ":" + ProducerId : string.Empty;

        /// <summary>The name to show: "Tungsten Carbide (job 2/4)" for a split step.</summary>
        public string Label => Parts > 1 ? $"{Name} (job {Part}/{Parts})" : Name;
    }

    public sealed class CraftOrderLogEntry
    {
        public DateTime Utc { get; set; }
        public string Text { get; set; } = string.Empty;
    }

    /// <summary>A confirmed craft plan being carried out. Stored inside the game save together with the jobs it started.</summary>
    public sealed class CraftOrder
    {
        public const int MaxLog = 60;

        public string Id { get; set; } = string.Empty;
        public DateTime CreatedUtc { get; set; }
        public DateTime FinishedUtc { get; set; }
        public string ForgeSiteId { get; set; } = string.Empty;
        public string ForgeName { get; set; } = string.Empty;
        public string RecipeId { get; set; } = string.Empty;
        public string TargetLabel { get; set; } = string.Empty;
        public int Quantity { get; set; }
        public long QuotedTotalFees { get; set; }
        public CraftOrderState State { get; set; } = CraftOrderState.Running;
        /// <summary>Why the order is paused, or how it ended.</summary>
        public string Message { get; set; } = string.Empty;
        /// <summary>The task that caused the current pause, if any. Resume lets only that task accept the live fee and level.</summary>
        public string PausedTaskId { get; set; } = string.Empty;
        /// <summary>Where the finished item landed (ship cargo, Armory or station storage), when known.</summary>
        public string DeliveredTo { get; set; } = string.Empty;
        public List<CraftOrderTask> Tasks { get; set; } = new List<CraftOrderTask>();
        public List<CraftOrderLogEntry> Log { get; set; } = new List<CraftOrderLogEntry>();

        public bool IsActive => State == CraftOrderState.Running || State == CraftOrderState.Paused;
        public bool HasOpenJobs => Tasks.Any(t => t.State == CraftOrderTaskState.Started);
        /// <summary>The final craft, or every job of it when it was split.</summary>
        public IEnumerable<CraftOrderTask> FinalTasks => Tasks.Where(t => t.Kind == CraftOrderTaskKind.Final);
        public long FeesPaid => Tasks.Sum(t => t.FeePaid);
        public CraftOrderTask Task(string id) => Tasks.FirstOrDefault(t => t.Id == id);

        public void AddLog(string text, DateTime utc)
        {
            Log.Add(new CraftOrderLogEntry { Utc = utc, Text = text ?? string.Empty });
            if (Log.Count > MaxLog) Log.RemoveRange(0, Log.Count - MaxLog);
        }

        /// <summary>Route names are capped at 32 characters by the game and must be unique per order task.</summary>
        public string RouteNameFor(CraftOrderTask task)
        {
            string shortId = Id.Length > 8 ? Id.Substring(0, 8) : Id;
            string name = "ECHO Craft " + shortId + "." + task.Id;
            return name.Length > 32 ? name.Substring(0, 32) : name;
        }
    }

    /// <summary>Turns a feasible <see cref="CraftPlan"/> into tasks with dependencies. Pure: no game types.</summary>
    public static class CraftOrderBuilder
    {
        public static bool TryBuild(CraftPlan plan, string orderId, DateTime nowUtc, out CraftOrder order, out string error)
        {
            order = null;
            error = string.Empty;
            if (plan == null || !plan.Ok)
            {
                error = plan?.Message ?? "There is no plan to start.";
                return false;
            }
            if (!plan.Feasible || plan.Shortages.Count > 0)
            {
                var first = plan.Shortages.FirstOrDefault();
                error = "This plan has shortages, so it can't be started" + (first != null ? $" (first: {first.Name}, missing {first.Missing:N0})." : ".");
                return false;
            }
            var final = plan.Steps.FirstOrDefault(s => s.Kind == PlanStepKind.Final);
            if (final == null)
            {
                error = "The plan has no final craft step.";
                return false;
            }

            string forge = plan.Target.ForgeSiteId;
            order = new CraftOrder
            {
                Id = orderId,
                CreatedUtc = nowUtc,
                ForgeSiteId = forge,
                ForgeName = plan.Target.ForgeName,
                RecipeId = plan.Target.RecipeId,
                TargetLabel = CraftPlanText.TargetLabel(plan.Target),
                Quantity = plan.Target.Quantity,
                QuotedTotalFees = plan.Totals.TotalFees
            };
            var names = CraftPlanText.NameLookup(plan);

            int next = 1;
            string NewId() => "t" + next++;

            // 1. Stock pulls: independent, can start right away.
            foreach (var leg in plan.Pulls)
            {
                if (leg.Items.All(i => i.Count <= 0)) continue;
                order.Tasks.Add(new CraftOrderTask
                {
                    Id = NewId(),
                    Kind = CraftOrderTaskKind.Ship,
                    Name = $"Ship {ItemsText(leg.Items.Select(i => new PlanItemQty(i.ItemId, i.Count)), names)} to {leg.DestinationName}",
                    SiteId = leg.SourceSiteId,
                    SiteName = leg.SourceName,
                    DestinationId = leg.DestinationSiteId,
                    DestinationName = leg.DestinationName,
                    Items = leg.Items.Where(i => i.Count > 0).Select(i => new PlanItemQty(i.ItemId, i.Count)).ToList(),
                    QuotedFee = leg.Fee
                });
            }

            // Items consumed by jobs at the Forge: remote outputs of these are shipped back.
            var forgeInputs = new HashSet<string>(plan.Steps.Where(s => s.SiteId == forge && s.Kind != PlanStepKind.Refine)
                .SelectMany(s => s.Inputs).Where(i => i.Count > 0).Select(i => i.ItemId));

            // 2. Steps in plan order (deepest first, final last), each remote step followed by its output shipment.
            //    A split step becomes one task per Forge job; the jobs don't wait for each other.
            foreach (var step in plan.Steps)
            {
                if (step.Cycles <= 0) continue;
                var kind = step.Kind == PlanStepKind.Refine ? CraftOrderTaskKind.Refine : step.Kind == PlanStepKind.Final ? CraftOrderTaskKind.Final : CraftOrderTaskKind.Craft;
                bool split = step.Jobs > 1 && kind != CraftOrderTaskKind.Refine;
                var parts = split
                    ? step.Parts.Select(p => (p.Cycles, p.Inputs, p.Outputs, p.Fee)).ToList()
                    : new List<(int Cycles, List<PlanItemQty> Inputs, List<PlanItemQty> Outputs, long Fee)> { (step.Cycles, step.Inputs, step.Outputs, step.Fee) };
                var stepTasks = new List<CraftOrderTask>();
                for (int n = 0; n < parts.Count; n++)
                {
                    var part = parts[n];
                    if (part.Cycles <= 0) continue;
                    var task = new CraftOrderTask
                    {
                        Id = NewId(),
                        Kind = kind,
                        Name = step.Name,
                        ProducerId = step.ProducerId,
                        Amount = part.Cycles,
                        SiteId = step.SiteId,
                        SiteName = step.SiteName,
                        Inputs = part.Inputs.Where(i => i.Count > 0).Select(i => new PlanItemQty(i.ItemId, i.Count)).ToList(),
                        Outputs = part.Outputs.Where(o => o.Count > 0).Select(o => new PlanItemQty(o.ItemId, o.Count)).ToList(),
                        QuotedFee = part.Fee,
                        QuotedLevel = step.Kind == PlanStepKind.Final ? plan.Target.Level : 0,
                        Part = split ? n + 1 : 0,
                        Parts = split ? parts.Count : 0
                    };
                    order.Tasks.Add(task);
                    stepTasks.Add(task);
                }

                if (step.SiteId != forge && stepTasks.Count > 0)
                {
                    var carry = step.Outputs.Where(o => o.Count > 0 && forgeInputs.Contains(o.ItemId)).Select(o => new PlanItemQty(o.ItemId, o.Count)).ToList();
                    if (carry.Count > 0)
                    {
                        order.Tasks.Add(new CraftOrderTask
                        {
                            Id = NewId(),
                            Kind = CraftOrderTaskKind.Ship,
                            Name = $"Ship {ItemsText(carry, names)} to {plan.Target.ForgeName}",
                            SiteId = step.SiteId,
                            SiteName = step.SiteName,
                            DestinationId = forge,
                            DestinationName = plan.Target.ForgeName,
                            Items = carry,
                            QuotedFee = step.TransportFee,
                            DependsOn = stepTasks.Select(x => x.Id).ToList()
                        });
                    }
                }
            }

            // 3. Dependencies: a job waits for every task that brings one of its inputs to its site.
            foreach (var t in order.Tasks.Where(t => t.Kind != CraftOrderTaskKind.Ship))
            {
                var needs = new HashSet<string>(t.Inputs.Select(i => i.ItemId));
                foreach (var other in order.Tasks)
                {
                    if (ReferenceEquals(other, t) || (t.GroupKey.Length > 0 && other.GroupKey == t.GroupKey)) continue;
                    bool feeds = other.Kind == CraftOrderTaskKind.Ship
                        ? other.DestinationId == t.SiteId && other.Items.Any(i => needs.Contains(i.ItemId))
                        : other.SiteId == t.SiteId && other.Kind != CraftOrderTaskKind.Final && other.Outputs.Any(o => needs.Contains(o.ItemId));
                    if (feeds && !t.DependsOn.Contains(other.Id)) t.DependsOn.Add(other.Id);
                }
            }

            if (HasCycle(order))
            {
                error = "The plan's steps depend on each other in a loop, so they can't be ordered.";
                order = null;
                return false;
            }
            int splitSteps = plan.Steps.Count(s => s.Jobs > 1 && s.Kind != PlanStepKind.Refine);
            order.AddLog($"Order confirmed: {order.Quantity}× {order.TargetLabel} at {order.ForgeName}, {order.Tasks.Count} task(s), quoted fees {order.QuotedTotalFees:N0} cr."
                + (splitSteps > 0 ? $" {splitSteps} long step(s) run as parallel Forge jobs." : string.Empty), nowUtc);
            return true;
        }

        public static string ItemsText(IEnumerable<PlanItemQty> items, Func<string, string> names)
        {
            var list = items.Where(i => i.Count > 0).ToList();
            string text = string.Join(", ", list.Take(3).Select(i => $"{i.Count:N0}× {names(i.ItemId)}"));
            return list.Count > 3 ? text + $" +{list.Count - 3} more" : text;
        }

        private static bool HasCycle(CraftOrder order)
        {
            var state = new Dictionary<string, int>();
            bool Visit(CraftOrderTask t)
            {
                state.TryGetValue(t.Id, out int s);
                if (s == 1) return true;
                if (s == 2) return false;
                state[t.Id] = 1;
                foreach (var d in t.DependsOn)
                {
                    var dep = order.Task(d);
                    if (dep != null && Visit(dep)) return true;
                }
                state[t.Id] = 2;
                return false;
            }
            return order.Tasks.Any(Visit);
        }
    }
}

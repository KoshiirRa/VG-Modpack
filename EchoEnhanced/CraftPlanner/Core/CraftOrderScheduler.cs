using System;
using System.Collections.Generic;
using System.Linq;

namespace EchoEnhanced.CraftPlanner
{
    public enum CraftOrderJobStatus
    {
        /// <summary>The job or route still exists.</summary>
        Running,
        /// <summary>The job or route is gone, was not cancelled, and (for Forge jobs) was seen delivering its output.</summary>
        Finished,
        /// <summary>The player cancelled it (seen through the game's own cancel path).</summary>
        Cancelled,
        /// <summary>The job cannot be checked: no job key was recorded, or its station is not in the loaded game.</summary>
        Unavailable,
        /// <summary>A Forge job is gone, but no delivery from it was seen. It may have been lost or cancelled unseen.</summary>
        Missing
    }

    /// <summary>
    /// Turns what the game shows about a started task into a status (issue #44, M2). A Forge job that disappeared only
    /// counts as finished once its delivery was seen, and a job that cannot be checked is never assumed finished.
    /// </summary>
    public static class CraftOrderJobCheck
    {
        /// <param name="cancelled">The game's cancel path reported this job key.</param>
        /// <param name="siteFound">The station the job runs at is in the loaded game (always true for shipments).</param>
        /// <param name="jobPresent">The job or route still exists.</param>
        public static CraftOrderJobStatus Classify(CraftOrderTask task, bool cancelled, bool siteFound, bool jobPresent)
        {
            if (task == null || string.IsNullOrEmpty(task.JobKey)) return CraftOrderJobStatus.Unavailable;
            if (cancelled) return CraftOrderJobStatus.Cancelled;
            if (jobPresent) return CraftOrderJobStatus.Running;
            if (!siteFound) return CraftOrderJobStatus.Unavailable;
            bool forgeJob = task.Kind == CraftOrderTaskKind.Craft || task.Kind == CraftOrderTaskKind.Final;
            if (forgeJob && !task.Delivered && !task.AcceptMissing) return CraftOrderJobStatus.Missing;
            return CraftOrderJobStatus.Finished;
        }
    }

    /// <summary>Live facts about one pending task, read on the game thread just before a possible start.</summary>
    public sealed class CraftOrderProbe
    {
        /// <summary>False when the site is gone, not owned, raided or otherwise unusable. Pauses the order.</summary>
        public bool SiteUsable { get; set; } = true;
        public string SiteProblem { get; set; } = string.Empty;
        /// <summary>Something only the player can fix (trade routes locked, items in a ship's hold). Pauses the order.</summary>
        public bool Blocked { get; set; }
        public string BlockedReason { get; set; } = string.Empty;
        /// <summary>All inputs are available where the job needs them (including the free supply-depot draw).</summary>
        public bool Ready { get; set; }
        /// <summary>What is missing when not ready, e.g. "Titanium Plate 3/5".</summary>
        public string Waiting { get; set; } = string.Empty;
        public bool SlotFree { get; set; } = true;
        /// <summary>Free job slots at the site right now; -1 when not known (then only <see cref="SlotFree"/> counts).</summary>
        public int FreeSlots { get; set; } = -1;
        /// <summary>A temporary hold that clears by itself (e.g. raid recovery). Waits without counting as a stall.</summary>
        public string Hold { get; set; } = string.Empty;
        /// <summary>The fee the game would charge now for this task.</summary>
        public long Fee { get; set; }
        /// <summary>Output level the job would craft at now (Final only; 0 = not checked).</summary>
        public int Level { get; set; }
    }

    public sealed class CraftOrderStartResult
    {
        public bool Ok { get; set; }
        /// <summary>The new job's supplyKey or the route name.</summary>
        public string Key { get; set; } = string.Empty;
        public long FeeCharged { get; set; }
        public string Error { get; set; } = string.Empty;

        public static CraftOrderStartResult Fail(string error) => new CraftOrderStartResult { Ok = false, Error = error ?? "The game refused to start it." };
    }

    /// <summary>The game, as the scheduler sees it. Implemented on the main thread by the adapter, and by fakes in tests.</summary>
    public interface ICraftOrderWorld
    {
        /// <summary>Game time in seconds; only differences are used.</summary>
        double Now { get; }
        DateTime UtcNow { get; }
        long Credits { get; }
        CraftOrderJobStatus Status(CraftOrder order, CraftOrderTask task);
        CraftOrderProbe Probe(CraftOrder order, CraftOrderTask task);
        CraftOrderStartResult Start(CraftOrder order, CraftOrderTask task);
    }

    public sealed class CraftOrderSettings
    {
        /// <summary>Starting a task must leave at least this many credits.</summary>
        public long CreditReserve { get; set; }
        /// <summary>A task whose dependencies are all done but whose inputs stay missing this long pauses the order.</summary>
        public double StallSeconds { get; set; } = 180;
        /// <summary>
        /// False when nothing new may start (e.g. [CraftPlanner] Orders = false). Started work is still tracked; a running
        /// order with unstarted tasks is paused with <see cref="StartsBlockedReason"/> and stays paused until resumed.
        /// </summary>
        public bool AllowStarts { get; set; } = true;
        public string StartsBlockedReason { get; set; } = "Craft orders are turned off. Paid jobs and shipments keep running; turn orders on and resume to start the rest.";
    }

    /// <summary>
    /// Advances one order: records finished and cancelled jobs, then starts pending tasks whose inputs are ready.
    /// Pure logic over <see cref="ICraftOrderWorld"/>. It never starts a task twice and never restarts a cancelled one.
    /// </summary>
    public static class CraftOrderScheduler
    {
        /// <summary>Returns true when anything about the order changed (for saving the UI state).</summary>
        public static bool Tick(CraftOrder order, ICraftOrderWorld world, CraftOrderSettings settings)
        {
            if (order == null || world == null) return false;
            settings ??= new CraftOrderSettings();
            bool changed = TrackStarted(order, world);

            var finals = order.FinalTasks.ToList();
            if (finals.Count > 0 && finals.All(t => t.State == CraftOrderTaskState.Done) && order.State != CraftOrderState.Completed)
            {
                order.State = CraftOrderState.Completed;
                order.FinishedUtc = world.UtcNow;
                order.Message = $"Finished: {order.Quantity}× {order.TargetLabel}" + (string.IsNullOrEmpty(order.DeliveredTo) ? "." : $", delivered to {order.DeliveredTo}.");
                order.AddLog(order.Message, world.UtcNow);
                return true;
            }
            if (order.State == CraftOrderState.Stopped && !order.HasOpenJobs && order.FinishedUtc == default)
            {
                order.FinishedUtc = world.UtcNow;
                changed = true;
            }
            if (order.State != CraftOrderState.Running) return changed;
            if (!settings.AllowStarts)
            {
                if (order.Tasks.Any(t => t.State == CraftOrderTaskState.Pending))
                    return Pause(order, world, settings.StartsBlockedReason) || changed;
                return changed;
            }

            long credits = world.Credits;
            foreach (var task in StartOrder(order))
            {
                if (task.State != CraftOrderTaskState.Pending) continue;

                var open = task.DependsOn.Select(order.Task).Where(d => d != null && d.State != CraftOrderTaskState.Done).ToList();
                if (open.Count > 0)
                {
                    var blocking = open.FirstOrDefault(d => d.State == CraftOrderTaskState.Cancelled || d.State == CraftOrderTaskState.Skipped);
                    task.Waiting = blocking != null ? $"needs '{blocking.Label}', which was {blocking.State.ToString().ToLowerInvariant()}" : "after " + WaitingFor(open);
                    task.DepsDoneAt = -1;
                    continue;
                }
                if (task.DepsDoneAt < 0) task.DepsDoneAt = world.Now;

                var probe = world.Probe(order, task) ?? new CraftOrderProbe { SiteUsable = false, SiteProblem = "could not read the game state" };
                if (!probe.SiteUsable)
                    return Pause(order, world, task, $"'{task.Label}' can't run at {task.SiteName}: {probe.SiteProblem}.");
                if (probe.Blocked)
                    return Pause(order, world, task, $"'{task.Label}': {probe.BlockedReason}");

                if (task.AcceptLive)
                {
                    if (task.QuotedLevel > 0 && probe.Level > 0) task.QuotedLevel = probe.Level;
                    task.QuotedFee = Math.Max(task.QuotedFee, probe.Fee);
                }
                if (task.QuotedLevel > 0 && probe.Level > 0 && probe.Level != task.QuotedLevel)
                    return Pause(order, world, task, $"'{task.Label}' would now craft at level {probe.Level}, not the confirmed {task.QuotedLevel}. Resume to accept.");
                if (probe.Fee > task.QuotedFee)
                    return Pause(order, world, task, $"'{task.Label}' now costs {probe.Fee:N0} cr, more than the confirmed {task.QuotedFee:N0} cr. Resume to accept.");

                if (!string.IsNullOrEmpty(probe.Hold))
                {
                    task.Waiting = probe.Hold;
                    task.DepsDoneAt = world.Now;
                    continue;
                }
                if (!probe.Ready)
                {
                    task.Waiting = string.IsNullOrEmpty(probe.Waiting) ? "waiting for inputs" : probe.Waiting;
                    if (world.Now - task.DepsDoneAt >= settings.StallSeconds)
                        return Pause(order, world, task, $"'{task.Label}' is stuck: {task.Waiting}. Its inputs should be here by now; were they moved or used by another job?");
                    continue;
                }
                if (!probe.SlotFree || probe.FreeSlots == 0)
                {
                    task.Waiting = "all job slots at " + task.SiteName + " are busy";
                    continue;
                }
                if (probe.FreeSlots > 0 && IsExtraJob(order, task))
                {
                    var others = WaitingForSlot(order, task);
                    if (probe.FreeSlots <= others.Count)
                    {
                        task.Waiting = $"leaving a slot at {task.SiteName} free for {others[0].Name}" + (others.Count > 1 ? $" and {others.Count - 1} other step(s)" : string.Empty);
                        continue;
                    }
                }
                if (probe.Fee > 0 && credits - probe.Fee < settings.CreditReserve)
                    return Pause(order, world, task, $"'{task.Label}' costs {probe.Fee:N0} cr, which would take credits below the reserve of {settings.CreditReserve:N0} cr.");

                var result = world.Start(order, task) ?? CraftOrderStartResult.Fail(null);
                if (!result.Ok)
                    return Pause(order, world, task, $"'{task.Label}' could not start: {result.Error}");

                task.State = CraftOrderTaskState.Started;
                task.JobKey = result.Key ?? string.Empty;
                task.FeePaid = result.FeeCharged;
                task.StartedUtc = world.UtcNow;
                task.Waiting = string.Empty;
                task.AcceptLive = false;
                credits -= result.FeeCharged;
                order.AddLog($"Started: {task.Label}" + (result.FeeCharged > 0 ? $" ({result.FeeCharged:N0} cr)." : "."), world.UtcNow);
                changed = true;
            }
            return changed;
        }

        /// <summary>Pause: nothing new starts; started jobs and shipments carry on.</summary>
        public static bool Pause(CraftOrder order, ICraftOrderWorld world, string reason) => Pause(order, world, null, reason);

        private static bool Pause(CraftOrder order, ICraftOrderWorld world, CraftOrderTask cause, string reason)
        {
            if (order.State != CraftOrderState.Running) return false;
            order.State = CraftOrderState.Paused;
            order.PausedTaskId = cause?.Id ?? string.Empty;
            order.Message = reason;
            order.AddLog("Paused: " + reason, world.UtcNow);
            return true;
        }

        /// <summary>Resume after a pause. Cancelled tasks become pending again because the player asked for it.</summary>
        public static bool Resume(CraftOrder order, DateTime utc, out string error)
        {
            error = string.Empty;
            if (order == null || order.State != CraftOrderState.Paused)
            {
                error = "Only a paused order can be resumed.";
                return false;
            }
            foreach (var t in order.Tasks)
            {
                if (t.State == CraftOrderTaskState.Cancelled)
                {
                    t.State = CraftOrderTaskState.Pending;
                    t.JobKey = string.Empty;
                }
                t.DepsDoneAt = -1;
            }
            var cause = order.Task(order.PausedTaskId);
            // The player checked a Forge job that vanished without a seen delivery and chose to count it as done.
            if (cause != null && cause.State == CraftOrderTaskState.Started) cause.AcceptMissing = true;
            if (cause != null && cause.State == CraftOrderTaskState.Pending)
            {
                // The other jobs of a split step would hit the same fee or level change, so they accept it too.
                foreach (var t in order.Tasks.Where(t => t.State == CraftOrderTaskState.Pending && (ReferenceEquals(t, cause) || (cause.GroupKey.Length > 0 && t.GroupKey == cause.GroupKey))))
                    t.AcceptLive = true;
            }
            order.PausedTaskId = string.Empty;
            order.State = CraftOrderState.Running;
            order.Message = string.Empty;
            string accepted = cause == null ? "." : cause.State == CraftOrderTaskState.Started
                ? $" (counting '{cause.Label}' as done)."
                : $" (accepting the current fee and level for '{cause.Label}').";
            order.AddLog("Resumed by the player" + accepted, utc);
            return true;
        }

        /// <summary>Stop: drop unstarted tasks. Jobs and shipments already paid for run to completion; nothing is cancelled.</summary>
        public static bool Stop(CraftOrder order, DateTime utc, out string error)
        {
            error = string.Empty;
            if (order == null || !order.IsActive)
            {
                error = "There is no running or paused order to stop.";
                return false;
            }
            int dropped = 0;
            foreach (var t in order.Tasks.Where(t => t.State == CraftOrderTaskState.Pending || t.State == CraftOrderTaskState.Cancelled))
            {
                t.State = CraftOrderTaskState.Skipped;
                t.Waiting = string.Empty;
                dropped++;
            }
            order.State = CraftOrderState.Stopped;
            int running = order.Tasks.Count(t => t.State == CraftOrderTaskState.Started);
            order.Message = $"Stopped by the player: {dropped} unstarted task(s) dropped" + (running > 0 ? $", {running} paid job(s) or shipment(s) still finishing." : ".");
            order.AddLog(order.Message, utc);
            if (running == 0) order.FinishedUtc = utc;
            return true;
        }

        // ------------------------------------------------------------------ split steps

        /// <summary>
        /// The order tasks are tried in: plan order, except that further jobs of a split step whose first job is
        /// already running (or is first in line) come last, so every other step gets a free slot before them.
        /// </summary>
        private static List<CraftOrderTask> StartOrder(CraftOrder order)
        {
            var first = new List<CraftOrderTask>();
            var extra = new List<CraftOrderTask>();
            var claimed = new HashSet<string>(order.Tasks.Where(t => t.State == CraftOrderTaskState.Started && t.GroupKey.Length > 0).Select(t => t.GroupKey));
            foreach (var t in order.Tasks)
            {
                if (t.GroupKey.Length == 0 || t.State != CraftOrderTaskState.Pending) first.Add(t);
                else if (claimed.Add(t.GroupKey)) first.Add(t);
                else extra.Add(t);
            }
            first.AddRange(extra);
            return first;
        }

        /// <summary>A job of a split step while another job of the same step is already running.</summary>
        private static bool IsExtraJob(CraftOrder order, CraftOrderTask task)
            => task.GroupKey.Length > 0 && order.Tasks.Any(t => !ReferenceEquals(t, task) && t.GroupKey == task.GroupKey && t.State == CraftOrderTaskState.Started);

        /// <summary>
        /// Other Forge steps of the order at the same site that still need a slot and could run while this job does:
        /// pending, nothing of theirs running yet, and not waiting for this step. One entry per step.
        /// </summary>
        private static List<CraftOrderTask> WaitingForSlot(CraftOrder order, CraftOrderTask task)
        {
            var after = Dependents(order, order.Tasks.Where(t => t.GroupKey == task.GroupKey));
            var running = new HashSet<string>(order.Tasks.Where(t => t.State == CraftOrderTaskState.Started && t.GroupKey.Length > 0).Select(t => t.GroupKey));
            var seen = new HashSet<string>();
            var result = new List<CraftOrderTask>();
            foreach (var t in order.Tasks)
            {
                if (t.State != CraftOrderTaskState.Pending || t.SiteId != task.SiteId || t.GroupKey == task.GroupKey) continue;
                if (t.Kind != CraftOrderTaskKind.Craft && t.Kind != CraftOrderTaskKind.Final) continue;
                if (after.Contains(t.Id)) continue;
                if (t.GroupKey.Length > 0 && (running.Contains(t.GroupKey) || !seen.Add(t.GroupKey))) continue;
                result.Add(t);
            }
            return result;
        }

        /// <summary>Ids of every task that waits, directly or not, for one of <paramref name="roots"/>.</summary>
        private static HashSet<string> Dependents(CraftOrder order, IEnumerable<CraftOrderTask> roots)
        {
            var result = new HashSet<string>();
            var frontier = new Queue<string>(roots.Select(r => r.Id));
            while (frontier.Count > 0)
            {
                string id = frontier.Dequeue();
                foreach (var t in order.Tasks)
                {
                    if (t.DependsOn.Contains(id) && result.Add(t.Id)) frontier.Enqueue(t.Id);
                }
            }
            return result;
        }

        /// <summary>"Plate, Tungsten Carbide (3 jobs)": split steps are named once.</summary>
        private static string WaitingFor(IEnumerable<CraftOrderTask> open)
        {
            var parts = new List<string>();
            foreach (var g in open.GroupBy(d => d.GroupKey.Length > 0 ? d.GroupKey : "\u0001" + d.Id))
            {
                var first = g.First();
                parts.Add(first.GroupKey.Length > 0 ? $"{first.Name} ({g.Count()} job{(g.Count() == 1 ? "" : "s")})" : first.Label);
            }
            return string.Join(", ", parts);
        }

        private static bool TrackStarted(CraftOrder order, ICraftOrderWorld world)
        {
            bool changed = false;
            foreach (var task in order.Tasks)
            {
                if (task.State != CraftOrderTaskState.Started) continue;
                var status = world.Status(order, task);
                if (status == CraftOrderJobStatus.Finished)
                {
                    task.State = CraftOrderTaskState.Done;
                    task.DoneUtc = world.UtcNow;
                    order.AddLog("Done: " + task.Label, world.UtcNow);
                    changed = true;
                }
                else if (status == CraftOrderJobStatus.Cancelled)
                {
                    task.State = CraftOrderTaskState.Cancelled;
                    order.AddLog("You cancelled: " + task.Label, world.UtcNow);
                    changed = true;
                    if (order.State == CraftOrderState.Running)
                    {
                        Pause(order, world, $"You cancelled '{task.Label}'. The game refunded what it does for a cancel; resume to start it again, or stop the order.");
                    }
                }
                else if (status == CraftOrderJobStatus.Unavailable)
                {
                    string why = string.IsNullOrEmpty(task.JobKey) ? "its job was never recorded" : $"{task.SiteName} is not in the loaded game";
                    changed |= Pause(order, world, task, $"Can't check '{task.Label}': {why}. Check it in game, then stop the order if the job is gone.");
                }
                else if (status == CraftOrderJobStatus.Missing)
                {
                    changed |= Pause(order, world, task, $"'{task.Label}' is no longer at {task.SiteName}, but no finished item from it was seen. Check the forge: resume to count it as done, or stop the order.");
                }
            }
            return changed;
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;

namespace EchoEnhanced.CraftPlanner
{
    public enum CraftOrderJobStatus
    {
        /// <summary>The job or route still exists.</summary>
        Running,
        /// <summary>The job or route is gone and was not cancelled by the player: its output has been delivered.</summary>
        Finished,
        /// <summary>The player cancelled it (seen through the game's own cancel path).</summary>
        Cancelled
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

            var final = order.Tasks.FirstOrDefault(t => t.Kind == CraftOrderTaskKind.Final);
            if (final != null && final.State == CraftOrderTaskState.Done && order.State != CraftOrderState.Completed)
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

            long credits = world.Credits;
            foreach (var task in order.Tasks)
            {
                if (task.State != CraftOrderTaskState.Pending) continue;

                var open = task.DependsOn.Select(order.Task).Where(d => d != null && d.State != CraftOrderTaskState.Done).ToList();
                if (open.Count > 0)
                {
                    var blocking = open.FirstOrDefault(d => d.State == CraftOrderTaskState.Cancelled || d.State == CraftOrderTaskState.Skipped);
                    task.Waiting = blocking != null ? $"needs '{blocking.Name}', which was {blocking.State.ToString().ToLowerInvariant()}" : "after " + string.Join(", ", open.Select(d => d.Name));
                    task.DepsDoneAt = -1;
                    continue;
                }
                if (task.DepsDoneAt < 0) task.DepsDoneAt = world.Now;

                var probe = world.Probe(order, task) ?? new CraftOrderProbe { SiteUsable = false, SiteProblem = "could not read the game state" };
                if (!probe.SiteUsable)
                    return Pause(order, world, task, $"'{task.Name}' can't run at {task.SiteName}: {probe.SiteProblem}.");
                if (probe.Blocked)
                    return Pause(order, world, task, $"'{task.Name}': {probe.BlockedReason}");

                if (task.AcceptLive)
                {
                    if (task.QuotedLevel > 0 && probe.Level > 0) task.QuotedLevel = probe.Level;
                    task.QuotedFee = Math.Max(task.QuotedFee, probe.Fee);
                }
                if (task.QuotedLevel > 0 && probe.Level > 0 && probe.Level != task.QuotedLevel)
                    return Pause(order, world, task, $"'{task.Name}' would now craft at level {probe.Level}, not the confirmed {task.QuotedLevel}. Resume to accept.");
                if (probe.Fee > task.QuotedFee)
                    return Pause(order, world, task, $"'{task.Name}' now costs {probe.Fee:N0} cr, more than the confirmed {task.QuotedFee:N0} cr. Resume to accept.");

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
                        return Pause(order, world, task, $"'{task.Name}' is stuck: {task.Waiting}. Its inputs should be here by now; were they moved or used by another job?");
                    continue;
                }
                if (!probe.SlotFree)
                {
                    task.Waiting = "all job slots at " + task.SiteName + " are busy";
                    continue;
                }
                if (probe.Fee > 0 && credits - probe.Fee < settings.CreditReserve)
                    return Pause(order, world, task, $"'{task.Name}' costs {probe.Fee:N0} cr, which would take credits below the reserve of {settings.CreditReserve:N0} cr.");

                var result = world.Start(order, task) ?? CraftOrderStartResult.Fail(null);
                if (!result.Ok)
                    return Pause(order, world, task, $"'{task.Name}' could not start: {result.Error}");

                task.State = CraftOrderTaskState.Started;
                task.JobKey = result.Key ?? string.Empty;
                task.FeePaid = result.FeeCharged;
                task.StartedUtc = world.UtcNow;
                task.Waiting = string.Empty;
                task.AcceptLive = false;
                credits -= result.FeeCharged;
                order.AddLog($"Started: {task.Name}" + (result.FeeCharged > 0 ? $" ({result.FeeCharged:N0} cr)." : "."), world.UtcNow);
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
            if (cause != null && cause.State == CraftOrderTaskState.Pending) cause.AcceptLive = true;
            order.PausedTaskId = string.Empty;
            order.State = CraftOrderState.Running;
            order.Message = string.Empty;
            order.AddLog("Resumed by the player" + (cause != null ? $" (accepting the current fee and level for '{cause.Name}')." : "."), utc);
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
                    order.AddLog("Done: " + task.Name, world.UtcNow);
                    changed = true;
                }
                else if (status == CraftOrderJobStatus.Cancelled)
                {
                    task.State = CraftOrderTaskState.Cancelled;
                    order.AddLog("You cancelled: " + task.Name, world.UtcNow);
                    changed = true;
                    if (order.State == CraftOrderState.Running)
                    {
                        Pause(order, world, $"You cancelled '{task.Name}'. The game refunded what it does for a cancel; resume to start it again, or stop the order.");
                    }
                }
            }
            return changed;
        }
    }
}

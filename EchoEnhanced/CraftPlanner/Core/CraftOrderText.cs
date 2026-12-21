using System.Collections.Generic;
using System.Linq;

namespace EchoEnhanced.CraftPlanner
{
    /// <summary>Shared wording for craft orders, so the overlay, Web UI and Discord say the same thing.</summary>
    public static class CraftOrderText
    {
        public static string StateLabel(CraftOrderState s)
        {
            switch (s)
            {
                case CraftOrderState.Running: return "Running";
                case CraftOrderState.Paused: return "Paused";
                case CraftOrderState.Stopped: return "Stopped";
                default: return "Finished";
            }
        }

        public static string TaskStateLabel(CraftOrderTaskState s)
        {
            switch (s)
            {
                case CraftOrderTaskState.Pending: return "waiting";
                case CraftOrderTaskState.Started: return "running";
                case CraftOrderTaskState.Done: return "done";
                case CraftOrderTaskState.Cancelled: return "cancelled by you";
                default: return "dropped";
            }
        }

        /// <summary>One line: state, progress and what happens next.</summary>
        public static string Summary(CraftOrder o)
        {
            if (o == null) return "No craft order.";
            int done = o.Tasks.Count(t => t.State == CraftOrderTaskState.Done);
            string head = $"{StateLabel(o.State)}: {o.Quantity}× {o.TargetLabel} at {o.ForgeName}, {done}/{o.Tasks.Count} task(s) done, fees {CraftPlanText.Credits(o.FeesPaid)} of {CraftPlanText.Credits(o.QuotedTotalFees)} quoted.";
            if (o.State == CraftOrderState.Paused || o.State == CraftOrderState.Stopped || o.State == CraftOrderState.Completed)
                return string.IsNullOrEmpty(o.Message) ? head : head + " " + o.Message;
            var running = o.Tasks.Where(t => t.State == CraftOrderTaskState.Started).Select(t => t.Label).ToList();
            var next = o.Tasks.FirstOrDefault(t => t.State == CraftOrderTaskState.Pending);
            if (running.Count > 0) head += " Running: " + string.Join(", ", running.Take(3)) + (running.Count > 3 ? $" +{running.Count - 3} more." : ".");
            if (next != null) head += $" Next: {next.Label}" + (string.IsNullOrEmpty(next.Waiting) ? "." : $" ({next.Waiting}).");
            return head;
        }

        /// <summary>Short lines for Discord: one per task, capped.</summary>
        public static List<string> TaskLines(CraftOrder o, int max = 12)
        {
            var lines = new List<string>();
            if (o == null) return lines;
            foreach (var t in o.Tasks.Take(max))
            {
                string extra = t.State == CraftOrderTaskState.Pending && !string.IsNullOrEmpty(t.Waiting) ? $" ({t.Waiting})" : string.Empty;
                lines.Add($"{TaskStateLabel(t.State)}: {t.Label}{extra}");
            }
            if (o.Tasks.Count > max) lines.Add($"+{o.Tasks.Count - max} more task(s)");
            return lines;
        }
    }
}

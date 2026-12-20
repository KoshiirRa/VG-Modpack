using System;
using System.Collections.Generic;
using System.Linq;

namespace EchoEnhanced.CraftPlanner
{
    /// <summary>A confirmed plan waiting for its turn. It is planned again with live data when it starts.</summary>
    public sealed class QueuedCraftOrder
    {
        public string Id { get; set; } = string.Empty;
        public string ForgeSiteId { get; set; } = string.Empty;
        public string ForgeName { get; set; } = string.Empty;
        public string RecipeId { get; set; } = string.Empty;
        public string TargetLabel { get; set; } = string.Empty;
        public int Quantity { get; set; }
        /// <summary>Total fees of the plan the player confirmed.</summary>
        public long PreviewFees { get; set; }
        /// <summary>Higher fees the player accepted with Resume after the queue held on them; -1 = none.</summary>
        public long AcceptedFees { get; set; } = -1;
        public string Source { get; set; } = string.Empty;
        public DateTime AddedUtc { get; set; }

        public long FeeCap => AcceptedFees >= 0 ? Math.Max(AcceptedFees, PreviewFees) : PreviewFees;
        public string Label => $"{Quantity}× {TargetLabel} at {ForgeName}";
    }

    public enum CraftQueueHold
    {
        None,
        /// <summary>The player pressed Stop: nothing new starts until Resume.</summary>
        Stopped,
        /// <summary>The next order's fresh plan could not start as confirmed.</summary>
        Blocked
    }

    /// <summary>
    /// Orders waiting behind the active one. They run one at a time, in order. The queue never skips an order: when the
    /// next one cannot start as confirmed, the queue holds until the player resumes, removes it or fixes the cause.
    /// </summary>
    public sealed class CraftOrderQueue
    {
        public const int MaxQueued = 10;

        public List<QueuedCraftOrder> Items { get; } = new List<QueuedCraftOrder>();
        public CraftQueueHold Hold { get; set; }
        public string HoldReason { get; set; } = string.Empty;
        /// <summary>When held on higher fees: the live total that Resume accepts for the next order.</summary>
        public long HeldFees { get; set; } = -1;

        public bool IsHeld => Hold != CraftQueueHold.None;
        public QueuedCraftOrder Next => Items.FirstOrDefault();
        public bool CanAdvance => Items.Count > 0 && !IsHeld;

        public void HoldOn(CraftQueueHold kind, string reason, long heldFees = -1)
        {
            Hold = kind;
            HoldReason = reason ?? string.Empty;
            HeldFees = heldFees;
        }

        public void Release()
        {
            Hold = CraftQueueHold.None;
            HoldReason = string.Empty;
            HeldFees = -1;
        }

        /// <summary>Resume: lift the hold. After a fee hold, the next order may cost up to the fees that were shown.</summary>
        public bool TryResume(out string message)
        {
            if (!IsHeld)
            {
                message = "The queue isn't paused.";
                return false;
            }
            var next = Next;
            if (Hold == CraftQueueHold.Blocked && HeldFees >= 0 && next != null) next.AcceptedFees = HeldFees;
            message = Items.Count == 0 ? "Queue resumed (it's empty)." : $"Queue resumed; next: {next.Label}.";
            Release();
            return true;
        }

        /// <summary>Remove a queued order. Removing the order the queue is held on lets the rest continue.</summary>
        public bool Remove(string id, out QueuedCraftOrder removed)
        {
            removed = Items.FirstOrDefault(q => string.Equals(q.Id, id, StringComparison.OrdinalIgnoreCase));
            if (removed == null) return false;
            bool wasNext = ReferenceEquals(removed, Next);
            Items.Remove(removed);
            if (wasNext && Hold == CraftQueueHold.Blocked) Release();
            if (Items.Count == 0 && Hold == CraftQueueHold.Stopped) Release();
            return true;
        }
    }

    /// <summary>The checks every order passes right before it starts, whether started now or from the queue.</summary>
    public static class CraftOrderGate
    {
        /// <summary>
        /// Empty when the plan may start. Otherwise the reason; <paramref name="liveFees"/> is set when only the fee cap
        /// failed, so the player can accept the new total.
        /// </summary>
        public static string Check(CraftPlan plan, long maxFees, bool checkReserve, out long liveFees)
        {
            liveFees = -1;
            if (plan == null || !plan.Ok) return plan?.Message is string m && m.Length > 0 ? m : "The plan could not be made.";
            if (!plan.Feasible || plan.Shortages.Count > 0)
            {
                var first = plan.Shortages.FirstOrDefault();
                return "The plan has shortages" + (first != null ? $" (first: {first.Name}, missing {first.Missing:N0})." : ".");
            }
            if (checkReserve && !plan.Totals.WithinReserve)
                return $"The quoted fees ({plan.Totals.TotalFees:N0} cr) would take credits below the reserve of {plan.Totals.CreditReserve:N0} cr.";
            if (maxFees >= 0 && plan.Totals.TotalFees > maxFees)
            {
                liveFees = plan.Totals.TotalFees;
                return $"Fees rose from {maxFees:N0} cr to {plan.Totals.TotalFees:N0} cr since the preview.";
            }
            return string.Empty;
        }
    }
}

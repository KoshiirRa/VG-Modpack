using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace EchoEnhanced.CraftPlanner
{
    /// <summary>Shared wording for every surface (overlay, Web UI summary, Discord), so they describe a plan the same way.</summary>
    public static class CraftPlanText
    {
        public static string Duration(double seconds)
        {
            if (double.IsNaN(seconds) || seconds <= 0.5) return "now";
            long s = (long)Math.Round(seconds);
            long d = s / 86400, h = (s % 86400) / 3600, m = (s % 3600) / 60, sec = s % 60;
            if (d > 0) return $"{d}d {h:00}h";
            if (h > 0) return $"{h}h {m:00}m";
            if (m > 0) return $"{m}m {sec:00}s";
            return $"{sec}s";
        }

        /// <summary>Item id to display name for everything the plan mentions (the target recipe id maps to its label).</summary>
        public static Func<string, string> NameLookup(CraftPlan plan)
        {
            var names = new Dictionary<string, string>(StringComparer.Ordinal);
            if (plan != null)
            {
                foreach (var l in plan.Lines) if (!string.IsNullOrEmpty(l.ItemId)) names[l.ItemId] = l.Name;
                foreach (var p in plan.Pulls) foreach (var i in p.Items) if (!names.ContainsKey(i.ItemId)) names[i.ItemId] = i.Name;
                if (!string.IsNullOrEmpty(plan.Target?.RecipeId) && !names.ContainsKey(plan.Target.RecipeId)) names[plan.Target.RecipeId] = TargetLabel(plan.Target);
            }
            return id => id != null && names.TryGetValue(id, out var n) ? n : (id ?? string.Empty);
        }

        public static string Credits(long cr) => cr.ToString("N0", CultureInfo.InvariantCulture) + " cr";

        public static string Count(int n) => n.ToString("N0", CultureInfo.InvariantCulture);

        public static string ReasonLabel(ShortageReason reason)
        {
            switch (reason)
            {
                case ShortageReason.RawInputUnavailable: return "raw input unavailable";
                case ShortageReason.LockedRecipe: return "locked recipe";
                case ShortageReason.Cycle: return "recipe cycle";
                case ShortageReason.ExpansionBound: return "expansion limit";
                case ShortageReason.NoSite: return "no site";
                case ShortageReason.Unreachable: return "unreachable stock";
                default: return reason.ToString();
            }
        }

        public static string TargetLabel(PlanTarget t)
        {
            if (t == null) return string.Empty;
            string name = string.IsNullOrEmpty(t.ResultName) ? t.Name : t.ResultName;
            var bits = new List<string>();
            if (!string.IsNullOrEmpty(t.Rarity)) bits.Add(t.Rarity);
            if (t.Level > 0) bits.Add("L" + t.Level);
            return bits.Count > 0 ? $"{name} ({string.Join(", ", bits)})" : name;
        }

        /// <summary>One line: what, where, and whether it works out.</summary>
        public static string Headline(CraftPlan plan)
        {
            if (plan == null) return "No plan.";
            if (!plan.Ok) return "Plan failed: " + plan.Message;
            var t = plan.Totals;
            string status = plan.Feasible ? "feasible" : $"{t.ShortageCount} shortage(s)";
            return $"{Count(plan.Target.Quantity)}x {TargetLabel(plan.Target)} at {plan.Target.ForgeName}: {status}, fees {Credits(t.TotalFees)}, ready in ~{Duration(t.FinishSeconds)}.";
        }

        public static string TotalsLine(CraftPlan plan)
        {
            var t = plan.Totals;
            return $"Craft {Credits(t.CraftFees)} · Refine {Credits(t.RefineFees)} · Freight {Credits(t.FreightFees)} · Total {Credits(t.TotalFees)}"
                + $" · {t.CraftSteps} craft / {t.RefineSteps} refine step(s) · {t.PullLegs} Global Depots leg(s)";
        }

        public static string ShortageLine(PlanShortage s)
            => $"{Count(s.Missing)}x {s.Name} ({ReasonLabel(s.Reason)}) via {string.Join(" > ", s.Path ?? new List<string>())}";

        public static string StepLine(PlanStep s, Func<string, string> itemName = null)
        {
            string outs = string.Join(", ", s.Outputs.Where(o => o.Count > 0).Select(o => $"{Count(o.Count)}x {(itemName != null ? itemName(o.ItemId) : o.ItemId)}"));
            string where = s.Local ? s.SiteName : $"{s.SiteName} (remote)";
            string kind = s.Kind == PlanStepKind.Refine ? "Refine" : (s.Kind == PlanStepKind.Final ? "Final" : "Craft");
            string extra = s.SiteOptions.Count > 1 ? $" · {s.SiteOptions.Count} site options" : string.Empty;
            if (s.Jobs > 1) extra = $" · {s.Jobs} parallel jobs" + extra;
            return $"{s.Index}. {kind} {s.Name} x{Count(s.Cycles)} at {where} -> {outs} · {Credits(s.Fee + s.TransportFee)} · done ~{Duration(s.FinishSeconds)}{extra}";
        }

        /// <summary>"2 long step(s) run as parallel Forge jobs: ready in ~1h 5m instead of ~3h 40m." Empty when nothing is split.</summary>
        public static string SplitLine(CraftPlan plan)
        {
            var t = plan?.Totals;
            if (t == null || t.SplitSteps <= 0 || t.UnsplitFinishSeconds <= 0) return string.Empty;
            return $"{t.SplitSteps} long step(s) run as parallel Forge jobs: ready in ~{Duration(t.FinishSeconds)} instead of ~{Duration(t.UnsplitFinishSeconds)}.";
        }

        public static string PullLine(PlanPullLeg p)
            => $"{p.SourceName} ({p.SourceKind}, {p.Jumps}j) -> {p.DestinationName}: {string.Join(", ", p.Items.Select(i => $"{Count(i.Count)}x {i.Name}"))} · {p.M3:0.#} m³ · {Credits(p.Fee)} · {Duration(p.TransitSeconds)}";

        /// <summary>The short form posted to Discord: headline, shortages and totals, never the full table.</summary>
        public static List<string> SummaryLines(CraftPlan plan, int maxShortages = 8)
        {
            var lines = new List<string> { Headline(plan) };
            if (plan == null || !plan.Ok) return lines;
            if (plan.Shortages.Count > 0)
            {
                lines.Add("Shortages:");
                foreach (var s in plan.Shortages.Take(Math.Max(1, maxShortages))) lines.Add("- " + ShortageLine(s));
                if (plan.Shortages.Count > maxShortages) lines.Add($"- ... and {plan.Shortages.Count - maxShortages} more");
            }
            lines.Add(TotalsLine(plan));
            string split = SplitLine(plan);
            if (split.Length > 0) lines.Add(split);
            if (plan.Ambiguities.Count > 0) lines.Add($"{plan.Ambiguities.Count} item(s) have more than one producer; defaults are marked in the full plan.");
            if (plan.NotShippable.Count > 0) lines.Add($"{plan.NotShippable.Count} stack(s) are present but not shippable (move manually).");
            return lines;
        }
    }
}

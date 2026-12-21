using System;
using System.Collections.Generic;
using System.Linq;

namespace EchoEnhanced.CraftPlanner
{
    /// <summary>
    /// Same-Forge job splitting. Every job in a Forge's slots crafts at the same time (<c>Forge.ProgressJobs</c>), so a
    /// long craft step started as k jobs finishes about k times sooner, with the same fee. Pure: no game types.
    /// </summary>
    public static class CraftJobSplitter
    {
        public const string FinalKey = "final";

        /// <summary>Identifies a craft step within one plan (the planner keeps one step per recipe).</summary>
        public static string Key(PlanStep step) => step.Kind == PlanStepKind.Final ? FinalKey : "craft:" + step.ProducerId;

        /// <summary>
        /// How many jobs each craft step at the Forge should run as; only steps that get two or more are returned.
        /// A step shares the free slots equally with every other Forge step of the plan that could run at the same
        /// time (neither one feeds the other), so a split never takes a slot another step of the plan could use.
        /// Each job runs for at least <paramref name="minJobSeconds"/>.
        /// </summary>
        public static Dictionary<string, int> Choose(CraftPlan plan, string forgeId, int freeSlots, double minJobSeconds)
        {
            var result = new Dictionary<string, int>(StringComparer.Ordinal);
            if (plan == null || freeSlots < 2 || minJobSeconds <= 0) return result;
            var steps = plan.Steps.Where(s => s.Cycles > 0).ToList();
            var forgeSteps = steps.Where(s => s.SiteId == forgeId && s.Kind != PlanStepKind.Refine).ToList();
            var ancestors = Ancestors(steps);
            foreach (var s in forgeSteps)
            {
                if (s.Cycles < 2) continue;
                int concurrent = forgeSteps.Count(o => !ReferenceEquals(o, s) && !ancestors[s].Contains(o) && !ancestors[o].Contains(s));
                int share = freeSlots / (1 + concurrent);
                int byLength = (int)Math.Floor(s.DurationSeconds / minJobSeconds + 1e-9);
                int parts = Math.Min(Math.Min(share, byLength), s.Cycles);
                if (parts >= 2) result[Key(s)] = parts;
            }
            return result;
        }

        /// <summary>Crafts per job when <paramref name="units"/> are split as evenly as possible (larger jobs first).</summary>
        public static int[] SplitUnits(int units, int parts)
        {
            if (units <= 0) return new int[0];
            parts = Math.Max(1, Math.Min(parts, units));
            var result = new int[parts];
            for (int i = 0; i < parts; i++) result[i] = units / parts + (i < units % parts ? 1 : 0);
            return result;
        }

        /// <summary>Canisters the jobs use together: the game rounds each job up to whole canisters on its own.</summary>
        public static int Canisters(double amountPerUnit, int units, int parts)
            => SplitUnits(units, parts).Sum(u => CraftPlanCalculator.RoundUpToCanisters(amountPerUnit * u));

        /// <summary>Crafts in the largest job, which sets how long the split step takes.</summary>
        public static int LargestJob(int units, int parts)
        {
            parts = Math.Max(1, Math.Min(parts, Math.Max(1, units)));
            return (units + parts - 1) / parts;
        }

        /// <summary>For each step, every step that has to finish before it can start (it feeds it, directly or not).</summary>
        private static Dictionary<PlanStep, HashSet<PlanStep>> Ancestors(List<PlanStep> steps)
        {
            var feeders = steps.ToDictionary(s => s, s =>
            {
                var needs = new HashSet<string>(s.Inputs.Where(i => i.Count > 0).Select(i => i.ItemId), StringComparer.Ordinal);
                return steps.Where(o => !ReferenceEquals(o, s) && o.Kind != PlanStepKind.Final && o.Outputs.Any(x => x.Count > 0 && needs.Contains(x.ItemId))).ToList();
            });
            var result = new Dictionary<PlanStep, HashSet<PlanStep>>();
            HashSet<PlanStep> Visit(PlanStep s, HashSet<PlanStep> busy)
            {
                if (result.TryGetValue(s, out var done)) return done;
                var set = new HashSet<PlanStep>();
                if (!busy.Add(s)) return set;
                foreach (var f in feeders[s])
                {
                    set.Add(f);
                    set.UnionWith(Visit(f, busy));
                }
                busy.Remove(s);
                result[s] = set;
                return set;
            }
            foreach (var s in steps) Visit(s, new HashSet<PlanStep>());
            return result;
        }
    }
}

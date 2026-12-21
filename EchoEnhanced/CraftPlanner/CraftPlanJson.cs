using System;
using System.Collections.Generic;
using System.Linq;
using LightJson;

namespace EchoEnhanced.CraftPlanner.Game
{
    /// <summary>One JSON shape for the Web UI and Discord, built from the same <see cref="CraftPlan"/> the overlay draws.</summary>
    public static class CraftPlanJson
    {
        public static JsonObject ToJson(CraftPlan plan)
        {
            var itemName = CraftPlanText.NameLookup(plan);

            var t = plan.Target;
            var obj = new JsonObject
            {
                { "ok", plan.Ok },
                { "feasible", plan.Feasible },
                { "message", plan.Message ?? string.Empty },
                { "readOnly", true },
                { "target", new JsonObject
                    {
                        { "recipeId", t.RecipeId },
                        { "name", t.Name },
                        { "resultName", t.ResultName },
                        { "label", CraftPlanText.TargetLabel(t) },
                        { "rarity", t.Rarity },
                        { "level", t.Level },
                        { "category", t.Category },
                        { "quantity", t.Quantity },
                        { "unlocked", t.Unlocked },
                        { "custom", t.Custom },
                        { "forgeGuid", t.ForgeSiteId },
                        { "forgeName", t.ForgeName },
                        { "forgeSystem", t.ForgeSystem }
                    }
                },
                { "lines", Arr(plan.Lines, l => new JsonObject
                    {
                        { "itemId", l.ItemId },
                        { "name", l.Name },
                        { "path", StrArr(l.Path) },
                        { "depth", l.Depth },
                        { "required", l.Required },
                        { "fromForgeStock", l.FromForgeStock },
                        { "fromSupplyDepot", l.FromSupplyDepot },
                        { "fromSiteStock", l.FromSiteStock },
                        { "fromGlobalDepots", l.FromGlobalDepots },
                        { "fromSurplus", l.FromSurplus },
                        { "produced", l.Produced },
                        { "missing", l.Missing },
                        { "leftover", l.Leftover },
                        { "notShippableElsewhere", l.NotShippableElsewhere },
                        { "producerId", l.ProducerId },
                        { "producerName", l.ProducerName },
                        { "readySeconds", Math.Round(l.ReadySeconds, 1) }
                    })
                },
                { "steps", Arr(plan.Steps, s => new JsonObject
                    {
                        { "index", s.Index },
                        { "kind", s.Kind.ToString() },
                        { "producerId", s.ProducerId },
                        { "name", s.Name },
                        { "cycles", s.Cycles },
                        { "outputs", Arr(s.Outputs.Where(o => o.Count > 0), o => Qty(o, itemName)) },
                        { "inputs", Arr(s.Inputs, o => Qty(o, itemName)) },
                        { "siteGuid", s.SiteId },
                        { "siteName", s.SiteName },
                        { "systemName", s.SystemName },
                        { "local", s.Local },
                        { "fee", s.Fee },
                        { "transportFee", s.TransportFee },
                        { "waitSeconds", Math.Round(s.WaitSeconds, 1) },
                        { "durationSeconds", Math.Round(s.DurationSeconds, 1) },
                        { "transportSeconds", Math.Round(s.TransportSeconds, 1) },
                        { "startSeconds", Math.Round(s.StartSeconds, 1) },
                        { "finishSeconds", Math.Round(s.FinishSeconds, 1) },
                        { "jobs", s.Jobs },
                        { "unsplitSeconds", Math.Round(s.UnsplitSeconds, 1) },
                        { "parts", Arr(s.Parts, p => new JsonObject { { "cycles", p.Cycles }, { "fee", p.Fee } }) },
                        { "siteOptions", Arr(s.SiteOptions, o => new JsonObject
                            {
                                { "siteGuid", o.SiteId },
                                { "siteName", o.SiteName },
                                { "systemName", o.SystemName },
                                { "local", o.Local },
                                { "default", o.Default },
                                { "finishSeconds", Math.Round(o.FinishSeconds, 1) },
                                { "fee", o.Fee },
                                { "note", o.Note }
                            })
                        },
                        { "notes", StrArr(s.Notes) },
                        { "text", CraftPlanText.StepLine(s, itemName) }
                    })
                },
                { "pulls", Arr(plan.Pulls, p => new JsonObject
                    {
                        { "sourceGuid", p.SourceSiteId },
                        { "sourceName", p.SourceName },
                        { "sourceSystem", p.SourceSystem },
                        { "sourceKind", p.SourceKind },
                        { "destinationGuid", p.DestinationSiteId },
                        { "destinationName", p.DestinationName },
                        { "jumps", p.Jumps },
                        { "items", Arr(p.Items, i => new JsonObject { { "itemId", i.ItemId }, { "name", i.Name }, { "count", i.Count }, { "m3", Math.Round(i.M3, 2) } }) },
                        { "m3", Math.Round(p.M3, 1) },
                        { "fee", p.Fee },
                        { "transitSeconds", Math.Round(p.TransitSeconds, 1) }
                    })
                },
                { "rejectedSources", Arr(plan.RejectedSources, r => new JsonObject
                    {
                        { "itemId", r.ItemId }, { "name", r.Name }, { "sourceGuid", r.SourceSiteId }, { "sourceName", r.SourceName }, { "count", r.Count }, { "reason", r.Reason }
                    })
                },
                { "notShippable", Arr(plan.NotShippable, n => new JsonObject
                    {
                        { "itemId", n.ItemId }, { "name", n.Name }, { "siteGuid", n.SiteId }, { "siteName", n.SiteName }, { "location", n.Location }, { "count", n.Count }, { "reason", n.Reason }
                    })
                },
                { "shortages", Arr(plan.Shortages, s => new JsonObject
                    {
                        { "itemId", s.ItemId },
                        { "name", s.Name },
                        { "missing", s.Missing },
                        { "reason", s.Reason.ToString() },
                        { "reasonLabel", CraftPlanText.ReasonLabel(s.Reason) },
                        { "path", StrArr(s.Path) },
                        { "detail", s.Detail }
                    })
                },
                { "ambiguities", Arr(plan.Ambiguities, a => new JsonObject
                    {
                        { "itemId", a.ItemId },
                        { "name", a.Name },
                        { "path", StrArr(a.Path) },
                        { "candidates", Arr(a.Candidates, c => new JsonObject
                            {
                                { "id", c.Id }, { "name", c.Name }, { "kind", c.Kind }, { "locked", c.Locked }, { "custom", c.Custom }, { "cyclic", c.Cyclic }, { "default", c.Default }, { "note", c.Note }
                            })
                        }
                    })
                },
                { "warnings", StrArr(plan.Warnings) },
                { "unknowns", StrArr(plan.Unknowns) },
                { "totals", new JsonObject
                    {
                        { "craftFees", plan.Totals.CraftFees },
                        { "refineFees", plan.Totals.RefineFees },
                        { "freightFees", plan.Totals.FreightFees },
                        { "totalFees", plan.Totals.TotalFees },
                        { "credits", plan.Totals.Credits },
                        { "creditReserve", plan.Totals.CreditReserve },
                        { "withinReserve", plan.Totals.WithinReserve },
                        { "finishSeconds", Math.Round(plan.Totals.FinishSeconds, 1) },
                        { "finishText", CraftPlanText.Duration(plan.Totals.FinishSeconds) },
                        { "unsplitFinishSeconds", Math.Round(plan.Totals.UnsplitFinishSeconds, 1) },
                        { "splitSteps", plan.Totals.SplitSteps },
                        { "splitText", CraftPlanText.SplitLine(plan) },
                        { "craftSteps", plan.Totals.CraftSteps },
                        { "refineSteps", plan.Totals.RefineSteps },
                        { "pullLegs", plan.Totals.PullLegs },
                        { "shortageCount", plan.Totals.ShortageCount },
                        { "missingUnits", plan.Totals.MissingUnits }
                    }
                },
                { "summary", new JsonObject
                    {
                        { "headline", CraftPlanText.Headline(plan) },
                        { "totalsLine", plan.Ok ? CraftPlanText.TotalsLine(plan) : string.Empty },
                        { "lines", StrArr(CraftPlanText.SummaryLines(plan)) }
                    }
                }
            };
            return obj;
        }

        private static JsonObject Qty(PlanItemQty q, Func<string, string> name)
            => new JsonObject { { "itemId", q.ItemId }, { "name", name(q.ItemId) }, { "count", q.Count } };

        private static JsonArray Arr<T>(IEnumerable<T> items, Func<T, JsonValue> map)
        {
            var arr = new JsonArray();
            if (items == null) return arr;
            foreach (var i in items) arr.Add(map(i));
            return arr;
        }

        private static JsonArray StrArr(IEnumerable<string> items)
        {
            var arr = new JsonArray();
            if (items == null) return arr;
            foreach (var s in items) arr.Add(s ?? string.Empty);
            return arr;
        }
    }
}

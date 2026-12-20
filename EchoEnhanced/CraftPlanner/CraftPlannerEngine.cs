using System;
using System.Collections.Generic;
using System.Linq;
using LightJson;
using LightJson.Serialization;

namespace EchoEnhanced.CraftPlanner.Game
{
    /// <summary>
    /// Entry point shared by the Forge-window overlay, the EchoMonitor Web UI tab and the Discord command, so all three
    /// get the same plan for the same inputs. Read-only: it plans and reports, it never acts.
    /// </summary>
    public sealed class CraftPlannerEngine
    {
        private readonly EchoEnhancedConfig _config;
        private readonly object _lock = new object();
        private string _lastHeadline = string.Empty;
        private DateTime _lastPlanUtc = DateTime.MinValue;

        public CraftPlannerAdapter Adapter { get; }

        public CraftPlannerEngine(EchoEnhancedConfig config)
        {
            _config = config;
            Adapter = new CraftPlannerAdapter(config);
        }

        public bool Enabled => _config.CraftPlannerEnabled.Value;

        /// <summary>Set by the order engine: a start token for a feasible plan, or empty when it can't be started.</summary>
        public Func<CraftPlan, string> DraftFactory { get; set; }

        /// <summary>Set by the order engine: true when a confirmed plan would wait in the queue instead of starting now.</summary>
        public Func<bool> StartWouldQueue { get; set; }

        public JsonObject GetStatusObject()
        {
            string headline;
            DateTime last;
            lock (_lock)
            {
                headline = _lastHeadline;
                last = _lastPlanUtc;
            }
            return new JsonObject
            {
                { "enabled", _config.CraftPlannerEnabled.Value },
                { "forgeButton", _config.CraftPlannerForgeButton.Value },
                { "maxJumps", _config.CraftPlannerMaxJumps.Value },
                { "maxFeePerLeg", _config.CraftPlannerMaxFeePerLeg.Value },
                { "minCreditReserve", _config.CraftPlannerMinCreditReserve.Value },
                { "maxExpansionDepth", _config.CraftPlannerMaxExpansionDepth.Value },
                { "lastPlanUtc", last == DateTime.MinValue ? string.Empty : last.ToString("o") },
                { "lastHeadline", headline }
            };
        }

        /// <summary>Plans on the calling (main) thread. Never throws; failures come back as a plan with Ok = false.</summary>
        public CraftPlan Plan(string forgeGuid, string recipeId, int quantity)
        {
            CraftPlan plan;
            if (!Enabled)
            {
                plan = CraftPlan.Failure("The craft planner is disabled in the EchoEnhanced config ([CraftPlanner] Enabled).");
            }
            else
            {
                try
                {
                    plan = Adapter.Plan(forgeGuid, recipeId, quantity);
                }
                catch (Exception ex)
                {
                    Plugin.Log?.LogError($"[CraftPlanner] Planning failed: {ex}");
                    plan = CraftPlan.Failure("Could not read the game state for this plan: " + ex.Message);
                }
            }
            lock (_lock)
            {
                _lastHeadline = CraftPlanText.Headline(plan);
                _lastPlanUtc = DateTime.UtcNow;
            }
            return plan;
        }

        // ------------------------------------------------------------------ HTTP (main thread)

        public string GetCatalogJson()
        {
            try
            {
                var cat = Adapter.BuildCatalog();
                if (!cat.Ok) return Error(cat.Error);
                var forges = new JsonArray();
                foreach (var f in cat.Forges)
                {
                    forges.Add(new JsonObject
                    {
                        { "guid", f.Guid }, { "name", f.Name }, { "systemName", f.SystemName }, { "sectorName", f.SectorName },
                        { "tier", f.Tier }, { "docked", f.Docked }, { "operational", f.Operational }
                    });
                }
                var recipes = new JsonArray();
                foreach (var g in cat.Recipes)
                {
                    var variants = new JsonArray();
                    foreach (var v in g.Variants)
                    {
                        variants.Add(new JsonObject { { "id", v.Id }, { "rarity", v.Rarity }, { "level", v.Level }, { "unlocked", v.Unlocked }, { "custom", v.Custom } });
                    }
                    recipes.Add(new JsonObject { { "parentId", g.ParentId }, { "name", g.Name }, { "category", g.Category }, { "variants", variants } });
                }
                return new JsonObject
                {
                    { "ok", true },
                    { "enabled", Enabled },
                    { "defaultForgeGuid", cat.DefaultForgeGuid },
                    { "forges", forges },
                    { "recipes", recipes },
                    { "status", GetStatusObject() }
                }.ToString();
            }
            catch (Exception ex)
            {
                return Error("Could not read the recipe catalogue: " + ex.Message);
            }
        }

        /// <summary>
        /// Body: { forgeGuid | forge (name), recipeId | recipe (name) [+ rarity], quantity }. Names are resolved strictly:
        /// an ambiguous name or a missing rarity is an error that lists the choices, never a silent pick.
        /// </summary>
        public string PlanJson(string body)
        {
            try
            {
                var parsed = JsonReader.Parse(string.IsNullOrWhiteSpace(body) ? "{}" : body);
                if (!parsed.IsJsonObject) return Error("Expected a JSON object.");
                var obj = parsed.AsJsonObject;

                int qty = 1;
                if (obj["quantity"].IsNumber) qty = (int)Math.Round(obj["quantity"].AsNumber);
                if (qty < 1) return Error("Quantity must be at least 1.");

                var cat = Adapter.BuildCatalog();
                if (!cat.Ok) return Error(cat.Error);

                if (!ResolveForge(cat, Str(obj, "forgeGuid"), Str(obj, "forge"), out string forgeGuid, out string forgeError)) return Error(forgeError);
                if (!ResolveRecipe(cat, Str(obj, "recipeId"), Str(obj, "recipe"), Str(obj, "rarity"), out string recipeId, out string recipeError)) return Error(recipeError);

                var plan = Plan(forgeGuid, recipeId, qty);
                var json = CraftPlanJson.ToJson(plan);
                if (!plan.Ok) json["error"] = plan.Message;
                string draftId = DraftFactory != null ? DraftFactory(plan) : string.Empty;
                json["draftId"] = draftId ?? string.Empty;
                json["canStart"] = !string.IsNullOrEmpty(draftId);
                json["startMode"] = StartWouldQueue != null && StartWouldQueue() ? "queue" : "start";
                json["source"] = Str(obj, "source");
                return json.ToString();
            }
            catch (Exception ex)
            {
                return Error("The craft planner hit an error: " + ex.Message);
            }
        }

        public string UpdateConfigJson(string body)
        {
            try
            {
                var parsed = JsonReader.Parse(string.IsNullOrWhiteSpace(body) ? "{}" : body);
                if (!parsed.IsJsonObject) return Error("Expected a JSON object.");
                var o = parsed.AsJsonObject;
                if (o["enabled"].IsBoolean) _config.CraftPlannerEnabled.Value = o["enabled"].AsBoolean;
                if (o["forgeButton"].IsBoolean) _config.CraftPlannerForgeButton.Value = o["forgeButton"].AsBoolean;
                if (o["maxJumps"].IsNumber) _config.CraftPlannerMaxJumps.Value = Math.Max(0, Math.Min(200, (int)Math.Round(o["maxJumps"].AsNumber)));
                if (o["maxFeePerLeg"].IsNumber) _config.CraftPlannerMaxFeePerLeg.Value = Math.Max(0L, (long)Math.Round(o["maxFeePerLeg"].AsNumber));
                if (o["minCreditReserve"].IsNumber) _config.CraftPlannerMinCreditReserve.Value = Math.Max(0L, (long)Math.Round(o["minCreditReserve"].AsNumber));
                if (o["maxExpansionDepth"].IsNumber) _config.CraftPlannerMaxExpansionDepth.Value = Math.Max(1, Math.Min(32, (int)Math.Round(o["maxExpansionDepth"].AsNumber)));
                return new JsonObject { { "ok", true }, { "status", GetStatusObject() } }.ToString();
            }
            catch (Exception ex)
            {
                return Error(ex.Message);
            }
        }

        // ------------------------------------------------------------------ resolution

        public static bool ResolveForge(CraftPlannerCatalog cat, string guid, string query, out string forgeGuid, out string error)
        {
            forgeGuid = string.Empty;
            error = string.Empty;
            if (cat.Forges.Count == 0)
            {
                error = "You have no Forge outposts. Build one to use the craft planner.";
                return false;
            }
            if (!string.IsNullOrWhiteSpace(guid))
            {
                var byGuid = cat.Forges.FirstOrDefault(f => string.Equals(f.Guid, guid.Trim(), StringComparison.OrdinalIgnoreCase));
                if (byGuid == null)
                {
                    error = $"'{guid}' is not one of your Forge outposts.";
                    return false;
                }
                forgeGuid = byGuid.Guid;
                return true;
            }
            if (string.IsNullOrWhiteSpace(query))
            {
                if (!string.IsNullOrEmpty(cat.DefaultForgeGuid))
                {
                    forgeGuid = cat.DefaultForgeGuid;
                    return true;
                }
                error = "Pick a Forge: " + string.Join(", ", cat.Forges.Select(f => $"{f.Name} ({f.SystemName})")) + ".";
                return false;
            }
            string q = query.Trim();
            var byGuidQuery = cat.Forges.FirstOrDefault(f => string.Equals(f.Guid, q, StringComparison.OrdinalIgnoreCase));
            if (byGuidQuery != null)
            {
                forgeGuid = byGuidQuery.Guid;
                return true;
            }
            var exact = cat.Forges.Where(f => string.Equals(f.Name, q, StringComparison.OrdinalIgnoreCase) || string.Equals(f.SystemName, q, StringComparison.OrdinalIgnoreCase)).ToList();
            if (exact.Count == 0 && SplitLabel(q, out string labelName, out string labelDetail))
            {
                // A choice label such as "Halden Base (Fissure 4S, T5) · docked" (Discord can send the label it showed).
                exact = cat.Forges.Where(f => string.Equals(f.Name, labelName, StringComparison.OrdinalIgnoreCase)).ToList();
                if (exact.Count > 1 && labelDetail.Length > 0)
                    exact = exact.Where(f => labelDetail.StartsWith(f.SystemName ?? string.Empty, StringComparison.OrdinalIgnoreCase)).ToList();
            }
            var matches = exact.Count > 0 ? exact : cat.Forges.Where(f => Contains(f.Name, q) || Contains(f.SystemName, q) || Contains(f.SectorName, q)).ToList();
            if (matches.Count == 1)
            {
                forgeGuid = matches[0].Guid;
                return true;
            }
            error = matches.Count == 0
                ? $"No Forge outpost matches '{q}'. Yours: " + string.Join(", ", cat.Forges.Select(f => $"{f.Name} ({f.SystemName})")) + "."
                : $"'{q}' matches {matches.Count} Forges: " + string.Join(", ", matches.Select(f => $"{f.Name} ({f.SystemName})")) + ". Be more specific.";
            return false;
        }

        public static bool ResolveRecipe(CraftPlannerCatalog cat, string recipeId, string query, string rarity, out string resolvedId, out string error)
        {
            resolvedId = string.Empty;
            error = string.Empty;
            var all = cat.Recipes.SelectMany(g => g.Variants.Select(v => (Group: g, Variant: v))).ToList();

            if (!string.IsNullOrWhiteSpace(recipeId))
            {
                var hit = all.FirstOrDefault(x => string.Equals(x.Variant.Id, recipeId.Trim(), StringComparison.Ordinal));
                if (hit.Variant == null)
                {
                    error = $"Recipe '{recipeId}' was not found in the game's recipe lists.";
                    return false;
                }
                resolvedId = hit.Variant.Id;
                return true;
            }
            if (string.IsNullOrWhiteSpace(query))
            {
                error = "Name the equipment to plan (recipe name or id).";
                return false;
            }

            string q = query.Trim();
            // A parent recipe id names the whole group (the parent is also one of its own variants), so it still
            // goes through the rarity check below instead of silently resolving to the parent's rarity.
            var groups = cat.Recipes.Where(g => string.Equals(g.ParentId, q, StringComparison.OrdinalIgnoreCase)).ToList();
            if (groups.Count == 0)
            {
                var byId = all.Where(x => string.Equals(x.Variant.Id, q, StringComparison.OrdinalIgnoreCase)).ToList();
                if (byId.Count == 1)
                {
                    if (!string.IsNullOrWhiteSpace(rarity) && !string.Equals(byId[0].Variant.Rarity, rarity.Trim(), StringComparison.OrdinalIgnoreCase))
                    {
                        error = $"Recipe '{byId[0].Variant.Id}' is the {byId[0].Variant.Rarity} variant, not {rarity.Trim()}.";
                        return false;
                    }
                    resolvedId = byId[0].Variant.Id;
                    return true;
                }
                groups = cat.Recipes.Where(g => string.Equals(g.Name, q, StringComparison.OrdinalIgnoreCase)).ToList();
                if (groups.Count == 0 && SplitLabel(q, out string labelName, out _))
                    groups = cat.Recipes.Where(g => string.Equals(g.Name, labelName, StringComparison.OrdinalIgnoreCase)).ToList();
            }
            if (groups.Count == 0) groups = cat.Recipes.Where(g => Contains(g.Name, q) || Contains(g.ParentId, q)).ToList();
            if (groups.Count == 0)
            {
                error = $"No recipe matches '{q}'.";
                return false;
            }
            if (groups.Count > 1)
            {
                error = $"'{q}' matches {groups.Count} recipes: " + string.Join(", ", groups.Take(10).Select(g => g.Name)) + (groups.Count > 10 ? ", ..." : string.Empty) + ". Be more specific.";
                return false;
            }

            var group = groups[0];
            if (!string.IsNullOrWhiteSpace(rarity))
            {
                var v = group.Variants.FirstOrDefault(x => string.Equals(x.Rarity, rarity.Trim(), StringComparison.OrdinalIgnoreCase));
                if (v == null)
                {
                    error = $"{group.Name} has no {rarity.Trim()} variant. Variants: " + VariantList(group) + ".";
                    return false;
                }
                resolvedId = v.Id;
                return true;
            }
            if (group.Variants.Count == 1)
            {
                resolvedId = group.Variants[0].Id;
                return true;
            }
            error = $"Pick a rarity for {group.Name}: " + VariantList(group) + ". The planner never picks a rarity for you.";
            return false;
        }

        /// <summary>
        /// Splits a list label back into its name: "Name (detail) · tags" or "Name · tags" gives "Name" and "detail".
        /// Only used after the normal matching fails, so names that really contain brackets still match first.
        /// </summary>
        internal static bool SplitLabel(string label, out string name, out string detail)
        {
            name = label ?? string.Empty;
            detail = string.Empty;
            int dot = name.IndexOf(" · ", StringComparison.Ordinal);
            if (dot > 0) name = name.Substring(0, dot).TrimEnd();
            int open = name.LastIndexOf(" (", StringComparison.Ordinal);
            if (open > 0 && name.EndsWith(")", StringComparison.Ordinal))
            {
                detail = name.Substring(open + 2, name.Length - open - 3).Trim();
                name = name.Substring(0, open).TrimEnd();
            }
            return name.Length > 0 && !string.Equals(name, label?.Trim(), StringComparison.Ordinal);
        }

        private static string VariantList(CraftRecipeGroupInfo g)
            => string.Join(", ", g.Variants.Select(v => $"{v.Rarity}{(v.Unlocked ? string.Empty : " (locked)")}"));

        private static bool Contains(string hay, string needle)
            => !string.IsNullOrEmpty(hay) && hay.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0;

        private static string Str(JsonObject o, string key) => o[key].IsString ? o[key].AsString : string.Empty;

        private static string Error(string message) => new JsonObject { { "ok", false }, { "error", message ?? "Unknown error." } }.ToString();
    }
}

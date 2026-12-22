using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text;
using Behaviour.Crew;
using Behaviour.Equipment.Builder;
using Behaviour.Gameplay;
using Behaviour.Item.Builder;
using Behaviour.Managers;
using Behaviour.UI.Spacestation;
using Behaviour.Util;
using EchoEnhanced.AutoBuy;
using EchoEnhanced.AutoFavorite;
using EchoEnhanced.Exploration;
using EchoEnhanced.NaturalLanguage;
using HarmonyLib;
using LightJson;
using Source.Galaxy;
using Source.Galaxy.POI;
using Source.Item;
using Source.Player;
using Source.Util;

namespace EchoEnhanced.ShoppingTours
{
    /// <summary>
    /// Milestone 5 — freeform ECHO shopping tours. A plain-English instruction is parsed by the BYO LLM (the same
    /// client the Natural Language rule compiler uses) into a strict tour spec, checked against the live shop catalog,
    /// planned into a capped route and returned as a preview. Nothing travels or buys until the user confirms that
    /// exact preview; the tour is then driven one stop at a time through the ECHO autopilot cycle.
    /// </summary>
    public sealed class ShoppingTourEngine
    {
        private const int DraftTtlMinutes = 10;
        private const int MaxCatalogItemsInPrompt = 250;
        /// <summary>Flag a logged shop that restocks within this much game time (seconds).</summary>
        private const double RestockWarningSeconds = 600.0;

        private const string SystemPrompt =
            "You are ECHO Enhanced's shopping-tour compiler for the game Vanguard Galaxy.\n"
            + "Convert the user's shopping instruction into ONE JSON object with NO markdown fences and NO extra prose.\n"
            + "Example. Instruction: buy 10 explosive mines\n"
            + "Output: {\"summary\":\"Buy 10 explosive mines\",\"items\":[{\"label\":\"Explosive mines\",\"quantity\":10,\"nameContains\":[\"Explosive Mine\"]}]}\n"
            + "Copy the item words exactly as the user wrote them into nameContains (singular is fine). Do not add words such as Cell, Mk or a rarity, and do not swap in a catalog name the user did not write; the game matches shop names itself. Never substitute another item or broaden a named request to a category.\n"
            + "Each line requires label, whole-number quantity (1-9999), and nameContains. Use categories alone only for an explicit category request, such as any turret.\n"
            + "Optional top-level fields: creditCap (positive integer, never above the user's budget), maxJumps (nonnegative integer), and stations (array of exact catalog station names). Include these only if explicitly requested.\n"
            + "Optional item filters, only when explicitly requested: nameExcludes, sizes, minRarity, maxRarity, minItemLevel, maxItemLevel, maxUnitPrice, onlyUnknownBlueprints.\n"
            + "nameExcludes and sizes are arrays of strings. Use exact rarity and size names, integer item levels from 1 to 1000, positive integer unit prices, and a boolean for onlyUnknownBlueprints.\n"
            + "Omit any unused field entirely. Never fill unused fields with zero, empty strings, null, or placeholder values. If the instruction only names an item and quantity, do not add level, rarity, size, or price filters.\n"
            + "You describe the shopping list. The game computes the route and prices.\n"
            + "Return ONLY valid JSON.";

        private static readonly MethodInfo SetActivityDelayMethod = AccessTools.Method(typeof(IdleManager), "SetActivityDelay");
        private static readonly MethodInfo RequestDockingMethod = AccessTools.Method(typeof(IdleManager), "RequestDocking");
        private static readonly MethodInfo SetIdleCombatModeMethod = AccessTools.Method(typeof(IdleManager), "SetIdleCombatMode");
        private static readonly MethodInfo TryLootBeforeLeavingMethod = AccessTools.Method(typeof(IdleManager), "TryLootBeforeLeaving");
        private static readonly MethodInfo TravelToPoiMethod = AccessTools.Method(
            typeof(IdleManager), "TravelToPoi", new[] { typeof(MapPointOfInterest), typeof(string), typeof(object[]) });

        private sealed class TourDraft
        {
            public string Id;
            public string Instruction;
            public string Source;
            public ShoppingTourSpec Spec;
            public TourPlan Plan;
            public string StartSystemId;
            public GamePlayer Player;
            public DateTime CreatedUtc;
        }

        private sealed class StopResult
        {
            public string StationName;
            public string Label;
            public string DisplayName;
            public int Planned;
            public int Bought;
            public long Spent;
            public string Note;
        }

        private sealed class TourRun
        {
            public string Id;
            public string Summary;
            public string Source;
            public ShoppingTourSpec Spec;
            public TourPlan Plan;
            public GamePlayer Player;
            public Dictionary<string, SpaceStation> Stations = new Dictionary<string, SpaceStation>(StringComparer.Ordinal);
            public int StopIndex;
            public long Spent;
            public int UnitsBought;
            public DateTime StartedUtc;
            public DateTime StopStartedUtc;
            public DateTime FinishedUtc;
            public bool Active;
            public string Status = "Running";
            public string Message = string.Empty;
            public List<StopResult> Results = new List<StopResult>();
            public int[] LineBought = new int[0];
        }

        private readonly EchoEnhancedConfig _config;
        private readonly DirectLlmClient _llm;
        private readonly AutoBuyEngine _autoBuy;
        private readonly AutoExplorer _explorer;
        private readonly object _lock = new object();
        private readonly Dictionary<string, TourDraft> _drafts = new Dictionary<string, TourDraft>(StringComparer.OrdinalIgnoreCase);
        private TourRun _run;
        private GamePlayer _logOwner;

        /// <summary>Shops ECHO has docked at, saved inside the game save (see <see cref="ShopLog"/>).</summary>
        public ShopLog Log { get; } = new ShopLog();

        public ShoppingTourEngine(EchoEnhancedConfig config, DirectLlmClient llm, AutoBuyEngine autoBuy, AutoExplorer explorer)
        {
            _config = config;
            _llm = llm;
            _autoBuy = autoBuy;
            _explorer = explorer;
        }

        private int MaxScoutStops => Math.Max(0, _config.ShoppingTourMaxScoutStops.Value);

        /// <summary>
        /// Plans the tour. With a named budget that is the cap. Without one, plan against spendable credits (credits less
        /// the reserve, under any ceiling), then cap the tour at the planned cost plus the scouting margin, so planned
        /// purchases are never blocked by an arbitrary default while unpreviewed scouting spend stays bounded.
        /// Deterministic for the same catalog and wallet, so the confirm-time re-plan reproduces the fingerprint.
        /// </summary>
        private TourPlan PlanTour(ShoppingTourSpec spec, TourCatalog catalog, List<string> errors)
        {
            if (!spec.CapIsImplicit) return ShoppingTourPlanner.Plan(spec, catalog, errors, MaxScoutStops);

            long ceiling = Math.Max(0L, _config.ShoppingTourCreditCeiling.Value);
            long spendable = Math.Max(0L, catalog.Credits - Math.Max(0L, _config.ShoppingTourMinCreditsReserve.Value));
            if (ceiling > 0L) spendable = Math.Min(spendable, ceiling);
            if (spendable <= 0L)
            {
                errors.Add("No budget was named and you have no spendable credits above ShoppingTours.MinCreditsReserve.");
                return null;
            }
            long margin = Math.Max(0L, _config.ShoppingTourScoutingMargin.Value);

            spec.CreditCap = spendable;
            var plan = ShoppingTourPlanner.Plan(spec, catalog, errors, MaxScoutStops);
            if (plan == null) return null;

            long planned = plan.TotalCost;
            // En-route checks only replace planned purchases at or below their price; only shortfall scouting can add spend.
            int shortfallScouts = plan.ScoutStopCount - plan.EnRouteStopCount;
            long cap = shortfallScouts == 0 ? planned
                : margin > 0L ? Math.Min(spendable, planned + margin)
                : spendable;
            spec.CreditCap = cap;
            plan.CreditCap = cap;
            plan.Warnings.Add(shortfallScouts == 0
                ? $"No budget named: cap is the planned cost, {ShoppingTourSpecParser.Fmt(cap)}."
                : margin > 0L
                    ? $"No budget named: cap is the planned {ShoppingTourSpecParser.Fmt(planned)} plus {ShoppingTourSpecParser.Fmt(cap - planned)} for {shortfallScouts} scouting stop(s), {ShoppingTourSpecParser.Fmt(cap)} in all (ShoppingTours.ScoutingBudget). Name a budget to change it."
                    : $"No budget named: scouting stops may spend up to your {ShoppingTourSpecParser.Fmt(cap)} of spendable credits on matching items. Name a budget (e.g. \"max 5M\") to limit it.");
            return plan;
        }

        private static readonly System.Text.RegularExpressions.Regex JumpsPattern =
            new System.Text.RegularExpressions.Regex(@"\b(\d{1,3})\s*-?\s*jumps?\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

        /// <summary>A jump range typed in the instruction ("20 jump cap", "within 12 jumps"), or null.</summary>
        public static int? JumpsInInstruction(string instruction)
        {
            if (string.IsNullOrEmpty(instruction)) return null;
            var m = JumpsPattern.Match(instruction);
            return m.Success && int.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) ? n : (int?)null;
        }

        /// <summary>"2 scouting" or "1 scouting, 2 on the way" (en-route checks are scouting stops that add no jumps).</summary>
        private static string ScoutText(TourPlan plan)
        {
            int enRoute = plan.EnRouteStopCount;
            int shortfall = plan.ScoutStopCount - enRoute;
            if (enRoute == 0) return $"{shortfall} scouting";
            return shortfall == 0 ? $"{enRoute} on the way" : $"{shortfall} scouting, {enRoute} on the way";
        }

        /// <summary>True while a confirmed tour is driving the autopilot. Other autopilot takeovers stand down.</summary>
        public bool IsTourActive
        {
            get { lock (_lock) { return _run != null && _run.Active; } }
        }

        // ------------------------------------------------------------------ HTTP: parse (preview)

        /// <summary>POST /api/enhanced/nl/tour/parse — runs on the HTTP thread; game reads hop to the main thread.</summary>
        public string ParseTourJson(string rawBody)
        {
            try
            {
                if (!_config.ShoppingToursEnabled.Value) return Fail("Shopping tours are disabled (ShoppingTours.Enabled = false).");

                JsonValue reqVal = string.IsNullOrWhiteSpace(rawBody) ? JsonValue.Null : JsonValue.Parse(rawBody);
                if (!reqVal.IsJsonObject) return Fail("Expected JSON object body.");
                var req = reqVal.AsJsonObject;

                string instruction = req["instruction"].IsString ? req["instruction"].AsString.Trim() : string.Empty;
                if (string.IsNullOrWhiteSpace(instruction)) return Fail("Missing 'instruction' field.");
                if (instruction.Length > 600) return Fail("Instruction is too long (600 characters max).");
                string source = req["source"].IsString ? Clip(req["source"].AsString.Trim(), 20) : "Web UI";

                var limits = new ShoppingTourLimits
                {
                    MaxCreditCap = Math.Max(0L, _config.ShoppingTourCreditCeiling.Value),
                    MaxJumps = Math.Max(0, _config.ShoppingTourMaxJumpsLimit.Value),
                    DefaultJumps = Math.Max(0, _config.ShoppingTourMaxJumps.Value)
                };
                if (!req["creditCap"].IsNull)
                {
                    if (!req["creditCap"].IsNumber || req["creditCap"].AsNumber <= 0 || double.IsNaN(req["creditCap"].AsNumber))
                        return Fail("'creditCap' must be a positive number.");
                    long cap = (long)Math.Min(req["creditCap"].AsNumber, 1e15);
                    string capError = ShoppingTourSpecParser.ValidateRequestedCreditCap(cap, limits.MaxCreditCap);
                    if (capError != null) return Fail(capError);
                    limits.RequestedCreditCap = cap;
                }
                if (!req["maxJumps"].IsNull)
                {
                    if (!req["maxJumps"].IsNumber || req["maxJumps"].AsNumber < 0) return Fail("'maxJumps' must be zero or more.");
                    limits.RequestedMaxJumps = (int)Math.Min(req["maxJumps"].AsNumber, 100);
                }

                if (!_llm.IsConfigured(out _, out _, out string modelName, out string cfgErr))
                {
                    return Fail($"No LLM provider configured. {cfgErr}");
                }

                // "search 20 jumps" in the instruction is an explicit limit too; don't rely on the model to copy it.
                if (!limits.RequestedMaxJumps.HasValue)
                {
                    int? typed = JumpsInInstruction(instruction);
                    if (typed.HasValue) limits.RequestedMaxJumps = typed.Value;
                }
                // An explicit jump limit bounds the catalog before it is sent to the model.
                int catalogJumps = Math.Min(limits.RequestedMaxJumps ?? limits.DefaultJumps ?? limits.MaxJumps, limits.MaxJumps);
                string catalogError = null;
                string startSystemId = null;
                GamePlayer player = null;
                TourCatalog catalog = EchoMonitor.Plugin.RunOnMainThread(() =>
                {
                    player = GamePlayer.current;
                    startSystemId = SystemMapData.current?.guid;
                    return BuildCatalog(catalogJumps, out catalogError);
                }, 10000);
                if (catalog == null) return Fail(catalogError ?? "Could not read the shop catalog.");

                // 2. Ask the model for the shopping list only.
                string userPrompt = new StringBuilder()
                    .Append("Instruction: ").Append(instruction).Append('\n')
                    .Append(limits.RequestedCreditCap.HasValue ? $"The user set a credit cap of {limits.RequestedCreditCap.Value} credits.\n" : string.Empty)
                    .Append("\nShop catalog (stations ECHO can reach; items from shops it has logged this restock, plus names seen on earlier visits):\n")
                    .Append(BuildPromptCatalog(catalog))
                    .ToString();
                var llmRes = _llm.Complete(SystemPrompt, userPrompt);
                if (!llmRes.Ok) return Fail(llmRes.Error);

                // 3. Untrusted output: strict schema, then known items/stations, then the deterministic planner.
                string jsonCandidate = ExtractJsonObject(llmRes.Content);
                JsonValue parsed;
                try { parsed = string.IsNullOrEmpty(jsonCandidate) ? JsonValue.Null : JsonValue.Parse(jsonCandidate); }
                catch { parsed = JsonValue.Null; }
                if (!parsed.IsJsonObject)
                {
                    return new JsonObject
                    {
                        { "ok", false },
                        { "error", "The LLM did not return a valid shopping-tour JSON object. Nothing was planned." },
                        { "rawResponse", Clip(llmRes.Content ?? string.Empty, 1500) }
                    }.ToString();
                }

                var errors = new List<string>();
                var spec = ShoppingTourSpecParser.Parse(parsed.AsJsonObject, limits, errors, instruction);
                if (spec != null && spec.MaxJumps > catalogJumps)
                {
                    // The model read a wider range from the instruction than the catalog covered: re-read the shops.
                    int wider = spec.MaxJumps;
                    var widerCatalog = EchoMonitor.Plugin.RunOnMainThread(() =>
                        ReferenceEquals(GamePlayer.current, player) && SystemMapData.current?.guid == startSystemId
                            ? BuildCatalog(wider, out catalogError) : null, 10000);
                    if (widerCatalog == null) return Fail(catalogError ?? "The game state changed while planning. Try again.");
                    catalog = widerCatalog;
                }
                TourPlan plan = spec != null ? PlanTour(spec, catalog, errors) : null;
                if (spec == null || plan == null || errors.Count > 0)
                {
                    // Keep the parser's notes (such as a clamped jump limit): they often explain the rejection.
                    if (spec != null) foreach (var w in spec.Warnings) if (!errors.Contains(w)) errors.Add("Note: " + w);
                    Plugin.Log?.LogInfo($"[ShoppingTour] Rejected ({source}, {modelName}): {string.Join(" | ", errors)}");
                    return FailList("The shopping tour was rejected. Nothing was planned.", errors, parsed.AsJsonObject);
                }

                var draft = new TourDraft
                {
                    Id = Guid.NewGuid().ToString("N").Substring(0, 8),
                    Instruction = instruction,
                    Source = source,
                    Spec = spec,
                    Plan = plan,
                    StartSystemId = startSystemId,
                    Player = player,
                    CreatedUtc = DateTime.UtcNow
                };
                lock (_lock)
                {
                    PruneExpiredLocked();
                    _drafts[draft.Id] = draft;
                }

                Plugin.Log?.LogInfo($"[ShoppingTour] Draft {draft.Id} ({source}, {modelName}): {plan.Stops.Count} stop(s) ({ScoutText(plan)}), {plan.TotalUnits} unit(s), {plan.TotalCost:N0} / {spec.CreditCap:N0} cr cap.");
                foreach (var l in spec.Lines) Plugin.Log?.LogInfo($"[ShoppingTour]   line '{l.Label}' x{l.Quantity}: {l.RuleJson}");
                foreach (var w in plan.Warnings) Plugin.Log?.LogInfo($"[ShoppingTour]   note: {w}");
                return DraftJson(draft, catalog.Credits).ToString();
            }
            catch (TimeoutException)
            {
                return Fail("The game did not respond in time (main thread busy). Try again.");
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogError($"[ShoppingTour] Parse failed: {ex}");
                return Fail($"Failed to parse shopping tour: {ex.Message}");
            }
        }

        // ------------------------------------------------------------------ HTTP: confirm / cancel / abort / status

        public string ConfirmTourJson(string rawBody)
        {
            string draftId = ReadDraftId(rawBody);
            if (string.IsNullOrWhiteSpace(draftId)) return Fail("Missing 'draftId'.");
            try
            {
                return EchoMonitor.Plugin.RunOnMainThread(() => ConfirmOnMainThread(draftId), 10000);
            }
            catch (EchoMonitor.MainThreadIndeterminateException)
            {
                return Fail("The game is still starting the tour; check the tour status before confirming again.");
            }
            catch (TimeoutException)
            {
                return Fail("The game did not respond in time (main thread busy). The tour was not started.");
            }
            catch (Exception ex)
            {
                return Fail(ex.Message);
            }
        }

        public string CancelTourJson(string rawBody)
        {
            string draftId = ReadDraftId(rawBody);
            if (string.IsNullOrWhiteSpace(draftId)) return Fail("Missing 'draftId'.");
            bool removed;
            lock (_lock) { removed = _drafts.Remove(draftId); }
            return new JsonObject
            {
                { "ok", true },
                { "removed", removed },
                { "message", removed ? $"Discarded shopping tour draft '{draftId}'." : $"Draft '{draftId}' was already cleared." }
            }.ToString();
        }

        public string AbortTourJson(string reason)
        {
            try
            {
                return EchoMonitor.Plugin.RunOnMainThread(() =>
                {
                    bool active;
                    lock (_lock) { active = _run != null && _run.Active; }
                    if (!active) return new JsonObject { { "ok", true }, { "message", "No shopping tour is running." } }.ToString();
                    Finish("Aborted", reason);
                    return new JsonObject { { "ok", true }, { "message", "Shopping tour aborted. Purchases already made are kept." }, { "tour", RunJson() } }.ToString();
                }, 5000);
            }
            catch (Exception ex)
            {
                return Fail(ex.Message);
            }
        }

        public JsonObject GetStatusObject()
        {
            int pending;
            lock (_lock)
            {
                PruneExpiredLocked();
                pending = _drafts.Count;
            }
            bool llmOk = _llm.IsConfigured(out _, out _, out string model, out _);
            return new JsonObject
            {
                { "enabled", _config.ShoppingToursEnabled.Value },
                { "llmConfigured", llmOk },
                { "model", model ?? string.Empty },
                { "maxCreditCap", (double)Math.Max(0L, _config.ShoppingTourCreditCeiling.Value) },
                { "scoutingMargin", (double)Math.Max(0L, _config.ShoppingTourScoutingMargin.Value) },
                { "maxJumps", _config.ShoppingTourMaxJumps.Value },
                { "maxJumpsLimit", _config.ShoppingTourMaxJumpsLimit.Value },
                { "pendingDrafts", pending },
                { "active", IsTourActive },
                { "tour", RunJson() }
            };
        }

        public string GetStatusJson() => new JsonObject { { "ok", true }, { "shoppingTour", GetStatusObject() } }.ToString();

        private string ConfirmOnMainThread(string draftId)
        {
            TourDraft draft;
            lock (_lock)
            {
                PruneExpiredLocked();
                if (!_drafts.TryGetValue(draftId, out draft)) return Fail($"Shopping tour draft '{draftId}' was not found or expired ({DraftTtlMinutes} min). Parse the instruction again.");
                // Single use: a rejected confirm also discards the draft, so a stale preview can never be retried.
                _drafts.Remove(draftId);
                if (_run != null && _run.Active) return Fail("Another shopping tour is already running. Abort it first.");
            }

            if (!_config.ShoppingToursEnabled.Value) return Fail("Shopping tours are disabled (ShoppingTours.Enabled = false).");

            var gp = GamePlayer.current;
            if (gp == null || SystemMapData.current == null) return Fail("No game is loaded.");
            if (!ReferenceEquals(gp, draft.Player)) return Fail("The loaded save changed since the preview. Parse the instruction again.");
            if (!string.Equals(SystemMapData.current.guid, draft.StartSystemId, StringComparison.Ordinal))
                return Fail("You moved to another system since the preview, so the route is stale. Parse the instruction again.");
            if (_explorer != null && _explorer.IsDedicatedRunActive) return Fail("A Dedicated Exploration Run is active. Stop it before starting a shopping tour.");

            // Re-plan from live shop data; refuse unless it is exactly the tour the user saw.
            var catalog = BuildCatalog(draft.Spec.MaxJumps, out string catalogError, out var stationRefs);
            if (catalog == null) return Fail(catalogError ?? "Could not read the shop catalog.");
            var errors = new List<string>();
            var livePlan = PlanTour(draft.Spec, catalog, errors);
            if (livePlan == null || errors.Count > 0)
                return FailList("The shopping tour is no longer valid. Nothing was started.", errors, null);
            // A named budget must match exactly. Without one the cap tracks live spendable credits (income ticks between
            // preview and confirm), so only the route, items, quantities and prices must match.
            string liveFp = draft.Spec.CapIsImplicit ? livePlan.RouteFingerprint : livePlan.Fingerprint;
            string draftFp = draft.Spec.CapIsImplicit ? draft.Plan.RouteFingerprint : draft.Plan.Fingerprint;
            if (!string.Equals(liveFp, draftFp, StringComparison.Ordinal))
            {
                Plugin.Log?.LogInfo($"[ShoppingTour] Confirm {draft.Id} rejected: plan changed.\n  preview: {draftFp}\n  now:     {liveFp}");
                return Fail("Shop stock, prices or reachability changed since the preview. Nothing was started; parse the instruction again for a fresh preview.");
            }
            if (livePlan.TotalCost > draft.Spec.CreditCap) return Fail("Planned cost is over the credit cap. Nothing was started.");

            if (gp.autopilotSettings?.noTravel == true)
                return Fail("ECHO 'No Travel' is enabled in-game. Disable it before starting a shopping tour.");

            var run = new TourRun
            {
                LineBought = new int[draft.Spec.Lines.Count],
                Id = draft.Id,
                Summary = draft.Spec.Summary,
                Source = draft.Source,
                Spec = draft.Spec,
                Plan = livePlan,
                Player = gp,
                StartedUtc = DateTime.UtcNow,
                StopStartedUtc = DateTime.UtcNow,
                Active = true,
                Message = $"Heading to {livePlan.Stops[0].Station.Name}."
            };
            foreach (var stop in livePlan.Stops)
            {
                if (stationRefs.TryGetValue(stop.Station.Id, out var st)) run.Stations[stop.Station.Id] = st;
            }
            lock (_lock) { _run = run; }

            if (!gp.autoPlay) gp.autoPlay = true;
            try
            {
                IdleManager.DelayIdleActivities(0f);
                IdleManager.ForceImmediateActivityCheck();
            }
            catch { }

            Plugin.Log?.LogInfo($"[ShoppingTour] Tour {run.Id} confirmed: {livePlan.Stops.Count} stop(s), up to {livePlan.TotalCost:N0} cr (cap {draft.Spec.CreditCap:N0}).");
            return new JsonObject
            {
                { "ok", true },
                { "message", livePlan.ScoutStopCount > 0
                    ? $"Shopping tour started: {livePlan.Stops.Count} stop(s) ({ScoutText(livePlan)}), {livePlan.TotalJumps} jump(s), {ShoppingTourSpecParser.Fmt(livePlan.TotalCost)} planned, never over the {ShoppingTourSpecParser.Fmt(draft.Spec.CreditCap)} cap."
                    : $"Shopping tour started: {livePlan.Stops.Count} stop(s), {livePlan.TotalJumps} jump(s), up to {ShoppingTourSpecParser.Fmt(livePlan.TotalCost)} (cap {ShoppingTourSpecParser.Fmt(draft.Spec.CreditCap)})." },
                { "tour", RunJson() }
            }.ToString();
        }

        // ------------------------------------------------------------------ main-thread execution

        /// <summary>Called every frame from Plugin.Update.</summary>
        public void Tick()
        {
            TourRun run;
            lock (_lock) { run = _run; }
            if (run == null || !run.Active) return;

            var gp = GamePlayer.current;
            if (gp == null || !ReferenceEquals(gp, run.Player))
            {
                Finish("Aborted", "The game session ended.");
                return;
            }
            if (!gp.autoPlay)
            {
                Finish("Aborted", "ECHO was turned off.");
            }
        }

        /// <summary>
        /// Harmony prefix hook for IdleManager.FindActivity. Returns true when the tour consumed this autopilot cycle
        /// (skip the original); false lets normal ECHO behaviour run.
        /// </summary>
        public bool TryHandleIdleCycle(IdleManager mgr)
        {
            TourRun run;
            lock (_lock) { run = _run; }
            if (run == null || !run.Active) return false;

            var gp = GamePlayer.current;
            if (gp == null || !ReferenceEquals(gp, run.Player) || !gp.autoPlay) return false;

            if (gp.autopilotSettings != null && gp.autopilotSettings.noTravel)
            {
                Finish("Aborted", "ECHO 'No Travel' was enabled.");
                return false;
            }

            Invoke(mgr, SetActivityDelayMethod);

            // Scouting stops only matter while something is still missing and credits remain under the cap; planned stops
            // only while one of their lines is (an en-route check may already have bought it).
            while (run.StopIndex < run.Plan.Stops.Count && !StopStillUseful(run, run.Plan.Stops[run.StopIndex]))
            {
                Plugin.Log?.LogInfo($"[ShoppingTour] Skipping stop {run.Plan.Stops[run.StopIndex].Station.Name}: nothing it could fill is still missing.");
                run.StopIndex++;
                run.StopStartedUtc = DateTime.UtcNow;
            }
            if (run.StopIndex >= run.Plan.Stops.Count)
            {
                Finish("Completed", CompletionMessage(run));
                return false;
            }

            var stop = run.Plan.Stops[run.StopIndex];
            string stationName = stop.Station.Name;
            double timeoutMin = Math.Max(1.0, _config.ShoppingTourStopTimeoutMinutes.Value);
            if ((DateTime.UtcNow - run.StopStartedUtc).TotalMinutes > timeoutMin)
            {
                Finish("Aborted", $"Could not reach and dock at {stationName} within {timeoutMin:0} minutes.");
                return false;
            }

            if (!run.Stations.TryGetValue(stop.Station.Id, out var station) || station == null)
            {
                Finish("Aborted", $"Station {stationName} is no longer available.");
                return false;
            }

            var interior = SpaceStationInterior.instance;
            if (interior != null && ReferenceEquals(interior.spacestation, station))
            {
                ObserveDockedStation(station);
                ExecuteStop(gp, run, stop, station);
                run.StopIndex++;
                while (run.StopIndex < run.Plan.Stops.Count && !StopStillUseful(run, run.Plan.Stops[run.StopIndex]))
                {
                    Plugin.Log?.LogInfo($"[ShoppingTour] Skipping stop {run.Plan.Stops[run.StopIndex].Station.Name}: nothing it could fill is still missing.");
                    run.StopIndex++;
                }
                if (run.StopIndex >= run.Plan.Stops.Count)
                {
                    Finish("Completed", CompletionMessage(run));
                    return false; // hand this cycle straight back to ECHO
                }
                run.StopStartedUtc = DateTime.UtcNow;
                run.Message = $"Heading to {run.Plan.Stops[run.StopIndex].Station.Name}.";
                return true;
            }

            var travel = Singleton<TravelManager>.Instance;
            if (travel == null) return true;
            if (travel.TravelActive() || gp.waypoints.Count > 0) return true; // en route; keep ECHO from re-routing

            // Never pull the ship out of a running dungeon/boarding operation; ECHO handles those first.
            var dungeons = Singleton<DungeonManager>.Instance;
            if ((object)dungeons != null && dungeons.HasAnyActiveOperation) return false;

            if (!TravelManager.IsSafeStation(station))
            {
                Finish("Aborted", $"{stationName} is no longer safe to dock at.");
                return false;
            }

            if (ReferenceEquals(MapPointOfInterest.current, station))
            {
                var ship = GameplayManager.Instance?.spaceShip;
                if (ship != null && !station.DockingAvailableFor(ship))
                {
                    Finish("Aborted", $"Docking is not available at {stationName}.");
                    return false;
                }
                run.Message = $"Docking at {stationName}.";
                Invoke(mgr, RequestDockingMethod);
                return true;
            }

            if (!travel.CanWeTravel(station))
            {
                run.Message = $"Waiting to travel to {stationName}.";
                return true; // transient (jump tunnel, repairs); the stop timeout ends the tour if it persists
            }

            // Same preparation the autopilot does before it leaves a point of interest.
            var activeShip = GameplayManager.Instance?.spaceShip;
            if (activeShip != null) Invoke(mgr, SetIdleCombatModeMethod, activeShip, false);
            if (Invoke(mgr, TryLootBeforeLeavingMethod) is bool looting && looting) return true;

            run.Message = $"Traveling to {stationName} ({stop.Station.SystemName}).";
            Invoke(mgr, TravelToPoiMethod, station, $"Shopping tour: heading to {stationName}", Array.Empty<object>());
            Plugin.Log?.LogInfo($"[ShoppingTour] Stop {run.StopIndex + 1}/{run.Plan.Stops.Count}: traveling to {stationName}.");
            return true;
        }

        /// <summary>
        /// At a docked stop: first the previewed purchases (same item, rarity and level, at no more than the previewed
        /// price), then anything still missing that this stop is meant to cover, from whatever matching stock the shops
        /// hold now (scouting stops, or a logged shop that restocked on the way). Never past the credit cap or reserve.
        /// </summary>
        private void ExecuteStop(GamePlayer gp, TourRun run, PlannedStop stop, SpaceStation station)
        {
            long reserve = Math.Max(0L, _config.ShoppingTourMinCreditsReserve.Value);
            long cap = run.Spec.CreditCap;
            bool docked = ReferenceEquals(MapPointOfInterest.current, station);

            foreach (var p in stop.Purchases)
            {
                var result = new StopResult
                {
                    StationName = stop.Station.Name,
                    Label = p.Label,
                    DisplayName = p.DisplayName,
                    Planned = p.Quantity
                };
                var line = run.Spec.Lines[p.LineIndex];
                string stopReason = null;
                string skip = null;
                // Units an earlier en-route check already bought for this line are not bought again.
                int want = Math.Min(p.Quantity, LineNeed(run, p.LineIndex));
                if (want <= 0)
                {
                    result.Note = "already bought on the way";
                    lock (_lock) { run.Results.Add(result); }
                    Plugin.Log?.LogInfo($"[ShoppingTour] {stop.Station.Name}: skipped {p.DisplayName}, already bought on the way.");
                    continue;
                }

                foreach (var (_, entry) in ShopEntries(station, p.Facility))
                {
                    if (result.Bought >= want || stopReason != null) break;
                    if (entry?.item == null || entry.count <= 0 || entry.costItem != null) continue;
                    // Generated items have a null catalog id (stored as ""); name, rarity and level below tell them apart.
                    if (!string.Equals(entry.item.identifier ?? string.Empty, p.ItemId, StringComparison.Ordinal)) continue;
                    // The game charges entry.cost, which applies the discount of the station the player is at.
                    long unitCost = docked ? entry.cost : StationUnitPrice(entry, station);
                    if (unitCost <= 0L || unitCost > p.UnitCost)
                    {
                        skip = $"price is {unitCost:N0} cr, previewed {p.UnitCost:N0} cr";
                        continue;
                    }

                    var snap = ModuleInspector.Inspect(entry.item);
                    if (!string.Equals(snap.DisplayName, p.DisplayName, StringComparison.Ordinal)
                        || !string.Equals(snap.Rarity.ToString(), p.Rarity, StringComparison.Ordinal)
                        || snap.ItemLevel != p.ItemLevel)
                    {
                        skip = $"listing is now {snap.DisplayName} {snap.Rarity} L{snap.ItemLevel}";
                        continue;
                    }
                    if (_autoBuy.IsBlueprintAlreadyKnown(gp, entry.item) is not bool knownBp) { skip = "blueprint state unknown"; continue; }
                    if (!line.Rule.Matches(snap, unitCost, knownBp)) { skip = "no longer matches the request filters"; continue; }

                    stopReason = BuyUnits(gp, run, station, entry, unitCost, want, p.LineIndex, reserve, cap, result);
                }

                if (result.Bought < want && stopReason == null)
                    stopReason = skip != null ? "skipped: " + skip : "no longer in this station's stock";
                result.Note = stopReason ?? string.Empty;
                lock (_lock) { run.Results.Add(result); }
                Plugin.Log?.LogInfo($"[ShoppingTour] {stop.Station.Name}: bought {result.Bought}/{p.Quantity} {p.DisplayName} for {result.Spent:N0} cr{(string.IsNullOrEmpty(result.Note) ? "" : " (" + result.Note + ")")}.");
            }

            BuyMissingHere(gp, run, stop, station, docked, reserve, cap);

            try { Behaviour.UI.Side_Menu.SidePanel.instance?.RefreshIfOpen(); } catch { }
        }

        /// <summary>Buys up to <paramref name="want"/> units of one entry. Returns why it stopped early, or null.</summary>
        private string BuyUnits(GamePlayer gp, TourRun run, SpaceStation station, Inventory.InventoryItem entry, long unitCost,
            int want, int lineIndex, long reserve, long cap, StopResult result)
        {
            while (result.Bought < want && entry.count > 0)
            {
                if (run.Spent + unitCost > cap) return "credit cap reached";
                if (gp.credits - unitCost < reserve) return "credit reserve reached";
                if (!AutoBuyEngine.CanPurchaseStoreEntry(gp, station, entry, reserve)) return "cannot afford or not allowed";
                if (!AutoBuyEngine.ExecuteStoreBuy(gp, station, entry, unitCost)) return "Armory and cargo are full";
                result.Bought++;
                result.Spent += unitCost;
                run.Spent += unitCost;
                run.UnitsBought++;
                if (lineIndex >= 0 && lineIndex < run.LineBought.Length) run.LineBought[lineIndex]++;
            }
            return null;
        }

        /// <summary>Units of a line still wanted that no later stop has planned to buy.</summary>
        private static int OpenUnits(TourRun run, int lineIndex)
        {
            int planned = 0;
            for (int i = run.StopIndex + 1; i < run.Plan.Stops.Count; i++)
            {
                foreach (var p in run.Plan.Stops[i].Purchases) if (p.LineIndex == lineIndex) planned += p.Quantity;
            }
            int bought = lineIndex < run.LineBought.Length ? run.LineBought[lineIndex] : 0;
            return Math.Max(0, run.Spec.Lines[lineIndex].Quantity - bought - planned);
        }

        /// <summary>Units of a line still wanted, ignoring what later stops planned (en-route checks may replace those).</summary>
        private static int LineNeed(TourRun run, int lineIndex)
        {
            int bought = lineIndex < run.LineBought.Length ? run.LineBought[lineIndex] : 0;
            return Math.Max(0, run.Spec.Lines[lineIndex].Quantity - bought);
        }

        /// <summary>Units this stop may still buy for a line: everything still needed on the way, else what no later stop planned.</summary>
        private static int StopOpenUnits(TourRun run, PlannedStop stop, int lineIndex)
            => stop.EnRoute ? LineNeed(run, lineIndex) : OpenUnits(run, lineIndex);

        private static bool StopStillUseful(TourRun run, PlannedStop stop)
        {
            if (!stop.IsScout)
            {
                foreach (var p in stop.Purchases) if (LineNeed(run, p.LineIndex) > 0) return true;
                return false;
            }
            if (run.Spent >= run.Spec.CreditCap) return false;
            foreach (int li in stop.ScoutLines) if (StopOpenUnits(run, stop, li) > 0) return true;
            return false;
        }

        /// <summary>
        /// Fills open lines from the stock this stop's shops hold right now: every line for a scouting stop, and the lines
        /// of the previewed purchases for a planned stop (covers a shop that restocked on the way). Cheapest first.
        /// </summary>
        private void BuyMissingHere(GamePlayer gp, TourRun run, PlannedStop stop, SpaceStation station, bool docked, long reserve, long cap)
        {
            var lines = new List<int>(stop.IsScout ? stop.ScoutLines : new List<int>());
            if (!stop.IsScout)
            {
                foreach (var p in stop.Purchases) if (!lines.Contains(p.LineIndex)) lines.Add(p.LineIndex);
            }
            Faction faction = station.faction;

            foreach (int li in lines)
            {
                int open = StopOpenUnits(run, stop, li);
                if (open <= 0) continue;
                var line = run.Spec.Lines[li];
                // On the way, buy only at or below the price planned further along; otherwise keep the planned stop.
                long priceLimit = stop.EnRoute && stop.MaxUnitPrice.TryGetValue(li, out long lim) ? lim : long.MaxValue;

                var candidates = new List<(Inventory.InventoryItem Entry, long Cost, ModuleSnapshot Snap)>();
                foreach (var (_, entry) in ShopEntries(station, null))
                {
                    if (entry?.item == null || entry.count <= 0 || entry.costItem != null) continue;
                    if (faction != null && !entry.item.EnoughRepWithFaction(faction)) continue;
                    if (entry.item.shopItemData != null && gp.level < entry.item.shopItemData.levelRequirement) continue;
                    long unitCost = docked ? entry.cost : StationUnitPrice(entry, station);
                    if (unitCost <= 0L || unitCost > priceLimit) continue;
                    var snap = ModuleInspector.Inspect(entry.item);
                    if (_autoBuy.IsBlueprintAlreadyKnown(gp, entry.item) is not bool knownBp) continue;
                    if (!line.Rule.Matches(snap, unitCost, knownBp)) continue;
                    candidates.Add((entry, unitCost, snap));
                }
                if (candidates.Count == 0)
                {
                    if (stop.IsScout) Plugin.Log?.LogInfo($"[ShoppingTour] {stop.Station.Name}: scouted, no {line.Label} in stock{(priceLimit != long.MaxValue ? $" at or below {priceLimit:N0} cr" : string.Empty)}.");
                    continue;
                }
                candidates.Sort((a, b) => a.Cost.CompareTo(b.Cost));

                foreach (var c in candidates)
                {
                    open = StopOpenUnits(run, stop, li);
                    if (open <= 0) break;
                    var result = new StopResult
                    {
                        StationName = stop.Station.Name,
                        Label = line.Label,
                        DisplayName = c.Snap.DisplayName,
                        Planned = 0
                    };
                    string reason = BuyUnits(gp, run, station, c.Entry, c.Cost, open, li, reserve, cap, result);
                    if (result.Bought == 0 && reason == null) continue;
                    result.Note = (stop.EnRoute ? "found on the way" : stop.IsScout ? "found while scouting" : "replacement after restock") + (reason != null ? "; " + reason : string.Empty);
                    lock (_lock) { run.Results.Add(result); }
                    Plugin.Log?.LogInfo($"[ShoppingTour] {stop.Station.Name}: bought {result.Bought} {c.Snap.DisplayName} for {result.Spent:N0} cr ({result.Note}).");
                    if (reason != null) break;
                }
            }
        }

        private static string CompletionMessage(TourRun run)
        {
            var missing = new List<string>();
            for (int i = 0; i < run.Spec.Lines.Count; i++)
            {
                int bought = i < run.LineBought.Length ? run.LineBought[i] : 0;
                if (bought < run.Spec.Lines[i].Quantity) missing.Add($"{run.Spec.Lines[i].Label} {bought}/{run.Spec.Lines[i].Quantity}");
            }
            string msg = $"Bought {run.UnitsBought} item(s) for {ShoppingTourSpecParser.Fmt(run.Spent)}.";
            return missing.Count == 0 ? msg : msg + " Not found: " + string.Join(", ", missing) + ".";
        }

        // ------------------------------------------------------------------ shop log

        private void EnsureLogOwner(GamePlayer gp)
        {
            if (gp == null || ReferenceEquals(gp, _logOwner)) return;
            if (_logOwner != null) Log.Clear(); // a new game started without passing through a save load
            _logOwner = gp;
        }

        /// <summary>Save-load hook: the log saved with this player (empty for saves made before the shop log).</summary>
        public void OnPlayerLoaded(GamePlayer gp, JsonValue saved)
        {
            _logOwner = gp;
            Log.LoadJson(saved);
            Plugin.Log?.LogInfo($"[ShoppingTour] Shop log loaded: {Log.Count} station(s).");
        }

        /// <summary>Save hook: the log to store with this player, or null when it belongs to another session.</summary>
        public JsonObject LogJsonFor(GamePlayer gp)
            => gp != null && ReferenceEquals(gp, _logOwner) ? Log.ToJson() : null;

        /// <summary>Called every frame while docked; cheap unless this is the station's first dock in its restock epoch.</summary>
        public void ObserveDockedStation(SpaceStation st)
        {
            var gp = GamePlayer.current;
            if (gp == null || st == null || string.IsNullOrEmpty(st.guid) || st.shopRefreshTime < 0f) return;
            EnsureLogOwner(gp);
            var existing = Log.Get(st.guid);
            if (existing != null && Math.Abs(existing.Epoch - st.shopRefreshTime) <= 0.5) return;

            var sightings = new List<TourSighting>();
            foreach (var (_, entry) in ShopEntries(st, null))
            {
                if (entry?.item == null) continue;
                try
                {
                    var snap = ModuleInspector.Inspect(entry.item);
                    sightings.Add(new TourSighting { Category = snap.Category, DisplayName = snap.DisplayName, Identifier = snap.Identifier ?? string.Empty });
                }
                catch { }
            }
            if (sightings.Count == 0) return; // shops not materialised yet; try again next frame
            if (Log.Observe(st.guid, TranslateIfNeeded(st.name), st.shopRefreshTime, gp.elapsedTime, sightings))
                Plugin.Log?.LogInfo($"[ShoppingTour] Logged {TranslateIfNeeded(st.name)}: {sightings.Count} listing(s), valid until its next restock.");
        }

        private static readonly string[] ShopFacilities =
            { "GeneralShop", "MiningShop", "SalvageShop", "BountyShop", "PatrolShop", "IndustryShop", "ConquestShop", "UmbralShop" };

        private static ShopInventory ShopFor(SpaceStation st, string facility)
        {
            switch (facility)
            {
                case "GeneralShop": return st.generalShopInventory;
                case "MiningShop": return st.miningShopInventory;
                case "SalvageShop": return st.salvageShopInventory;
                case "BountyShop": return st.bountyShopInventory;
                case "PatrolShop": return st.patrolShopInventory;
                case "IndustryShop": return st.industryShopInventory;
                case "ConquestShop": return st.conquestShopInventory;
                case "UmbralShop": return st.umbralShopInventory;
                default: return null;
            }
        }

        /// <summary>Every entry of every shop at the station (or just <paramref name="facility"/>), as a stable copy.</summary>
        private static List<(string Facility, Inventory.InventoryItem Entry)> ShopEntries(SpaceStation st, string facility)
        {
            var list = new List<(string, Inventory.InventoryItem)>();
            foreach (string f in ShopFacilities)
            {
                if (!string.IsNullOrEmpty(facility) && !string.Equals(f, facility, StringComparison.Ordinal)) continue;
                var shop = ShopFor(st, f);
                if (shop?.items == null) continue;
                foreach (var e in shop.items) list.Add((f, e));
            }
            return list;
        }

        private void Finish(string status, string message)
        {
            TourRun run;
            lock (_lock)
            {
                run = _run;
                if (run == null || !run.Active) return;
                run.Active = false;
                run.Status = status;
                run.Message = message;
                run.FinishedUtc = DateTime.UtcNow;
            }

            Plugin.Log?.LogInfo($"[ShoppingTour] Tour {run.Id} {status.ToLowerInvariant()}: {message} Spent {run.Spent:N0} / {run.Spec.CreditCap:N0} cr.");
            if (_config.ShoppingTourDiscordAlert.Value)
            {
                try
                {
                    var payload = RunJson();
                    payload["kind"] = "shoppingtour";
                    EchoMonitor.Plugin.BroadcastSseEvent("enhanced_alert", payload.ToString());
                }
                catch (Exception ex)
                {
                    Plugin.Log?.LogDebug($"[ShoppingTour] Failed to broadcast alert: {ex.Message}");
                }
            }
        }

        // ------------------------------------------------------------------ catalog

        private TourCatalog BuildCatalog(int maxJumps, out string error)
            => BuildCatalog(maxJumps, out error, out _);

        /// <summary>Main thread only. Friendly, safe, dockable stations with a shop, within <paramref name="maxJumps"/>.</summary>
        private TourCatalog BuildCatalog(int maxJumps, out string error, out Dictionary<string, SpaceStation> stationRefs)
        {
            error = null;
            stationRefs = new Dictionary<string, SpaceStation>(StringComparer.Ordinal);
            var gp = GamePlayer.current;
            var start = SystemMapData.current;
            if (gp == null || start == null)
            {
                error = "No game is loaded.";
                return null;
            }
            EnsureLogOwner(gp);

            var depth = Bfs(start, maxJumps);
            var catalog = new TourCatalog
            {
                StartSystemId = start.guid ?? string.Empty,
                StartSystemName = TranslateIfNeeded(start.name),
                CurrentStationId = (MapPointOfInterest.current as SpaceStation)?.guid ?? string.Empty,
                Credits = gp.credits
            };

            var ship = GameplayManager.Instance?.spaceShip;
            foreach (var kv in depth)
            {
                var sys = kv.Key;
                if (sys?.pointsOfInterest == null) continue;
                foreach (var poi in sys.pointsOfInterest)
                {
                    if (!(poi is SpaceStation st) || st.hidden || st is IndustryStation) continue;
                    if (string.IsNullOrEmpty(st.guid) || stationRefs.ContainsKey(st.guid)) continue;
                    if (st.shopInventory == null) continue; // no shop facility at all
                    if (!TravelManager.IsSafeStation(st)) continue;
                    if (ship != null && !st.DockingAvailableFor(ship)) continue;

                    bool tradingGuild = st.faction == Faction.tradingGuild;
                    bool hasBlueprintShop = st.generalShopInventory != null || st.miningShopInventory != null || st.salvageShopInventory != null;
                    var logEntry = Log.Get(st.guid);
                    var ts = new TourStation
                    {
                        Id = st.guid,
                        Name = TranslateIfNeeded(st.name),
                        SystemId = sys.guid ?? string.Empty,
                        SystemName = TranslateIfNeeded(sys.name),
                        JumpsFromStart = kv.Value,
                        // Only stock ECHO saw this restock epoch counts; anything else is a scouting candidate.
                        Logged = ShopLog.IsCurrent(logEntry, st.shopRefreshTime, gp.elapsedTime, SpaceStation.ShopRefreshInterval),
                        CanSellCreditBlueprints = hasBlueprintShop && (st.forge != null || tradingGuild),
                        CanSellShipBlueprintPieces = tradingGuild && st.generalShopInventory != null,
                        ProfileKnown = true,
                        Level = st.level,
                        Guild = GuildOf(st.faction),
                        HasGeneralShop = st.generalShopInventory != null,
                        HasMiningShop = st.miningShopInventory != null,
                        HasSalvageShop = st.salvageShopInventory != null,
                        Sightings = logEntry?.Sightings != null ? new List<TourSighting>(logEntry.Sightings) : new List<TourSighting>()
                    };
                    if (ts.Logged)
                    {
                        // Same epoch as the logged dock, so this only materialises the saved stock; it never restocks.
                        st.EnsureShopsInitialized();
                        AddOffers(gp, st, ts);
                        ts.StockMayRefresh = st.shopRefreshTime + SpaceStation.ShopRefreshInterval - gp.elapsedTime < RestockWarningSeconds;
                    }
                    catalog.Stations.Add(ts);
                    stationRefs[st.guid] = st;
                }
            }

            // Jumps between any two systems of interest; pairs within maxJumps of the start are within 2*maxJumps of each other.
            var systems = new Dictionary<string, SystemMapData>(StringComparer.Ordinal) { [catalog.StartSystemId] = start };
            foreach (var kv in depth)
            {
                if (kv.Key?.guid != null && catalog.Stations.Exists(s => s.SystemId == kv.Key.guid)) systems[kv.Key.guid] = kv.Key;
            }
            var hops = new Dictionary<string, Dictionary<string, int>>(StringComparer.Ordinal);
            foreach (var kv in systems)
            {
                var fromHere = new Dictionary<string, int>(StringComparer.Ordinal);
                foreach (var reached in Bfs(kv.Value, Math.Max(0, maxJumps) * 2))
                {
                    if (reached.Key?.guid != null) fromHere[reached.Key.guid] = reached.Value;
                }
                hops[kv.Key] = fromHere;
            }
            catalog.Hops = (a, b) =>
            {
                if (string.Equals(a, b, StringComparison.Ordinal)) return 0;
                return a != null && b != null && hops.TryGetValue(a, out var m) && m.TryGetValue(b, out int h) ? h : int.MaxValue;
            };

            if (catalog.Stations.Count == 0)
            {
                error = $"No friendly station with a shop is within {maxJumps} jumps.";
                return null;
            }
            catalog.ItemProfiles = BuildItemProfiles();
            return catalog;
        }

        private static string GuildOf(Faction f)
        {
            if (f == null) return string.Empty;
            if (f == Faction.bountyGuild) return "bounty";
            if (f == Faction.policeGuild) return "police";
            if (f == Faction.tradingGuild) return "trading";
            if (f == Faction.mercenaryGuild) return "mercenary";
            return string.Empty;
        }

        // Items every matching shop adds outright, mirroring SpaceStation.Generate*ShopInventory.
        // (identifier, equipment builder?, general, mining, salvage, required guild, min station level)
        private static readonly (string Id, bool Equipment, bool General, bool Mining, bool Salvage, string Guild, int MinLevel)[] FixedShopItems =
        {
            ("WarpFuel", false, true, false, false, "", 0),
            ("ExplosiveMine", false, true, false, false, "", 0),
            ("DepMissileTurret", false, true, false, false, "", 0),
            ("DepShieldPylon", false, true, false, false, "", 0),
            ("DepTauntPylon", false, true, false, false, "", 0),
            ("OfficerUpgradeEnhanced", false, true, false, false, "mercenary", 20),
            ("DepMiningTurret", false, false, true, false, "", 0),
            ("MiningClaim", false, false, true, false, "", 0),
            ("SalvageClaim", false, false, false, true, "", 0),
            ("HazardProtectionBooster", false, false, true, true, "", 0),
            ("ResonantTradeBooster", true, true, false, false, "trading", 0),
            ("ResonantOfficerBooster", true, true, false, false, "mercenary", 0),
            ("ResonantMiningBooster", true, false, true, false, "", 0),
            ("ResonantSalvageBooster", true, false, false, true, "", 0),
        };

        /// <summary>
        /// Main thread only. Which shops can stock each equipment builder (general: IncludedInGeneralShop; mining and
        /// salvage: builders with that power stat; all within the builder's level window), plus the fixed shop items.
        /// </summary>
        private static List<TourItemProfile> BuildItemProfiles()
        {
            var list = new List<TourItemProfile>();
            var fixedIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var f in FixedShopItems) fixedIds.Add(f.Id);
            try
            {
                foreach (var b in EquipmentBuilder.availableBuilders)
                {
                    if (b == null || (b.identifier != null && fixedIds.Contains(b.identifier))) continue;
                    bool mining = false, salvage = false;
                    foreach (var stat in b.availableStats)
                    {
                        if (stat == EquipStat.MiningPower) mining = true;
                        else if (stat == EquipStat.SalvagePower) salvage = true;
                    }
                    list.Add(new TourItemProfile
                    {
                        Name = BuilderName(b.prefab != null ? b.prefab.displayName : null),
                        Identifier = b.identifier ?? string.Empty,
                        Rolled = true,
                        Hardpoint = b.slot == EquipmentSlot.Hardpoint,
                        Size = b.equipmentSize,
                        GeneralShop = b.IncludedInGeneralShop,
                        MiningShop = mining,
                        SalvageShop = salvage,
                        MinLevel = b.minLevel,
                        MaxLevel = b.maxLevel
                    });
                }
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"[ShoppingTour] Could not read equipment builders for shop profiles: {ex.Message}");
                return new List<TourItemProfile>(); // unknown: every station stays plausible
            }

            foreach (var f in FixedShopItems)
            {
                string name = string.Empty;
                try
                {
                    if (f.Equipment && EquipmentBuilder.TryGet(f.Id, out var eb) && eb.prefab != null) name = BuilderName(eb.prefab.displayName);
                    else if (!f.Equipment && ItemBuilder.TryGet(f.Id, out var ib) && ib.prefab != null) name = BuilderName(ib.prefab.displayName);
                }
                catch { }
                list.Add(new TourItemProfile
                {
                    Name = name,
                    Identifier = f.Id,
                    Rolled = false,
                    GeneralShop = f.General,
                    MiningShop = f.Mining,
                    SalvageShop = f.Salvage,
                    RequiredGuild = f.Guild,
                    MinStationLevel = f.MinLevel
                });
            }
            return list;
        }

        private static string BuilderName(string raw)
        {
            string name = TranslateIfNeeded(raw);
            // Some definitions carry a "{0}" placeholder; keep only the fixed words.
            int brace = name.IndexOf('{');
            return (brace >= 0 ? name.Substring(0, brace) : name).Trim();
        }

        private void AddOffers(GamePlayer gp, SpaceStation st, TourStation ts)
        {
            Faction faction = st.faction;
            foreach (var (facility, entry) in ShopEntries(st, null))
            {
                if (entry?.item == null || entry.count <= 0) continue;
                string excluded = null;
                if (entry.costItem != null) excluded = $"priced in {TranslateIfNeeded(entry.costItem.displayName)} (tours only spend credits)";
                else if (entry.cost <= 0L) excluded = "no credit price";
                else if (faction != null && !entry.item.EnoughRepWithFaction(faction)) excluded = $"needs more reputation with {TranslateIfNeeded(faction.name)}";
                else if (entry.item.shopItemData != null && gp.level < entry.item.shopItemData.levelRequirement) excluded = $"needs player level {entry.item.shopItemData.levelRequirement}";
                if (excluded != null)
                {
                    try
                    {
                        ts.Excluded.Add(new TourExcludedOffer
                        {
                            Offer = new TourOffer { ItemId = entry.item.identifier ?? string.Empty, Snapshot = ModuleInspector.Inspect(entry.item), Available = entry.count, Facility = facility },
                            Reason = excluded
                        });
                    }
                    catch { }
                    continue;
                }
                if (_autoBuy.IsBlueprintAlreadyKnown(gp, entry.item) is not bool knownBp) continue;

                ts.Offers.Add(new TourOffer
                {
                    ItemId = entry.item.identifier ?? string.Empty,
                    Snapshot = ModuleInspector.Inspect(entry.item),
                    UnitCost = StationUnitPrice(entry, st),
                    Available = entry.count,
                    KnownBlueprint = knownBp,
                    Facility = facility
                });
            }
        }

        /// <summary>
        /// The credit price of a shop entry once docked at <paramref name="st"/>. Vanilla <c>InventoryItemType.discount</c>
        /// reads the reputation of whatever station the player is at right now, so a remote preview priced through
        /// <c>entry.cost</c> would carry the wrong faction discount. This mirrors that getter for the target station.
        /// </summary>
        internal static long StationUnitPrice(Inventory.InventoryItem entry, SpaceStation st)
        {
            if (entry?.item == null) return 0L;
            if (entry.canBuyback) return entry.cost;
            var item = entry.item;
            float discount = 1f;
            ReputationLevel level = st?.faction?.GetPlayerPerkLevel() ?? ReputationLevel.Neutral;
            discount -= level.GetShopDiscount();
            var cat = item.itemCategory;
            if (cat == ItemCategory.Module || cat == ItemCategory.Booster || cat == ItemCategory.Turret)
                discount -= SkilltreeNode.economyEquipmentCost?.currentIncrease ?? 0f;
            discount -= SkilltreeNode.economyGlobalValue?.currentIncrease ?? 0f;
            return GameMath.RoundToLongClamped((double)item.baseValue * (double)discount);
        }

        /// <summary>Breadth-first over usable jump gates, never into hostile, pocket or undiscovered systems.</summary>
        private static Dictionary<SystemMapData, int> Bfs(SystemMapData start, int maxDepth)
        {
            var depth = new Dictionary<SystemMapData, int> { [start] = 0 };
            var queue = new Queue<SystemMapData>();
            queue.Enqueue(start);
            while (queue.Count > 0)
            {
                var current = queue.Dequeue();
                int d = depth[current];
                if (d >= maxDepth) continue;
                foreach (JumpGate gate in current.GetJumpGateList())
                {
                    if (gate == null || !gate.canUseJumpGate || gate.targetSystem == null) continue;
                    var next = gate.targetSystem;
                    if (next.pocketSystem || next.isReservedSlot || !next.isDiscovered) continue;
                    if (next.faction != null && next.faction.IsEnemy(Faction.player)) continue;
                    if (depth.ContainsKey(next)) continue;
                    depth[next] = d + 1;
                    queue.Enqueue(next);
                }
            }
            return depth;
        }

        private static string BuildPromptCatalog(TourCatalog catalog)
        {
            var stations = new JsonArray();
            var items = new Dictionary<string, JsonObject>(StringComparer.OrdinalIgnoreCase);
            foreach (var st in catalog.Stations)
            {
                stations.Add(new JsonObject { { "name", st.Name }, { "system", st.SystemName }, { "jumps", st.JumpsFromStart }, { "stockKnown", st.Logged } });
                foreach (var o in st.Offers)
                {
                    string key = o.Snapshot.DisplayName + "|" + o.Snapshot.Category;
                    if (items.TryGetValue(key, out var existing))
                    {
                        if (o.UnitCost < (long)existing["minPrice"].AsNumber) existing["minPrice"] = (double)o.UnitCost;
                        continue;
                    }
                    if (items.Count >= MaxCatalogItemsInPrompt) continue;
                    items[key] = new JsonObject
                    {
                        { "name", o.Snapshot.DisplayName },
                        { "category", o.Snapshot.Category.ToString() },
                        { "rarity", o.Snapshot.Rarity.ToString() },
                        { "minPrice", (double)o.UnitCost }
                    };
                }
            }
            // Items seen on earlier visits whose current stock is unknown: names only, so the model can spell them.
            foreach (var st in catalog.Stations)
            {
                foreach (var seen in st.Sightings)
                {
                    if (items.Count >= MaxCatalogItemsInPrompt) break;
                    string key = seen.DisplayName + "|" + seen.Category;
                    if (items.ContainsKey(key)) continue;
                    items[key] = new JsonObject { { "name", seen.DisplayName }, { "category", seen.Category.ToString() }, { "seenBefore", true } };
                }
            }
            var itemArr = new JsonArray();
            foreach (var v in items.Values) itemArr.Add(v);
            return new JsonObject
            {
                { "currentSystem", catalog.StartSystemName },
                { "credits", (double)catalog.Credits },
                { "stations", stations },
                { "items", itemArr }
            }.ToString();
        }

        // ------------------------------------------------------------------ JSON helpers

        private JsonObject DraftJson(TourDraft d, long credits)
        {
            var lines = new JsonArray();
            foreach (var l in d.Spec.Lines)
            {
                lines.Add(new JsonObject { { "label", l.Label }, { "quantity", l.Quantity }, { "rule", l.RuleJson } });
            }
            return new JsonObject
            {
                { "ok", true },
                { "draftId", d.Id },
                { "instruction", d.Instruction },
                { "summary", d.Spec.Summary },
                { "credits", (double)credits },
                { "expiresInSeconds", DraftTtlMinutes * 60 },
                { "lines", lines },
                { "plan", ShoppingTourPlanner.ToJson(d.Plan) },
                { "message", d.Plan.ScoutStopCount > 0
                    ? $"Preview: {d.Plan.Stops.Count} stop(s) ({ScoutText(d.Plan)}), {d.Plan.TotalJumps} jump(s), {d.Plan.TotalUnits} item(s) planned for {ShoppingTourSpecParser.Fmt(d.Plan.TotalCost)}; scouting buys stay under the {ShoppingTourSpecParser.Fmt(d.Spec.CreditCap)} cap. Confirm to start."
                    : $"Preview: {d.Plan.Stops.Count} stop(s), {d.Plan.TotalJumps} jump(s), {d.Plan.TotalUnits} item(s), {ShoppingTourSpecParser.Fmt(d.Plan.TotalCost)} of a {ShoppingTourSpecParser.Fmt(d.Spec.CreditCap)} cap. Confirm to start." }
            };
        }

        private JsonObject RunJson()
        {
            // Read from the HTTP thread while the main thread advances the tour, so snapshot under the lock.
            lock (_lock) { return RunJsonLocked(); }
        }

        private JsonObject RunJsonLocked()
        {
            var run = _run;
            if (run == null) return new JsonObject();

            var results = new JsonArray();
            foreach (var r in run.Results)
            {
                results.Add(new JsonObject
                {
                    { "stationName", r.StationName },
                    { "label", r.Label },
                    { "displayName", r.DisplayName },
                    { "planned", r.Planned },
                    { "bought", r.Bought },
                    { "spent", (double)r.Spent },
                    { "note", r.Note ?? string.Empty }
                });
            }

            return new JsonObject
            {
                { "id", run.Id },
                { "summary", run.Summary },
                { "source", run.Source },
                { "status", run.Status },
                { "active", run.Active },
                { "message", run.Message },
                { "stopIndex", run.StopIndex },
                { "stopCount", run.Plan.Stops.Count },
                { "spent", (double)run.Spent },
                { "unitsBought", run.UnitsBought },
                { "creditCap", (double)run.Spec.CreditCap },
                { "startedUtc", run.StartedUtc.ToString("o", CultureInfo.InvariantCulture) },
                { "finishedUtc", run.FinishedUtc == default ? string.Empty : run.FinishedUtc.ToString("o", CultureInfo.InvariantCulture) },
                { "plan", ShoppingTourPlanner.ToJson(run.Plan) },
                { "results", results }
            };
        }

        private void PruneExpiredLocked()
        {
            var cutoff = DateTime.UtcNow.AddMinutes(-DraftTtlMinutes);
            var expired = new List<string>();
            foreach (var kv in _drafts) if (kv.Value.CreatedUtc < cutoff) expired.Add(kv.Key);
            foreach (var k in expired) _drafts.Remove(k);
        }

        private static object Invoke(IdleManager mgr, MethodInfo method, params object[] args)
        {
            if (method == null || mgr == null) return null;
            try { return method.Invoke(mgr, args); }
            catch (Exception ex) { Plugin.Log?.LogWarning($"[ShoppingTour] {method.Name} failed: {ex.InnerException?.Message ?? ex.Message}"); return null; }
        }

        private static string ReadDraftId(string rawBody)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(rawBody)) return string.Empty;
                JsonValue val = JsonValue.Parse(rawBody);
                return val.IsJsonObject && val.AsJsonObject["draftId"].IsString ? val.AsJsonObject["draftId"].AsString.Trim() : string.Empty;
            }
            catch { return string.Empty; }
        }

        internal static string ExtractJsonObject(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return string.Empty;
            int start = text.IndexOf('{');
            int end = text.LastIndexOf('}');
            if (start < 0 || end <= start) return string.Empty;
            return text.Substring(start, end - start + 1);
        }

        private static string TranslateIfNeeded(string text)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            if (text.StartsWith("@", StringComparison.Ordinal))
            {
                try
                {
                    string t = Translation.Translate(text);
                    if (!string.IsNullOrEmpty(t)) return t;
                }
                catch { }
            }
            return text;
        }

        private static string Clip(string s, int max) => s.Length <= max ? s : s.Substring(0, max);

        private static string Fail(string error) => new JsonObject { { "ok", false }, { "error", error } }.ToString();

        private static string FailList(string headline, List<string> errors, JsonObject parsed)
        {
            var arr = new JsonArray();
            foreach (var e in errors) arr.Add(e);
            var obj = new JsonObject
            {
                { "ok", false },
                { "error", errors.Count > 0 ? headline + " " + errors[0] + (errors.Count > 1 ? $" (+{errors.Count - 1} more)" : string.Empty) : headline },
                { "errors", arr }
            };
            if (parsed != null) obj["parsedTour"] = parsed;
            return obj.ToString();
        }
    }
}

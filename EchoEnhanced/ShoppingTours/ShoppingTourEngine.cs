using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Text;
using Behaviour.Gameplay;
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

        private const string SystemPrompt =
            "You are ECHO Enhanced's shopping-tour compiler for the game Vanguard Galaxy.\n"
            + "Convert the user's shopping instruction into ONE JSON object with NO markdown fences and NO extra prose.\n"
            + "Output format (use ONLY these fields):\n"
            + "{\n"
            + "  \"summary\": \"One sentence describing the shopping list\",\n"
            + "  \"creditCap\": 2000000,\n"
            + "  \"maxJumps\": 3,\n"
            + "  \"stations\": [\"exact station name from the catalog\"],\n"
            + "  \"items\": [\n"
            + "    {\n"
            + "      \"label\": \"Short name for this line\",\n"
            + "      \"quantity\": 20,\n"
            + "      \"nameContains\": [\"exact or partial item name from the catalog\"],\n"
            + "      \"nameExcludes\": [],\n"
            + "      \"categories\": [\"category from the catalog\"],\n"
            + "      \"sizes\": [\"Tiny|Small|Medium|Large\"],\n"
            + "      \"minRarity\": \"Standard|Enhanced|HighGrade|Exotic|Legendary\",\n"
            + "      \"maxRarity\": \"Standard|Enhanced|HighGrade|Exotic|Legendary\",\n"
            + "      \"minItemLevel\": 50,\n"
            + "      \"maxItemLevel\": 90,\n"
            + "      \"maxUnitPrice\": 5000,\n"
            + "      \"onlyUnknownBlueprints\": false\n"
            + "    }\n"
            + "  ]\n"
            + "}\n"
            + "STRICT RULES:\n"
            + "- Only use item names, categories and station names that appear in the provided catalog. Never invent names.\n"
            + "- Every item line needs \"label\", a whole-number \"quantity\", and \"nameContains\" or \"categories\".\n"
            + "- Set \"creditCap\" ONLY if the user states a budget/limit; otherwise omit it. Never raise a stated budget.\n"
            + "- Set \"maxJumps\" ONLY if the user limits distance; set \"stations\" ONLY if the user names stations.\n"
            + "- Omit every optional field the user did not ask for. Do not add any other field.\n"
            + "- You only describe the shopping list. The route, the stations visited and the prices are computed by the game.\n"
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
        }

        private readonly EchoEnhancedConfig _config;
        private readonly DirectLlmClient _llm;
        private readonly AutoBuyEngine _autoBuy;
        private readonly AutoExplorer _explorer;
        private readonly object _lock = new object();
        private readonly Dictionary<string, TourDraft> _drafts = new Dictionary<string, TourDraft>(StringComparer.OrdinalIgnoreCase);
        private TourRun _run;

        public ShoppingTourEngine(EchoEnhancedConfig config, DirectLlmClient llm, AutoBuyEngine autoBuy, AutoExplorer explorer)
        {
            _config = config;
            _llm = llm;
            _autoBuy = autoBuy;
            _explorer = explorer;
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
                    MaxCreditCap = _config.ShoppingTourMaxCreditCap.Value,
                    DefaultCreditCap = _config.ShoppingTourDefaultCreditCap.Value,
                    MaxJumps = Math.Max(0, _config.ShoppingTourMaxJumps.Value)
                };
                if (!req["creditCap"].IsNull)
                {
                    if (!req["creditCap"].IsNumber || req["creditCap"].AsNumber <= 0 || double.IsNaN(req["creditCap"].AsNumber))
                        return Fail("'creditCap' must be a positive number.");
                    limits.RequestedCreditCap = (long)Math.Min(req["creditCap"].AsNumber, 1e15);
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

                // 1. Snapshot every shop ECHO could reach at the configured ceiling, to ground the model.
                string catalogError = null;
                string startSystemId = null;
                GamePlayer player = null;
                TourCatalog catalog = EchoMonitor.Plugin.RunOnMainThread(() =>
                {
                    player = GamePlayer.current;
                    startSystemId = SystemMapData.current?.guid;
                    return BuildCatalog(limits.MaxJumps, out catalogError);
                }, 10000);
                if (catalog == null) return Fail(catalogError ?? "Could not read the shop catalog.");

                // 2. Ask the model for the shopping list only.
                string userPrompt = new StringBuilder()
                    .Append("Instruction: ").Append(instruction).Append('\n')
                    .Append(limits.RequestedCreditCap.HasValue ? $"The user set a credit cap of {limits.RequestedCreditCap.Value} credits.\n" : string.Empty)
                    .Append("\nLive shop catalog (stations ECHO can reach, and items they sell for credits):\n")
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
                var spec = ShoppingTourSpecParser.Parse(parsed.AsJsonObject, limits, errors);
                TourPlan plan = spec != null ? ShoppingTourPlanner.Plan(spec, catalog, errors) : null;
                if (spec == null || plan == null || errors.Count > 0)
                {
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

                Plugin.Log?.LogInfo($"[ShoppingTour] Draft {draft.Id} ({source}, {modelName}): {plan.Stops.Count} stop(s), {plan.TotalUnits} unit(s), {plan.TotalCost:N0} / {spec.CreditCap:N0} cr cap.");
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
                { "maxCreditCap", (double)_config.ShoppingTourMaxCreditCap.Value },
                { "defaultCreditCap", (double)_config.ShoppingTourDefaultCreditCap.Value },
                { "maxJumps", _config.ShoppingTourMaxJumps.Value },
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
            var livePlan = ShoppingTourPlanner.Plan(draft.Spec, catalog, errors);
            if (livePlan == null || errors.Count > 0)
                return FailList("The shopping tour is no longer valid. Nothing was started.", errors, null);
            if (!string.Equals(livePlan.Fingerprint, draft.Plan.Fingerprint, StringComparison.Ordinal))
                return Fail("Shop stock, prices or reachability changed since the preview. Nothing was started; parse the instruction again for a fresh preview.");
            if (livePlan.TotalCost > draft.Spec.CreditCap) return Fail("Planned cost is over the credit cap. Nothing was started.");

            bool needsTravel = false;
            foreach (var stop in livePlan.Stops)
            {
                if (!string.Equals(stop.Station.Id, catalog.CurrentStationId, StringComparison.Ordinal)) { needsTravel = true; break; }
            }
            if (needsTravel && gp.autopilotSettings != null && gp.autopilotSettings.noTravel)
                return Fail("ECHO 'No Travel' is enabled in-game. Disable it before starting a shopping tour.");

            var run = new TourRun
            {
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
                { "message", $"Shopping tour started: {livePlan.Stops.Count} stop(s), {livePlan.TotalJumps} jump(s), up to {ShoppingTourSpecParser.Fmt(livePlan.TotalCost)} (cap {ShoppingTourSpecParser.Fmt(draft.Spec.CreditCap)})." },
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

            Invoke(mgr, SetActivityDelayMethod);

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
                ExecuteStop(gp, run, stop, station);
                run.StopIndex++;
                if (run.StopIndex >= run.Plan.Stops.Count)
                {
                    Finish("Completed", $"Bought {run.UnitsBought} item(s) for {ShoppingTourSpecParser.Fmt(run.Spent)}.");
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

            if (gp.autopilotSettings != null && gp.autopilotSettings.noTravel)
            {
                Finish("Aborted", "ECHO 'No Travel' was enabled.");
                return false;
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
        /// Buys only what was previewed: same item, same rarity and level, still matching the line, at no more than the
        /// previewed unit price, never past the credit cap or the credit reserve.
        /// </summary>
        private void ExecuteStop(GamePlayer gp, TourRun run, PlannedStop stop, SpaceStation station)
        {
            var shop = station.shopInventory;
            long reserve = Math.Max(0L, _config.ShoppingTourMinCreditsReserve.Value);
            long cap = run.Spec.CreditCap;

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

                if (shop?.items == null)
                {
                    result.Note = "shop unavailable";
                    lock (_lock) { run.Results.Add(result); }
                    continue;
                }

                var entries = new List<Inventory.InventoryItem>(shop.items);
                foreach (var entry in entries)
                {
                    if (result.Bought >= p.Quantity || stopReason != null) break;
                    if (entry?.item == null || entry.count <= 0 || entry.costItem != null) continue;
                    if (!string.Equals(entry.item.identifier, p.ItemId, StringComparison.Ordinal)) continue;
                    long unitCost = entry.cost;
                    if (unitCost <= 0L || unitCost > p.UnitCost) continue;

                    var snap = ModuleInspector.Inspect(entry.item);
                    if (!string.Equals(snap.DisplayName, p.DisplayName, StringComparison.Ordinal)
                        || !string.Equals(snap.Rarity.ToString(), p.Rarity, StringComparison.Ordinal)
                        || snap.ItemLevel != p.ItemLevel) continue;
                    if (_autoBuy.IsBlueprintAlreadyKnown(gp, entry.item) is not bool knownBp) continue;
                    if (!line.Rule.Matches(snap, unitCost, knownBp)) continue;

                    while (result.Bought < p.Quantity && entry.count > 0)
                    {
                        if (run.Spent + unitCost > cap) { stopReason = "credit cap reached"; break; }
                        if (gp.credits - unitCost < reserve) { stopReason = "credit reserve reached"; break; }
                        if (!AutoBuyEngine.CanPurchaseStoreEntry(gp, station, entry, reserve)) { stopReason = "cannot afford or not allowed"; break; }
                        if (!AutoBuyEngine.ExecuteStoreBuy(gp, station, entry, unitCost)) { stopReason = "Armory and cargo are full"; break; }
                        result.Bought++;
                        result.Spent += unitCost;
                        run.Spent += unitCost;
                        run.UnitsBought++;
                    }
                }

                if (result.Bought < p.Quantity && stopReason == null) stopReason = "no longer in stock at the previewed price";
                result.Note = stopReason ?? string.Empty;
                lock (_lock) { run.Results.Add(result); }
                Plugin.Log?.LogInfo($"[ShoppingTour] {stop.Station.Name}: bought {result.Bought}/{p.Quantity} {p.DisplayName} for {result.Spent:N0} cr{(string.IsNullOrEmpty(result.Note) ? "" : " (" + result.Note + ")")}.");
            }

            try { Behaviour.UI.Side_Menu.SidePanel.instance?.RefreshIfOpen(); } catch { }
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
                    if (st.shopInventory?.items == null) continue;
                    if (!TravelManager.IsSafeStation(st)) continue;
                    if (ship != null && !st.DockingAvailableFor(ship)) continue;

                    var ts = new TourStation
                    {
                        Id = st.guid,
                        Name = TranslateIfNeeded(st.name),
                        SystemId = sys.guid ?? string.Empty,
                        SystemName = TranslateIfNeeded(sys.name),
                        JumpsFromStart = kv.Value,
                        StockMayRefresh = st.shopRefreshTime < 0f || st.shopRefreshTime + SpaceStation.ShopRefreshInterval < gp.elapsedTime
                    };
                    AddOffers(gp, st, ts);
                    if (ts.Offers.Count == 0) continue;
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
                error = $"No friendly station shop within {maxJumps} jumps sells anything for credits.";
                return null;
            }
            return catalog;
        }

        private void AddOffers(GamePlayer gp, SpaceStation st, TourStation ts)
        {
            Faction faction = st.faction;
            foreach (var entry in st.shopInventory.items)
            {
                if (entry?.item == null || entry.count <= 0 || entry.costItem != null || entry.cost <= 0L) continue;
                if (faction != null && !entry.item.EnoughRepWithFaction(faction)) continue;
                if (entry.item.shopItemData != null && gp.level < entry.item.shopItemData.levelRequirement) continue;
                if (_autoBuy.IsBlueprintAlreadyKnown(gp, entry.item) is not bool knownBp) continue;

                ts.Offers.Add(new TourOffer
                {
                    ItemId = entry.item.identifier ?? string.Empty,
                    Snapshot = ModuleInspector.Inspect(entry.item),
                    UnitCost = entry.cost,
                    Available = entry.count,
                    KnownBlueprint = knownBp
                });
            }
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
                stations.Add(new JsonObject { { "name", st.Name }, { "system", st.SystemName }, { "jumps", st.JumpsFromStart } });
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
                { "message", $"Preview: {d.Plan.Stops.Count} stop(s), {d.Plan.TotalJumps} jump(s), {d.Plan.TotalUnits} item(s), {ShoppingTourSpecParser.Fmt(d.Plan.TotalCost)} of a {ShoppingTourSpecParser.Fmt(d.Spec.CreditCap)} cap. Confirm to start." }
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

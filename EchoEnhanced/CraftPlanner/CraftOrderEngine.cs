using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using LightJson;
using LightJson.Serialization;
using Source.Player;

namespace EchoEnhanced.CraftPlanner.Game
{
    /// <summary>
    /// Owns the active craft order: confirms plans, ticks the scheduler on the main thread, persists the order inside the
    /// game save (next to the jobs and routes it started), and serves it to the overlay, Web UI and Discord.
    /// One active order at a time.
    /// </summary>
    public sealed class CraftOrderEngine
    {
        public const string SaveKey = "echoEnhancedCraftOrders";
        private const int MaxHistory = 5;
        private const float TickSeconds = 2f;
        private const float RefreshSeconds = 20f;
        private static readonly TimeSpan DraftLifetime = TimeSpan.FromMinutes(10);

        private readonly EchoEnhancedConfig _config;
        private readonly CraftPlannerEngine _planner;
        private readonly HashSet<string> _cancelledKeys = new HashSet<string>(StringComparer.Ordinal);
        private readonly CraftOrderWorld _world;
        private readonly List<CraftOrder> _history = new List<CraftOrder>();
        private readonly Dictionary<string, Draft> _drafts = new Dictionary<string, Draft>(StringComparer.Ordinal);
        private readonly object _lock = new object();

        private GamePlayer _owner;
        private float _nextTick;
        private float _nextRefresh;
        private CraftOrderState _lastAlertState;
        private string _lastAlertMessage = string.Empty;

        private sealed class Draft
        {
            public string ForgeGuid;
            public string RecipeId;
            public int Quantity;
            public long TotalFees;
            public DateTime CreatedUtc;
        }

        public CraftOrderEngine(EchoEnhancedConfig config, CraftPlannerEngine planner)
        {
            _config = config;
            _planner = planner;
            _world = new CraftOrderWorld(_cancelledKeys);
        }

        public CraftOrder Active { get; private set; }
        public IReadOnlyList<CraftOrder> History => _history;
        public bool OrdersEnabled => _config.CraftPlannerEnabled.Value && _config.CraftOrdersEnabled.Value && Patches.CraftOrderPatches.SaveHooked;

        private CraftOrderSettings Settings => new CraftOrderSettings
        {
            CreditReserve = Math.Max(0, _config.CraftPlannerMinCreditReserve.Value),
            StallSeconds = Math.Max(1, Math.Min(120, _config.CraftOrdersStallMinutes.Value)) * 60.0
        };

        // ------------------------------------------------------------------ tick (main thread)

        public void Tick()
        {
            float now = UnityEngine.Time.unscaledTime;
            if (now < _nextTick) return;
            _nextTick = now + TickSeconds;
            var gp = GamePlayer.current;
            if (gp == null) return;
            EnsureOwner(gp);
            var order = Active;
            if (order == null) return;
            if (now >= _nextRefresh)
            {
                _nextRefresh = now + RefreshSeconds;
                _world.Refresh();
            }

            try
            {
                CraftOrderScheduler.Tick(order, _world, Settings);
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogError($"[CraftOrder] Tick failed: {ex}");
                CraftOrderScheduler.Pause(order, _world, "ECHO hit an error while advancing the order: " + ex.Message);
            }
            AfterChange(order);
        }

        private void AfterChange(CraftOrder order)
        {
            if (order == null) return;
            bool ended = order.State == CraftOrderState.Completed || (order.State == CraftOrderState.Stopped && !order.HasOpenJobs);
            if (order.State != _lastAlertState || order.Message != _lastAlertMessage)
            {
                bool alert = order.State == CraftOrderState.Paused || ended;
                _lastAlertState = order.State;
                _lastAlertMessage = order.Message;
                if (alert)
                {
                    Plugin.Log?.LogInfo($"[CraftOrder] {order.Id} {order.State}: {order.Message}");
                    Broadcast(order);
                }
            }
            if (ended)
            {
                lock (_lock)
                {
                    if (ReferenceEquals(Active, order))
                    {
                        Active = null;
                        _history.Insert(0, order);
                        if (_history.Count > MaxHistory) _history.RemoveRange(MaxHistory, _history.Count - MaxHistory);
                        foreach (var t in order.Tasks) if (!string.IsNullOrEmpty(t.JobKey)) _cancelledKeys.Remove(t.JobKey);
                    }
                }
            }
        }

        private void Broadcast(CraftOrder order)
        {
            if (!_config.CraftOrdersDiscordAlert.Value) return;
            try
            {
                var payload = OrderJson(order, includeLog: false);
                payload["kind"] = "craftorder";
                EchoMonitor.Plugin.BroadcastSseEvent("enhanced_alert", payload.ToString());
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogDebug($"[CraftOrder] Failed to broadcast alert: {ex.Message}");
            }
        }

        // ------------------------------------------------------------------ commands (main thread)

        public bool TryStart(string forgeGuid, string recipeId, int quantity, long maxFees, string source, out CraftOrder order, out string error)
        {
            order = null;
            error = string.Empty;
            if (!OrdersEnabled)
            {
                error = Patches.CraftOrderPatches.SaveHooked
                    ? "Craft orders are turned off ([CraftPlanner] Orders = false). Plans are preview only."
                    : "Craft orders are unavailable because ECHO could not hook the save game (see the BepInEx log). Plans are preview only.";
                return false;
            }
            var gp = GamePlayer.current;
            if (gp == null)
            {
                error = "Not currently in game.";
                return false;
            }
            EnsureOwner(gp);
            if (Active != null)
            {
                error = $"An order is already active ({Active.Quantity}× {Active.TargetLabel}, {Active.State.ToString().ToLowerInvariant()}). Stop it or let it finish first.";
                return false;
            }

            var plan = _planner.Plan(forgeGuid, recipeId, quantity);
            if (!plan.Ok)
            {
                error = plan.Message;
                return false;
            }
            if (maxFees >= 0 && plan.Totals.TotalFees > maxFees)
            {
                error = $"Fees rose from {maxFees:N0} cr to {plan.Totals.TotalFees:N0} cr since the preview. Plan again to see why.";
                return false;
            }
            if (!plan.Totals.WithinReserve)
            {
                error = $"The quoted fees ({plan.Totals.TotalFees:N0} cr) would take credits below the reserve of {plan.Totals.CreditReserve:N0} cr.";
                return false;
            }
            string id = Guid.NewGuid().ToString("N");
            if (!CraftOrderBuilder.TryBuild(plan, id, DateTime.UtcNow, out order, out error)) return false;

            Active = order;
            _lastAlertState = order.State;
            _lastAlertMessage = order.Message;
            order.AddLog($"Confirmed from {(string.IsNullOrWhiteSpace(source) ? "the game" : source)}.", DateTime.UtcNow);
            Plugin.Log?.LogInfo($"[CraftOrder] Started order {id}: {order.Quantity}× {order.TargetLabel} at {order.ForgeName}, {order.Tasks.Count} task(s).");
            _nextTick = 0f;
            Tick();
            return true;
        }

        public bool Stop(out string error)
        {
            var order = Active;
            if (!CraftOrderScheduler.Stop(order, DateTime.UtcNow, out error)) return false;
            AfterChange(order);
            return true;
        }

        public bool Resume(out string error)
        {
            var order = Active;
            if (!CraftOrderScheduler.Resume(order, DateTime.UtcNow, out error)) return false;
            _lastAlertState = order.State;
            _lastAlertMessage = order.Message;
            _nextTick = 0f;
            Tick();
            return true;
        }

        /// <summary>A short-lived token for a previewed plan, so Discord's Start button starts exactly what was shown.</summary>
        public string CreateDraft(CraftPlan plan)
        {
            if (plan == null || !plan.Ok || !plan.Feasible || !OrdersEnabled) return string.Empty;
            lock (_lock)
            {
                foreach (var k in _drafts.Where(d => DateTime.UtcNow - d.Value.CreatedUtc > DraftLifetime).Select(d => d.Key).ToList()) _drafts.Remove(k);
                string id = Guid.NewGuid().ToString("N").Substring(0, 12);
                _drafts[id] = new Draft
                {
                    ForgeGuid = plan.Target.ForgeSiteId,
                    RecipeId = plan.Target.RecipeId,
                    Quantity = plan.Target.Quantity,
                    TotalFees = plan.Totals.TotalFees,
                    CreatedUtc = DateTime.UtcNow
                };
                return id;
            }
        }

        // ------------------------------------------------------------------ game hooks

        /// <summary>From the Forge/Refinery CancelJob and CargoRoute.Cancel hooks: remember cancels of jobs this order started.</summary>
        public void OnCancelled(string key)
        {
            if (string.IsNullOrEmpty(key)) return;
            var order = Active;
            if (order == null || !order.Tasks.Any(t => t.State == CraftOrderTaskState.Started && t.JobKey == key)) return;
            _cancelledKeys.Add(key);
        }

        /// <summary>From the ForgeJob delivery hook: where the final item went.</summary>
        public void OnForgeDelivery(string supplyKey, string location)
        {
            var order = Active;
            var final = order?.Tasks.FirstOrDefault(t => t.Kind == CraftOrderTaskKind.Final);
            if (final == null || final.JobKey != supplyKey || string.IsNullOrEmpty(location)) return;
            if (string.IsNullOrEmpty(order.DeliveredTo)) order.DeliveredTo = location;
            else if (!order.DeliveredTo.Split(new[] { " and " }, StringSplitOptions.None).Contains(location)) order.DeliveredTo += " and " + location;
        }

        // ------------------------------------------------------------------ save / load

        public JsonObject SaveJsonFor(GamePlayer gp)
        {
            if (gp == null || !ReferenceEquals(gp, _owner)) return null;
            var obj = new JsonObject
            {
                { "version", 1 },
                { "active", Active != null ? OrderToSave(Active) : JsonValue.Null },
                { "history", new JsonArray(_history.Select(o => (JsonValue)OrderToSave(o)).ToArray()) }
            };
            var keys = new JsonArray();
            if (Active != null)
            {
                foreach (var t in Active.Tasks) if (!string.IsNullOrEmpty(t.JobKey) && _cancelledKeys.Contains(t.JobKey)) keys.Add(t.JobKey);
            }
            obj["cancelled"] = keys;
            return obj;
        }

        public void OnPlayerLoaded(GamePlayer gp, JsonValue saved)
        {
            _owner = gp;
            Active = null;
            _history.Clear();
            _cancelledKeys.Clear();
            _world.Refresh();
            if (!saved.IsJsonObject) return;
            try
            {
                var o = saved.AsJsonObject;
                if (o["active"].IsJsonObject) Active = OrderFromSave(o["active"].AsJsonObject);
                if (o["history"].IsJsonArray)
                {
                    foreach (var h in o["history"].AsJsonArray) if (h.IsJsonObject) _history.Add(OrderFromSave(h.AsJsonObject));
                }
                if (o["cancelled"].IsJsonArray)
                {
                    foreach (var k in o["cancelled"].AsJsonArray) if (k.IsString) _cancelledKeys.Add(k.AsString);
                }
                if (Active != null)
                {
                    _lastAlertState = Active.State;
                    _lastAlertMessage = Active.Message;
                    Active.AddLog("Loaded with the save; jobs and shipments are matched again by their saved keys.", DateTime.UtcNow);
                    Plugin.Log?.LogInfo($"[CraftOrder] Loaded active order {Active.Id} ({Active.State}).");
                }
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogError($"[CraftOrder] Could not read the saved craft orders; starting with none: {ex}");
                Active = null;
                _history.Clear();
            }
        }

        private void EnsureOwner(GamePlayer gp)
        {
            if (ReferenceEquals(gp, _owner)) return;
            // A different session without our load hook (e.g. a new game): orders belong to the old save.
            _owner = gp;
            Active = null;
            _history.Clear();
            _cancelledKeys.Clear();
            _world.Refresh();
        }

        private static JsonObject OrderToSave(CraftOrder o)
        {
            var tasks = new JsonArray();
            foreach (var t in o.Tasks)
            {
                tasks.Add(new JsonObject
                {
                    { "id", t.Id }, { "kind", t.Kind.ToString() }, { "name", t.Name }, { "producer", t.ProducerId }, { "amount", t.Amount },
                    { "site", t.SiteId }, { "siteName", t.SiteName }, { "dest", t.DestinationId }, { "destName", t.DestinationName },
                    { "inputs", Qty(t.Inputs) }, { "outputs", Qty(t.Outputs) }, { "items", Qty(t.Items) },
                    { "deps", new JsonArray(t.DependsOn.Select(d => (JsonValue)d).ToArray()) },
                    { "fee", t.QuotedFee }, { "level", t.QuotedLevel }, { "state", t.State.ToString() }, { "key", t.JobKey },
                    { "paid", t.FeePaid }, { "started", Iso(t.StartedUtc) }, { "done", Iso(t.DoneUtc) }
                });
            }
            return new JsonObject
            {
                { "id", o.Id }, { "created", Iso(o.CreatedUtc) }, { "finished", Iso(o.FinishedUtc) },
                { "forge", o.ForgeSiteId }, { "forgeName", o.ForgeName }, { "recipe", o.RecipeId }, { "label", o.TargetLabel },
                { "quantity", o.Quantity }, { "quoted", o.QuotedTotalFees }, { "state", o.State.ToString() }, { "message", o.Message },
                { "deliveredTo", o.DeliveredTo }, { "pausedTask", o.PausedTaskId }, { "tasks", tasks },
                { "log", new JsonArray(o.Log.Select(l => (JsonValue)new JsonObject { { "utc", Iso(l.Utc) }, { "text", l.Text } }).ToArray()) }
            };
        }

        private static CraftOrder OrderFromSave(JsonObject j)
        {
            var o = new CraftOrder
            {
                Id = Str(j, "id"), CreatedUtc = Date(j, "created"), FinishedUtc = Date(j, "finished"),
                ForgeSiteId = Str(j, "forge"), ForgeName = Str(j, "forgeName"), RecipeId = Str(j, "recipe"), TargetLabel = Str(j, "label"),
                Quantity = Int(j, "quantity"), QuotedTotalFees = Long(j, "quoted"), State = Enum(j, "state", CraftOrderState.Paused),
                Message = Str(j, "message"), DeliveredTo = Str(j, "deliveredTo"), PausedTaskId = Str(j, "pausedTask")
            };
            if (j["tasks"].IsJsonArray)
            {
                foreach (var v in j["tasks"].AsJsonArray)
                {
                    if (!v.IsJsonObject) continue;
                    var t = v.AsJsonObject;
                    o.Tasks.Add(new CraftOrderTask
                    {
                        Id = Str(t, "id"), Kind = Enum(t, "kind", CraftOrderTaskKind.Craft), Name = Str(t, "name"), ProducerId = Str(t, "producer"),
                        Amount = Int(t, "amount"), SiteId = Str(t, "site"), SiteName = Str(t, "siteName"), DestinationId = Str(t, "dest"),
                        DestinationName = Str(t, "destName"), Inputs = QtyList(t["inputs"]), Outputs = QtyList(t["outputs"]), Items = QtyList(t["items"]),
                        DependsOn = t["deps"].IsJsonArray ? t["deps"].AsJsonArray.Where(d => d.IsString).Select(d => d.AsString).ToList() : new List<string>(),
                        QuotedFee = Long(t, "fee"), QuotedLevel = Int(t, "level"), State = Enum(t, "state", CraftOrderTaskState.Pending),
                        JobKey = Str(t, "key"), FeePaid = Long(t, "paid"), StartedUtc = Date(t, "started"), DoneUtc = Date(t, "done")
                    });
                }
            }
            if (j["log"].IsJsonArray)
            {
                foreach (var v in j["log"].AsJsonArray)
                {
                    if (v.IsJsonObject) o.Log.Add(new CraftOrderLogEntry { Utc = Date(v.AsJsonObject, "utc"), Text = Str(v.AsJsonObject, "text") });
                }
            }
            // A saved Running order resumes running; the scheduler only starts tasks that are still pending.
            return o;
        }

        // ------------------------------------------------------------------ HTTP (main thread)

        public JsonObject StatusObject()
        {
            var a = Active;
            return new JsonObject
            {
                { "ordersEnabled", OrdersEnabled },
                { "active", a == null ? JsonValue.Null : new JsonObject
                    {
                        { "id", a.Id }, { "label", a.TargetLabel }, { "quantity", a.Quantity }, { "state", a.State.ToString() }, { "message", a.Message },
                        { "done", a.Tasks.Count(t => t.State == CraftOrderTaskState.Done) }, { "total", a.Tasks.Count }
                    }
                }
            };
        }

        public string OrdersJson()
        {
            var gp = GamePlayer.current;
            if (gp != null) EnsureOwner(gp);
            return new JsonObject
            {
                { "ok", true },
                { "ordersEnabled", OrdersEnabled },
                { "active", Active != null ? OrderJson(Active, includeLog: true) : JsonValue.Null },
                { "history", new JsonArray(_history.Select(o => (JsonValue)OrderJson(o, includeLog: false)).ToArray()) }
            }.ToString();
        }

        /// <summary>Body: { draftId } or { forgeGuid|forge, recipeId|recipe [+ rarity], quantity, maxFees }.</summary>
        public string StartJson(string body)
        {
            try
            {
                var parsed = JsonReader.Parse(string.IsNullOrWhiteSpace(body) ? "{}" : body);
                if (!parsed.IsJsonObject) return Error("Expected a JSON object.");
                var obj = parsed.AsJsonObject;
                string source = Str(obj, "source");
                string forgeGuid, recipeId;
                int qty;
                long maxFees = obj["maxFees"].IsNumber ? (long)Math.Round(obj["maxFees"].AsNumber) : -1;

                string draftId = Str(obj, "draftId");
                if (!string.IsNullOrEmpty(draftId))
                {
                    Draft d;
                    lock (_lock)
                    {
                        if (!_drafts.TryGetValue(draftId, out d) || DateTime.UtcNow - d.CreatedUtc > DraftLifetime)
                            return Error("That plan preview has expired (10 minutes). Plan again, then start it.");
                        _drafts.Remove(draftId);
                    }
                    forgeGuid = d.ForgeGuid;
                    recipeId = d.RecipeId;
                    qty = d.Quantity;
                    maxFees = d.TotalFees;
                }
                else
                {
                    qty = obj["quantity"].IsNumber ? (int)Math.Round(obj["quantity"].AsNumber) : 1;
                    if (qty < 1) return Error("Quantity must be at least 1.");
                    var cat = _planner.Adapter.BuildCatalog();
                    if (!cat.Ok) return Error(cat.Error);
                    if (!CraftPlannerEngine.ResolveForge(cat, Str(obj, "forgeGuid"), Str(obj, "forge"), out forgeGuid, out string fe)) return Error(fe);
                    if (!CraftPlannerEngine.ResolveRecipe(cat, Str(obj, "recipeId"), Str(obj, "recipe"), Str(obj, "rarity"), out recipeId, out string re)) return Error(re);
                }

                if (!TryStart(forgeGuid, recipeId, qty, maxFees, source, out var order, out string error)) return Error(error);
                return new JsonObject { { "ok", true }, { "message", $"Order started: {order.Quantity}× {order.TargetLabel} at {order.ForgeName}." }, { "order", OrderJson(order, includeLog: true) } }.ToString();
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogError($"[CraftOrder] Start failed: {ex}");
                return Error("Could not start the order: " + ex.Message);
            }
        }

        public string StopJson()
            => Stop(out string error)
                ? new JsonObject { { "ok", true }, { "message", Last()?.Message ?? "Stopped." } }.ToString()
                : Error(error);

        public string ResumeJson()
            => Resume(out string error)
                ? new JsonObject { { "ok", true }, { "message", "Order resumed." } }.ToString()
                : Error(error);

        private CraftOrder Last() => Active ?? _history.FirstOrDefault();

        public JsonObject OrderJson(CraftOrder o, bool includeLog)
        {
            var tasks = new JsonArray();
            foreach (var t in o.Tasks)
            {
                string progress = t.State == CraftOrderTaskState.Started ? _world.Progress(o, t) : string.Empty;
                tasks.Add(new JsonObject
                {
                    { "id", t.Id }, { "kind", t.Kind.ToString() }, { "name", t.Name }, { "amount", t.Amount },
                    { "siteName", t.SiteName }, { "destinationName", t.DestinationName }, { "state", t.State.ToString() },
                    { "waiting", t.State == CraftOrderTaskState.Pending ? t.Waiting : string.Empty }, { "progress", progress },
                    { "quotedFee", t.QuotedFee }, { "feePaid", t.FeePaid }, { "dependsOn", new JsonArray(t.DependsOn.Select(d => (JsonValue)d).ToArray()) }
                });
            }
            var obj = new JsonObject
            {
                { "id", o.Id }, { "label", o.TargetLabel }, { "quantity", o.Quantity }, { "forgeName", o.ForgeName },
                { "state", o.State.ToString() }, { "message", o.Message }, { "deliveredTo", o.DeliveredTo },
                { "createdUtc", Iso(o.CreatedUtc) }, { "finishedUtc", Iso(o.FinishedUtc) },
                { "quotedFees", o.QuotedTotalFees }, { "feesPaid", o.FeesPaid },
                { "done", o.Tasks.Count(t => t.State == CraftOrderTaskState.Done) }, { "total", o.Tasks.Count },
                { "summary", CraftOrderText.Summary(o) }, { "tasks", tasks }
            };
            if (includeLog) obj["log"] = new JsonArray(o.Log.Skip(Math.Max(0, o.Log.Count - 20)).Select(l => (JsonValue)new JsonObject { { "utc", Iso(l.Utc) }, { "text", l.Text } }).ToArray());
            return obj;
        }

        public string ProgressFor(CraftOrder o, CraftOrderTask t) => t.State == CraftOrderTaskState.Started ? _world.Progress(o, t) : string.Empty;

        // ------------------------------------------------------------------ json helpers

        private static JsonArray Qty(List<PlanItemQty> list)
            => new JsonArray(list.Select(q => (JsonValue)new JsonObject { { "id", q.ItemId }, { "n", q.Count } }).ToArray());

        private static List<PlanItemQty> QtyList(JsonValue v)
            => v.IsJsonArray
                ? v.AsJsonArray.Where(x => x.IsJsonObject).Select(x => new PlanItemQty(Str(x.AsJsonObject, "id"), Int(x.AsJsonObject, "n"))).ToList()
                : new List<PlanItemQty>();

        private static string Iso(DateTime d) => d == default ? string.Empty : d.ToString("o", CultureInfo.InvariantCulture);

        private static DateTime Date(JsonObject o, string key)
            => o[key].IsString && DateTime.TryParse(o[key].AsString, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var d) ? d : default;

        private static string Str(JsonObject o, string key) => o[key].IsString ? o[key].AsString : string.Empty;
        private static int Int(JsonObject o, string key) => o[key].IsNumber ? (int)Math.Round(o[key].AsNumber) : 0;
        private static long Long(JsonObject o, string key) => o[key].IsNumber ? (long)Math.Round(o[key].AsNumber) : 0L;

        private static T Enum<T>(JsonObject o, string key, T fallback) where T : struct
            => o[key].IsString && System.Enum.TryParse(o[key].AsString, out T v) ? v : fallback;

        private static string Error(string message) => new JsonObject { { "ok", false }, { "error", message ?? "Unknown error." } }.ToString();
    }
}

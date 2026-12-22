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
    /// One active order at a time; further confirmed plans wait in a queue and start, one after another, when the
    /// active order completes.
    /// </summary>
    public sealed class CraftOrderEngine
    {
        public const string SaveKey = "echoEnhancedCraftOrders";
        private const int MaxHistory = 5;
        private const float TickSeconds = 2f;
        private const float RefreshSeconds = 20f;

        private readonly EchoEnhancedConfig _config;
        private readonly CraftPlannerEngine _planner;
        private readonly CraftOrderCancellations _cancelledKeys = new CraftOrderCancellations();
        private readonly CraftOrderWorld _world;
        private readonly List<CraftOrder> _history = new List<CraftOrder>();
        private readonly CraftOrderQueue _queue = new CraftOrderQueue();
        private readonly CraftOrderDrafts _drafts = new CraftOrderDrafts();
        private readonly object _lock = new object();

        private GamePlayer _owner;
        /// <summary>A craft-order block this build cannot read safely, kept to be saved back unchanged (issue #44, M8).</summary>
        private JsonValue _unsupportedSave = JsonValue.Null;
        private string _unsupportedReason = string.Empty;
        private float _nextTick;
        private float _nextRefresh;
        private CraftOrderState _lastAlertState;
        private string _lastAlertMessage = string.Empty;

        public CraftOrderEngine(EchoEnhancedConfig config, CraftPlannerEngine planner)
        {
            _config = config;
            _planner = planner;
            _world = new CraftOrderWorld(_cancelledKeys);
        }

        public CraftOrder Active { get; private set; }
        public IReadOnlyList<CraftOrder> History => _history;
        public CraftOrderQueue Queue => _queue;
        /// <summary>True when a newly confirmed plan would be queued instead of started right away.</summary>
        public bool WouldQueue => Active != null || _queue.Items.Count > 0;
        public bool OrdersEnabled => _config.CraftPlannerEnabled.Value && _config.CraftOrdersEnabled.Value && Patches.CraftOrderPatches.SaveHooked;

        private CraftOrderSettings Settings => new CraftOrderSettings
        {
            CreditReserve = Math.Max(0, _config.CraftPlannerMinCreditReserve.Value),
            StallSeconds = Math.Max(1, Math.Min(120, _config.CraftOrdersStallMinutes.Value)) * 60.0,
            // Preview only: a saved or running order starts nothing new (and pauses) while orders are off.
            AllowStarts = OrdersEnabled,
            StartsBlockedReason = OrdersOffReason + " Paid jobs and shipments keep running; turn orders on and resume to start the rest."
        };

        private string OrdersOffReason => !Patches.CraftOrderPatches.SaveHooked
            ? "Craft orders are unavailable because ECHO could not hook the save game (see the BepInEx log)."
            : "Craft orders are turned off ([CraftPlanner] Orders = false).";

        // ------------------------------------------------------------------ tick (main thread)

        public void Tick()
        {
            float now = UnityEngine.Time.unscaledTime;
            if (now < _nextTick) return;
            _nextTick = now + TickSeconds;
            var gp = GamePlayer.current;
            if (gp == null) return;
            EnsureOwner(gp);
            if (now >= _nextRefresh)
            {
                _nextRefresh = now + RefreshSeconds;
                _world.Refresh();
            }

            using var perf = CraftPerf.Measure("orders.tick");
            var order = Active;
            if (order != null)
            {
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
            if (Active == null) AdvanceQueue();
        }

        /// <summary>Start the next queued order with a fresh plan, or hold the queue (and alert) if it can't start as confirmed.</summary>
        private void AdvanceQueue()
        {
            if (!_queue.CanAdvance || !OrdersEnabled) return;
            using var perf = CraftPerf.Measure("orders.queue");
            var next = _queue.Next;
            CraftOrder order = null;
            string reason;
            long liveFees = -1;
            try
            {
                var plan = _planner.Plan(next.ForgeSiteId, next.RecipeId, next.Quantity);
                reason = CraftOrderGate.Check(plan, next.FeeCap, checkReserve: true, out liveFees);
                if (reason.Length == 0 && !CraftOrderBuilder.TryBuild(plan, NewOrderId(), DateTime.UtcNow, out order, out reason)) order = null;
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogError($"[CraftOrder] Planning the next queued order failed: {ex}");
                reason = "ECHO hit an error while planning it: " + ex.Message;
                liveFees = -1;
            }
            if (order == null)
            {
                string msg = $"Queue paused: the next order ({next.Label}) can't start. {reason} "
                    + (liveFees >= 0 ? "Resume to accept the new fees, or remove it from the queue." : "Fix the cause and resume, or remove it from the queue.");
                _queue.HoldOn(CraftQueueHold.Blocked, msg, liveFees);
                Plugin.Log?.LogInfo("[CraftOrder] " + msg);
                BroadcastQueue();
                return;
            }
            _queue.Items.RemoveAt(0);
            Activate(order, $"Started from the queue (confirmed from {SourceText(next.Source)} at {next.AddedUtc.ToLocalTime():g}).");
            Broadcast(order, "queueStarted");
        }

        private void Activate(CraftOrder order, string logText)
        {
            Active = order;
            _lastAlertState = order.State;
            _lastAlertMessage = order.Message;
            order.AddLog(logText, DateTime.UtcNow);
            Plugin.Log?.LogInfo($"[CraftOrder] Started order {order.Id}: {order.Quantity}× {order.TargetLabel} at {order.ForgeName}, {order.Tasks.Count} task(s).");
            _nextTick = 0f;
        }

        private static string NewOrderId() => Guid.NewGuid().ToString("N");
        private static string SourceText(string source) => string.IsNullOrWhiteSpace(source) ? "the game" : source;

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

        private void Broadcast(CraftOrder order, string evt = "")
        {
            if (!_config.CraftOrdersDiscordAlert.Value) return;
            try
            {
                var payload = OrderJson(order, includeLog: false);
                payload["kind"] = "craftorder";
                payload["event"] = evt ?? string.Empty;
                payload["queue"] = QueueJson();
                EchoMonitor.Plugin.BroadcastSseEvent("enhanced_alert", payload.ToString());
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogDebug($"[CraftOrder] Failed to broadcast alert: {ex.Message}");
            }
        }

        private void BroadcastQueue()
        {
            if (!_config.CraftOrdersDiscordAlert.Value) return;
            try
            {
                var payload = QueueJson();
                payload["kind"] = "craftqueue";
                EchoMonitor.Plugin.BroadcastSseEvent("enhanced_alert", payload.ToString());
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogDebug($"[CraftOrder] Failed to broadcast queue alert: {ex.Message}");
            }
        }

        // ------------------------------------------------------------------ commands (main thread)

        /// <summary>
        /// Confirm a plan: start it now, or queue it when an order is active or others are already waiting.
        /// Exactly one of <paramref name="started"/> / <paramref name="queued"/> is set on success.
        /// </summary>
        public bool TrySubmit(string forgeGuid, string recipeId, int quantity, long maxFees, string source,
            out CraftOrder started, out QueuedCraftOrder queued, out string error)
        {
            started = null;
            queued = null;
            error = string.Empty;
            if (!OrdersEnabled)
            {
                error = OrdersOffReason + " Plans are preview only.";
                return false;
            }
            if (!_unsupportedSave.IsNull)
            {
                error = $"Craft orders are off for this save: its orders were {_unsupportedReason}. Update ECHO Enhanced to continue them.";
                return false;
            }
            var gp = GamePlayer.current;
            if (gp == null)
            {
                error = "Not currently in game.";
                return false;
            }
            EnsureOwner(gp);
            bool toQueue = WouldQueue;
            if (toQueue && _queue.Items.Count >= CraftOrderQueue.MaxQueued)
            {
                error = $"The queue is full ({CraftOrderQueue.MaxQueued} orders). Remove one or wait for the queue to move.";
                return false;
            }

            var plan = _planner.Plan(forgeGuid, recipeId, quantity);
            // A queued order is checked against the credit reserve when its turn comes, not now.
            string reason = CraftOrderGate.Check(plan, maxFees, checkReserve: !toQueue, out long liveFees);
            if (reason.Length > 0)
            {
                error = liveFees >= 0 ? reason + " Plan again to see why." : reason;
                return false;
            }
            if (!CraftOrderBuilder.TryBuild(plan, NewOrderId(), DateTime.UtcNow, out var order, out error)) return false;

            if (toQueue)
            {
                queued = new QueuedCraftOrder
                {
                    Id = Guid.NewGuid().ToString("N").Substring(0, 8),
                    ForgeSiteId = order.ForgeSiteId,
                    ForgeName = order.ForgeName,
                    RecipeId = order.RecipeId,
                    TargetLabel = order.TargetLabel,
                    Quantity = order.Quantity,
                    PreviewFees = plan.Totals.TotalFees,
                    Source = SourceText(source),
                    AddedUtc = DateTime.UtcNow
                };
                _queue.Items.Add(queued);
                Plugin.Log?.LogInfo($"[CraftOrder] Queued {queued.Label} as #{_queue.Items.Count} (from {queued.Source}).");
                return true;
            }

            Activate(order, $"Confirmed from {SourceText(source)}.");
            started = order;
            Tick();
            return true;
        }

        /// <summary>Stop the active order (unstarted tasks dropped, paid work finishes) and pause the queue behind it.</summary>
        public bool Stop(out string message)
        {
            var order = Active;
            if (order != null && order.IsActive)
            {
                if (!CraftOrderScheduler.Stop(order, DateTime.UtcNow, out message)) return false;
                if (_queue.Items.Count > 0)
                    _queue.HoldOn(CraftQueueHold.Stopped, $"Queue paused because you stopped the running order. Resume to continue with {_queue.Next.Label}.");
                message = order.Message + (_queue.Items.Count > 0 ? $" The queue ({_queue.Items.Count}) is paused." : string.Empty);
                AfterChange(order);
                return true;
            }
            if (_queue.Items.Count > 0 && !_queue.IsHeld) return PauseQueue(out message);
            message = order != null ? "The order is already stopped; its paid jobs are finishing."
                : _queue.IsHeld ? "The queue is already paused."
                : "There is no active order.";
            return false;
        }

        /// <summary>Keep the queued orders from starting (the active order carries on) until Resume.</summary>
        public bool PauseQueue(out string message)
        {
            if (_queue.Items.Count == 0)
            {
                message = "The queue is empty.";
                return false;
            }
            if (_queue.IsHeld)
            {
                message = "The queue is already paused.";
                return false;
            }
            _queue.HoldOn(CraftQueueHold.Stopped, "Queue paused by you. Resume to continue.");
            message = $"Queue paused; {_queue.Items.Count} order(s) waiting.";
            Plugin.Log?.LogInfo("[CraftOrder] " + message);
            return true;
        }

        public string PauseQueueJson()
            => PauseQueue(out string message) ? new JsonObject { { "ok", true }, { "message", message } }.ToString() : Error(message);

        /// <summary>Resume a paused order, or else a paused queue.</summary>
        public bool Resume(out string message)
        {
            if (!OrdersEnabled)
            {
                message = OrdersOffReason + " Plans are preview only, so nothing can be resumed.";
                return false;
            }
            var order = Active;
            if (order != null && order.State == CraftOrderState.Paused)
            {
                // The cancels of tasks being retried are spent: a retried shipment reuses its route name.
                var retried = order.Tasks.Where(t => t.State == CraftOrderTaskState.Cancelled).Select(t => t.JobKey).ToList();
                if (!CraftOrderScheduler.Resume(order, DateTime.UtcNow, out message)) return false;
                foreach (var key in retried) _cancelledKeys.Remove(key);
                _lastAlertState = order.State;
                _lastAlertMessage = order.Message;
                message = "Order resumed.";
                _nextTick = 0f;
                Tick();
                return true;
            }
            if (_queue.IsHeld)
            {
                if (!_queue.TryResume(out message)) return false;
                Plugin.Log?.LogInfo("[CraftOrder] " + message);
                _nextTick = 0f;
                Tick();
                if (_queue.IsHeld) message = _queue.HoldReason;
                return true;
            }
            if (order != null)
            {
                // Not paused: the scheduler only explains why (running, or stopped and finishing).
                CraftOrderScheduler.Resume(order, DateTime.UtcNow, out message);
                return false;
            }
            message = "There is nothing to resume.";
            return false;
        }

        public bool RemoveQueued(string id, out string message)
        {
            if (!_queue.Remove(id, out var removed))
            {
                message = "That order is no longer in the queue.";
                return false;
            }
            message = $"Removed {removed.Label} from the queue.";
            Plugin.Log?.LogInfo("[CraftOrder] " + message);
            _nextTick = 0f;
            return true;
        }

        /// <summary>A short-lived token for a previewed plan, so Discord's Start button starts exactly what was shown.</summary>
        public string CreateDraft(CraftPlan plan)
        {
            if (plan == null || !plan.Ok || !plan.Feasible || !OrdersEnabled) return string.Empty;
            return _drafts.Add(new CraftOrderDraft
            {
                ForgeGuid = plan.Target.ForgeSiteId,
                RecipeId = plan.Target.RecipeId,
                Quantity = plan.Target.Quantity,
                TotalFees = plan.Totals.TotalFees,
                Owner = GamePlayer.current
            }, DateTime.UtcNow);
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

        /// <summary>
        /// From the ForgeJob delivery hook: marks the job as having delivered (the positive sign that it finished, issue
        /// #44, M2) and records where the final item went.
        /// </summary>
        public void OnForgeDelivery(string supplyKey, string location)
        {
            var order = Active;
            if (order == null || string.IsNullOrEmpty(supplyKey)) return;
            foreach (var t in order.Tasks)
            {
                if (t.State == CraftOrderTaskState.Started && t.JobKey == supplyKey
                    && (t.Kind == CraftOrderTaskKind.Craft || t.Kind == CraftOrderTaskKind.Final))
                    t.Delivered = true;
            }
            if (string.IsNullOrEmpty(location) || !order.FinalTasks.Any(t => t.JobKey == supplyKey)) return;
            if (string.IsNullOrEmpty(order.DeliveredTo)) order.DeliveredTo = location;
            else if (!order.DeliveredTo.Split(new[] { " and " }, StringSplitOptions.None).Contains(location)) order.DeliveredTo += " and " + location;
        }

        // ------------------------------------------------------------------ save / load

        public JsonObject SaveJsonFor(GamePlayer gp)
        {
            if (gp == null || !ReferenceEquals(gp, _owner)) return null;
            if (_unsupportedSave.IsJsonObject) return _unsupportedSave.AsJsonObject;
            var obj = new JsonObject
            {
                { "version", CraftOrderSaveFormat.Version },
                { "active", Active != null ? OrderToSave(Active) : JsonValue.Null },
                { "history", new JsonArray(_history.Select(o => (JsonValue)OrderToSave(o)).ToArray()) }
            };
            var keys = new JsonArray();
            if (Active != null)
            {
                foreach (var t in Active.Tasks) if (!string.IsNullOrEmpty(t.JobKey) && _cancelledKeys.Contains(t.JobKey)) keys.Add(t.JobKey);
            }
            obj["cancelled"] = keys;
            obj["queue"] = new JsonObject
            {
                { "hold", _queue.Hold.ToString() }, { "holdReason", _queue.HoldReason }, { "heldFees", _queue.HeldFees },
                { "items", new JsonArray(_queue.Items.Select(q => (JsonValue)new JsonObject
                    {
                        { "id", q.Id }, { "forge", q.ForgeSiteId }, { "forgeName", q.ForgeName }, { "recipe", q.RecipeId },
                        { "label", q.TargetLabel }, { "quantity", q.Quantity }, { "previewFees", q.PreviewFees },
                        { "acceptedFees", q.AcceptedFees }, { "source", q.Source }, { "added", Iso(q.AddedUtc) }
                    }).ToArray()) }
            };
            return obj;
        }

        public void OnPlayerLoaded(GamePlayer gp, JsonValue saved)
        {
            _owner = gp;
            _drafts.Clear();
            Active = null;
            _history.Clear();
            _cancelledKeys.Clear();
            ClearQueue();
            _world.Refresh();
            _unsupportedSave = JsonValue.Null;
            _unsupportedReason = string.Empty;
            if (!saved.IsJsonObject) return;
            if (!CraftOrderSaveFormat.IsSupported(saved, out string unsupported))
            {
                _unsupportedSave = saved;
                _unsupportedReason = unsupported;
                Plugin.Log?.LogWarning($"[CraftOrder] The saved craft orders were {unsupported}. They are kept unchanged and craft orders stay off for this save.");
                return;
            }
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
                if (o["queue"].IsJsonObject)
                {
                    var q = o["queue"].AsJsonObject;
                    if (q["items"].IsJsonArray)
                    {
                        foreach (var v in q["items"].AsJsonArray)
                        {
                            if (!v.IsJsonObject) continue;
                            var e = v.AsJsonObject;
                            _queue.Items.Add(new QueuedCraftOrder
                            {
                                Id = Str(e, "id"), ForgeSiteId = Str(e, "forge"), ForgeName = Str(e, "forgeName"), RecipeId = Str(e, "recipe"),
                                TargetLabel = Str(e, "label"), Quantity = Int(e, "quantity"), PreviewFees = Long(e, "previewFees"),
                                AcceptedFees = e["acceptedFees"].IsNumber ? Long(e, "acceptedFees") : -1, Source = Str(e, "source"), AddedUtc = Date(e, "added")
                            });
                        }
                    }
                    var hold = Enum(q, "hold", CraftQueueHold.None);
                    if (hold != CraftQueueHold.None) _queue.HoldOn(hold, Str(q, "holdReason"), q["heldFees"].IsNumber ? Long(q, "heldFees") : -1);
                    if (_queue.Items.Count > 0) Plugin.Log?.LogInfo($"[CraftOrder] Loaded {_queue.Items.Count} queued order(s){(_queue.IsHeld ? " (queue paused)" : string.Empty)}.");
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
                ClearQueue();
            }
        }

        private void ClearQueue()
        {
            _queue.Items.Clear();
            _queue.Release();
        }

        private void EnsureOwner(GamePlayer gp)
        {
            if (ReferenceEquals(gp, _owner)) return;
            // A different session without our load hook (e.g. a new game): orders belong to the old save.
            _owner = gp;
            _drafts.Clear();
            _unsupportedSave = JsonValue.Null;
            _unsupportedReason = string.Empty;
            Active = null;
            _history.Clear();
            _cancelledKeys.Clear();
            ClearQueue();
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
                    { "paid", t.FeePaid }, { "started", Iso(t.StartedUtc) }, { "done", Iso(t.DoneUtc) },
                    { "part", t.Part }, { "parts", t.Parts }, { "delivered", t.Delivered }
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
                        JobKey = Str(t, "key"), FeePaid = Long(t, "paid"), StartedUtc = Date(t, "started"), DoneUtc = Date(t, "done"),
                        Part = Int(t, "part"), Parts = Int(t, "parts"),
                        Delivered = t["delivered"].IsBoolean && t["delivered"].AsBoolean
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
            // A saved Running order resumes running; the scheduler only starts tasks that are still pending, and pauses it
            // instead when craft orders are turned off.
            return o;
        }

        // ------------------------------------------------------------------ HTTP (main thread)

        public JsonObject StatusObject()
        {
            var a = Active;
            return new JsonObject
            {
                { "ordersEnabled", OrdersEnabled && _unsupportedSave.IsNull },
                { "unsupportedSave", _unsupportedReason },
                { "queued", _queue.Items.Count },
                { "queuePaused", _queue.IsHeld },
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
            using var perf = CraftPerf.Measure("http.craftorders");
            var gp = GamePlayer.current;
            if (gp != null) EnsureOwner(gp);
            return new JsonObject
            {
                { "ok", true },
                { "ordersEnabled", OrdersEnabled },
                { "active", Active != null ? OrderJson(Active, includeLog: true) : JsonValue.Null },
                { "history", new JsonArray(_history.Select(o => (JsonValue)OrderJson(o, includeLog: false)).ToArray()) },
                { "queue", QueueJson() }
            }.ToString();
        }

        public JsonObject QueueJson()
        {
            var items = new JsonArray();
            int n = 0;
            foreach (var q in _queue.Items)
            {
                items.Add(new JsonObject
                {
                    { "id", q.Id }, { "position", ++n }, { "label", q.TargetLabel }, { "quantity", q.Quantity }, { "forgeName", q.ForgeName },
                    { "text", q.Label }, { "previewFees", q.PreviewFees }, { "feeCap", q.FeeCap }, { "source", q.Source }, { "addedUtc", Iso(q.AddedUtc) }
                });
            }
            return new JsonObject
            {
                { "count", _queue.Items.Count }, { "max", CraftOrderQueue.MaxQueued },
                { "paused", _queue.IsHeld }, { "hold", _queue.Hold.ToString() }, { "holdReason", _queue.HoldReason },
                { "canAcceptFees", _queue.Hold == CraftQueueHold.Blocked && _queue.HeldFees >= 0 }, { "heldFees", _queue.HeldFees },
                { "items", items }
            };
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
                    if (!_drafts.TryTake(draftId, GamePlayer.current, DateTime.UtcNow, out var d, out string draftError))
                        return Error(draftError);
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

                if (!TrySubmit(forgeGuid, recipeId, qty, maxFees, source, out var order, out var queued, out string error)) return Error(error);
                if (queued != null)
                {
                    return new JsonObject
                    {
                        { "ok", true }, { "queued", true },
                        { "message", $"Queued as #{_queue.Items.Count}: {queued.Label}. It starts when the orders ahead of it finish." },
                        { "queue", QueueJson() }
                    }.ToString();
                }
                return new JsonObject
                {
                    { "ok", true }, { "queued", false },
                    { "message", $"Order started: {order.Quantity}× {order.TargetLabel} at {order.ForgeName}." },
                    { "order", OrderJson(order, includeLog: true) }, { "queue", QueueJson() }
                }.ToString();
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogError($"[CraftOrder] Start failed: {ex}");
                return Error("Could not start the order: " + ex.Message);
            }
        }

        public string StopJson()
            => Stop(out string message) ? new JsonObject { { "ok", true }, { "message", message } }.ToString() : Error(message);

        public string ResumeJson()
            => Resume(out string message) ? new JsonObject { { "ok", true }, { "message", message } }.ToString() : Error(message);

        /// <summary>Body: { id } of a queued order.</summary>
        public string RemoveQueuedJson(string body)
        {
            try
            {
                var parsed = JsonReader.Parse(string.IsNullOrWhiteSpace(body) ? "{}" : body);
                string id = parsed.IsJsonObject ? Str(parsed.AsJsonObject, "id") : string.Empty;
                if (string.IsNullOrEmpty(id)) return Error("Missing the queued order's id.");
                return RemoveQueued(id, out string message)
                    ? new JsonObject { { "ok", true }, { "message", message }, { "queue", QueueJson() } }.ToString()
                    : Error(message);
            }
            catch (Exception ex)
            {
                return Error("Could not remove the queued order: " + ex.Message);
            }
        }

        public JsonObject OrderJson(CraftOrder o, bool includeLog)
        {
            var tasks = new JsonArray();
            foreach (var t in o.Tasks)
            {
                string progress = t.State == CraftOrderTaskState.Started ? _world.Progress(o, t) : string.Empty;
                tasks.Add(new JsonObject
                {
                    { "id", t.Id }, { "kind", t.Kind.ToString() }, { "name", t.Label }, { "amount", t.Amount },
                    { "part", t.Part }, { "parts", t.Parts }, { "siteName", t.SiteName }, { "destinationName", t.DestinationName }, { "state", t.State.ToString() },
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

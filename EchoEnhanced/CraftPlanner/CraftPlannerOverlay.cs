using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using UnityEngine;

namespace EchoEnhanced.CraftPlanner.Game
{
    /// <summary>
    /// In-game craft plan window (IMGUI, like the drone loadout overlay). Opened from the Forge window's "Plan craft"
    /// button or the overlay hotkey. Planning changes nothing; a feasible plan can be confirmed as a craft order (two
    /// clicks), and the active order can be stopped or resumed here.
    /// </summary>
    public sealed class CraftPlannerOverlay
    {
        private const int WindowId = 49207;

        private readonly CraftPlannerEngine _engine;
        private readonly EchoEnhancedConfig _config;
        private readonly CraftOrderEngine _orders;
        private bool _confirmStart;

        private Rect _windowRect = new Rect(60f, 80f, 720f, 600f);
        private Vector2 _planScroll = Vector2.zero;
        private Vector2 _pickerScroll = Vector2.zero;
        private Texture2D _opaqueBg;
        private GUIStyle _windowStyle;
        private GUIStyle _wrap;
        private GUIStyle _bold;

        private CraftPlannerCatalog _catalog;
        private int _forgeIndex = -1;
        private string _recipeId = string.Empty;
        private string _recipeLabel = string.Empty;
        private string _search = string.Empty;
        private string _qtyText = "1";
        private bool _pickerOpen;
        private CraftPlan _plan;
        private string _status = string.Empty;

        // The result area (order, queue and plan) is drawn as a list of pre-built rows inside a plain GUI scroll view:
        // texts are built when they change (the order and queue at most once a second), row heights are measured
        // once per width, and only the rows inside the visible part of the scroll view are drawn. IMGUI calls the
        // window several times per frame, so drawing every line of a large plan each time is what made it stutter.
        private const float OrderTextSeconds = 1f;
        private const float RowGap = 2f;
        private CraftPlan _planTextFor;
        private bool _planRowsDirty = true;
        private bool _planRowsWouldQueue;
        private int _planRowsQueueCount = -1;
        private float _orderTextDue;
        private CraftOrder _orderTextFor;
        private CraftOrderState _orderTextState;
        private int _orderTextQueueCount = -1;
        private bool _orderTextQueueHeld;
        private readonly List<Row> _orderRows = new List<Row>();
        private readonly List<Row> _planRows = new List<Row>();
        private float _rowsWidth = -1f;
        private float _buttonHeight = -1f;
        private Action _pendingAction;

        private sealed class Row
        {
            public string Text = string.Empty;
            /// <summary>Null = an empty spacer of <see cref="Space"/> pixels.</summary>
            public GUIStyle Style;
            public float Space;
            public string[] Buttons;
            public Action[] Actions;
            public float[] ButtonWidths;
            public float Height = -1f;
        }

        private string _pickerFor;
        private CraftPlannerCatalog _pickerCatalog;
        private readonly List<KeyValuePair<string, string>> _pickerRows = new List<KeyValuePair<string, string>>();
        private bool _pickerMore;

        public bool Visible { get; set; }

        public CraftPlannerOverlay(CraftPlannerEngine engine, EchoEnhancedConfig config, CraftOrderEngine orders = null)
        {
            _engine = engine;
            _config = config;
            _orders = orders;
        }

        /// <summary>Open for a Forge and exact recipe variant (from the Forge window button), planning quantity 1.</summary>
        public void OpenFor(string forgeGuid, string recipeId, int quantity = 1)
        {
            LoadCatalog();
            SelectForge(forgeGuid);
            SelectRecipe(recipeId);
            _qtyText = Math.Max(1, quantity).ToString(CultureInfo.InvariantCulture);
            _pickerOpen = string.IsNullOrEmpty(_recipeId);
            Visible = true;
            RunPlan();
        }

        public void Toggle()
        {
            if (Visible)
            {
                Visible = false;
                return;
            }
            LoadCatalog();
            if (_forgeIndex < 0 && _catalog != null) SelectForge(_catalog.DefaultForgeGuid);
            _pickerOpen = string.IsNullOrEmpty(_recipeId);
            Visible = true;
        }

        private void LoadCatalog()
        {
            string previousForge = CurrentForge?.Guid;
            try
            {
                _catalog = _engine.Adapter.BuildCatalog();
                _status = _catalog.Ok ? string.Empty : _catalog.Error;
            }
            catch (Exception ex)
            {
                _catalog = null;
                _status = "Could not read recipes: " + ex.Message;
            }
            _forgeIndex = -1;
            if (!string.IsNullOrEmpty(previousForge)) SelectForge(previousForge);
        }

        private CraftForgeInfo CurrentForge
            => _catalog != null && _forgeIndex >= 0 && _forgeIndex < _catalog.Forges.Count ? _catalog.Forges[_forgeIndex] : null;

        private void SelectForge(string guid)
        {
            if (_catalog == null) return;
            int idx = _catalog.Forges.FindIndex(f => string.Equals(f.Guid, guid, StringComparison.OrdinalIgnoreCase));
            if (idx < 0 && _catalog.Forges.Count > 0 && _forgeIndex < 0) idx = string.IsNullOrEmpty(_catalog.DefaultForgeGuid) ? 0 : _catalog.Forges.FindIndex(f => f.Guid == _catalog.DefaultForgeGuid);
            if (idx >= 0) _forgeIndex = idx;
        }

        private void SelectRecipe(string recipeId)
        {
            _recipeId = recipeId ?? string.Empty;
            _recipeLabel = _recipeId;
            if (_catalog == null || string.IsNullOrEmpty(_recipeId)) return;
            foreach (var g in _catalog.Recipes)
            {
                var v = g.Variants.FirstOrDefault(x => x.Id == _recipeId);
                if (v != null)
                {
                    _recipeLabel = VariantLabel(g, v);
                    return;
                }
            }
        }

        private static string VariantLabel(CraftRecipeGroupInfo g, CraftRecipeVariantInfo v)
        {
            string tags = (v.Unlocked ? string.Empty : " [locked]") + (v.Custom ? " [custom]" : string.Empty);
            return $"{g.Name} — {v.Rarity}{(v.Level > 0 ? " L" + v.Level : string.Empty)}{tags}";
        }

        private int Quantity
        {
            get
            {
                if (int.TryParse((_qtyText ?? string.Empty).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int q)) return q;
                return 0;
            }
        }

        private void RunPlan()
        {
            var forge = CurrentForge;
            if (forge == null)
            {
                _plan = CraftPlan.Failure(_catalog != null && _catalog.Forges.Count == 0 ? "You have no Forge outposts." : "Pick a Forge.");
                return;
            }
            if (string.IsNullOrEmpty(_recipeId))
            {
                _plan = CraftPlan.Failure("Pick a recipe variant.");
                return;
            }
            if (Quantity < 1)
            {
                _plan = CraftPlan.Failure("Quantity must be a whole number of at least 1.");
                return;
            }
            _plan = _engine.Plan(forge.Guid, _recipeId, Quantity);
            _planScroll = Vector2.zero;
            _confirmStart = false;
            _planRowsDirty = true;
        }

        // ------------------------------------------------------------------ drawing

        private float Scale()
        {
            float configured = _config?.CraftPlannerUiScale?.Value ?? 0f;
            if (configured > 0.1f) return Mathf.Clamp(configured, 0.75f, 3.0f);
            return Mathf.Clamp(Screen.height / 1080f, 1.0f, 2.5f);
        }

        private void EnsureStyles()
        {
            if (_opaqueBg == null)
            {
                _opaqueBg = new Texture2D(1, 1, TextureFormat.RGBA32, false);
                _opaqueBg.SetPixel(0, 0, new Color(0.10f, 0.12f, 0.16f, 1.0f));
                _opaqueBg.Apply();
            }
            if (_windowStyle == null)
            {
                _windowStyle = new GUIStyle(GUI.skin.window);
                foreach (var st in new[] { _windowStyle.normal, _windowStyle.onNormal, _windowStyle.focused, _windowStyle.onFocused, _windowStyle.active, _windowStyle.onActive, _windowStyle.hover, _windowStyle.onHover })
                {
                    st.background = _opaqueBg;
                }
            }
            if (_wrap == null) _wrap = new GUIStyle(GUI.skin.label) { wordWrap = true, richText = false };
            if (_bold == null)
            {
                // Headings: a highlight colour rather than a bold font (keeps the TextRendering module out of the references).
                _bold = new GUIStyle(GUI.skin.label) { wordWrap = true };
                _bold.normal.textColor = new Color(0.55f, 0.85f, 1f, 1f);
            }
        }

        public void Draw()
        {
            if (!Visible) return;
            using (CraftPerf.Measure("overlay.draw")) DrawScaled();
        }

        private void DrawScaled()
        {
            EnsureStyles();
            float scale = Scale();
            Matrix4x4 prev = GUI.matrix;
            GUI.matrix = Matrix4x4.TRS(Vector3.zero, Quaternion.identity, new Vector3(scale, scale, 1f));
            try
            {
                _windowRect.x = Mathf.Clamp(_windowRect.x, 0f, Mathf.Max(0f, Screen.width / scale - _windowRect.width));
                _windowRect.y = Mathf.Clamp(_windowRect.y, 0f, Mathf.Max(0f, Screen.height / scale - _windowRect.height));
                _windowRect = GUILayout.Window(WindowId, _windowRect, DrawWindow, "Craft Planner", _windowStyle);
            }
            finally
            {
                GUI.matrix = prev;
            }
        }

        private void DrawWindow(int id)
        {
            try
            {
                DrawWindowContents();
            }
            catch (Exception ex)
            {
                GUILayout.Label("Overlay error: " + ex.Message, _wrap);
                Plugin.Log?.LogDebug($"[CraftPlanner] Overlay draw error: {ex}");
            }
            GUI.DragWindow(new Rect(0, 0, 10000, 22));
        }

        private void DrawWindowContents()
        {
            GUILayout.Label(_orders != null && _orders.OrdersEnabled
                ? "Planning changes nothing. Start order lets ECHO run the jobs and shipments for a feasible plan."
                : "Preview only: nothing is crafted, shipped, reserved or bought.", _wrap);
            if (!string.IsNullOrEmpty(_status)) GUILayout.Label(_status, _wrap);

            // Forge
            GUILayout.BeginHorizontal();
            GUILayout.Label("Forge:", GUILayout.Width(70));
            int forgeCount = _catalog?.Forges.Count ?? 0;
            GUI.enabled = forgeCount > 1;
            if (GUILayout.Button("<", GUILayout.Width(26))) { _forgeIndex = (_forgeIndex - 1 + forgeCount) % Math.Max(1, forgeCount); _plan = null; }
            GUI.enabled = true;
            var forge = CurrentForge;
            GUILayout.Label(forge != null ? $"{forge.Name} ({forge.SystemName}, T{forge.Tier}){(forge.Docked ? " · docked" : string.Empty)}" : "(no Forge outposts)", GUILayout.ExpandWidth(true));
            GUI.enabled = forgeCount > 1;
            if (GUILayout.Button(">", GUILayout.Width(26))) { _forgeIndex = (_forgeIndex + 1) % Math.Max(1, forgeCount); _plan = null; }
            GUI.enabled = true;
            if (GUILayout.Button("Reload", GUILayout.Width(64))) LoadCatalog();
            GUILayout.EndHorizontal();

            // Recipe
            GUILayout.BeginHorizontal();
            GUILayout.Label("Recipe:", GUILayout.Width(70));
            GUILayout.Label(string.IsNullOrEmpty(_recipeLabel) ? "(pick one)" : _recipeLabel, GUILayout.ExpandWidth(true));
            if (GUILayout.Button(_pickerOpen ? "Hide list" : "Change", GUILayout.Width(80))) _pickerOpen = !_pickerOpen;
            GUILayout.EndHorizontal();
            if (_pickerOpen) DrawPicker();

            // Quantity
            GUILayout.BeginHorizontal();
            GUILayout.Label("Quantity:", GUILayout.Width(70));
            if (GUILayout.Button("-", GUILayout.Width(26))) _qtyText = Math.Max(1, Quantity - 1).ToString(CultureInfo.InvariantCulture);
            _qtyText = GUILayout.TextField(_qtyText ?? "1", 6, GUILayout.Width(60));
            if (GUILayout.Button("+", GUILayout.Width(26))) _qtyText = Math.Max(1, Quantity + 1).ToString(CultureInfo.InvariantCulture);
            GUILayout.FlexibleSpace();
            if (GUILayout.Button("Plan", GUILayout.Width(90))) RunPlan();
            if (GUILayout.Button("Close", GUILayout.Width(70))) Visible = false;
            GUILayout.EndHorizontal();

            GUILayout.Space(4);
            float viewHeight = _pickerOpen ? 260f : 400f;
            Rect view = GUILayoutUtility.GetRect(10f, viewHeight, GUILayout.ExpandWidth(true), GUILayout.Height(viewHeight));
            if (Event.current.type == EventType.Layout)
            {
                RefreshRows();
                return;
            }
            DrawRows(view);
            if (_pendingAction != null)
            {
                var action = _pendingAction;
                _pendingAction = null;
                action();
            }
        }

        private void DrawPicker()
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label("Search:", GUILayout.Width(70));
            _search = GUILayout.TextField(_search ?? string.Empty, 60, GUILayout.ExpandWidth(true));
            GUILayout.EndHorizontal();
            _pickerScroll = GUILayout.BeginScrollView(_pickerScroll, GUILayout.Height(130f));
            if (_catalog == null || !_catalog.Ok)
            {
                GUILayout.Label("No recipe list (not in game?).", _wrap);
            }
            else
            {
                string q = (_search ?? string.Empty).Trim();
                if (!string.Equals(q, _pickerFor, StringComparison.Ordinal) || !ReferenceEquals(_catalog, _pickerCatalog))
                {
                    if (Event.current.type == EventType.Layout) BuildPickerRows(q);
                }
                foreach (var row in _pickerRows)
                {
                    if (GUILayout.Button(row.Value, GUILayout.ExpandWidth(true)))
                    {
                        _recipeId = row.Key;
                        _recipeLabel = row.Value;
                        _pickerOpen = false;
                        RunPlan();
                        break;
                    }
                }
                if (_pickerMore) GUILayout.Label("More matches: refine the search.", _wrap);
                if (_pickerRows.Count == 0) GUILayout.Label(q.Length > 0 ? "No recipe matches." : "Type to search all recipes (unlocked ones are listed first).", _wrap);
            }
            GUILayout.EndScrollView();
        }

        private void BuildPickerRows(string q)
        {
            _pickerFor = q;
            _pickerCatalog = _catalog;
            _pickerRows.Clear();
            _pickerMore = false;
            if (_catalog == null || !_catalog.Ok) return;
            foreach (var g in _catalog.Recipes)
            {
                if (q.Length > 0 && g.Name.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0 && g.ParentId.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0) continue;
                if (q.Length == 0 && !g.Variants.Any(v => v.Unlocked)) continue;
                foreach (var v in g.Variants)
                {
                    if (_pickerRows.Count >= 60)
                    {
                        _pickerMore = true;
                        return;
                    }
                    _pickerRows.Add(new KeyValuePair<string, string>(v.Id, VariantLabel(g, v)));
                }
            }
        }

        // ------------------------------------------------------------------ result rows

        private static Row Text(string text, GUIStyle style) => new Row { Text = text ?? string.Empty, Style = style };
        private static Row Gap(float px) => new Row { Space = px };

        private static Row Buttons(string text, GUIStyle style, params (string Label, Action Action)[] buttons)
            => new Row
            {
                Text = text ?? string.Empty,
                Style = style,
                Buttons = buttons.Select(b => b.Label).ToArray(),
                Actions = buttons.Select(b => b.Action).ToArray()
            };

        /// <summary>Layout pass only: rebuild whatever changed, so every pass of one frame draws the same rows.</summary>
        private void RefreshRows()
        {
            if (_orders != null)
            {
                var order = _orders.Active;
                var queue = _orders.Queue;
                if (Time.unscaledTime >= _orderTextDue || !ReferenceEquals(order, _orderTextFor) || (order != null && order.State != _orderTextState)
                    || queue.Items.Count != _orderTextQueueCount || queue.IsHeld != _orderTextQueueHeld)
                {
                    BuildOrderRows(order);
                }
            }
            bool wouldQueue = _orders != null && _orders.WouldQueue;
            int queueCount = _orders?.Queue.Items.Count ?? 0;
            if (_planRowsDirty || !ReferenceEquals(_plan, _planTextFor) || wouldQueue != _planRowsWouldQueue || queueCount != _planRowsQueueCount)
            {
                BuildPlanRows(_plan);
                _planRowsWouldQueue = wouldQueue;
                _planRowsQueueCount = queueCount;
            }
        }

        private void DrawRows(Rect view)
        {
            if (_buttonHeight < 0f) _buttonHeight = Mathf.Max(20f, GUI.skin.button.CalcHeight(new GUIContent("Xy"), 100f));
            float width = Mathf.Max(100f, view.width - 20f); // room for the vertical scrollbar
            if (Mathf.Abs(width - _rowsWidth) > 0.5f)
            {
                _rowsWidth = width;
                foreach (var r in _orderRows) r.Height = -1f;
                foreach (var r in _planRows) r.Height = -1f;
            }
            float total = 0f;
            foreach (var r in _orderRows) total += Measure(r, width) + RowGap;
            foreach (var r in _planRows) total += Measure(r, width) + RowGap;

            _planScroll = GUI.BeginScrollView(view, _planScroll, new Rect(0f, 0f, width, Mathf.Max(total, 1f)));
            float top = _planScroll.y - 4f, bottom = _planScroll.y + view.height + 4f;
            float y = 0f;
            foreach (var list in new[] { _orderRows, _planRows })
            {
                foreach (var r in list)
                {
                    if (y + r.Height >= top && y <= bottom) DrawRow(r, new Rect(0f, y, width, r.Height));
                    y += r.Height + RowGap;
                }
            }
            GUI.EndScrollView();
        }

        private float Measure(Row r, float width)
        {
            if (r.Height >= 0f) return r.Height;
            if (r.Style == null)
            {
                r.Height = r.Space;
                return r.Height;
            }
            float buttons = 0f;
            if (r.Buttons != null)
            {
                r.ButtonWidths = r.Buttons.Select(b => Mathf.Ceil(GUI.skin.button.CalcSize(new GUIContent(b)).x) + 12f).ToArray();
                buttons = r.ButtonWidths.Sum() + 6f * r.ButtonWidths.Length;
            }
            float textHeight = r.Text.Length == 0 ? 0f : r.Style.CalcHeight(new GUIContent(r.Text), Mathf.Max(60f, width - buttons));
            r.Height = Mathf.Ceil(Mathf.Max(textHeight, r.Buttons != null ? _buttonHeight : 0f));
            return r.Height;
        }

        private void DrawRow(Row r, Rect rect)
        {
            if (r.Style == null) return;
            if (r.Buttons == null)
            {
                GUI.Label(rect, r.Text, r.Style);
                return;
            }
            float x;
            if (r.Text.Length == 0)
            {
                x = rect.x; // buttons only: left-aligned
            }
            else
            {
                float buttons = r.ButtonWidths.Sum() + 6f * r.ButtonWidths.Length;
                GUI.Label(new Rect(rect.x, rect.y, rect.width - buttons, rect.height), r.Text, r.Style);
                x = rect.xMax - buttons + 6f;
            }
            for (int i = 0; i < r.Buttons.Length; i++)
            {
                if (GUI.Button(new Rect(x, rect.y, r.ButtonWidths[i], _buttonHeight), r.Buttons[i]) && r.Actions[i] != null) _pendingAction = r.Actions[i];
                x += r.ButtonWidths[i] + 6f;
            }
        }

        private void AfterOrderAction(string message)
        {
            _status = message;
            _orderTextDue = 0f;
            _planRowsDirty = true;
        }

        private void BuildOrderRows(CraftOrder order)
        {
            _orderTextFor = order;
            _orderTextState = order?.State ?? CraftOrderState.Completed;
            _orderTextDue = Time.unscaledTime + OrderTextSeconds;
            var queue = _orders.Queue;
            _orderTextQueueCount = queue.Items.Count;
            _orderTextQueueHeld = queue.IsHeld;
            _orderRows.Clear();

            if (order == null)
            {
                var last = _orders.History.FirstOrDefault();
                if (last != null)
                {
                    _orderRows.Add(Text("Last order", _bold));
                    _orderRows.Add(Text(CraftOrderText.Summary(last), _wrap));
                    _orderRows.Add(Gap(6f));
                }
            }
            else
            {
                _orderRows.Add(Text("Active order", _bold));
                _orderRows.Add(Text(CraftOrderText.Summary(order), _wrap));
                var actions = new List<(string, Action)>();
                if (order.State == CraftOrderState.Paused)
                    actions.Add(("Resume", () => { _orders.Resume(out string m); AfterOrderAction(m); }));
                if (order.IsActive)
                    actions.Add(("Stop order", () => { _orders.Stop(out string m); AfterOrderAction(m); }));
                if (actions.Count > 0) _orderRows.Add(Buttons(string.Empty, _wrap, actions.ToArray()));
                foreach (var t in order.Tasks)
                {
                    string detail = t.State == CraftOrderTaskState.Started ? _orders.ProgressFor(order, t) : t.State == CraftOrderTaskState.Pending ? t.Waiting : string.Empty;
                    _orderRows.Add(Text($"  [{CraftOrderText.TaskStateLabel(t.State)}] {t.Label}{(string.IsNullOrEmpty(detail) ? string.Empty : " — " + detail)}", _wrap));
                }
            }

            if (queue.Items.Count > 0 || queue.IsHeld)
            {
                _orderRows.Add(Gap(4f));
                _orderRows.Add(Text($"Queue ({queue.Items.Count}/{CraftOrderQueue.MaxQueued}){(queue.IsHeld ? ", paused" : string.Empty)}", _bold));
                if (queue.IsHeld)
                {
                    _orderRows.Add(Text(queue.HoldReason, _wrap));
                    bool orderNeedsResume = order != null && order.State == CraftOrderState.Paused;
                    if (!orderNeedsResume)
                        _orderRows.Add(Buttons(string.Empty, _wrap, (queue.HeldFees >= 0 ? "Resume queue (accept new fees)" : "Resume queue", () => { _orders.Resume(out string m); AfterOrderAction(m); })));
                }
                else
                {
                    _orderRows.Add(Buttons(string.Empty, _wrap, ("Pause queue", () => { _orders.PauseQueue(out string m); AfterOrderAction(m); })));
                }
                int n = 0;
                foreach (var q in queue.Items)
                {
                    string id = q.Id;
                    _orderRows.Add(Buttons($"  {++n}. {q.Label} (quoted {CraftPlanText.Credits(q.PreviewFees)})", _wrap,
                        ("Remove", () => { _orders.RemoveQueued(id, out string m); AfterOrderAction(m); })));
                }
            }
            if (order != null || queue.Items.Count > 0) _orderRows.Add(Gap(8f));
        }

        private void BuildPlanRows(CraftPlan plan)
        {
            _planTextFor = plan;
            _planRowsDirty = false;
            _planRows.Clear();
            if (plan == null)
            {
                _planRows.Add(Text("Pick a Forge and recipe, then press Plan.", _wrap));
                return;
            }
            _planRows.Add(Text(CraftPlanText.Headline(plan), _bold));
            if (!plan.Ok) return;
            _planRows.Add(Text(CraftPlanText.TotalsLine(plan), _wrap));
            string split = CraftPlanText.SplitLine(plan);
            if (split.Length > 0) _planRows.Add(Text(split, _wrap));
            AddStartRows(plan);
            var name = CraftPlanText.NameLookup(plan);

            Section("Shortages", plan.Shortages.Count == 0 ? new[] { "None." } : plan.Shortages.Select(s => CraftPlanText.ShortageLine(s) + " — " + s.Detail));

            Section("Steps (proposed, nothing is started)", plan.Steps.SelectMany(s =>
            {
                var lines = new List<string> { CraftPlanText.StepLine(s, name) };
                if (s.SiteOptions.Count > 1)
                {
                    lines.AddRange(s.SiteOptions.Select(o => $"      {(o.Default ? "[default] " : "")}{o.SiteName}{(o.Local ? " (local)" : "")}: ~{CraftPlanText.Duration(o.FinishSeconds)}, {CraftPlanText.Credits(o.Fee)}{(string.IsNullOrEmpty(o.Note) ? "" : " — " + o.Note)}"));
                }
                lines.AddRange(s.Notes.Select(n => "      " + n));
                return lines;
            }));

            Section("Stock and demand", plan.Lines.Select(l =>
                $"{l.Name}: need {CraftPlanText.Count(l.Required)} · Forge {l.FromForgeStock} · depot {l.FromSupplyDepot} · on site {l.FromSiteStock} · Global Depots {l.FromGlobalDepots} · surplus {l.FromSurplus} · made {l.Produced} · missing {l.Missing} · left over {l.Leftover}"
                + (l.NotShippableElsewhere > 0 ? $" · {l.NotShippableElsewhere} not shippable elsewhere" : string.Empty)));

            Section("Global Depots quote (no routes created)", plan.Pulls.Count == 0 ? new[] { "No pulls needed or possible within the limits." } : plan.Pulls.Select(CraftPlanText.PullLine));
            if (plan.RejectedSources.Count > 0)
            {
                Section("Skipped sources (limits)", plan.RejectedSources.Select(r => $"{r.Count:N0}x {r.Name} at {r.SourceName}: {r.Reason}"));
            }
            if (plan.NotShippable.Count > 0)
            {
                Section("Present but not shippable (move manually)", plan.NotShippable.Select(n => $"{n.Count:N0}x {n.Name} at {n.SiteName} ({n.Location}): {n.Reason}"));
            }
            if (plan.Ambiguities.Count > 0)
            {
                Section("More than one producer (default marked)", plan.Ambiguities.SelectMany(a =>
                    new[] { a.Name + ":" }.Concat(a.Candidates.Select(c => $"      {(c.Default ? "[default] " : "")}{c.Name}{(c.Locked ? " (locked)" : "")}{(c.Cyclic ? " (circular)" : "")}{(c.Custom ? " (custom)" : "")}"))));
            }
            if (plan.Warnings.Count > 0) Section("Warnings", plan.Warnings);
            if (plan.Unknowns.Count > 0) Section("Unknowns (check in game)", plan.Unknowns);
        }

        private void AddStartRows(CraftPlan plan)
        {
            if (_orders == null || !_orders.OrdersEnabled) return;
            if (!plan.Feasible)
            {
                _planRows.Add(Text("This plan has shortages, so it can't be started as an order.", _wrap));
                return;
            }
            bool queue = _orders.WouldQueue;
            if (queue && _orders.Queue.Items.Count >= CraftOrderQueue.MaxQueued)
            {
                _planRows.Add(Text($"The queue is full ({CraftOrderQueue.MaxQueued} orders).", _wrap));
                return;
            }
            if (!_confirmStart)
            {
                string label = $"{(queue ? "Queue order" : "Start order")} (quoted fees {CraftPlanText.Credits(plan.Totals.TotalFees)})";
                _planRows.Add(Buttons(string.Empty, _wrap, (label, () => { _confirmStart = true; _planRowsDirty = true; })));
                return;
            }
            _planRows.Add(Text(queue
                ? $"Queue it as #{_orders.Queue.Items.Count + 1}? It's planned again with live stock when its turn comes, and the queue pauses if it can't start as shown."
                : $"Start {plan.Steps.Count} step(s) and {plan.Pulls.Count} shipment(s)? The game charges each fee when it starts.", _wrap));
            _planRows.Add(Buttons(string.Empty, _wrap,
                ("Confirm", () => ConfirmStart(plan)),
                ("Cancel", () => { _confirmStart = false; _planRowsDirty = true; })));
        }

        private void ConfirmStart(CraftPlan plan)
        {
            _confirmStart = false;
            _planRowsDirty = true;
            _orderTextDue = 0f;
            var forge = CurrentForge;
            if (forge == null) _status = "Could not start: pick a Forge.";
            else if (_orders.TrySubmit(forge.Guid, _recipeId, Quantity, plan.Totals.TotalFees, "the in-game overlay", out var order, out var queued, out string error))
                _status = queued != null ? $"Queued as #{_orders.Queue.Items.Count}: {queued.Label}." : $"Order started: {order.Quantity}× {order.TargetLabel}.";
            else _status = "Could not start: " + error;
        }

        /// <summary>A heading plus one row per line.</summary>
        private void Section(string title, IEnumerable<string> lines)
        {
            _planRows.Add(Gap(4f));
            _planRows.Add(Text(title, _bold));
            foreach (var l in lines) _planRows.Add(Text(l, _wrap));
        }
    }
}

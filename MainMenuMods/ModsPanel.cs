using System;
using System.Linq;
using Behaviour.UI;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace MainMenuMods
{
    internal sealed partial class ModsPanel : IDisposable
    {
        private const float TabWidth = 94f;
        private const float TabHeight = 40f;
        private const float DesignHeight = 800f;
        private static readonly Color PanelColor = new Color32(14, 23, 34, 250);
        private static readonly Color ButtonColor = new Color32(39, 62, 79, 255);
        private static readonly Color Bright = new Color32(231, 241, 248, 255);
        private static readonly Color Muted = new Color32(178, 199, 214, 255);
        private static readonly Color Accent = new Color32(161, 224, 249, 255);
        private static readonly Color Warning = new Color32(255, 205, 146, 255);

        private readonly RectTransform _parent;
        private readonly Canvas _canvas;
        private readonly Button[] _menuButtons;
        private readonly Rect[] _buttonBounds;
        private readonly Vector3[] _corners = new Vector3[4];
        private readonly TMP_FontAsset _font;
        private readonly RectTransform _root;
        private readonly RectTransform _shade;
        private readonly RectTransform _panel;
        private readonly CancelButton _tab;
        private readonly CancelButton _close;
        private readonly ScrollSelection _scrollFocus;
        private readonly ScrollRect _scroll;
        private PanelSide? _side;
        private MenuEntry _entry;
        private Button _entryButton;
        private Selectable _lastMenuSelection;
        private bool _open;
        private bool _seedFocus = true;

        public static ModsPanel Create(MainMenuUI menu, StartupReport report, ModStore store, bool canManage, Action<string> warn)
        {
            var buttons = menu.GetComponentsInChildren<Button>(true);
            var canvas = menu.GetComponentInParent<Canvas>();
            if (!canvas && buttons.Length > 0)
                canvas = buttons[0].GetComponentInParent<Canvas>();
            if (!canvas)
                return null;

            var label = menu.GetComponentInChildren<TMP_Text>(true);
            var parent = menu.transform as RectTransform ?? (RectTransform)canvas.transform;
            return new ModsPanel(parent, canvas.rootCanvas, buttons, label ? label.font : null, report, store, canManage, warn);
        }

        private ModsPanel(RectTransform parent, Canvas canvas, Button[] buttons, TMP_FontAsset font,
            StartupReport report, ModStore store, bool canManage, Action<string> warn)
        {
            _parent = parent;
            _canvas = canvas;
            _menuButtons = buttons;
            _buttonBounds = new Rect[buttons.Length];
            _font = font;
            _root = AddRect(parent, "Main Menu Mods");
            _root.gameObject.AddComponent<LayoutElement>().ignoreLayout = true;

            _shade = AddRect(_root, "Modal backdrop");
            Fill(_shade, 0, 0, 0, 0);
            var backdrop = _shade.gameObject.AddComponent<Button>();
            backdrop.targetGraphic = AddImage(_shade, new Color(0, 0, 0, 0.62f));
            backdrop.transition = Selectable.Transition.None;
            backdrop.navigation = new Navigation { mode = Navigation.Mode.None };
            backdrop.onClick.AddListener(ClosePanel);

            _tab = AddButton(_root, "Mods", OpenPanel, ReturnToMenu);
            _panel = AddRect(_root, "Mods panel");
            AddImage(_panel, PanelColor);
            var title = AddText(_panel, "Mod Manager", 26, Accent);
            title.rectTransform.anchorMin = new Vector2(0, 1);
            title.rectTransform.anchorMax = Vector2.one;
            title.rectTransform.offsetMin = new Vector2(16, -56);
            title.rectTransform.offsetMax = new Vector2(-102, 0);
            title.alignment = TextAlignmentOptions.MidlineLeft;
            _close = AddButton(_panel, "Close", ClosePanel, ClosePanel);
            var closeRect = (RectTransform)_close.transform;
            closeRect.anchorMin = closeRect.anchorMax = closeRect.pivot = Vector2.one;
            closeRect.anchoredPosition = new Vector2(-12, -9);
            closeRect.sizeDelta = new Vector2(78, 36);

            var scrollRect = AddRect(_panel, "Mod list");
            Fill(scrollRect, 12, 101, 12, 12);
            _scroll = scrollRect.gameObject.AddComponent<ScrollRect>();
            _scroll.horizontal = false;
            _scroll.movementType = ScrollRect.MovementType.Clamped;
            _scroll.scrollSensitivity = 36;

            var viewport = AddRect(scrollRect, "Viewport");
            Fill(viewport, 0, 0, 16, 0);
            viewport.gameObject.AddComponent<RectMask2D>();
            _scrollFocus = viewport.gameObject.AddComponent<ScrollSelection>();
            _scrollFocus.targetGraphic = AddImage(viewport, Color.white);
            _scrollFocus.colors = FocusColors(new Color32(22, 35, 48, 255), new Color32(42, 68, 86, 255));
            _scrollFocus.navigation = new Navigation { mode = Navigation.Mode.Explicit };
            _scrollFocus.Scroll = _scroll;
            _scrollFocus.Cancel = ClosePanel;

            _scroll.viewport = viewport;
            _scroll.verticalScrollbar = AddScrollbar(scrollRect);
            _launchContent = CreateContent(viewport, "Startup entries");
            AddStartupReport(_launchContent, report);
            _installedContent = CreateContent(viewport, "Installed DLLs");
            _installedTab = AddPageTab("Installed", 0, true);
            _launchTab = AddPageTab("This Launch", 0.5f, false);
            _store = store;
            _canManage = canManage;
            _warn = warn;
            BuildInstalled();
            ShowPage(true);
        }

        private static RectTransform CreateContent(RectTransform viewport, string name)
        {
            var content = AddRect(viewport, name);
            content.anchorMin = new Vector2(0, 1);
            content.anchorMax = Vector2.one;
            content.pivot = new Vector2(0.5f, 1);
            content.sizeDelta = Vector2.zero;
            var layout = content.gameObject.AddComponent<VerticalLayoutGroup>();
            layout.padding = new RectOffset(10, 10, 10, 10);
            layout.spacing = 8;
            layout.childControlWidth = true;
            layout.childControlHeight = true;
            layout.childForceExpandHeight = false;
            content.gameObject.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            return content;
        }

        private void AddStartupReport(RectTransform content, StartupReport report)
        {
            AddText(content, $"Loaded Mods ({report.Loaded.Length})", 19, Accent);
            if (report.Loaded.Length == 0)
                AddText(content, "No mods in the BepInEx registry.", 16, Muted);
            foreach (var mod in report.Loaded)
                AddText(content, $"{mod.Name}  v{mod.Version}\n{mod.Guid}", 16, Bright);

            AddText(content, $"Skipped or Failed ({report.Failures.Length})", 19, Accent);
            if (!report.Complete)
                AddText(content, "Startup diagnostics are incomplete. Some load errors may be missing.", 16, Warning);
            if (report.Failures.Length == 0)
                AddText(content, "No startup skips or failures found.", 16, Muted);
            foreach (var failure in report.Failures)
            {
                AddText(content, $"{failure.Kind} · {failure.Plugin}", 16, Warning);
                AddText(content, failure.Reason, 16, Bright);
            }
        }

        public void UpdateLayout(bool menuAvailable)
        {
            if (!menuAvailable)
            {
                Hide();
                return;
            }

            var pixels = _canvas.pixelRect;
            if (pixels.height <= 0 || pixels.width <= 0)
                return;

            _root.gameObject.SetActive(true);
            var camera = _canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : _canvas.worldCamera;
            float scale = pixels.height / DesignHeight;
            float width = pixels.width / scale;
            RectTransformUtility.ScreenPointToLocalPointInRectangle(_parent,
                new Vector2(pixels.xMin, pixels.yMax), camera, out var topLeft);
            RectTransformUtility.ScreenPointToLocalPointInRectangle(_parent,
                new Vector2(pixels.xMax, pixels.yMin), camera, out var bottomRight);
            _root.anchorMin = _root.anchorMax = _parent.pivot;
            _root.pivot = new Vector2(0, 1);
            _root.anchoredPosition = topLeft;
            _root.localScale = new Vector3((bottomRight.x - topLeft.x) / width,
                (topLeft.y - bottomRight.y) / DesignHeight, 1);
            _root.sizeDelta = new Vector2(width, DesignHeight);

            var system = EventSystem.current;
            var selected = system ? system.currentSelectedGameObject : null;
            float left = width, right = 0;
            for (int i = 0; i < _menuButtons.Length; i++)
            {
                var button = _menuButtons[i];
                if (!button || !button.isActiveAndEnabled)
                {
                    _buttonBounds[i] = default;
                    continue;
                }
                if (button.gameObject == selected)
                    _lastMenuSelection = button;
                ((RectTransform)button.transform).GetWorldCorners(_corners);
                var min = new Vector2(float.PositiveInfinity, float.PositiveInfinity);
                var max = new Vector2(float.NegativeInfinity, float.NegativeInfinity);
                foreach (var corner in _corners)
                {
                    var point = RectTransformUtility.WorldToScreenPoint(camera, corner);
                    var logical = new Vector2(point.x - pixels.xMin, pixels.yMax - point.y) / scale;
                    min = Vector2.Min(min, logical);
                    max = Vector2.Max(max, logical);
                }
                _buttonBounds[i] = Rect.MinMaxRect(min.x, min.y, max.x, max.y);
                left = Mathf.Min(left, min.x);
                right = Mathf.Max(right, max.x);
            }

            var side = PanelLayout.Choose(width, left, width - right);
            bool hadPanelFocus = selected && selected.transform.IsChildOf(_panel);
            bool hadTabFocus = selected == _tab.gameObject;
            if (side != _side)
            {
                _side = side;
                _open = side != PanelSide.Compact;
            }

            bool compact = side == PanelSide.Compact;
            float panelScale = compact ? 1f : PanelLayout.DockedScale;
            float panelWidth = compact ? Mathf.Min(500, width - 2 * PanelLayout.Margin) : PanelLayout.Width;
            float displayedWidth = panelWidth * panelScale;
            const float panelHeight = DesignHeight - 2 * 94f;
            float panelTop = (DesignHeight - panelHeight * panelScale) / 2;
            float panelX = side switch
            {
                PanelSide.Left => PanelLayout.Margin,
                PanelSide.Right => width - displayedWidth - PanelLayout.Margin,
                _ => (width - displayedWidth) / 2
            };
            _panel.localScale = new Vector3(panelScale, panelScale, 1f);
            Place(_panel, new Rect(panelX, panelTop, panelWidth, panelHeight));
            Rect tabBounds = compact
                ? FindTabSpace(width)
                : new Rect(side == PanelSide.Right ? width - TabWidth - PanelLayout.Margin : PanelLayout.Margin,
                    panelTop, TabWidth, TabHeight);
            Place((RectTransform)_tab.transform, tabBounds);

            float entryX = _open ? panelX + displayedWidth / 2 : tabBounds.center.x;
            float entryY = _open ? DesignHeight / 2 : tabBounds.center.y;
            SetMenuEntry(new Vector2(entryX, entryY));
            UpdateVisibility();
            if (hadPanelFocus && !_open)
                _tab.Select();
            else if (_open && (hadTabFocus || (side == PanelSide.Compact && !selected)))
                ListEntry.Select();
            else if (_seedFocus && system)
            {
                _seedFocus = false;
                if (!selected)
                    ReturnToMenu();
            }
        }

        private Rect FindTabSpace(float width)
        {
            // Prefer a control next to the stock menu. If that row is full,
            // look along the screen edges before falling back to its top corner.
            var best = new Rect(Mathf.Max(0, width - TabWidth - PanelLayout.Margin), PanelLayout.Margin,
                TabWidth, TabHeight);
            float bestScore = float.PositiveInfinity;
            foreach (var bounds in _buttonBounds)
            {
                if (bounds.width <= 0)
                    continue;
                Consider(bounds.xMax + 10, bounds.center.y - TabHeight / 2, 0);
                Consider(bounds.xMin - TabWidth - 10, bounds.center.y - TabHeight / 2, 1);
            }
            for (float y = PanelLayout.Margin; y + TabHeight <= DesignHeight - PanelLayout.Margin; y += TabHeight / 2)
            {
                Consider(width - TabWidth - PanelLayout.Margin, y, 500);
                Consider(PanelLayout.Margin, y, 501);
            }
            return best;

            void Consider(float x, float y, float penalty)
            {
                var candidate = new Rect(x, y, TabWidth, TabHeight);
                if (x < PanelLayout.Margin || candidate.xMax > width - PanelLayout.Margin ||
                    y < PanelLayout.Margin || candidate.yMax > DesignHeight - PanelLayout.Margin)
                    return;

                float distance = float.PositiveInfinity;
                foreach (var bounds in _buttonBounds)
                {
                    if (bounds.width <= 0)
                        continue;
                    if (candidate.Overlaps(bounds))
                        return;
                    distance = Mathf.Min(distance, (bounds.center - candidate.center).sqrMagnitude);
                }
                float score = Mathf.Sqrt(distance) + penalty;
                if (score < bestScore)
                {
                    best = candidate;
                    bestScore = score;
                }
            }
        }

        private void SetMenuEntry(Vector2 target)
        {
            Button nearest = null;
            float best = float.PositiveInfinity;
            var direction = MoveDirection.None;
            for (int i = 0; i < _menuButtons.Length; i++)
            {
                var button = _menuButtons[i];
                if (!button || !button.isActiveAndEnabled || !button.IsInteractable() || _buttonBounds[i].width <= 0)
                    continue;

                var delta = target - _buttonBounds[i].center;
                var candidate = delta.x < 0 ? MoveDirection.Left : MoveDirection.Right;
                // Preserve working links to other stock controls.
                var neighbor = candidate == MoveDirection.Left
                    ? button.FindSelectableOnLeft() : button.FindSelectableOnRight();
                bool hasStockNeighbor = neighbor && !neighbor.transform.IsChildOf(_root);
                float distance = delta.sqrMagnitude + (hasStockNeighbor ? 1000000f : 0f);
                if (distance < best)
                {
                    nearest = button;
                    best = distance;
                    direction = candidate;
                }
            }

            if (nearest != _entryButton)
            {
                ClearEntry();
                _entryButton = nearest;
                if (nearest)
                    _entry = nearest.gameObject.AddComponent<MenuEntry>();
            }
            if (_entry)
            {
                _entry.Direction = direction;
                _entry.Target = _open ? ListEntry : _tab;
            }

            _tab.navigation = new Navigation
            {
                mode = Navigation.Mode.Explicit,
                selectOnLeft = nearest, selectOnRight = nearest,
                selectOnUp = nearest, selectOnDown = nearest
            };
            _close.navigation = new Navigation
            {
                mode = Navigation.Mode.Explicit,
                selectOnDown = _installedPage ? _installedTab : _launchTab,
                selectOnLeft = _installedTab,
                selectOnRight = _open && _side != PanelSide.Compact ? nearest : null
            };
        }

        private void OpenPanel()
        {
            _open = true;
            UpdateVisibility();
            (_installedPage ? _installedTab : _launchTab).Select();
        }

        private void ClosePanel()
        {
            _open = false;
            UpdateVisibility();
            ReturnToMenu();
        }

        private void ReturnToMenu()
        {
            if (_lastMenuSelection && _lastMenuSelection.isActiveAndEnabled && _lastMenuSelection.IsInteractable())
                _lastMenuSelection.Select();
            else if (_entryButton)
                _entryButton.Select();
            else
                _tab.Select();
        }

        private void UpdateVisibility()
        {
            _shade.gameObject.SetActive(_open && _side == PanelSide.Compact);
            _panel.gameObject.SetActive(_open);
            _tab.gameObject.SetActive(!_open);
            if (_entry)
                _entry.Target = _open ? ListEntry : _tab;
        }

        public void Hide()
        {
            if (_root)
                _root.gameObject.SetActive(false);
            if (_entry)
                _entry.Target = null;
            _seedFocus = true;
            if (_side == PanelSide.Compact)
                _open = false;
        }

        private void ClearEntry()
        {
            if (!_entry)
                return;
            _entry.Target = null;
            Object.Destroy(_entry);
            _entry = null;
        }

        public void Dispose()
        {
            Hide();
            ClearEntry();
            if (_root)
                Object.Destroy(_root.gameObject);
        }

        private static RectTransform AddRect(Transform parent, string name)
        {
            var rect = (RectTransform)new GameObject(name, typeof(RectTransform)).transform;
            rect.SetParent(parent, false);
            return rect;
        }

        private static Image AddImage(RectTransform rect, Color color)
        {
            var image = rect.gameObject.AddComponent<Image>();
            image.color = color;
            return image;
        }

        private TMP_Text AddText(RectTransform parent, string value, float size, Color color)
        {
            var text = AddRect(parent, "Label").gameObject.AddComponent<TextMeshProUGUI>();
            if (_font)
                text.font = _font;
            text.richText = false;
            text.raycastTarget = false;
            text.textWrappingMode = TextWrappingModes.Normal;
            text.fontSize = size;
            text.color = color;
            text.text = value;
            return text;
        }

        private CancelButton AddButton(RectTransform parent, string label, Action click, Action cancel)
        {
            var rect = AddRect(parent, label);
            var button = rect.gameObject.AddComponent<CancelButton>();
            button.targetGraphic = AddImage(rect, Color.white);
            button.colors = FocusColors(ButtonColor, new Color32(58, 102, 124, 255));
            button.onClick.AddListener(() => click());
            button.Cancel = cancel;
            var text = AddText(rect, label, 18, Bright);
            text.alignment = TextAlignmentOptions.Center;
            Fill(text.rectTransform, 4, 0, 4, 0);
            return button;
        }

        private static ColorBlock FocusColors(Color normal, Color focus)
        {
            var colors = ColorBlock.defaultColorBlock;
            colors.normalColor = normal;
            colors.highlightedColor = focus;
            colors.selectedColor = focus;
            colors.pressedColor = new Color32(70, 117, 140, 255);
            return colors;
        }

        private static Scrollbar AddScrollbar(RectTransform parent)
        {
            var rect = AddRect(parent, "Scrollbar");
            rect.anchorMin = new Vector2(1, 0);
            rect.anchorMax = Vector2.one;
            rect.offsetMin = new Vector2(-11, 0);
            rect.offsetMax = Vector2.zero;
            AddImage(rect, ButtonColor);

            var track = AddRect(rect, "Sliding area");
            Fill(track, 0, 4, 0, 4);
            var handle = AddRect(track, "Handle");
            Fill(handle, 0, 0, 0, 0);
            var scrollbar = rect.gameObject.AddComponent<Scrollbar>();
            scrollbar.direction = Scrollbar.Direction.BottomToTop;
            scrollbar.targetGraphic = AddImage(handle, Accent);
            scrollbar.handleRect = handle;
            scrollbar.navigation = new Navigation { mode = Navigation.Mode.None };
            return scrollbar;
        }

        private static void Fill(RectTransform rect, float left, float top, float right, float bottom)
        {
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = new Vector2(left, bottom);
            rect.offsetMax = new Vector2(-right, -top);
        }

        private static void Place(RectTransform rect, Rect bounds)
        {
            rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0, 1);
            rect.anchoredPosition = new Vector2(bounds.x, -bounds.y);
            rect.sizeDelta = bounds.size;
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace MainMenuMods
{
    internal sealed partial class ModsPanel
    {
        private readonly ModStore _store;
        private readonly bool _canManage;
        private readonly Action<string> _warn;
        private readonly RectTransform _installedContent;
        private readonly RectTransform _launchContent;
        private readonly CancelButton _installedTab;
        private readonly CancelButton _launchTab;
        private readonly List<CancelButton> _rows = new List<CancelButton>();
        private Dictionary<string, ModRequest> _requests = new Dictionary<string, ModRequest>(ModStore.PathComparer);
        private bool _installedPage;
        private TMP_Text _summary;

        private Selectable ListEntry => _installedPage && _rows.Count > 0 ? _rows[0] : _scrollFocus;

        private CancelButton AddPageTab(string text, float left, bool installed)
        {
            var button = AddButton(_panel, text, () => ShowPage(installed), ClosePanel);
            var rect = (RectTransform)button.transform;
            rect.anchorMin = new Vector2(left, 1);
            rect.anchorMax = new Vector2(left + 0.5f, 1);
            rect.offsetMin = new Vector2(left == 0 ? 12 : 4, -92);
            rect.offsetMax = new Vector2(left == 0 ? -4 : -12, -53);
            return button;
        }

        private void ShowPage(bool installed)
        {
            bool changed = _scroll.content == null || _installedPage != installed;
            _installedPage = installed;
            _installedContent.gameObject.SetActive(installed);
            _launchContent.gameObject.SetActive(!installed);
            _scroll.content = installed ? _installedContent : _launchContent;
            _scrollFocus.Header = installed ? _installedTab : _launchTab;
            _installedTab.GetComponentInChildren<TMP_Text>().color = installed ? Accent : Bright;
            _launchTab.GetComponentInChildren<TMP_Text>().color = installed ? Bright : Accent;
            _installedTab.navigation = new Navigation
            {
                mode = Navigation.Mode.Explicit,
                selectOnUp = _close,
                selectOnRight = _launchTab,
                selectOnDown = ListEntry
            };
            _launchTab.navigation = new Navigation
            {
                mode = Navigation.Mode.Explicit,
                selectOnUp = _close,
                selectOnLeft = _installedTab,
                selectOnDown = ListEntry
            };

            if (changed)
            {
                _scroll.StopMovement();
                if (_scroll.content.gameObject.activeInHierarchy)
                    LayoutRebuilder.ForceRebuildLayoutImmediate(_scroll.content);
                _scroll.verticalNormalizedPosition = 1;
            }
        }

        private void BuildInstalled()
        {
            _summary = AddText(_installedContent, "", 15, Muted);
            RefreshRequests();
            InstalledMod[] mods;
            try
            {
                mods = _store.Scan(_warn);
            }
            catch (Exception ex) when (ModStore.IsFileError(ex))
            {
                _warn($"Could not scan installed mods: {ex.Message}");
                _summary.text = "The installed mods folder could not be read.";
                return;
            }

            var unavailable = _requests.Keys.Except(mods.Select(mod => mod.RelativePath), ModStore.PathComparer)
                .OrderBy(path => path, ModStore.PathComparer)
                .Select(path => new InstalledMod(path, Array.Empty<PluginMetadata>(), false, false));
            foreach (var mod in mods.Concat(unavailable))
            {
                var row = AddRect(_installedContent, "Plugin DLL");
                var button = row.gameObject.AddComponent<CancelButton>();
                button.targetGraphic = AddImage(row, Color.white);
                button.colors = FocusColors(ButtonColor, new Color32(58, 102, 124, 255));
                button.Cancel = ClosePanel;
                button.Selected = () => Reveal(row);
                var layout = row.gameObject.AddComponent<VerticalLayoutGroup>();
                layout.padding = new RectOffset(9, 9, 6, 6);
                layout.spacing = 3;
                layout.childControlWidth = layout.childControlHeight = true;
                layout.childForceExpandHeight = false;
                string names = mod.Plugins.Length > 0
                    ? string.Join("\n", mod.Plugins.Select(plugin => $"{plugin.Name}  v{plugin.Version}"))
                    : "Unavailable DLL";
                AddText(row, names, 17, Bright);
                AddText(row, mod.RelativePath, 14, Muted);
                var status = AddText(row, "", 14, Muted);
                var action = AddText(row, "", 16, Accent);
                UpdateRow(mod, status, action);
                button.onClick.AddListener(() => Change(mod, status, action));
                _rows.Add(button);
            }

            for (int i = 0; i < _rows.Count; i++)
            {
                _rows[i].navigation = new Navigation
                {
                    mode = Navigation.Mode.Explicit,
                    selectOnUp = i == 0 ? _installedTab : _rows[i - 1],
                    selectOnDown = i + 1 < _rows.Count ? _rows[i + 1] : null,
                    selectOnLeft = _installedTab,
                    selectOnRight = _launchTab
                };
            }
        }

        private void RefreshRequests()
        {
            try
            {
                _requests = _store.ReadRequests();
                _summary.text = _canManage
                    ? "Changes take effect on restart and apply to every plugin in the same DLL."
                    : "Install MainMenuMods.Preloader.dll in BepInEx/patchers to enable changes.";
                if (_requests.Count > 0)
                    _summary.text += $"\nQueued changes: {_requests.Count}";
            }
            catch (Exception ex) when (ModStore.IsFileError(ex))
            {
                _warn($"Could not read queued mod changes: {ex.Message}");
                _summary.text = "The mod change queue could not be read.";
            }
        }

        private void UpdateRow(InstalledMod mod, TMP_Text status, TMP_Text action)
        {
            status.text = mod.Plugins.Length == 0 ? "DLL unavailable" : mod.Enabled ? "Enabled" : "Disabled";
            if (_requests.TryGetValue(mod.RelativePath, out var request))
            {
                if (request.Error.Length > 0)
                    status.text += $" · Change failed\n{request.Error}";
                else if (request.Enable)
                    status.text += " · Enable on restart";
                else
                {
                    status.text += " · Disable on restart";
                    string warning = ModStore.DisableWarning(mod);
                    if (warning.Length > 0)
                        status.text += "\n" + warning;
                }

                action.text = "Cancel change";
            }
            else if (mod.IsManager)
                action.text = "Mod Manager stays enabled";
            else if (mod.Conflict)
                action.text = "Both DLL file names are occupied";
            else
                action.text = _canManage && mod.Plugins.Length > 0
                    ? (mod.Enabled ? "Disable on restart" : "Enable on restart")
                    : "";
            action.gameObject.SetActive(action.text.Length > 0);
        }

        private void Change(InstalledMod mod, TMP_Text status, TMP_Text action)
        {
            try
            {
                if (_requests.ContainsKey(mod.RelativePath))
                    _store.Cancel(mod.RelativePath);
                else if (_canManage && !mod.Conflict && !mod.IsManager && mod.Plugins.Length > 0)
                    _store.Queue(mod);
                else
                    return;
                RefreshRequests();
                UpdateRow(mod, status, action);
            }
            catch (Exception ex) when (ModStore.IsFileError(ex))
            {
                _warn($"Could not queue a change for {mod.RelativePath}: {ex.Message}");
                status.text = $"Could not change this mod\n{ex.Message}";
            }
        }

        private void Reveal(RectTransform row)
        {
            LayoutRebuilder.ForceRebuildLayoutImmediate(_installedContent);
            var viewport = _scroll.viewport;
            float overflow = _installedContent.rect.height - viewport.rect.height;
            if (overflow <= 0)
                return;

            var bounds = RectTransformUtility.CalculateRelativeRectTransformBounds(viewport, row);
            float above = bounds.max.y - viewport.rect.yMax;
            float below = bounds.min.y - viewport.rect.yMin;
            float offset = above > 0 ? above : Mathf.Min(0, below);
            _scroll.StopMovement();
            _scroll.verticalNormalizedPosition = Mathf.Clamp01(_scroll.verticalNormalizedPosition + offset / overflow);
        }
    }
}

using System;
using Behaviour.UI.Forge;
using Behaviour.UI.Shared;
using EchoEnhanced.CraftPlanner.Game;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;

namespace EchoEnhanced.Patches
{
    /// <summary>
    /// Adds a "Plan craft" button to the vanilla Forge window (docked tab and remote Forge popup) at your own Forge
    /// outposts, just left of the result icon. The button sits outside the craftable / not-craftable panels, so it works
    /// when the quantity slider is zero. Clicking it only opens the read-only planner overlay. If the patch can't attach, the overlay hotkey remains.
    /// </summary>
    public static class CraftPlannerPatches
    {
        private const string ButtonName = "EchoEnhancedPlanCraftButton";

        internal static EchoEnhancedConfig Config;
        internal static CraftPlannerOverlay Overlay;

        private static readonly AccessTools.FieldRef<ForgeTabContents, Image> RecipeIconRef = TryFieldRef("recipeIcon");

        private static bool _warned;

        public static bool Attached { get; private set; }

        public static void Apply(Harmony harmony)
        {
            try
            {
                var target = AccessTools.Method(typeof(ForgeTabContents), nameof(ForgeTabContents.SetSelectedRecipe));
                if (target == null)
                {
                    Plugin.Log?.LogWarning("[CraftPlanner] ForgeTabContents.SetSelectedRecipe not found; the Forge window button is unavailable. Use the overlay hotkey instead.");
                    return;
                }
                harmony.Patch(target, postfix: new HarmonyMethod(typeof(CraftPlannerPatches), nameof(SetSelectedRecipe_Postfix)));
                Attached = true;
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"[CraftPlanner] Could not patch the Forge window ({ex.Message}); use the overlay hotkey instead.");
            }
        }

        private static void SetSelectedRecipe_Postfix(ForgeTabContents __instance)
        {
            using var perf = EchoEnhanced.CraftPlanner.Game.CraftPerf.Measure("forge.button");
            try
            {
                if (__instance == null) return;
                var existing = __instance.transform.Find(ButtonName);
                bool wanted = Config != null && Config.Enabled.Value && Config.CraftPlannerEnabled.Value && Config.CraftPlannerForgeButton.Value
                    && CraftPlannerAdapter.IsOwnedForge(__instance.forge?.spaceStation);
                if (!wanted)
                {
                    if (existing != null) existing.gameObject.SetActive(false);
                    return;
                }
                if (existing != null)
                {
                    existing.gameObject.SetActive(true);
                    PlaceButton(__instance, (RectTransform)existing);
                    return;
                }

                var tab = __instance;
                var button = UiButton.Add((RectTransform)tab.transform, "Plan craft", () => OnPlanClicked(tab), ButtonRole.Plain, 118f, null, null, 28f, 13f);
                button.name = ButtonName;
                var rt = (RectTransform)button.transform;
                rt.anchorMin = new Vector2(1f, 1f);
                rt.anchorMax = new Vector2(1f, 1f);
                rt.pivot = new Vector2(1f, 1f);
                var layout = button.GetComponent<LayoutElement>() ?? button.gameObject.AddComponent<LayoutElement>();
                layout.ignoreLayout = true;
                button.transform.SetAsLastSibling();
                PlaceButton(tab, rt);
            }
            catch (Exception ex)
            {
                if (!_warned)
                {
                    _warned = true;
                    Plugin.Log?.LogWarning($"[CraftPlanner] Could not add the Plan craft button: {ex.Message}. Use the overlay hotkey instead.");
                }
            }
        }

        /// <summary>
        /// Puts the button just left of the recipe's result icon, level with its top edge, so it never covers the icon
        /// (or its tooltip). Falls back to a fixed offset from the top-right corner if the icon can't be found.
        /// </summary>
        private static void PlaceButton(ForgeTabContents tab, RectTransform button)
        {
            const float Gap = 8f;
            var fallback = new Vector2(-84f, -12f);
            try
            {
                var tabRt = (RectTransform)tab.transform;
                var icon = RecipeIconRef != null ? RecipeIconRef(tab) : null;
                if (icon == null)
                {
                    button.anchoredPosition = fallback;
                    return;
                }
                var corners = new Vector3[4];
                icon.rectTransform.GetWorldCorners(corners); // 0 bottom-left, 1 top-left, 2 top-right, 3 bottom-right
                Vector3 topLeft = tabRt.InverseTransformPoint(corners[1]);
                Vector3 topRight = tabRt.InverseTransformPoint(corners[2]);
                Rect r = tabRt.rect;
                if (topRight.x - topLeft.x < 1f || topLeft.x <= r.xMin || topLeft.y > r.yMax + 1f)
                {
                    button.anchoredPosition = fallback;
                    return;
                }
                // Anchor and pivot are top-right, so the position is measured from the tab's top-right corner.
                button.anchoredPosition = new Vector2(topLeft.x - r.xMax - Gap, Mathf.Min(0f, topLeft.y - r.yMax));
            }
            catch (Exception)
            {
                button.anchoredPosition = fallback;
            }
        }

        private static AccessTools.FieldRef<ForgeTabContents, Image> TryFieldRef(string name)
        {
            try
            {
                return AccessTools.Field(typeof(ForgeTabContents), name) != null
                    ? AccessTools.FieldRefAccess<ForgeTabContents, Image>(name)
                    : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static void OnPlanClicked(ForgeTabContents tab)
        {
            try
            {
                var station = tab != null ? tab.forge?.spaceStation : null;
                var recipe = tab != null ? tab.subRecipe : null;
                if (station == null || Overlay == null) return;
                Overlay.OpenFor(station.guid, recipe != null ? recipe.identifier : string.Empty, 1);
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"[CraftPlanner] Plan craft click failed: {ex.Message}");
            }
        }
    }
}

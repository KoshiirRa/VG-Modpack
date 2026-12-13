using System.Collections.Generic;
using System.Linq;
using Behaviour.UI.Spacestation.Location.StationWindow;
using Behaviour.UI.Tooltip;
using CustomOutposts.Core;
using HarmonyLib;
using Source.Galaxy.POI;
using Source.Spacestation;
using Source.UI.Tooltip;
using Source.Util;
using UnityEngine;

namespace CustomOutposts.Patches;

/// <summary>
/// Core Harmony patches that plug any registered <see cref="CustomOutpostDefinition"/>
/// into Vanguard Galaxy's outpost storage, cost calculator, icons, colors, tooltips,
/// localization, status/alert evaluation, and removal hooks.
/// </summary>
[HarmonyPatch]
internal static class CustomOutpostCorePatches
{
    private static Dictionary<string, string> _cachedLoc;
    private static int _cachedLocCount = -1;

    private static Dictionary<string, string> GetLocMap()
    {
        int count = CustomOutpostRegistry.All.Count;
        if (_cachedLoc == null || _cachedLocCount != count)
        {
            _cachedLoc = CustomOutpostRegistry.BuildLocalizationMap();
            _cachedLocCount = count;
        }
        return _cachedLoc;
    }

    // 1. Storage capacity override
    [HarmonyPatch(typeof(PlayerStation), nameof(PlayerStation.GetMaterialCapacityAtTier))]
    [HarmonyPrefix]
    private static bool PlayerStation_GetMaterialCapacityAtTier_Prefix(int tier, PlayerStationType stationType, ref float? __result)
    {
        if (CustomOutpostRegistry.TryGet(stationType, out var def))
        {
            __result = def.GetMaterialCapacityAtTier(tier);
            return false;
        }
        return true;
    }

    // 2. Cost calculator signature part (10% material weight)
    [HarmonyPatch(typeof(StationCostCalculator), nameof(StationCostCalculator.GetSignaturePart))]
    [HarmonyPrefix]
    private static bool StationCostCalculator_GetSignaturePart_Prefix(PlayerStationType type, ref string __result)
    {
        if (CustomOutpostRegistry.TryGet(type, out var def))
        {
            __result = def.SignaturePart;
            return false;
        }
        return true;
    }

    [HarmonyPatch(typeof(StationCostCalculator), nameof(StationCostCalculator.GetPartWeights))]
    [HarmonyPrefix]
    private static bool StationCostCalculator_GetPartWeights_Prefix(int step, PlayerStationType type, ref List<(string itemId, float weight)> __result)
    {
        if (!CustomOutpostRegistry.TryGet(type, out var def))
            return true;

        // Compute base weights from a vanilla type then swap its signature part cleanly
        // Avoids duplicating private PartsByStep table while keeping exact vanilla math.
        var partsByStepField = AccessTools.Field(typeof(StationCostCalculator), "PartsByStep");
        if (partsByStepField?.GetValue(null) is (string itemId, float weight)[][] partsByStep &&
            step >= 0 && step < partsByStep.Length)
        {
            string signature = def.SignaturePart;
            var list = partsByStep[step].Select(p => (p.itemId, p.weight * (1f - StationCostCalculator.SignatureShare))).ToList();
            int idx = list.FindIndex(p => p.itemId == signature);
            if (idx >= 0)
            {
                list[idx] = (signature, list[idx].Item2 + StationCostCalculator.SignatureShare);
            }
            else
            {
                list.Add((signature, StationCostCalculator.SignatureShare));
            }
            __result = list;
            return false;
        }

        // Fallback to ConstructionYard if reflection ever changes
        __result = StationCostCalculator.GetPartWeights(step, def.VanillaSaveFallback);
        return false;
    }

    // 3. Icons & accent colors
    [HarmonyPatch(typeof(StationIconSet), nameof(StationIconSet.GetTypeIcon))]
    [HarmonyPrefix]
    private static bool StationIconSet_GetTypeIcon_Prefix(ref PlayerStationType type, ref Sprite __result)
    {
        if (CustomOutpostRegistry.TryGet(type, out var def))
        {
            if (!string.IsNullOrEmpty(def.CustomIconKey) && PoiIconLibrary.Instance != null)
            {
                Sprite customSprite = PoiIconLibrary.Instance.Get(def.CustomIconKey);
                if (customSprite != null)
                {
                    __result = customSprite;
                    return false;
                }
            }
            type = def.IconFallbackType;
        }
        return true;
    }

    [HarmonyPatch(typeof(PoiIconKeys), nameof(PoiIconKeys.StationType))]
    [HarmonyPrefix]
    private static bool PoiIconKeys_StationType_Prefix(ref PlayerStationType type, ref string __result)
    {
        if (CustomOutpostRegistry.TryGet(type, out var def))
        {
            if (!string.IsNullOrEmpty(def.CustomIconKey))
            {
                __result = def.CustomIconKey;
                return false;
            }
            type = def.IconFallbackType;
        }
        return true;
    }

    [HarmonyPatch(typeof(ColorHelper), nameof(ColorHelper.GetStationTypeAccent))]
    [HarmonyPrefix]
    private static bool ColorHelper_GetStationTypeAccent_Prefix(PlayerStationType type, ref Color __result)
    {
        if (CustomOutpostRegistry.TryGet(type, out var def))
        {
            __result = def.AccentColor;
            return false;
        }
        return true;
    }

    // 4. Localization injection for custom outpost keys
    [HarmonyPatch(typeof(Translation), nameof(Translation.Get))]
    [HarmonyPostfix]
    private static void Translation_Get_Postfix(string key, ref string __result)
    {
        if (__result != null || string.IsNullOrEmpty(key)) return;
        if (GetLocMap().TryGetValue(key, out var customValue))
        {
            __result = customValue;
        }
    }

    // 5. Tooltip rows
    [HarmonyPatch(typeof(PlayerStation), nameof(PlayerStation.DescribeTooltip))]
    [HarmonyPostfix]
    private static void PlayerStation_DescribeTooltip_Postfix(PlayerStation __instance, TooltipCard card)
    {
        if (__instance != null && CustomOutpostRegistry.TryGet(__instance.stationType, out var def))
        {
            def.AddTooltipRows(__instance, card);
        }
    }

    // 6. Operational status
    [HarmonyPatch(typeof(PlayerStationStatus), nameof(PlayerStationStatus.Get))]
    [HarmonyPrefix]
    private static bool PlayerStationStatus_Get_Prefix(PlayerStation station, ref PlayerStationState __result)
    {
        if (station != null && CustomOutpostRegistry.TryGet(station.stationType, out var def))
        {
            var customState = def.EvaluateStatus(station);
            if (customState.HasValue)
            {
                __result = customState.Value;
                return false;
            }
        }
        return true;
    }

    // 7. Removal / dismantle / destruction hooks
    [HarmonyPatch(typeof(StationDestruction), nameof(StationDestruction.Destroy))]
    [HarmonyPrefix]
    private static void StationDestruction_Destroy_Prefix(PlayerStation station)
    {
        if (station != null && CustomOutpostRegistry.TryGet(station.stationType, out var def))
        {
            def.OnStationRemoved(station);
        }
    }

    [HarmonyPatch(typeof(StationDecommission), "RedirectDeliveries")]
    [HarmonyPrefix]
    private static void StationDecommission_RedirectDeliveries_Prefix(PlayerStation station)
    {
        if (station != null && CustomOutpostRegistry.TryGet(station.stationType, out var def))
        {
            def.OnStationRemoved(station);
        }
    }
}

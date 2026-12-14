using System.Reflection;
using Behaviour.Crafting;
using Behaviour.Equipment.Builder;
using Behaviour.Item;
using Behaviour.Item.Usable;
using CustomEquipment.Core;
using HarmonyLib;
using LightJson;

namespace CustomEquipment.Patches
{
    [HarmonyPatch]
    internal static class CustomEquipmentPatches
    {
        private static readonly FieldInfo VisualsField =
            AccessTools.Field(typeof(EquipmentBuilder), "visuals");

        [HarmonyPatch(typeof(EquipmentBuilder), nameof(EquipmentBuilder.LoadAll))]
        [HarmonyPostfix]
        private static void EquipmentBuilder_LoadAll_Postfix()
        {
            CustomEquipmentRegistry.RegisterAllBuilders();
            // Vanilla calls CraftingRecipe.LoadAll() before EquipmentBuilder.LoadAll(),
            // so register custom recipes once our cloned builders exist.
            CustomEquipmentRegistry.RegisterAllRecipes();
        }

        [HarmonyPatch(typeof(CraftingRecipe), nameof(CraftingRecipe.LoadAll))]
        [HarmonyPostfix]
        private static void CraftingRecipe_LoadAll_Postfix()
        {
            CustomEquipmentRegistry.RegisterAllRecipes();
        }

        [HarmonyPatch(typeof(InventoryItemType), "BuildEquipmentSaveJson")]
        [HarmonyPostfix]
        private static void InventoryItemType_BuildEquipmentSaveJson_Postfix(string equipmentType, ref JsonObject __result)
        {
            if (__result == null || string.IsNullOrEmpty(equipmentType)) return;
            if (!CustomEquipmentRegistry.TryGetByBuilderId(equipmentType, out var def)) return;

            string fallbackBuilderId = def.VanillaSaveFallbackBuilderId;
            if (string.IsNullOrEmpty(fallbackBuilderId) || !EquipmentBuilder.TryGet(fallbackBuilderId, out var fallbackBuilder))
                return;

            __result[CustomEquipmentRegistry.SaveEquipmentIdKey] = def.Id;
            if (__result["visual"].IsString)
            {
                __result[CustomEquipmentRegistry.SaveVisualKey] = __result["visual"].AsString;
            }

            __result["equipmentType"] = fallbackBuilderId;
            string fallbackVisual = GetFirstVisualName(fallbackBuilder);
            if (!string.IsNullOrEmpty(fallbackVisual))
            {
                __result["visual"] = fallbackVisual;
            }
        }

        [HarmonyPatch(typeof(InventoryItemType), nameof(InventoryItemType.FromJson), new[] { typeof(JsonValue) })]
        [HarmonyPrefix]
        private static void InventoryItemType_FromJson_Prefix(JsonValue data)
        {
            if (!data.IsJsonObject) return;
            var obj = data.AsJsonObject;
            if (!obj[CustomEquipmentRegistry.SaveEquipmentIdKey].IsString) return;

            string customId = obj[CustomEquipmentRegistry.SaveEquipmentIdKey].AsString;
            if (!CustomEquipmentRegistry.TryGetById(customId, out var def)) return;

            if (EquipmentBuilder.TryGet(def.BuilderId, out _))
            {
                obj["equipmentType"] = def.BuilderId;
                if (obj[CustomEquipmentRegistry.SaveVisualKey].IsString)
                {
                    obj["visual"] = obj[CustomEquipmentRegistry.SaveVisualKey].AsString;
                }
            }
        }

        [HarmonyPatch(typeof(BlueprintState), nameof(BlueprintState.WriteJson))]
        [HarmonyPostfix]
        private static void BlueprintState_WriteJson_Postfix(BlueprintState __instance, JsonObject data)
        {
            if (__instance == null || data == null || string.IsNullOrEmpty(__instance.blueprintName)) return;
            if (!CustomEquipmentRegistry.TryGetByRecipeOrSubRecipeId(__instance.blueprintName, out var def, out string subSuffix))
                return;

            string fallbackRoot = def.VanillaSaveFallbackRecipeId;
            if (string.IsNullOrEmpty(fallbackRoot)) return;

            data[CustomEquipmentRegistry.SaveBlueprintNameKey] = __instance.blueprintName;

            string candidateFallback = fallbackRoot + subSuffix;
            data["blueprintName"] = CraftingRecipe.TryGet(candidateFallback, out _)
                ? candidateFallback
                : fallbackRoot;
        }

        [HarmonyPatch(typeof(BlueprintState), nameof(BlueprintState.ReadJson))]
        [HarmonyPostfix]
        private static void BlueprintState_ReadJson_Postfix(BlueprintState __instance, JsonObject data)
        {
            if (__instance == null || data == null) return;
            if (!data[CustomEquipmentRegistry.SaveBlueprintNameKey].IsString) return;

            string customBp = data[CustomEquipmentRegistry.SaveBlueprintNameKey].AsString;
            if (CraftingRecipe.TryGet(customBp, out _))
            {
                __instance.blueprintName = customBp;
            }
        }

        private static string GetFirstVisualName(EquipmentBuilder builder)
        {
            if (builder == null) return null;
            if (VisualsField?.GetValue(builder) is EquipmentBuilderVisual[] visuals && visuals.Length > 0 && visuals[0] != null)
            {
                return visuals[0].name;
            }
            return "Default";
        }
    }
}

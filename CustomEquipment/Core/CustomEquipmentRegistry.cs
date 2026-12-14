using System;
using System.Collections.Generic;
using System.Reflection;
using Behaviour.Crafting;
using Behaviour.Equipment.Builder;
using Behaviour.Item;
using HarmonyLib;
using UnityEngine;

namespace CustomEquipment.Core
{
    public static class CustomEquipmentRegistry
    {
        public const string SaveEquipmentIdKey = "customEquipmentId";
        public const string SaveVisualKey = "customVisual";
        public const string SaveBlueprintNameKey = "customBlueprintName";

        private static readonly Dictionary<string, CustomEquipmentDefinition> ById = new(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, CustomEquipmentDefinition> ByBuilderId = new(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, CustomEquipmentDefinition> ByRecipeId = new(StringComparer.OrdinalIgnoreCase);
        private static readonly List<CustomEquipmentDefinition> Ordered = new();

        private static GameObject _prefabHost;

        private static readonly FieldInfo AllBuildersField =
            AccessTools.Field(typeof(EquipmentBuilder), "allBuilders");
        private static readonly FieldInfo BaseItemField =
            AccessTools.Field(typeof(EquipmentBuilder), "baseItem");
        private static readonly PropertyInfo BuilderIdentifierProp =
            AccessTools.Property(typeof(EquipmentBuilder), nameof(EquipmentBuilder.identifier));

        private static readonly FieldInfo AllRecipesField =
            AccessTools.Field(typeof(CraftingRecipe), "allRecipes");
        private static readonly FieldInfo RecipeResultsField =
            AccessTools.Field(typeof(CraftingRecipe), "results");
        private static readonly PropertyInfo RecipeIdentifierProp =
            AccessTools.Property(typeof(CraftingRecipe), nameof(CraftingRecipe.identifier));

        public static IReadOnlyList<CustomEquipmentDefinition> All => Ordered;

        public static void Register(CustomEquipmentDefinition definition)
        {
            if (definition == null) throw new ArgumentNullException(nameof(definition));
            if (string.IsNullOrWhiteSpace(definition.Id))
                throw new ArgumentException("CustomEquipmentDefinition.Id cannot be empty.", nameof(definition));
            if (string.IsNullOrWhiteSpace(definition.BuilderId))
                throw new ArgumentException("CustomEquipmentDefinition.BuilderId cannot be empty.", nameof(definition));

            ById[definition.Id] = definition;
            ByBuilderId[definition.BuilderId] = definition;
            if (!string.IsNullOrWhiteSpace(definition.RecipeId))
            {
                ByRecipeId[definition.RecipeId] = definition;
            }

            Ordered.RemoveAll(d => string.Equals(d.Id, definition.Id, StringComparison.OrdinalIgnoreCase));
            Ordered.Add(definition);
            Plugin.Log?.LogInfo($"[CustomEquipment] Registered '{definition.Id}' (builder='{definition.BuilderId}', fallback='{definition.VanillaSaveFallbackBuilderId}').");
        }

        public static bool TryGetById(string id, out CustomEquipmentDefinition def)
        {
            if (string.IsNullOrEmpty(id)) { def = null; return false; }
            return ById.TryGetValue(id, out def);
        }

        public static bool TryGetByBuilderId(string builderId, out CustomEquipmentDefinition def)
        {
            if (string.IsNullOrEmpty(builderId)) { def = null; return false; }
            return ByBuilderId.TryGetValue(builderId, out def);
        }

        public static bool TryGetByRecipeOrSubRecipeId(string recipeName, out CustomEquipmentDefinition def, out string subSuffix)
        {
            def = null;
            subSuffix = string.Empty;
            if (string.IsNullOrEmpty(recipeName)) return false;

            int subIdx = recipeName.IndexOf("_SubRecipe_", StringComparison.Ordinal);
            string rootId = subIdx >= 0 ? recipeName.Substring(0, subIdx) : recipeName;
            subSuffix = subIdx >= 0 ? recipeName.Substring(subIdx) : string.Empty;
            return ByRecipeId.TryGetValue(rootId, out def);
        }

        private static Transform EnsurePrefabHost()
        {
            if (_prefabHost == null)
            {
                _prefabHost = new GameObject("CustomEquipment_PrefabHost");
                _prefabHost.SetActive(false);
                UnityEngine.Object.DontDestroyOnLoad(_prefabHost);
            }
            return _prefabHost.transform;
        }

        internal static void RegisterAllBuilders()
        {
            if (AllBuildersField?.GetValue(null) is not Dictionary<string, EquipmentBuilder> allBuilders)
            {
                Plugin.Log?.LogError("[CustomEquipment] Could not access EquipmentBuilder.allBuilders.");
                return;
            }

            var host = EnsurePrefabHost();
            foreach (var def in Ordered)
            {
                try
                {
                    if (!allBuilders.TryGetValue(def.TemplateBuilderId, out var templateBuilder) || templateBuilder == null)
                    {
                        Plugin.Log?.LogWarning($"[CustomEquipment] Template builder '{def.TemplateBuilderId}' not found for '{def.Id}'.");
                        continue;
                    }

                    if (templateBuilder.prefab == null)
                    {
                        Plugin.Log?.LogWarning($"[CustomEquipment] Template builder '{def.TemplateBuilderId}' has null prefab.");
                        continue;
                    }

                    var clonedItemGo = UnityEngine.Object.Instantiate(templateBuilder.prefab.gameObject, host);
                    clonedItemGo.name = def.BuilderId.Replace("Builder", string.Empty);
                    var clonedItemDef = clonedItemGo.GetComponent<ItemDefinition>();

                    var clonedBuilderGo = UnityEngine.Object.Instantiate(templateBuilder.gameObject, host);
                    clonedBuilderGo.name = def.BuilderId;
                    var clonedBuilder = clonedBuilderGo.GetComponent<EquipmentBuilder>();

                    BaseItemField?.SetValue(clonedBuilder, clonedItemDef);
                    BuilderIdentifierProp?.SetValue(clonedBuilder, def.BuilderId);

                    def.ConfigureClonedEquipment(clonedItemGo, clonedBuilder, templateBuilder);

                    clonedBuilder.Setup();
                    allBuilders[def.BuilderId] = clonedBuilder;

                    Plugin.Log?.LogInfo($"[CustomEquipment] Built & registered EquipmentBuilder '{def.BuilderId}' (size={clonedBuilder.equipmentSize}, minLevel={clonedBuilder.minLevel}).");
                }
                catch (Exception ex)
                {
                    Plugin.Log?.LogError($"[CustomEquipment] Failed to build '{def.Id}': {ex}");
                }
            }
        }

        internal static void RegisterAllRecipes()
        {
            if (AllRecipesField?.GetValue(null) is not Dictionary<string, CraftingRecipe> allRecipes)
            {
                Plugin.Log?.LogError("[CustomEquipment] Could not access CraftingRecipe.allRecipes.");
                return;
            }

            var host = EnsurePrefabHost();
            foreach (var def in Ordered)
            {
                if (string.IsNullOrWhiteSpace(def.RecipeId) || string.IsNullOrWhiteSpace(def.TemplateRecipeId))
                    continue;

                try
                {
                    if (allRecipes.ContainsKey(def.RecipeId))
                        continue;

                    if (!allRecipes.TryGetValue(def.TemplateRecipeId, out var templateRecipe) || templateRecipe == null)
                    {
                        continue;
                    }

                    if (!EquipmentBuilder.TryGet(def.BuilderId, out var clonedBuilder) || clonedBuilder == null)
                    {
                        continue;
                    }

                    var clonedRecipeGo = UnityEngine.Object.Instantiate(templateRecipe.gameObject, host);
                    clonedRecipeGo.name = def.RecipeId;
                    var clonedRecipe = clonedRecipeGo.GetComponent<CraftingRecipe>();
                    RecipeIdentifierProp?.SetValue(clonedRecipe, def.RecipeId);

                    if (RecipeResultsField?.GetValue(clonedRecipe) is List<CraftingRecipe.CraftingRecipeItemRow> rows && rows.Count > 0)
                    {
                        var itemField = AccessTools.Field(typeof(CraftingRecipe.CraftingRecipeItemRow), "<item>k__BackingField");
                        var countField = AccessTools.Field(typeof(CraftingRecipe.CraftingRecipeItemRow), "<count>k__BackingField");
                        if (itemField != null)
                        {
                            var newRows = new List<CraftingRecipe.CraftingRecipeItemRow>(rows.Count);
                            for (int i = 0; i < rows.Count; i++)
                            {
                                var r = new CraftingRecipe.CraftingRecipeItemRow();
                                itemField.SetValue(r, i == 0 ? clonedBuilder.gameObject : rows[i].item);
                                countField?.SetValue(r, rows[i].count);
                                newRows.Add(r);
                            }
                            RecipeResultsField.SetValue(clonedRecipe, newRows);
                        }
                    }

                    def.ConfigureClonedRecipe(clonedRecipe, templateRecipe, clonedBuilder);

                    allRecipes[def.RecipeId] = clonedRecipe;
                    clonedRecipe.InitializeRecipe();

                    Plugin.Log?.LogInfo($"[CustomEquipment] Built & registered CraftingRecipe '{def.RecipeId}' (minLevel={clonedRecipe.minLevel}, subRecipes={clonedRecipe.subRecipes.Count}).");
                }
                catch (Exception ex)
                {
                    Plugin.Log?.LogError($"[CustomEquipment] Failed to build recipe '{def.RecipeId}': {ex}");
                }
            }
        }
    }
}

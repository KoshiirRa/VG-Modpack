using Behaviour.Crafting;
using Behaviour.Equipment.Builder;
using UnityEngine;

namespace CustomEquipment.Core
{
    /// <summary>
    /// Declarative descriptor for a custom cloned/scaled equipment item (turret, module, or booster).
    /// Register instances with <see cref="CustomEquipmentRegistry"/> to integrate automatically with
    /// EquipmentBuilder.LoadAll, CraftingRecipe.LoadAll, General Shops, loot tables, and vanilla-safe save fallbacks.
    /// </summary>
    public abstract class CustomEquipmentDefinition
    {
        public abstract string Id { get; }
        public abstract string BuilderId { get; }
        public abstract string TemplateBuilderId { get; }
        public abstract string VanillaSaveFallbackBuilderId { get; }

        public virtual string RecipeId => null;
        public virtual string TemplateRecipeId => null;
        public virtual string VanillaSaveFallbackRecipeId => null;

        public abstract void ConfigureClonedEquipment(
            GameObject clonedItemPrefab,
            EquipmentBuilder clonedBuilder,
            EquipmentBuilder templateBuilder);

        public virtual void ConfigureClonedRecipe(
            CraftingRecipe clonedRecipe,
            CraftingRecipe templateRecipe,
            EquipmentBuilder clonedBuilder)
        {
        }
    }
}

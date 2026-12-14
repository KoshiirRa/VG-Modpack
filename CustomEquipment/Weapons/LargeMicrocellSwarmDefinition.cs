using System;
using System.Collections.Generic;
using System.Reflection;
using Behaviour.Crafting;
using Behaviour.Equipment.Builder;
using Behaviour.Equipment.Turret;
using CustomEquipment.Core;
using HarmonyLib;
using Source.Item;
using Source.SpaceShip;
using UnityEngine;

namespace CustomEquipment.Weapons
{
    /// <summary>
    /// Size 3 (Large) Microcell Swarm Launcher: clones and scales up MediumMicrocellMissileTurret,
    /// firing homing Microcell Missiles with Plasma Microcell ammo.
    /// Falls back safely to LargeCombatLaser (zero-ammo Size 3 energy turret) if uninstalled.
    /// </summary>
    public sealed class LargeMicrocellSwarmDefinition : CustomEquipmentDefinition
    {
        private readonly CustomEquipmentConfig _config;

        private static readonly FieldInfo TurretRangeField = AccessTools.Field(typeof(AbstractTurret), "_range");
        private static readonly FieldInfo TurretReloadField = AccessTools.Field(typeof(AbstractTurret), "_reloadDelay");
        private static readonly FieldInfo TurretMaxMagField = AccessTools.Field(typeof(AbstractTurret), "_maxMagSize");
        private static readonly FieldInfo BuilderMinLevelField = AccessTools.Field(typeof(EquipmentBuilder), "<minLevel>k__BackingField");
        private static readonly FieldInfo RecipeMinLevelField = AccessTools.Field(typeof(CraftingRecipe), "<minLevel>k__BackingField");
        private static readonly FieldInfo RecipeMaterialsField = AccessTools.Field(typeof(CraftingRecipe), "materials");
        private static readonly FieldInfo MaterialAmountField = AccessTools.Field(typeof(CraftingRecipe.CraftingRecipeMaterialRow), "<amount>k__BackingField");
        private static readonly FieldInfo MaterialTypeField = AccessTools.Field(typeof(CraftingRecipe.CraftingRecipeMaterialRow), "<material>k__BackingField");

        public LargeMicrocellSwarmDefinition(CustomEquipmentConfig config)
        {
            _config = config;
        }

        public override string Id => "large_microcell_swarm";
        public override string BuilderId => "LargeMicrocellMissileTurretBuilder";
        public override string TemplateBuilderId => "MediumMicrocellMissileTurretBuilder";
        public override string VanillaSaveFallbackBuilderId => "LargeCombatLaser";

        public override string RecipeId => "RecipeLargeMicrocellSwarm";
        public override string TemplateRecipeId => "RecipeMediumMicrocellSwarm";
        public override string VanillaSaveFallbackRecipeId => "RecipeLargeLaser";

        public override void ConfigureClonedEquipment(
            GameObject clonedItemPrefab,
            EquipmentBuilder clonedBuilder,
            EquipmentBuilder templateBuilder)
        {
            var turret = clonedItemPrefab.GetComponent<AbstractTurret>();
            if (turret != null)
            {
                turret.size = ModuleSize.Large;
                turret.capacityCost = Mathf.Round(turret.capacityCost * 1.5f);

                float burstMult = Mathf.Max(1.0f, _config.LargeSwarmBurstMultiplier.Value);
                float magMult = Mathf.Max(1.0f, _config.LargeSwarmMagMultiplier.Value);
                int newBurst = Mathf.Max(25, Mathf.RoundToInt(turret.burstAmount * burstMult));
                turret.burstAmount = newBurst;

                if (TurretMaxMagField != null)
                {
                    int oldMag = (int)TurretMaxMagField.GetValue(turret);
                    int targetMag = Mathf.Max(150, Mathf.RoundToInt(oldMag * magMult));
                    int salvos = Mathf.Max(4, Mathf.CeilToInt((float)targetMag / newBurst));
                    TurretMaxMagField.SetValue(turret, salvos * newBurst);
                }

                if (TurretRangeField != null)
                {
                    float oldRange = (float)TurretRangeField.GetValue(turret);
                    TurretRangeField.SetValue(turret, oldRange * Mathf.Max(1.0f, _config.LargeSwarmRangeMultiplier.Value));
                }

                if (TurretReloadField != null)
                {
                    float oldReload = (float)TurretReloadField.GetValue(turret);
                    TurretReloadField.SetValue(turret, oldReload * Mathf.Max(0.5f, _config.LargeSwarmReloadMultiplier.Value));
                }

                float vScale = Mathf.Clamp(_config.LargeSwarmVisualScale.Value, 1.0f, 2.0f);
                clonedItemPrefab.transform.localScale = clonedItemPrefab.transform.localScale * vScale;
            }

            float powerMult = Mathf.Max(1.0f, _config.LargeSwarmPowerMultiplier.Value);
            var statComponents = clonedBuilder.GetComponentsInChildren<EquipmentBuilderStat>(true);
            foreach (var st in statComponents)
            {
                if (st != null && st.isMainStat && st.stat == EquipStat.CombatPower)
                {
                    st.minValue *= powerMult;
                    st.maxValue *= powerMult;
                }
            }

            int targetMinLevel = templateBuilder.minLevel;
            if (EquipmentBuilder.TryGet(VanillaSaveFallbackBuilderId, out var largeLaser) && largeLaser != null)
            {
                targetMinLevel = Math.Max(targetMinLevel, largeLaser.minLevel);
            }
            BuilderMinLevelField?.SetValue(clonedBuilder, targetMinLevel);
        }

        public override void ConfigureClonedRecipe(
            CraftingRecipe clonedRecipe,
            CraftingRecipe templateRecipe,
            EquipmentBuilder clonedBuilder)
        {
            float targetMinLevel = Math.Max(templateRecipe.minLevel, clonedBuilder.minLevel);
            if (CraftingRecipe.TryGet(VanillaSaveFallbackRecipeId, out var largeLaserRecipe) && largeLaserRecipe != null)
            {
                targetMinLevel = Math.Max(targetMinLevel, largeLaserRecipe.minLevel);
            }
            RecipeMinLevelField?.SetValue(clonedRecipe, targetMinLevel);

            float matMult = Mathf.Max(1.0f, _config.LargeSwarmRecipeMaterialMultiplier.Value);
            ScaleRecipeMaterials(clonedRecipe, matMult);

            var subRecipes = clonedRecipe.GetComponentsInChildren<CraftingRecipe>(true);
            foreach (var sub in subRecipes)
            {
                if (sub != null && sub != clonedRecipe)
                {
                    ScaleRecipeMaterials(sub, matMult);
                }
            }
        }

        private static void ScaleRecipeMaterials(CraftingRecipe recipe, float multiplier)
        {
            if (RecipeMaterialsField?.GetValue(recipe) is not List<CraftingRecipe.CraftingRecipeMaterialRow> rows || rows.Count == 0)
                return;

            var scaled = new List<CraftingRecipe.CraftingRecipeMaterialRow>(rows.Count);
            foreach (var row in rows)
            {
                var copy = new CraftingRecipe.CraftingRecipeMaterialRow();
                MaterialTypeField?.SetValue(copy, row.material);
                MaterialAmountField?.SetValue(copy, Mathf.Ceil(row.amount * multiplier));
                scaled.Add(copy);
            }
            RecipeMaterialsField.SetValue(recipe, scaled);
        }
    }
}

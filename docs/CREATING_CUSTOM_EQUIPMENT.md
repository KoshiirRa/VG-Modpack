# Creating Custom Equipment for Vanguard Galaxy

`CustomEquipment` provides a declarative, vanilla-safe extensibility framework so any BepInEx 5 mod can add new turrets, modules, or boosters to **Vanguard Galaxy** by cloning and configuring existing vanilla prefabs — with automatic General Shop, combat/boss/salvage loot, mission reward, Forge Blueprint, and uninstall-safe save persistence support.

---

## Table of Contents

1. [Prerequisites & Naming Conventions](#1-prerequisites--naming-conventions)
2. [Minimal Custom Equipment Example](#2-minimal-custom-equipment-example)
3. [CustomEquipmentDefinition Reference](#3-customequipmentdefinition-reference)
4. [Scaling Turrets & Modules Properly](#4-scaling-turrets--modules-properly)
5. [Vanilla-Safe Save & Blueprint Persistence](#5-vanilla-safe-save--blueprint-persistence)
6. [Recommended Zero-Ammo Vanilla Fallback IDs](#6-recommended-zero-ammo-vanilla-fallback-ids)
7. [Reference Implementation](#7-reference-implementation)

---

## 1. Prerequisites & Naming Conventions

- **Target Framework**: `netstandard2.1` (Unity `6000.4.7f1` Mono, BepInEx 5 x64 + HarmonyX).
- **Project Reference**: Reference `CustomEquipment.dll` with `<Private>false</Private>` and declare a BepInEx dependency on your plugin class:

```csharp
using BepInEx;
using CustomEquipment.Core;

[BepInPlugin("com.yourname.myweapons", "My Custom Weapons", "1.0.0")]
[BepInDependency("com.vgmodpack.customequipment", BepInDependency.DependencyFlags.HardDependency)]
public sealed class Plugin : BaseUnityPlugin
{
    private void Awake()
    {
        CustomEquipmentRegistry.Register(new HeavyRailgunDefinition());
    }
}
```

### ID Naming Conventions
To avoid collisions between mods:
- **`Id`**: lowercase snake_case, prefixed if publishing a pack (e.g. `"myweapons_heavy_railgun"`). Persisted in save JSON under `"customEquipmentId"`.
- **`BuilderId`**: unique PascalCase name matching vanilla conventions (e.g. `"LargeHeavyRailgunBuilder"`). Must NOT start with `_`.
- **`RecipeId`**: unique PascalCase name (e.g. `"RecipeLargeHeavyRailgun"`). Optional — return `null` if the item is drop/shop-only.

---

## 2. Minimal Custom Equipment Example

Subclass `CustomEquipment.Core.CustomEquipmentDefinition` and register it in `Awake()`. `CustomEquipment` automatically:
1. Clones `TemplateBuilderId` and its `ItemDefinition` prefab under an inactive `DontDestroyOnLoad` host when `EquipmentBuilder.LoadAll()` finishes.
2. Runs your `ConfigureClonedEquipment(...)` callback, calls `clonedBuilder.Setup()`, and registers it in `EquipmentBuilder.allBuilders` — immediately integrating it into **General Shops**, **Combat/Boss Loot**, **Salvage Loot**, **Mission Rewards**, and **EchoMonitor / EchoEnhanced** catalogs.
3. Clones `TemplateRecipeId` (if `RecipeId` is set), rewires `results[0].item` to your cloned builder, runs `ConfigureClonedRecipe(...)`, calls `InitializeRecipe()`, and registers it in `CraftingRecipe.allRecipes` — automatically enabling **Forge crafting** and **Blueprint drops/shop spawns**. *(Vanilla calls `CraftingRecipe.LoadAll()` before `EquipmentBuilder.LoadAll()`; `CustomEquipment` handles that ordering automatically.)*

```csharp
using System.Reflection;
using Behaviour.Crafting;
using Behaviour.Equipment.Builder;
using Behaviour.Equipment.Turret;
using CustomEquipment.Core;
using HarmonyLib;
using Source.Item;
using Source.SpaceShip;
using UnityEngine;

public sealed class HeavyMiningLaserDefinition : CustomEquipmentDefinition
{
    private static readonly FieldInfo TurretRangeField = AccessTools.Field(typeof(AbstractTurret), "_range");

    public override string Id => "myweapons_heavy_mining_laser";
    public override string BuilderId => "LargeHeavyMiningLaserBuilder";
    public override string TemplateBuilderId => "LargeMiningLaser";
    public override string VanillaSaveFallbackBuilderId => "LargeMiningLaser";

    public override string RecipeId => "RecipeLargeHeavyMiningLaser";
    public override string TemplateRecipeId => "RecipeLargeMiningLaser";
    public override string VanillaSaveFallbackRecipeId => "RecipeLargeMiningLaser";

    public override void ConfigureClonedEquipment(
        GameObject clonedItemPrefab,
        EquipmentBuilder clonedBuilder,
        EquipmentBuilder templateBuilder)
    {
        var turret = clonedItemPrefab.GetComponent<AbstractTurret>();
        if (turret != null)
        {
            turret.size = ModuleSize.Large;
            turret.capacityCost = Mathf.Round(turret.capacityCost * 1.25f);
            if (TurretRangeField != null)
            {
                float oldRange = (float)TurretRangeField.GetValue(turret);
                TurretRangeField.SetValue(turret, oldRange * 1.2f);
            }
        }

        // Update visual display names on cloned EquipmentBuilderVisual children
        foreach (var vis in clonedBuilder.GetComponentsInChildren<EquipmentBuilderVisual>(true))
        {
            if (vis != null && !string.IsNullOrEmpty(vis.displayName))
            {
                AccessTools.Field(typeof(EquipmentBuilderVisual), "<displayName>k__BackingField")
                    ?.SetValue(vis, "Heavy Mining Laser");
            }
        }

        // Scale main MiningPower stat
        foreach (var st in clonedBuilder.GetComponentsInChildren<EquipmentBuilderStat>(true))
        {
            if (st != null && st.isMainStat && st.stat == EquipStat.MiningPower)
            {
                st.minValue *= 1.25f;
                st.maxValue *= 1.25f;
            }
        }
    }
}
```

---

## 3. `CustomEquipmentDefinition` Reference

| Member | Required | Default | Purpose |
| :--- | :---: | :--- | :--- |
| `string Id` | Yes | — | Stable string ID saved under `"customEquipmentId"` in save JSON. |
| `string BuilderId` | Yes | — | Unique key registered in `EquipmentBuilder.allBuilders`. |
| `string TemplateBuilderId` | Yes | — | Existing vanilla `EquipmentBuilder` identifier to clone. |
| `string VanillaSaveFallbackBuilderId` | Yes | — | Valid vanilla `EquipmentBuilder` identifier written to `"equipmentType"` on save so uninstalling never breaks saves. |
| `string RecipeId` | No | `null` | Unique key registered in `CraftingRecipe.allRecipes` for Forge & Blueprint drops. |
| `string TemplateRecipeId` | No | `null` | Existing vanilla `CraftingRecipe` identifier to clone. |
| `string VanillaSaveFallbackRecipeId` | No | `null` | Valid vanilla `CraftingRecipe` identifier written to unlearned `BlueprintState` save JSON on save. |
| `void ConfigureClonedEquipment(prefab, builder, template)` | Yes | — | Mutate the cloned `ItemDefinition`/`AbstractEquipment` prefab and `EquipmentBuilder` before `Setup()` runs. |
| `void ConfigureClonedRecipe(recipe, template, builder)` | No | no-op | Adjust `minLevel`, material costs, or sub-recipes before `InitializeRecipe()` runs. |

---

## 4. Scaling Turrets & Modules Properly

Keep these Vanguard Galaxy internals in mind when scaling a cloned turret or module to a new size:

1. **`turretEquivalentRating` scales automatically**: Setting `turret.size = ModuleSize.Large` automatically updates `turretEquivalentRating` (`Small = 1f`, `Medium = 2f`, `Large = 3f`) and `EquipmentBuilder.GetBaseValue(item)`.
2. **Main Power does NOT auto-scale by size**: `EquipmentBuilder.AutoScaleBySize` explicitly returns `false` for `CombatPower`, `MiningPower`, and `SalvagePower` main stats. Always scale the `EquipmentBuilderStat` child's `minValue` and `maxValue` yourself (e.g. `1.5×` when scaling Medium → Large to match `2.0 → 3.0`).
3. **Magazine & Burst Alignment**: For burst-fire weapons (`burstAmount > 1`), keep `_maxMagSize` a clean multiple of `burstAmount` so the final salvo before reload never fires short.
4. **Never mutate shared lists on `CraftingRecipe`**: When scaling `CraftingRecipe.materials`, construct a new `List<CraftingRecipeMaterialRow>` with fresh row instances so you never mutate the template recipe's serialized list.
5. **Sub-recipes (Rarities)**: Equipment recipes have child `CraftingRecipe` components for each rarity (`Enhanced`, `HighGrade`, `Exotic`, `Legendary`). Remember to scale materials on `clonedRecipe.GetComponentsInChildren<CraftingRecipe>(true)` as well!

---

## 5. Vanilla-Safe Save & Blueprint Persistence

`CustomEquipmentPatches` ensures that uninstalling `CustomEquipment.dll` (or your add-on mod) will **never** brick a save or strand a ship:

### Equipped & Stored Items
- On save (`InventoryItemType.BuildEquipmentSaveJson`), `CustomEquipment` writes:
  - `"equipmentType"` = `VanillaSaveFallbackBuilderId` (e.g. `"LargeCombatLaser"`)
  - `"visual"` = the fallback builder's first valid `EquipmentBuilderVisual.name` *(prevents `NullReferenceException` in `SetVisual(GetVisual(...))` on uninstall)*
  - `"customEquipmentId"` = `def.Id`
  - `"customVisual"` = the item's actual visual name
- On load (`InventoryItemType.FromJson(JsonValue)`), if `"customEquipmentId"` matches a registered definition, `CustomEquipment` restores `"equipmentType"` and `"visual"` before vanilla deserializes the item.
- **Ammo Compatibility Tip**: When choosing `VanillaSaveFallbackBuilderId` for a custom ammo-using weapon, prefer a **same-size zero-ammo energy turret** (such as `LargeCombatLaser` or `LargeLaserRepeater`) so ships still fire normally if the mod is ever removed.

### Unlearned Blueprints in Data Inventory
- On save (`BlueprintState.WriteJson`), `CustomEquipment` rewrites `"blueprintName"` to `VanillaSaveFallbackRecipeId` (preserving any `_SubRecipe_*` rarity suffix if valid on the fallback) and stores the real recipe ID in `"customBlueprintName"`.
- On load (`BlueprintState.ReadJson`), `"customBlueprintName"` restores the custom recipe cleanly.
- Already-learned recipes stored in `GamePlayer.blueprintLevels` are safely ignored by vanilla if the recipe ID is absent.

---

## 6. Recommended Zero-Ammo Vanilla Fallback IDs

All turrets below require **no ammo**, making them safe `VanillaSaveFallbackBuilderId` / `VanillaSaveFallbackRecipeId` targets across all three sizes if your mod is ever uninstalled:

| Size | Role | `EquipmentBuilder` ID | `CraftingRecipe` ID |
| :--- | :--- | :--- | :--- |
| Small | Combat Laser | `SmallLaser` | `RecipeSmallLaser` |
| Small | Laser Repeater | `SmallLaserRepeater` | `RecipeSmallLaserRepeater` |
| Small | Mining Laser | `SmallMiningLaser` | `Small Mining Laser` |
| Small | Salvage Laser | `SmallSalvageLaser` | `Small Salvage Turret` |
| Medium | Combat Laser | `MediumLaser` | `RecipeMediumLaser` |
| Medium | Laser Repeater | `MediumLaserRepeater` | `RecipeMediumLaserRepeater` |
| Medium | Mining Laser | `MediumMiningLaser` | `RecipeMediumMiningLaser` |
| Medium | Salvage Laser | `MediumSalvageLaser` | `RecipeMediumSalvageLaser` |
| Large | Combat Laser | `LargeCombatLaser` | `RecipeLargeLaser` |
| Large | Laser Repeater | `LargeLaserRepeater` | `RecipeLargeLaserRepeater` |
| Large | Mining Laser | `LargeMiningLaser` | `RecipeLargeMiningLaser` |
| Large | Salvage Laser | `LargeSalvageLaser` | `RecipeLargeSalvageLaser` |

---

## 7. Reference Implementation

See `CustomEquipment/Weapons/LargeMicrocellSwarmDefinition.cs` for a complete, production implementation covering turret scaling, `EquipmentBuilderStat` power scaling, `CraftingRecipe` + sub-recipe material scaling, `minLevel` matching, and zero-ammo vanilla fallback.

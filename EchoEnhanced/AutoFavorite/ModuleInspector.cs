using System;
using System.Collections.Generic;
using System.Reflection;
using Behaviour.Item;
using HarmonyLib;
using LightJson;
using Source.Item;
using Source.Player;
using Source.SpaceShip;
using Source.Util;

namespace EchoEnhanced.AutoFavorite
{
    public sealed class ModuleAspectSnapshot
    {
        public string Name { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
    }

    public sealed class ModuleSnapshot
    {
        public string DisplayName { get; set; } = string.Empty;
        public string Identifier { get; set; } = string.Empty;
        public ItemCategory Category { get; set; }
        public Rarity Rarity { get; set; }
        public int ItemLevel { get; set; }
        public ModuleSize? Size { get; set; }
        public List<string> Substats { get; set; } = new List<string>();
        public List<ModuleAspectSnapshot> Aspects { get; set; } = new List<ModuleAspectSnapshot>();
    }

    public static class ModuleInspector
    {
        private static readonly FieldInfo EquipmentStateField =
            AccessTools.Field(typeof(InventoryItemType), "equipmentState");
        private static readonly FieldInfo EquipmentViewField =
            AccessTools.Field(typeof(InventoryItemType), "view");

        public static bool IsEquipmentCategory(ItemCategory category)
        {
            return category == ItemCategory.Turret
                || category == ItemCategory.Module
                || category == ItemCategory.Booster
                || category == ItemCategory.Drone
                || category == ItemCategory.DefensiveTurret;
        }

        public static bool IsGatherableCategory(ItemCategory category)
        {
            return category == ItemCategory.Ore
                || category == ItemCategory.Crystal
                || category == ItemCategory.Salvage
                || category == ItemCategory.RefinedProduct
                || category == ItemCategory.TradeGoods
                || category == ItemCategory.BossSignal
                || category == ItemCategory.SignalFragment;
        }

        public static bool IsArmoryInventory(Inventory inv)
        {
            if (inv == null) return false;
            var gp = GamePlayer.current;
            return gp != null && inv == gp.globalInventory;
        }

        public static bool IsDataInventory(Inventory inv)
        {
            if (inv == null) return false;
            var gp = GamePlayer.current;
            return gp != null && inv == gp.dataInventory;
        }

        public static bool IsPlayerInventory(Inventory inv)
        {
            if (inv == null) return false;
            var gp = GamePlayer.current;
            if (gp == null) return false;

            if (inv == gp.globalInventory) return true;
            if (inv == gp.dataInventory) return true;
            if (gp.currentSpaceShip != null && gp.currentSpaceShip.cargo == inv) return true;

            if (gp.spaceShips != null)
            {
                foreach (SpaceShipData ship in gp.spaceShips)
                {
                    if (ship != null && ship.cargo == inv) return true;
                }
            }

            if (gp.activeFleet != null)
            {
                foreach (SpaceShipData ship in gp.activeFleet)
                {
                    if (ship != null && ship.cargo == inv) return true;
                }
            }

            return false;
        }

        public static IEnumerable<Inventory> EnumeratePlayerInventories(bool armoryOnly = false, bool includeDataInventory = false)
        {
            var gp = GamePlayer.current;
            if (gp == null) yield break;

            var seen = new HashSet<Inventory>();

            if (gp.globalInventory != null && seen.Add(gp.globalInventory))
                yield return gp.globalInventory;

            if (includeDataInventory && gp.dataInventory != null && seen.Add(gp.dataInventory))
                yield return gp.dataInventory;

            if (armoryOnly) yield break;

            if (gp.currentSpaceShip?.cargo != null && seen.Add(gp.currentSpaceShip.cargo))
                yield return gp.currentSpaceShip.cargo;

            if (gp.spaceShips != null)
            {
                foreach (SpaceShipData ship in gp.spaceShips)
                {
                    if (ship?.cargo != null && seen.Add(ship.cargo))
                        yield return ship.cargo;
                }
            }

            if (gp.activeFleet != null)
            {
                foreach (SpaceShipData ship in gp.activeFleet)
                {
                    if (ship?.cargo != null && seen.Add(ship.cargo))
                        yield return ship.cargo;
                }
            }
        }

        public static ModuleSnapshot Inspect(InventoryItemType item)
        {
            var snap = new ModuleSnapshot
            {
                DisplayName = TranslateIfNeeded(!string.IsNullOrEmpty(item.displayName) ? item.displayName : item.identifier),
                // Generated items (equipment, fuel cells, ...) have no catalog id; fall back to their builder's name
                // ("MissileLauncher", "WarpFuel") so rules and tours can still match them by id.
                Identifier = item.identifier ?? item.equipmentBuilder?.identifier ?? item.itemBuilder?.identifier ?? string.Empty,
                Category = item.itemCategory,
                Rarity = item.rarity,
                ItemLevel = item.itemLevel,
                Size = item.equipmentDefinition != null ? item.equipmentDefinition.size : (ModuleSize?)null
            };

            // Rolled substats only — excluding main stats (avoiding GetEquipmentView() so we don't instantiate GameObjects)
            try
            {
                IEnumerable<EquipStatLine> substatLines = null;
                var view = EquipmentViewField?.GetValue(item) as Behaviour.Equipment.AbstractEquipment;
                if (item.isEquipmentInstance && view == null && EquipmentStateField != null)
                {
                    if (EquipmentStateField.GetValue(item) is JsonObject eqState)
                    {
                        var terms = EquipmentSearchTerms.FromJson(eqState);
                        var filtered = FilterSubstatsFromJson(item.equipmentDefinition, terms.Item1);
                        if (item.equipmentDefinition is Behavior.Equipment.Booster.ResonantBooster)
                        {
                            var unlockVal = eqState["unlockBonus"];
                            if (!unlockVal.IsNull && unlockVal.IsJsonObject)
                            {
                                var unlockLine = EquipStatLine.FromJson(unlockVal);
                                if (unlockLine.stat != EquipStat.None)
                                {
                                    filtered.Add(unlockLine);
                                }
                            }
                        }
                        substatLines = filtered;
                    }
                }
                else
                {
                    var eq = view ?? item.equipmentDefinition;
                    if (eq != null)
                    {
                        var filtered = new List<EquipStatLine>();
                        foreach (var entry in eq.GetStatsWithIndex(includeMainStat: false))
                        {
                            filtered.Add(entry.stat);
                        }
                        if (eq is Behavior.Equipment.Booster.ResonantBooster rb && rb.unlockBonus.stat != EquipStat.None)
                        {
                            filtered.Add(rb.unlockBonus);
                        }
                        substatLines = filtered;
                    }
                }

                if (substatLines != null)
                {
                    foreach (var sl in substatLines)
                    {
                        string readable = sl.ToReadableString();
                        if (!string.IsNullOrWhiteSpace(readable))
                        {
                            snap.Substats.Add(readable.Trim());
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogDebug($"[ModuleInspector] Failed to read substats for {snap.DisplayName}: {ex.Message}");
            }

            // Aspects
            try
            {
                var aspectSlots = item.GetAspectSlots();
                if (aspectSlots != null)
                {
                    foreach (var aSlot in aspectSlots)
                    {
                        var asp = aSlot?.equipAspect;
                        if (asp == null) continue;
                        snap.Aspects.Add(new ModuleAspectSnapshot
                        {
                            Name = TranslateIfNeeded(asp.displayName ?? asp.name ?? string.Empty),
                            Description = TranslateIfNeeded(asp.description ?? string.Empty)
                        });
                    }
                }
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogDebug($"[ModuleInspector] Failed to read aspects for {snap.DisplayName}: {ex.Message}");
            }

            return snap;
        }

        /// <summary>
        /// Mirrors AbstractEquipment.GetStatsWithIndex(includeMainStat: false) without
        /// instantiating a Unity equipment GameObject from equipmentState JSON.
        /// </summary>
        private static List<EquipStatLine> FilterSubstatsFromJson(
            Behaviour.Equipment.AbstractEquipment def,
            List<EquipStatLine> statLines)
        {
            var result = new List<EquipStatLine>();
            if (statLines == null || statLines.Count == 0)
                return result;

            if (def is Behavior.Equipment.Booster.ResonantBooster)
                return result;

            bool isSimpleBooster = def is Behavior.Equipment.Booster.SimpleBooster;
            EquipStat mainStatType = EquipStat.None;
            bool mainStatIsMultiplier = false;

            if (def is Behaviour.Equipment.Turret.AbstractTurret turret)
            {
                mainStatType = turret.powerStat;
            }
            else if (def is Behaviour.Equipment.Module.TorpedoBayModule)
            {
                mainStatType = EquipStat.TorpedoPower;
            }
            else if (def is Behaviour.Equipment.Module.ArmorModule)
            {
                mainStatType = EquipStat.ArmorHP;
                mainStatIsMultiplier = true;
            }
            else if (def is Behaviour.Equipment.Module.HullModule)
            {
                mainStatType = EquipStat.HullHP;
                mainStatIsMultiplier = true;
            }
            else if (def is Behaviour.Equipment.Module.ShieldGeneratorModule)
            {
                mainStatType = EquipStat.ShieldHP;
                mainStatIsMultiplier = true;
            }
            else if (def is Behaviour.Equipment.Module.ReactorModule)
            {
                mainStatType = EquipStat.EnergyCapacity;
            }
            else if (def is Behaviour.Equipment.Module.ScannerModule)
            {
                mainStatType = EquipStat.Precision;
            }

            bool skippedMainStat = false;
            for (int i = 0; i < statLines.Count; i++)
            {
                var sl = statLines[i];
                if (sl.stat.IsCoreValueStat())
                    continue;

                if (isSimpleBooster && i == 0)
                    continue;

                if (!skippedMainStat && mainStatType != EquipStat.None && sl.stat == mainStatType)
                {
                    bool lineIsMultiplier = sl.multiplier != 1f;
                    if (lineIsMultiplier == mainStatIsMultiplier)
                    {
                        skippedMainStat = true;
                        continue;
                    }
                }

                result.Add(sl);
            }

            return result;
        }

        public static string TranslateIfNeeded(string text)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            try
            {
                if (text.StartsWith("@", StringComparison.Ordinal))
                {
                    return Translation.Translate(text) ?? text;
                }
            }
            catch { }
            return text;
        }
    }
}

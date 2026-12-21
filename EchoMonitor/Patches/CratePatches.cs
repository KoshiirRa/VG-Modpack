using System;
using System.Collections.Generic;
using System.Reflection;
using Behaviour.Item;
using Behaviour.Item.Usable;
using Behaviour.Tractoring;
using Behaviour.Unit;
using HarmonyLib;
using Source.Galaxy;
using Source.MissionSystem;
using Source.Player;

namespace EchoMonitor.Patches
{
    /// <summary>
    /// Counts locked crates as they are obtained, so the session's "Locked Crates Obtained" tally only
    /// ever goes up. Crates live in ship cargo and global storage, and opening them at a station removes
    /// them from there; an inventory-difference count therefore stalls as soon as the player opens crates.
    ///
    /// A crate reaches the player three ways, each hooked here:
    ///   - tractored in space by any player ship (TractorableItem.AddItemToShipInventory),
    ///   - granted as a mission reward (Source.MissionSystem.Rewards.Item.OnComplete),
    ///   - found inside another crate (LootManager.OpenLootBox's premium roll).
    /// Moving crates between inventories goes through none of these, so it is not counted.
    /// </summary>
    public static class CratePatches
    {
        /// <summary>saveId, crate display name, rarity, item level, count.</summary>
        public static Action<string, string, string, int, int> OnCrateObtained { get; set; }

        public static void Apply(Harmony harmony)
        {
            TryPatch(
                harmony,
                AccessTools.Method(typeof(TractorableItem), nameof(TractorableItem.AddItemToShipInventory), new[] { typeof(AbstractUnit) }),
                nameof(AddItemToShipInventoryPostfix));

            TryPatch(
                harmony,
                AccessTools.Method("Source.MissionSystem.Rewards.Item:OnComplete", new[] { typeof(Mission) }),
                nameof(MissionItemRewardPostfix));

            TryPatch(
                harmony,
                AccessTools.Method("Behaviour.Managers.LootManager:OpenLootBox", new[] { typeof(InventoryItemType) }),
                nameof(OpenLootBoxPostfix));
        }

        private static void TryPatch(Harmony harmony, MethodBase target, string postfixName)
        {
            if (target == null)
            {
                Plugin.Log?.LogWarning($"CratePatches: target method for {postfixName} not found; some locked crates will not be counted.");
                return;
            }
            try
            {
                harmony.Patch(target, postfix: new HarmonyMethod(typeof(CratePatches), postfixName));
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"CratePatches: failed to patch {target.DeclaringType?.Name}.{target.Name}: {ex.Message}");
            }
        }

        private static void AddItemToShipInventoryPostfix(TractorableItem __instance, AbstractUnit unit, int __result)
        {
            try
            {
                if (__result <= 0) return;
                var data = __instance?.data;
                // A jettisoned crate was already counted when it was first picked up.
                if (data == null || data.jettisoned) return;
                if (unit == null || unit.faction != Faction.player) return;
                Report(data.itemType, __result);
            }
            catch { }
        }

        private static void MissionItemRewardPostfix(Source.MissionSystem.Rewards.Item __instance)
        {
            try
            {
                if (__instance == null) return;
                Report(__instance.item, __instance.amount);
            }
            catch { }
        }

        private static void OpenLootBoxPostfix(Dictionary<InventoryItemType, int> __result)
        {
            try
            {
                if (__result == null) return;
                foreach (var kv in __result)
                {
                    Report(kv.Key, kv.Value);
                }
            }
            catch { }
        }

        private static void Report(InventoryItemType item, int count)
        {
            if (item == null || count <= 0 || !IsLockedCrate(item)) return;
            var handler = OnCrateObtained;
            if (handler == null) return;

            var gp = GamePlayer.current;
            if (gp == null) return;

            string name = TelemetryCollector.TranslateIfNeeded(item.displayName ?? item.identifier ?? "Locked Crate");
            handler(TelemetryCollector.ResolveSaveId(gp), name, item.rarity.ToString(), item.itemLevel, count);
        }

        // Same test TelemetryCollector uses to classify an inventory item as a locked crate.
        private static bool IsLockedCrate(InventoryItemType item)
            => item.TryGetPart<LootBoxItem>(out _) || item.TryGetState<LootBoxState>(out _);
    }
}

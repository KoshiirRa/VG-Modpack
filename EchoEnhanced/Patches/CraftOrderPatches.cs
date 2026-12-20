using System;
using Behaviour.Item;
using EchoEnhanced.CraftPlanner.Game;
using HarmonyLib;
using LightJson;
using Source.Galaxy.Trade;
using Source.Item;
using Source.Mining;
using Source.Player;

namespace EchoEnhanced.Patches
{
    /// <summary>
    /// Craft order hooks: store orders in the game save (so an order and the jobs it started are always saved together),
    /// notice when the player cancels a job or route the order started, and record where the final item was delivered.
    /// </summary>
    public static class CraftOrderPatches
    {
        internal static CraftOrderEngine Engine;

        /// <summary>Orders are only allowed when they can be saved with the game; otherwise a reload could repeat work.</summary>
        public static bool SaveHooked { get; private set; }

        public static void Apply(Harmony harmony)
        {
            try
            {
                var toJson = AccessTools.Method(typeof(GamePlayer), nameof(GamePlayer.ToJson));
                var loadRemaining = AccessTools.Method(typeof(GamePlayer), "LoadRemainingSection");
                if (toJson != null && loadRemaining != null)
                {
                    harmony.Patch(toJson, postfix: new HarmonyMethod(typeof(CraftOrderPatches), nameof(GamePlayer_ToJson_Postfix)));
                    harmony.Patch(loadRemaining, postfix: new HarmonyMethod(typeof(CraftOrderPatches), nameof(GamePlayer_LoadRemainingSection_Postfix)));
                    SaveHooked = true;
                }
                else
                {
                    Plugin.Log?.LogWarning("[CraftOrder] Could not hook the save game; craft orders are disabled (plans still work).");
                }
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"[CraftOrder] Could not hook the save game ({ex.Message}); craft orders are disabled (plans still work).");
            }

            TryPatch(harmony, AccessTools.Method(typeof(Forge), nameof(Forge.CancelJob), new[] { typeof(ForgeJob) }), nameof(Forge_CancelJob_Prefix), "Forge.CancelJob");
            TryPatch(harmony, AccessTools.Method(typeof(Refinery), nameof(Refinery.CancelJob), new[] { typeof(RefineryJob) }), nameof(Refinery_CancelJob_Prefix), "Refinery.CancelJob");
            TryPatch(harmony, AccessTools.Method(typeof(CargoRoute), nameof(CargoRoute.Cancel)), nameof(CargoRoute_Cancel_Prefix), "CargoRoute.Cancel");
            TryPatch(harmony, AccessTools.Method(typeof(ForgeJob), "AddForgeItemToCargo"), nameof(ForgeJob_AddForgeItemToCargo_Prefix), "ForgeJob.AddForgeItemToCargo");
        }

        private static void TryPatch(Harmony harmony, System.Reflection.MethodBase target, string prefix, string label)
        {
            try
            {
                if (target == null)
                {
                    Plugin.Log?.LogWarning($"[CraftOrder] {label} not found; that part of order tracking is unavailable.");
                    return;
                }
                harmony.Patch(target, prefix: new HarmonyMethod(typeof(CraftOrderPatches), prefix));
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"[CraftOrder] Could not hook {label}: {ex.Message}");
            }
        }

        private static void GamePlayer_ToJson_Postfix(GamePlayer __instance, JsonValue __result)
        {
            try
            {
                if (Engine == null || !__result.IsJsonObject) return;
                var data = Engine.SaveJsonFor(__instance);
                if (data != null) __result.AsJsonObject[CraftOrderEngine.SaveKey] = data;
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogError($"[CraftOrder] Save hook failed: {ex}");
            }
        }

        private static void GamePlayer_LoadRemainingSection_Postfix(GamePlayer player, JsonValue val)
        {
            try
            {
                if (Engine == null || player == null) return;
                Engine.OnPlayerLoaded(player, val.IsJsonObject ? val.AsJsonObject[CraftOrderEngine.SaveKey] : JsonValue.Null);
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogError($"[CraftOrder] Load hook failed; no craft order restored: {ex}");
            }
        }

        private static void Forge_CancelJob_Prefix(ForgeJob job)
        {
            try { Engine?.OnCancelled(job?.supplyKey); } catch { }
        }

        private static void Refinery_CancelJob_Prefix(RefineryJob job)
        {
            try { Engine?.OnCancelled(job?.supplyKey); } catch { }
        }

        private static void CargoRoute_Cancel_Prefix(CargoRoute __instance)
        {
            try { Engine?.OnCancelled(__instance?.customName); } catch { }
        }

        /// <summary>Mirrors the game's own delivery order: docked cargo (if opted in and it fits), then Armory, then storage.</summary>
        private static void ForgeJob_AddForgeItemToCargo_Prefix(ForgeJob __instance, InventoryItemType item, int amount)
        {
            using var perf = EchoEnhanced.CraftPlanner.Game.CraftPerf.Measure("forge.delivery");
            try
            {
                if (Engine?.Active == null || __instance == null || item == null) return;
                var st = __instance.forge?.spaceStation;
                if (st == null) return;
                string where;
                if (st.CanDepositInDockedCargo(ProductFacility.Forge, item.m3 * amount)) where = "your ship's cargo";
                else if (item.CanGoInArmory()) where = "the Armory";
                else where = "station storage at " + CraftPlannerAdapter.Tr(st.name, st.guid);
                Engine.OnForgeDelivery(__instance.supplyKey, where);
            }
            catch { }
        }
    }
}

using System;
using Behaviour.Item;
using HarmonyLib;
using LightJson;
using Source.Galaxy.Trade;

namespace EchoEnhanced.Patches
{
    /// <summary>
    /// Preserves stateful built items (such as crafted Signal Traps) when CargoRunEntry
    /// is serialized/deserialized during save/load while a convoy is in transit.
    /// </summary>
    public static class GlobalDepotsPatches
    {
        public static void Apply(Harmony harmony)
        {
            var toJson = AccessTools.Method(typeof(CargoRunEntry), nameof(CargoRunEntry.ToJson));
            var fromJson = AccessTools.Method(typeof(CargoRunEntry), nameof(CargoRunEntry.FromJson), new[] { typeof(JsonValue) });

            if (toJson != null)
            {
                harmony.Patch(toJson, postfix: new HarmonyMethod(typeof(GlobalDepotsPatches), nameof(CargoRunEntry_ToJson_Postfix)));
            }
            else
            {
                Plugin.Log?.LogWarning("[GlobalDepots] Could not find CargoRunEntry.ToJson to patch.");
            }

            if (fromJson != null)
            {
                harmony.Patch(fromJson, prefix: new HarmonyMethod(typeof(GlobalDepotsPatches), nameof(CargoRunEntry_FromJson_Prefix)));
            }
            else
            {
                Plugin.Log?.LogWarning("[GlobalDepots] Could not find CargoRunEntry.FromJson to patch.");
            }

            if (toJson != null && fromJson != null)
            {
                Plugin.Log?.LogInfo("[GlobalDepots] Hooked CargoRunEntry.ToJson / FromJson for stateful item transit persistence.");
            }
        }

        private static void CargoRunEntry_ToJson_Postfix(CargoRunEntry __instance, ref JsonValue __result)
        {
            try
            {
                if (__instance?.item == null || CargoRunEntry.CanShip(__instance.item)) return;
                if (!__result.IsJsonObject) return;

                JsonValue serialized = __instance.item.ToJson();
                if (!serialized.IsNull)
                {
                    __result.AsJsonObject["item"] = serialized;
                }
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogError($"[GlobalDepots] CargoRunEntry.ToJson postfix error: {ex}");
            }
        }

        private static bool CargoRunEntry_FromJson_Prefix(JsonValue json, ref CargoRunEntry __result)
        {
            try
            {
                if (!json.IsJsonObject || !json["item"].IsJsonObject) return true;

                InventoryItemType item = InventoryItemType.FromJson(json["item"]);
                __result = item != null ? new CargoRunEntry(item, json["amount"]) : null;
                return false;
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogError($"[GlobalDepots] CargoRunEntry.FromJson prefix error: {ex}");
                return true;
            }
        }
    }
}

using System;
using Behaviour.Gameplay;
using EchoEnhanced.ShoppingTours;
using HarmonyLib;
using LightJson;
using Source.Player;

namespace EchoEnhanced.Patches
{
    /// <summary>Lets a confirmed shopping tour drive the ECHO autopilot cycle (IdleManager.FindActivity).</summary>
    public static class ShoppingTourPatches
    {
        public static ShoppingTourEngine Engine { get; set; }

        /// <summary>Other EchoEnhanced autopilot takeovers stand down while a tour is running.</summary>
        public static bool TourActive => Engine != null && Engine.IsTourActive;

        public static void Apply(Harmony harmony)
        {
            var findActivity = AccessTools.Method(typeof(IdleManager), "FindActivity");
            if (findActivity == null)
            {
                Plugin.Log?.LogWarning("[ShoppingTour] Could not find IdleManager.FindActivity to patch; confirmed shopping tours cannot run.");
                return;
            }

            harmony.Patch(findActivity, prefix: new HarmonyMethod(typeof(ShoppingTourPatches), nameof(FindActivity_Prefix)) { priority = Priority.First });
            Plugin.Log?.LogInfo("[ShoppingTour] Hooked IdleManager.FindActivity.");

            // The shop log is stored inside the game save, so it always matches the shop restock epochs saved with it.
            var toJson = AccessTools.Method(typeof(GamePlayer), nameof(GamePlayer.ToJson));
            var loadRemaining = AccessTools.Method(typeof(GamePlayer), "LoadRemainingSection");
            if (toJson == null || loadRemaining == null)
            {
                Plugin.Log?.LogWarning("[ShoppingTour] Could not hook the save game; the shop log will not persist across restarts.");
                return;
            }
            harmony.Patch(toJson, postfix: new HarmonyMethod(typeof(ShoppingTourPatches), nameof(GamePlayer_ToJson_Postfix)));
            harmony.Patch(loadRemaining, postfix: new HarmonyMethod(typeof(ShoppingTourPatches), nameof(GamePlayer_LoadRemainingSection_Postfix)));
            Plugin.Log?.LogInfo("[ShoppingTour] Hooked save/load for the shop log.");
        }

        private static void GamePlayer_ToJson_Postfix(GamePlayer __instance, JsonValue __result)
        {
            try
            {
                if (Engine == null || !__result.IsJsonObject) return;
                var log = Engine.LogJsonFor(__instance);
                if (log != null) __result.AsJsonObject[ShopLog.SaveKey] = log;
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogError($"[ShoppingTour] Shop log save hook failed: {ex}");
            }
        }

        private static void GamePlayer_LoadRemainingSection_Postfix(GamePlayer player, JsonValue val)
        {
            try
            {
                if (Engine == null || player == null) return;
                Engine.OnPlayerLoaded(player, val.IsJsonObject ? val.AsJsonObject[ShopLog.SaveKey] : JsonValue.Null);
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogError($"[ShoppingTour] Shop log load hook failed; starting with an empty log: {ex}");
            }
        }

        // Returning false skips the original FindActivity for this cycle.
        private static bool FindActivity_Prefix(IdleManager __instance)
        {
            try
            {
                if (Engine != null && Engine.TryHandleIdleCycle(__instance)) return false;
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogError($"[ShoppingTour] FindActivity_Prefix error: {ex}");
            }
            return true;
        }
    }
}

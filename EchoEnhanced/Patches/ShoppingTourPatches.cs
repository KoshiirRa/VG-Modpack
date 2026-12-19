using System;
using Behaviour.Gameplay;
using EchoEnhanced.ShoppingTours;
using HarmonyLib;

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

using System;
using Behaviour.Gameplay;
using EchoEnhanced.AspectExtraction;
using HarmonyLib;

namespace EchoEnhanced.Patches
{
    /// <summary>Lets the Aspect Extraction engine take over a single autopilot cycle (IdleManager.FindActivity).</summary>
    public static class AspectExtractionPatches
    {
        public static AspectExtractionEngine Engine { get; set; }

        public static void Apply(Harmony harmony)
        {
            var findActivity = AccessTools.Method(typeof(IdleManager), "FindActivity");
            if (findActivity == null)
            {
                Plugin.Log?.LogWarning("[AspectExtraction] Could not find IdleManager.FindActivity to patch; autopilot trips to the workshop are disabled.");
                return;
            }

            harmony.Patch(findActivity, prefix: new HarmonyMethod(typeof(AspectExtractionPatches), nameof(FindActivity_Prefix)));
            Plugin.Log?.LogInfo("[AspectExtraction] Hooked IdleManager.FindActivity.");
        }

        // Returning false skips the original FindActivity for this cycle.
        private static bool FindActivity_Prefix(IdleManager __instance)
        {
            if (ShoppingTourPatches.TourActive) return true;
            try
            {
                if (Engine != null && Engine.TryHandleIdleCycle(__instance)) return false;
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogError($"[AspectExtraction] FindActivity_Prefix error: {ex}");
            }
            return true;
        }
    }
}

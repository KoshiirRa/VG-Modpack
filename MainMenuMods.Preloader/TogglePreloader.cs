using System;
using System.Collections.Generic;
using BepInEx;
using BepInEx.Logging;
using Mono.Cecil;

namespace MainMenuMods
{
    public static class TogglePreloader
    {
        // Use BepInEx's pre-discovery lifecycle. No game assemblies need patching.
        public static IEnumerable<string> TargetDLLs => Array.Empty<string>();
        public static void Patch(AssemblyDefinition assembly) { }

        public static void Initialize()
        {
            var log = Logger.CreateLogSource("Mod Manager Preloader");
            try
            {
                ModStore.ForBepInEx().ApplyPending(log.LogWarning);
                AppDomain.CurrentDomain.SetData(ModStore.ReadyKey, true);
            }
            catch (Exception ex)
            {
                log.LogWarning($"Could not process queued mod changes: {ex.Message}");
            }
        }
    }
}

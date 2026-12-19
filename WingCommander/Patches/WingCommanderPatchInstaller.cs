using System;
using HarmonyLib;

namespace WingCommander.Patches;

/// <summary>
/// Applies each patch class on its own so a game update that breaks one hook cannot take the save
/// patches (and therefore the player's saved ranks) down with it.
/// </summary>
internal static class WingCommanderPatchInstaller
{
    /// <summary>Always installed: they keep vanilla JSON free of the tree and preserve the saved key.</summary>
    public static readonly Type[] SavePatchClasses =
    {
        typeof(WingCommanderSavePatches),
    };

    /// <summary>Installed only while Wing Commander is enabled.</summary>
    public static readonly Type[] FeaturePatchClasses =
    {
        typeof(WingCommanderTreePatches),
        typeof(WingCommanderUiPatches),
        typeof(WingCommanderFleetPatches),
        typeof(WingCommanderStatPatches),
        typeof(WingCommanderCombatPatches),
        typeof(WingCommanderMasteryPatches),
        typeof(WingCommanderBoardingPatches),
        typeof(WingCommanderOversightPatches),
    };

    public static void Apply(Harmony harmony, bool featuresEnabled)
    {
        Install(harmony, SavePatchClasses);
        if (featuresEnabled) Install(harmony, FeaturePatchClasses);
    }

    private static void Install(Harmony harmony, Type[] classes)
    {
        foreach (var type in classes)
        {
            try
            {
                harmony.CreateClassProcessor(type).Patch();
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogError($"Failed to apply {type.Name}; those Wing Commander hooks are inactive. {ex}");
            }
        }
    }
}

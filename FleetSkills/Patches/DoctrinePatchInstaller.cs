using System;
using HarmonyLib;

namespace FleetSkills.Patches;

/// <summary>
/// Applies each patch class on its own so a game update that breaks one hook cannot take the save
/// patches (and therefore the player's saved ranks) down with it.
/// </summary>
internal static class DoctrinePatchInstaller
{
    private static readonly Type[] PatchClasses =
    {
        typeof(DoctrineSavePatches),
        typeof(DoctrineBastionPatches),
        typeof(DoctrineArmadaPatches),
        typeof(DoctrineAdmiraltyPatches),
        typeof(DoctrineBattleStrengthPatches),
        typeof(DoctrineHopsPatches),
        typeof(DoctrineUiPatches),
    };

    public static void Apply(Harmony harmony)
    {
        foreach (var type in PatchClasses)
        {
            try
            {
                harmony.CreateClassProcessor(type).Patch();
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogError($"Failed to apply {type.Name}; those Empire Doctrine hooks are inactive. {ex}");
            }
        }
    }
}

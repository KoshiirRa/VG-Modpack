using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;

namespace WingCommander.Patches;

/// <summary>
/// Applies each patch class on its own so a game update that breaks one feature hook cannot take the others
/// down. The save patches are different: Wing Commander puts its tree into vanilla data, so it may only run
/// while both the read hook and the write hook are in place (issue #44, H8). If any save patch fails, every
/// patch is removed and the tree stays off for the session.
/// </summary>
internal static class WingCommanderPatchInstaller
{
    /// <summary>Always installed: they keep vanilla JSON free of the tree and preserve the saved key.</summary>
    public static readonly Type[] SavePatchClasses =
    {
        typeof(WingCommanderSavePatches),
    };

    /// <summary>Installed only while Wing Commander is enabled and the save patches are in place.</summary>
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

    public const string PersistenceFailedMessage =
        "Wing Commander could not install its save hooks, so it is turned off for this session. Your saved Wing Commander "
        + "ranks are not loaded, and saving now does not keep them. Check BepInEx/LogOutput.log and look for a Wing Commander "
        + "update before you save.";

    internal sealed class Report
    {
        public bool PersistenceReady;
        public bool FeaturesInstalled;
        public readonly List<string> Failed = new List<string>();
        public string StartupError;
    }

    public static Report Apply(Harmony harmony, bool featuresEnabled)
    {
        var report = Apply(featuresEnabled, type => TryInstall(harmony, type), () => harmony.UnpatchSelf());
        if (report.StartupError != null)
            Plugin.Log?.LogError(report.StartupError);
        return report;
    }

    /// <summary>The install order and failure policy, without Harmony (tested directly).</summary>
    internal static Report Apply(bool featuresEnabled, Func<Type, bool> tryInstall, Action removeAll)
    {
        var report = new Report();
        foreach (var type in SavePatchClasses)
            if (!tryInstall(type)) report.Failed.Add(type.Name);

        if (report.Failed.Count > 0)
        {
            removeAll();
            report.StartupError = PersistenceFailedMessage + " Failed: " + string.Join(", ", report.Failed) + ".";
            return report;
        }

        report.PersistenceReady = true;
        if (!featuresEnabled) return report;

        foreach (var type in FeaturePatchClasses)
            if (!tryInstall(type)) report.Failed.Add(type.Name);
        report.FeaturesInstalled = true;
        return report;
    }

    /// <summary>Patches one class; if it throws part-way, removes whatever that class had already patched.</summary>
    private static bool TryInstall(Harmony harmony, Type type)
    {
        try
        {
            harmony.CreateClassProcessor(type).Patch();
            return true;
        }
        catch (Exception ex)
        {
            Plugin.Log?.LogError($"Failed to apply {type.Name}; those Wing Commander hooks are inactive. {ex}");
            RemoveClass(harmony, type);
            return false;
        }
    }

    private static void RemoveClass(Harmony harmony, Type type)
    {
        try
        {
            foreach (var original in harmony.GetPatchedMethods().ToList())
            {
                var info = Harmony.GetPatchInfo(original);
                if (info == null) continue;
                foreach (var patch in info.Prefixes.Concat(info.Postfixes).Concat(info.Transpilers).Concat(info.Finalizers))
                    if (patch.owner == harmony.Id && patch.PatchMethod?.DeclaringType == type)
                        harmony.Unpatch(original, patch.PatchMethod);
            }
        }
        catch (Exception ex)
        {
            Plugin.Log?.LogError($"Could not fully remove {type.Name} after it failed. {ex}");
        }
    }
}

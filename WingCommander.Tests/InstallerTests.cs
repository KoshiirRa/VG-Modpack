using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using LightJson;
using WingCommander.Core;
using WingCommander.Patches;
using Xunit;

namespace WingCommander.Tests;

/// <summary>
/// Issue #44, H8: the Wing Commander tree may only enter vanilla data while both the read and write save hooks are
/// installed, and a restore that did not finish must not let a partial tree replace the saved key.
/// </summary>
public sealed class InstallerTests
{
    private sealed class FakeHarmony
    {
        public readonly HashSet<Type> FailOn = new HashSet<Type>();
        public readonly List<Type> Installed = new List<Type>();
        public int RemoveAllCalls;

        public bool TryInstall(Type type)
        {
            if (FailOn.Contains(type)) return false;
            Installed.Add(type);
            return true;
        }

        public void RemoveAll()
        {
            RemoveAllCalls++;
            Installed.Clear();
        }
    }

    [Fact]
    public void FailedSaveHook_RemovesEverything_AndKeepsTheTreeOff()
    {
        var harmony = new FakeHarmony();
        harmony.FailOn.Add(typeof(WingCommanderSavePatches));

        var report = WingCommanderPatchInstaller.Apply(featuresEnabled: true, harmony.TryInstall, harmony.RemoveAll);

        Assert.False(report.PersistenceReady);
        Assert.False(report.FeaturesInstalled);
        Assert.Equal(1, harmony.RemoveAllCalls);
        Assert.Empty(harmony.Installed);
        Assert.Contains(nameof(WingCommanderSavePatches), report.StartupError);
    }

    [Fact]
    public void Disabled_InstallsOnlyTheSaveHooks()
    {
        var harmony = new FakeHarmony();

        var report = WingCommanderPatchInstaller.Apply(featuresEnabled: false, harmony.TryInstall, harmony.RemoveAll);

        Assert.True(report.PersistenceReady);
        Assert.False(report.FeaturesInstalled);
        Assert.Equal(WingCommanderPatchInstaller.SavePatchClasses, harmony.Installed);
    }

    [Fact]
    public void Enabled_InstallsSaveHooksFirst_AndToleratesOneBrokenFeature()
    {
        var harmony = new FakeHarmony();
        harmony.FailOn.Add(typeof(WingCommanderBoardingPatches));

        var report = WingCommanderPatchInstaller.Apply(featuresEnabled: true, harmony.TryInstall, harmony.RemoveAll);

        Assert.True(report.PersistenceReady);
        Assert.True(report.FeaturesInstalled);
        Assert.Null(report.StartupError);
        Assert.Equal(WingCommanderPatchInstaller.SavePatchClasses[0], harmony.Installed[0]);
        Assert.Equal(new[] { nameof(WingCommanderBoardingPatches) }, report.Failed);
    }

    [Fact]
    public void Installer_ListsEveryPatchClass()
    {
        // Only the patch namespace: reading attributes of UI types would load Unity modules the tests do not ship.
        var declared = typeof(WingCommanderPatchInstaller).Assembly.GetTypes()
            .Where(t => t.Namespace == "WingCommander.Patches" && t.IsClass && !t.IsNested && t.GetCustomAttributes<HarmonyPatch>().Any())
            .OrderBy(t => t.Name).ToList();
        var installed = WingCommanderPatchInstaller.SavePatchClasses.Concat(WingCommanderPatchInstaller.FeaturePatchClasses)
            .OrderBy(t => t.Name).ToList();
        Assert.Equal(declared, installed);
    }

    [Fact]
    public void UnfinishedRestore_SavesTheStashedKeyOverAPartialTree()
    {
        var stashed = new JsonObject { ["version"] = 1, ["ranks"] = new JsonObject { ["wcFlagship"] = 5 } };
        var partial = new WingCommanderSaveData();

        JsonValue key = WingCommanderSave.ChooseSavedKey(partial, active: true, stashed);

        Assert.Same(stashed, key.AsJsonObject);
    }

    [Fact]
    public void FinishedRestore_SavesTheLiveTree()
    {
        var live = new WingCommanderSaveData();
        live.Ranks[WingCommanderCatalog.WingmanCommandBudget] = 2;

        JsonValue key = WingCommanderSave.ChooseSavedKey(live, active: true, JsonValue.Null);

        Assert.Equal(2, key["ranks"][WingCommanderCatalog.WingmanCommandBudget].AsInteger);
    }

    [Fact]
    public void Inactive_WritesOnlyTheStash()
    {
        Assert.True(WingCommanderSave.ChooseSavedKey(new WingCommanderSaveData(), active: false, JsonValue.Null).IsNull);
        var stashed = new JsonObject { ["version"] = 1 };
        Assert.Same(stashed, WingCommanderSave.ChooseSavedKey(null, active: false, stashed).AsJsonObject);
    }
}

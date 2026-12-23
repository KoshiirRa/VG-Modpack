using System;
using System.Collections.Generic;
using System.Linq;
using FleetSkills.Patches;
using Xunit;

namespace FleetSkills.Tests;

/// <summary>
/// Issue #44, H8: Doctrine Points may only be spent while ranks can be both loaded and saved. A failed save hook
/// must remove every patch, install no features and report a startup error.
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
    public void FailedSaveHook_RemovesEverything_AndInstallsNoFeatures()
    {
        var harmony = new FakeHarmony();
        harmony.FailOn.Add(typeof(DoctrineSavePatches));

        var report = DoctrinePatchInstaller.Apply(harmony.TryInstall, harmony.RemoveAll);

        Assert.False(report.PersistenceReady);
        Assert.Equal(1, harmony.RemoveAllCalls);
        Assert.Empty(harmony.Installed);
        Assert.Contains(nameof(DoctrineSavePatches), report.StartupError);
        Assert.Equal(new[] { nameof(DoctrineSavePatches) }, report.Failed);
    }

    [Fact]
    public void SaveHooksFirst_ThenEveryFeature()
    {
        var harmony = new FakeHarmony();

        var report = DoctrinePatchInstaller.Apply(harmony.TryInstall, harmony.RemoveAll);

        Assert.True(report.PersistenceReady);
        Assert.Null(report.StartupError);
        Assert.Equal(DoctrinePatchInstaller.SavePatchClasses.Concat(DoctrinePatchInstaller.FeaturePatchClasses), harmony.Installed);
    }

    [Fact]
    public void FailedFeatureHook_LeavesPersistenceAndOtherFeatures()
    {
        var harmony = new FakeHarmony();
        harmony.FailOn.Add(typeof(DoctrineHopsPatches));

        var report = DoctrinePatchInstaller.Apply(harmony.TryInstall, harmony.RemoveAll);

        Assert.True(report.PersistenceReady);
        Assert.Equal(0, harmony.RemoveAllCalls);
        Assert.Equal(new[] { nameof(DoctrineHopsPatches) }, report.Failed);
        Assert.Contains(typeof(DoctrineUiPatches), harmony.Installed);
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using Behaviour.Dungeon;
using HarmonyLib;
using Source.Galaxy;
using Source.Galaxy.POI;
using Source.Personnel;
using Source.Player;
using Source.SpaceShip;
using WingCommander.Core;
using WingCommander.Patches;
using Xunit;

namespace WingCommander.Tests;

/// <summary>
/// Checks against the real game assembly that the budget and boarding hooks sit where the design says:
/// Wing Commander's budget bonuses reach only the Personal Fleet caps (never enemy threat, the Ship Captain
/// cap or rift restrictions), and Boarding Support modifies vanilla's Personal Fleet boarding reinforcements.
/// </summary>
public sealed class VanillaHookTests
{
    private static readonly MethodInfo PersonalFleetMaxPoints = AccessTools.Method(typeof(PersonalFleet), nameof(PersonalFleet.MaxPoints));
    private static readonly MethodInfo PersonalFleetMaxShips = AccessTools.Method(typeof(PersonalFleet), nameof(PersonalFleet.MaxShips));
    private static readonly MethodInfo StepsPersonalPoints = AccessTools.Method(typeof(FleetLevelSteps), nameof(FleetLevelSteps.PersonalPoints));
    private static readonly MethodInfo StepsPersonalShips = AccessTools.Method(typeof(FleetLevelSteps), nameof(FleetLevelSteps.PersonalShips));

    private static IEnumerable<MethodBase> AllPatchTargets()
    {
        foreach (var patchClass in WingCommanderPatchInstaller.SavePatchClasses.Concat(WingCommanderPatchInstaller.FeaturePatchClasses))
        {
            foreach (var patch in patchClass.GetMethods(BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public))
            {
                var attrs = patch.GetCustomAttributes<HarmonyPatch>().ToList();
                if (attrs.Count == 0) continue;
                var info = HarmonyMethod.Merge(attrs.Select(a => a.info).ToList());
                yield return AccessTools.Method(info.declaringType, info.methodName, info.argumentTypes);
            }
        }
    }

    [Fact]
    public void BudgetPatches_TargetOnlyThePersonalFleetWrappers()
    {
        var targets = AllPatchTargets().ToList();
        Assert.Contains(PersonalFleetMaxPoints, targets);
        Assert.Contains(PersonalFleetMaxShips, targets);

        var forbidden = new[] { typeof(FleetLevelSteps), typeof(MapPointOfInterest), typeof(ShipCaptains), typeof(RiftRestrictionRoll) };
        foreach (var target in targets)
            Assert.DoesNotContain(target.DeclaringType, forbidden);
    }

    [Fact]
    public void PersonalFleetWrappers_ReadTheRawStepTable()
    {
        Assert.Contains(StepsPersonalPoints, CalledMethods(PersonalFleetMaxPoints));
        Assert.Contains(StepsPersonalShips, CalledMethods(PersonalFleetMaxShips));
    }

    [Theory]
    [InlineData(typeof(MapPointOfInterest), nameof(MapPointOfInterest.ThreatPointsAt))]
    [InlineData(typeof(ShipCaptains), nameof(ShipCaptains.MaxCaptains))]
    [InlineData(typeof(RiftRestrictionRoll), nameof(RiftRestrictionRoll.ShipCap))]
    public void ThreatCaptainCapAndRifts_BypassThePatchedWrappers(Type type, string method)
    {
        var calls = CalledMethods(AccessTools.Method(type, method));
        Assert.True(calls.Contains(StepsPersonalPoints) || calls.Contains(StepsPersonalShips),
            $"{type.Name}.{method} no longer reads FleetLevelSteps directly; re-check that Wing Commander bonuses cannot reach it.");
        Assert.DoesNotContain(PersonalFleetMaxPoints, calls);
        Assert.DoesNotContain(PersonalFleetMaxShips, calls);
    }

    [Fact]
    public void BoardingSupport_HooksVanillaFleetReinforcements()
    {
        var chance = AccessTools.Method(typeof(DungeonOperation), nameof(DungeonOperation.GetFleetReinforcementChance), new[] { typeof(bool) });
        var dispatch = AccessTools.Method(typeof(DungeonOperation), "DispatchFleetReinforcer");
        var marines = AccessTools.Method(typeof(DungeonOperation), nameof(DungeonOperation.GetFleetReinforcementMarines));
        var targets = AllPatchTargets().ToList();

        Assert.Contains(chance, targets);
        Assert.Contains(dispatch, targets);
        // Also the eligibility threshold in FindFleetReinforcer, so it must stay unpatched.
        Assert.DoesNotContain(marines, targets);

        Assert.Contains(chance, CalledMethods(AccessTools.Method(typeof(DungeonOperation), "TryScheduleFleetReinforcements")));
        Assert.Contains(dispatch, CalledMethods(AccessTools.Method(typeof(DungeonOperation), "CheckFleetReinforcementRequest")));
    }

    [Fact]
    public void BoardingSupport_BaseChancesMatchVanilla()
    {
        Assert.Equal(WingCommanderMath.VanillaReinforcementChance,
            (float)AccessTools.Field(typeof(DungeonOperation), "FleetReinforcementChance").GetRawConstantValue());
        Assert.Equal(WingCommanderMath.VanillaReinforcementChanceWithEnemyReinforcements,
            (float)AccessTools.Field(typeof(DungeonOperation), "FleetReinforcementChanceWithEnemyReinforcements").GetRawConstantValue());
    }

    private static readonly Dictionary<short, OpCode> OpCodesByValue = typeof(OpCodes)
        .GetFields(BindingFlags.Public | BindingFlags.Static)
        .Select(f => (OpCode)f.GetValue(null))
        .ToDictionary(o => o.Value);

    /// <summary>Methods a method body calls (<c>call</c>, <c>callvirt</c>, <c>newobj</c>), read from its IL.</summary>
    private static HashSet<MethodBase> CalledMethods(MethodBase method)
    {
        Assert.NotNull(method);
        byte[] il = method.GetMethodBody()?.GetILAsByteArray() ?? Array.Empty<byte>();
        var result = new HashSet<MethodBase>();
        int i = 0;
        while (i < il.Length)
        {
            short value = il[i] == 0xFE ? (short)(0xFE00 | il[i + 1]) : il[i];
            i += il[i] == 0xFE ? 2 : 1;
            OpCode op = OpCodesByValue[value];
            int size = OperandSize(op, il, i);
            if (op == OpCodes.Call || op == OpCodes.Callvirt || op == OpCodes.Newobj)
            {
                try
                {
                    var called = method.Module.ResolveMethod(BitConverter.ToInt32(il, i));
                    if (called != null) result.Add(called);
                }
                catch (Exception)
                {
                    // Members of assemblies that cannot be resolved here are not the ones under test.
                }
            }
            i += size;
        }
        return result;
    }

    private static int OperandSize(OpCode op, byte[] il, int at)
    {
        switch (op.OperandType)
        {
            case OperandType.InlineNone: return 0;
            case OperandType.ShortInlineBrTarget:
            case OperandType.ShortInlineI:
            case OperandType.ShortInlineVar: return 1;
            case OperandType.InlineVar: return 2;
            case OperandType.InlineI8:
            case OperandType.InlineR: return 8;
            case OperandType.InlineSwitch: return 4 + 4 * BitConverter.ToInt32(il, at);
            default: return 4;
        }
    }
}

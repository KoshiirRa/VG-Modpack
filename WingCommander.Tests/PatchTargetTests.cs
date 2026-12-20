using System;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using WingCommander.Patches;
using Xunit;

namespace WingCommander.Tests;

/// <summary>
/// Checks every Harmony patch against the real game assembly: each target method resolves and each patch
/// method's parameters match the target. (HarmonyX cannot patch IL under .NET 9, so nothing is applied.)
/// </summary>
public sealed class PatchTargetTests
{
    public static TheoryData<Type> PatchClasses()
    {
        var data = new TheoryData<Type>();
        foreach (var type in WingCommanderPatchInstaller.SavePatchClasses.Concat(WingCommanderPatchInstaller.FeaturePatchClasses))
            data.Add(type);
        return data;
    }

    [Theory]
    [MemberData(nameof(PatchClasses))]
    public void EveryPatchTargetResolves_AndParametersMatch(Type patchClass)
    {
        Assert.NotEmpty(patchClass.GetCustomAttributes<HarmonyPatch>());

        var patchMethods = patchClass.GetMethods(BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)
            .Where(m => m.GetCustomAttributes<HarmonyPatch>().Any())
            .ToList();
        Assert.NotEmpty(patchMethods);

        foreach (var patch in patchMethods)
        {
            var info = HarmonyMethod.Merge(patch.GetCustomAttributes<HarmonyPatch>().Select(a => a.info).ToList());
            MethodBase target = AccessTools.Method(info.declaringType, info.methodName, info.argumentTypes);
            Assert.True(target != null, $"{patchClass.Name}.{patch.Name}: target {info.declaringType?.Name}.{info.methodName} not found");
            Assert.True(target.DeclaringType == info.declaringType,
                $"{patchClass.Name}.{patch.Name}: {info.methodName} is declared on {target.DeclaringType?.Name}, not {info.declaringType.Name}");

            var targetParams = target.GetParameters().ToDictionary(p => p.Name, p => p.ParameterType);
            foreach (var p in patch.GetParameters())
            {
                if (p.Name.StartsWith("__")) continue;
                Assert.True(targetParams.ContainsKey(p.Name), $"{patchClass.Name}.{patch.Name}: '{p.Name}' is not a parameter of {target.DeclaringType.Name}.{target.Name}");
                Type expected = targetParams[p.Name];
                Type actual = p.ParameterType.IsByRef ? p.ParameterType.GetElementType() : p.ParameterType;
                Assert.True(expected == actual, $"{patchClass.Name}.{patch.Name}: '{p.Name}' is {actual.Name}, target has {expected.Name}");
            }

            var instance = patch.GetParameters().FirstOrDefault(p => p.Name == "__instance");
            if (instance != null)
            {
                Assert.False(target.IsStatic, $"{patchClass.Name}.{patch.Name}: __instance on a static target");
                Assert.True(instance.ParameterType.IsAssignableFrom(target.DeclaringType), $"{patchClass.Name}.{patch.Name}: __instance type mismatch");
            }

            var resultParam = patch.GetParameters().FirstOrDefault(p => p.Name == "__result");
            if (resultParam != null && target is MethodInfo mi)
            {
                Type actual = resultParam.ParameterType.IsByRef ? resultParam.ParameterType.GetElementType() : resultParam.ParameterType;
                Assert.True(actual == mi.ReturnType, $"{patchClass.Name}.{patch.Name}: __result is {actual.Name}, target returns {mi.ReturnType.Name}");
            }
        }
    }

    [Fact]
    public void ReflectedVanillaMembers_Exist()
    {
        var unitData = typeof(Source.SpaceShip.SpaceShipData);
        Assert.NotNull(AccessTools.Method(unitData, "AddSkillNodeStatBoosts", new[] { typeof(Behaviour.Crew.SkilltreeNode), typeof(string), typeof(int) }));
        Assert.NotNull(AccessTools.Method(unitData, "AddMasteryStatBoosts", new[] { typeof(Behaviour.Crew.Skilltree), typeof(int), typeof(string) }));
        Assert.NotNull(AccessTools.Field(typeof(Behaviour.Crew.Skilltree), "allTrees"));
        Assert.NotNull(AccessTools.PropertySetter(typeof(Behaviour.Crew.Skilltree), nameof(Behaviour.Crew.Skilltree.passiveMasteryBonusses)));
        Assert.NotNull(AccessTools.PropertySetter(typeof(Behaviour.Crew.Skilltree), nameof(Behaviour.Crew.Skilltree.milestonesMastery)));
        Assert.NotNull(AccessTools.Field(typeof(Behaviour.UI.SkillTreeBadge), "icon"));
        Assert.NotNull(AccessTools.Field(typeof(Behaviour.UI.Side_Menu.SideTabs.CaptainSkillTree), "badgesContainer"));
        Assert.NotNull(AccessTools.Field(typeof(Behaviour.Crew.SkilltreeNode), nameof(Behaviour.Crew.SkilltreeNode.exclusiveNodes)));
    }
}

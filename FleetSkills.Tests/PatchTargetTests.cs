using System;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using FleetSkills.Patches;
using HarmonyLib;
using Source.Galaxy;
using Xunit;

namespace FleetSkills.Tests;

/// <summary>
/// Checks every Harmony patch against the real game assembly: each target method resolves, each patch
/// method's parameters match the target, and each transpiler finds the constant it replaces.
/// </summary>
public sealed class PatchTargetTests
{
    public static TheoryData<Type> PatchClasses => new()
    {
        typeof(DoctrineSavePatches),
        typeof(DoctrineBastionPatches),
        typeof(DoctrineArmadaPatches),
        typeof(DoctrineAdmiraltyPatches),
        typeof(DoctrineBattleStrengthPatches),
        typeof(DoctrineHopsPatches),
        typeof(DoctrineUiPatches),
    };

    [Theory]
    [MemberData(nameof(PatchClasses))]
    public void EveryPatchTargetResolves_AndParametersMatch(Type patchClass)
    {
        var patchMethods = patchClass.GetMethods(BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)
            .Where(m => m.GetCustomAttributes<HarmonyPatch>().Any())
            .ToList();
        Assert.NotEmpty(patchMethods);

        foreach (var patch in patchMethods)
        {
            var info = HarmonyMethod.Merge(patch.GetCustomAttributes<HarmonyPatch>().Select(a => a.info).ToList());
            MethodBase target = info.methodType == MethodType.Getter
                ? AccessTools.PropertyGetter(info.declaringType, info.methodName)
                : AccessTools.Method(info.declaringType, info.methodName, info.argumentTypes);
            Assert.True(target != null, $"{patchClass.Name}.{patch.Name}: target {info.declaringType?.Name}.{info.methodName} not found");

            var targetParams = target.GetParameters().ToDictionary(p => p.Name, p => p.ParameterType);
            foreach (var p in patch.GetParameters())
            {
                if (p.Name.StartsWith("__") || p.ParameterType == typeof(MethodBase) || p.ParameterType.Name.Contains("IEnumerable"))
                    continue;
                Assert.True(targetParams.ContainsKey(p.Name), $"{patchClass.Name}.{patch.Name}: '{p.Name}' is not a parameter of {target.DeclaringType.Name}.{target.Name}");
                Type expected = targetParams[p.Name];
                Type actual = p.ParameterType.IsByRef ? p.ParameterType.GetElementType() : p.ParameterType;
                Assert.True(expected == actual || expected.IsAssignableFrom(actual) || actual.IsAssignableFrom(expected),
                    $"{patchClass.Name}.{patch.Name}: '{p.Name}' is {actual.Name}, target has {expected.Name}");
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
    public void FleetReplacementsTick_HasRetryConstant()
    {
        Assert.Equal(1, CountLdcR4(AccessTools.Method(typeof(FleetReplacements), nameof(FleetReplacements.Tick)), FleetReplacements.RetrySeconds));
    }

    [Theory]
    [InlineData("IsReachable")]
    [InlineData("GetReturnTrip")]
    [InlineData("FindNearestHeldSystem")]
    public void EmpireFleetsHopChecks_HaveMaxOrderHopsConstant(string method)
    {
        Assert.Equal(1, CountLdcI4(AccessTools.Method(typeof(EmpireFleets), method), EmpireFleets.MaxOrderHops));
    }

    // HarmonyX 2.7 cannot read or patch IL under .NET 9 (its MonoMod build predates it), so the transpilers
    // run on synthetic instruction lists here; the tests above confirm the real IL holds each constant once.
    [Theory]
    [InlineData(typeof(DoctrineArmadaPatches), "FleetReplacements_Tick_Transpiler", "ReplacementRetrySeconds", false)]
    [InlineData(typeof(DoctrineHopsPatches), "EmpireFleets_IsReachable_Transpiler", "AdjustHops", true)]
    [InlineData(typeof(DoctrineHopsPatches), "EmpireFleets_GetReturnTrip_Transpiler", "AdjustHops", true)]
    [InlineData(typeof(DoctrineHopsPatches), "EmpireFleets_FindNearestHeldSystem_Transpiler", "AdjustHops", true)]
    public void Transpilers_InsertTheirHookOnce(Type patchClass, string transpiler, string hookName, bool hops)
    {
        var target = new CodeInstruction(hops ? OpCodes.Ldc_I4_S : OpCodes.Ldc_R4, hops ? (object)(sbyte)EmpireFleets.MaxOrderHops : FleetReplacements.RetrySeconds);
        var decoy = new CodeInstruction(hops ? OpCodes.Ldc_I4_S : OpCodes.Ldc_R4, hops ? (object)(sbyte)29 : 59f);
        var input = new System.Collections.Generic.List<CodeInstruction>
        {
            new CodeInstruction(OpCodes.Ldarg_0), decoy, new CodeInstruction(OpCodes.Pop), target, new CodeInstruction(OpCodes.Ret)
        };

        var method = AccessTools.Method(patchClass, transpiler);
        var args = method.GetParameters().Length == 2 ? new object[] { input, null } : new object[] { input };
        var output = ((System.Collections.Generic.IEnumerable<CodeInstruction>)method.Invoke(null, args)).ToList();

        Assert.Equal(1, output.Count(i => i.opcode == OpCodes.Call && i.operand is MethodInfo m && m.Name == hookName));
        Assert.Contains(output, i => ReferenceEquals(i, decoy));
        if (hops)
        {
            // Constant kept, then fleet + destination pushed and AdjustHops(base, fleet, destination) called.
            int at = output.IndexOf(target);
            Assert.True(at >= 0);
            Assert.Equal(OpCodes.Ldarg_0, output[at + 1].opcode);
            Assert.Equal(OpCodes.Call, output[at + 3].opcode);
            Assert.Equal(3, ((MethodInfo)output[at + 3].operand).GetParameters().Length);
        }
        else
        {
            Assert.DoesNotContain(output, i => ReferenceEquals(i, target));
        }
    }

    private static int CountLdcR4(MethodBase method, float value)
    {
        Assert.NotNull(method);
        byte[] il = method.GetMethodBody().GetILAsByteArray();
        byte[] pattern = new byte[] { (byte)OpCodes.Ldc_R4.Value }.Concat(BitConverter.GetBytes(value)).ToArray();
        return CountPattern(il, pattern);
    }

    private static int CountLdcI4(MethodBase method, int value)
    {
        Assert.NotNull(method);
        byte[] il = method.GetMethodBody().GetILAsByteArray();
        int count = CountPattern(il, new[] { (byte)OpCodes.Ldc_I4_S.Value, (byte)value });
        count += CountPattern(il, new byte[] { (byte)OpCodes.Ldc_I4.Value }.Concat(BitConverter.GetBytes(value)).ToArray());
        return count;
    }

    private static int CountPattern(byte[] haystack, byte[] needle)
    {
        int count = 0;
        for (int i = 0; i + needle.Length <= haystack.Length; i++)
        {
            bool match = true;
            for (int j = 0; j < needle.Length && match; j++)
                match = haystack[i + j] == needle[j];
            if (match) count++;
        }
        return count;
    }
}

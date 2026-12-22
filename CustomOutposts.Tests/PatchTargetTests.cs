using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Xunit;

namespace CustomOutposts.Tests;

/// <summary>
/// Checks every attribute-declared Harmony patch in CustomOutposts and OutpostLeasing against the real
/// game assembly: the target resolves, named parameters exist on it with matching types, and
/// <c>__instance</c> is never requested from a static target. Harmony silently passes null for
/// <c>__instance</c> on a static method, which is how the LoadCrewSection session hooks bound no player
/// (issue #44, B1). HarmonyX cannot patch IL under .NET 9, so nothing is applied here.
/// </summary>
public sealed class PatchTargetTests
{
    private static readonly Assembly[] PluginAssemblies =
    {
        typeof(CustomOutposts.Plugin).Assembly,
        typeof(OutpostLeasing.Patches.LeasingPatches).Assembly,
    };

    public static TheoryData<string> PatchClasses()
    {
        var data = new TheoryData<string>();
        foreach (var type in PatchTypes())
            data.Add(type.AssemblyQualifiedName);
        return data;
    }

    private static IEnumerable<Type> PatchTypes()
        => PluginAssemblies
            .SelectMany(a => a.GetTypes())
            .Where(t => t.GetMethods(BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.DeclaredOnly)
                .Any(m => m.GetCustomAttributes<HarmonyPatch>().Any()))
            .OrderBy(t => t.FullName, StringComparer.Ordinal);

    [Fact]
    public void AuditFindsThePatchClasses()
    {
        var names = PatchTypes().Select(t => t.Name).ToList();
        Assert.Contains("CrewBarracksPatches", names);
        Assert.Contains("RecyclerPatches", names);
        Assert.Contains("LeasingPatches", names);
    }

    [Theory]
    [MemberData(nameof(PatchClasses))]
    public void EveryPatchTargetResolves_AndParametersMatch(string patchClassName)
    {
        var patchClass = Type.GetType(patchClassName, throwOnError: true);
        var classInfo = HarmonyMethod.Merge(patchClass.GetCustomAttributes<HarmonyPatch>().Select(a => a.info).ToList());
        var errors = new List<string>();

        var patchMethods = patchClass.GetMethods(BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.DeclaredOnly)
            .Where(m => m.GetCustomAttributes<HarmonyPatch>().Any())
            .ToList();

        foreach (var patch in patchMethods)
        {
            var infos = new List<HarmonyMethod> { classInfo };
            infos.AddRange(patch.GetCustomAttributes<HarmonyPatch>().Select(a => a.info));
            var info = HarmonyMethod.Merge(infos);
            string where = $"{patchClass.Name}.{patch.Name}";

            if (info.declaringType == null || (info.methodName == null && info.methodType is null or MethodType.Normal))
            {
                errors.Add($"{where}: incomplete [HarmonyPatch] target");
                continue;
            }

            MethodBase target;
            try
            {
                target = info.methodType switch
                {
                    MethodType.Getter => AccessTools.PropertyGetter(info.declaringType, info.methodName),
                    MethodType.Setter => AccessTools.PropertySetter(info.declaringType, info.methodName),
                    MethodType.Constructor => AccessTools.Constructor(info.declaringType, info.argumentTypes),
                    _ => AccessTools.Method(info.declaringType, info.methodName, info.argumentTypes),
                };
            }
            catch (Exception ex)
            {
                errors.Add($"{where}: target {info.declaringType.Name}.{info.methodName} did not resolve ({ex.GetType().Name})");
                continue;
            }
            if (target == null)
            {
                errors.Add($"{where}: target {info.declaringType.Name}.{info.methodName} not found");
                continue;
            }

            var targetParams = target.GetParameters().ToDictionary(p => p.Name, p => p.ParameterType);
            foreach (var p in patch.GetParameters())
            {
                if (p.Name.StartsWith("__", StringComparison.Ordinal))
                {
                    if (p.Name == "__instance")
                    {
                        if (target.IsStatic)
                            errors.Add($"{where}: __instance on static {target.DeclaringType.Name}.{target.Name} is always null");
                        else if (!p.ParameterType.IsAssignableFrom(target.DeclaringType))
                            errors.Add($"{where}: __instance is {p.ParameterType.Name}, target is on {target.DeclaringType.Name}");
                    }
                    else if (p.Name == "__result" && target is MethodInfo mi)
                    {
                        Type actualResult = p.ParameterType.IsByRef ? p.ParameterType.GetElementType() : p.ParameterType;
                        if (actualResult != mi.ReturnType && actualResult != typeof(object))
                            errors.Add($"{where}: __result is {actualResult.Name}, target returns {mi.ReturnType.Name}");
                    }
                    continue;
                }

                if (p.ParameterType == typeof(MethodBase) || p.ParameterType == typeof(Harmony))
                    continue;

                if (!targetParams.TryGetValue(p.Name, out Type expected))
                {
                    errors.Add($"{where}: '{p.Name}' is not a parameter of {target.DeclaringType.Name}.{target.Name}");
                    continue;
                }
                Type actual = p.ParameterType.IsByRef ? p.ParameterType.GetElementType() : p.ParameterType;
                Type expectedElem = expected.IsByRef ? expected.GetElementType() : expected;
                if (actual != expectedElem && !actual.IsAssignableFrom(expectedElem))
                    errors.Add($"{where}: '{p.Name}' is {actual.Name}, target has {expectedElem.Name}");
            }
        }

        Assert.True(errors.Count == 0, string.Join(Environment.NewLine, errors));
    }
}

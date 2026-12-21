using System;
using System.Reflection;
using Source.Galaxy.POI;

namespace CustomOutposts.Core;

/// <summary>
/// Soft link to the OutpostLeasing mod. OutpostLeasing exposes
/// <c>OutpostLeasing.OutpostLeasingApi.RegisterDisallowedType(PlayerStationType, string)</c> for other mods to call by
/// reflection, so CustomOutposts can keep certain outpost types out of allied leased systems without a hard dependency.
/// </summary>
public static class LeasingExclusion
{
    public const string LeasingPluginGuid = "OutpostLeasing";
    public const string ApiTypeName = "OutpostLeasing.OutpostLeasingApi";
    public const string RegisterMethodName = "RegisterDisallowedType";

    /// <summary>
    /// Registers <paramref name="type"/> as disallowed in allied leased systems if OutpostLeasing is loaded.
    /// Returns true when the registration call was made; false (and changes nothing) when OutpostLeasing is absent
    /// or its API no longer matches.
    /// </summary>
    public static bool TryRegisterDisallowedType(PlayerStationType type, string reason)
        => TryRegisterDisallowedType(type, reason, FindApiType);

    /// <summary>Testable overload: <paramref name="resolveApiType"/> finds the OutpostLeasing API type (or null).</summary>
    public static bool TryRegisterDisallowedType(PlayerStationType type, string reason, Func<Type> resolveApiType)
    {
        Type api;
        try
        {
            api = resolveApiType?.Invoke();
        }
        catch
        {
            return false;
        }
        if (api == null) return false;

        MethodInfo method = api.GetMethod(
            RegisterMethodName,
            BindingFlags.Public | BindingFlags.Static,
            null,
            new[] { typeof(PlayerStationType), typeof(string) },
            null);
        if (method == null) return false;

        try
        {
            method.Invoke(null, new object[] { type, reason });
            return true;
        }
        catch (Exception ex)
        {
            Plugin.Log?.LogWarning($"LeasingExclusion: OutpostLeasing refused {type}: {ex.GetBaseException().Message}");
            return false;
        }
    }

    /// <summary>Finds <see cref="ApiTypeName"/> in the assemblies already loaded into the game.</summary>
    public static Type FindApiType()
    {
        foreach (Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
        {
            Type t;
            try
            {
                t = asm.GetType(ApiTypeName, throwOnError: false);
            }
            catch
            {
                continue;
            }
            if (t != null) return t;
        }
        return null;
    }
}

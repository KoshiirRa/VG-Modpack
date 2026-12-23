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

    public const string SuspendedMethodName = "IsLeaseSuspended";

    private static bool _suspendedLookedUp;
    private static Func<PlayerStation, bool> _suspendedCheck;

    /// <summary>
    /// True while OutpostLeasing (if installed) has suspended this outpost's lease (low credits, hostile takeover, standing
    /// lost). OutpostLeasing skips vanilla <c>UpdateJobs</c> for such an outpost, but other mods' postfixes still run, so
    /// every custom production, recruitment and supply-routing path must check this too (issue #44, H7).
    /// </summary>
    public static bool IsLeaseSuspended(PlayerStation station)
    {
        if (station == null) return false;
        if (!_suspendedLookedUp)
        {
            // OutpostLeasing is a soft dependency, so BepInEx has loaded it before the first tick when it is installed.
            _suspendedCheck = BindSuspendedCheck(FindApiType);
            _suspendedLookedUp = true;
        }
        if (_suspendedCheck == null) return false;
        try
        {
            return _suspendedCheck(station);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Re-resolve the OutpostLeasing API on the next call (tests, or a late-loaded plugin).</summary>
    public static void ResetLeaseLookup(Func<PlayerStation, bool> check = null)
    {
        _suspendedCheck = check;
        _suspendedLookedUp = check != null;
    }

    /// <summary>
    /// Binds <c>OutpostLeasingApi.IsLeaseSuspended(PlayerStation, out string)</c> from the type
    /// <paramref name="resolveApiType"/> returns, or null when it is absent or no longer matches.
    /// </summary>
    public static Func<PlayerStation, bool> BindSuspendedCheck(Func<Type> resolveApiType)
    {
        Type api;
        try
        {
            api = resolveApiType?.Invoke();
        }
        catch
        {
            return null;
        }
        MethodInfo method = api?.GetMethod(
            SuspendedMethodName,
            BindingFlags.Public | BindingFlags.Static,
            null,
            new[] { typeof(PlayerStation), typeof(string).MakeByRefType() },
            null);
        if (method == null || method.ReturnType != typeof(bool)) return null;
        SuspendedFn fn;
        try
        {
            fn = (SuspendedFn)Delegate.CreateDelegate(typeof(SuspendedFn), method);
        }
        catch
        {
            return null;
        }
        return station => fn(station, out _);
    }

    private delegate bool SuspendedFn(PlayerStation station, out string reason);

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

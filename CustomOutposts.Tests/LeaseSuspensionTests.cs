using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using CustomOutposts.Academy;
using CustomOutposts.Barracks;
using CustomOutposts.Core;
using CustomOutposts.Depot;
using CustomOutposts.JumpGates;
using CustomOutposts.Recycler;
using Source.Galaxy.POI;
using Xunit;

namespace CustomOutposts.Tests;

/// <summary>
/// Issue #44, H7: OutpostLeasing skips vanilla UpdateJobs and depot getters for a suspended lease, but CustomOutposts'
/// own postfixes and depot routing still ran. Every custom production, recruitment and routing path must use the one
/// suspension check. CustomOutposts and OutpostLeasing are both loaded in this test assembly.
/// </summary>
[CollectionDefinition("LeaseLookup", DisableParallelization = true)]
public sealed class LeaseLookupCollection { }

// Swaps the process-wide lease check, so it must not run beside other tests.
[Collection("LeaseLookup")]
public sealed class LeaseSuspensionTests : IDisposable
{
    public void Dispose() => LeasingExclusion.ResetLeaseLookup();

    private static class SuspendedApi
    {
        public static bool IsLeaseSuspended(PlayerStation station, out string reason)
        {
            reason = "Credits below lease reserve";
            return station != null;
        }
    }

    private static class WrongShapeApi
    {
        public static string IsLeaseSuspended(PlayerStation station) => "no";
    }

    private static PlayerStation Station(PlayerStationType type)
    {
        var station = (PlayerStation)RuntimeHelpers.GetUninitializedObject(typeof(PlayerStation));
        station.stationType = type;
        return station;
    }

    [Fact]
    public void BindsTheRealOutpostLeasingApi()
    {
        var check = LeasingExclusion.BindSuspendedCheck(() => typeof(OutpostLeasing.OutpostLeasingApi));
        Assert.NotNull(check);
        Assert.False(check(null));
    }

    [Fact]
    public void MissingOrChangedApi_MeansNotSuspended()
    {
        Assert.Null(LeasingExclusion.BindSuspendedCheck(() => null));
        Assert.Null(LeasingExclusion.BindSuspendedCheck(() => typeof(WrongShapeApi)));
        Assert.Null(LeasingExclusion.BindSuspendedCheck(() => throw new InvalidOperationException()));
    }

    [Fact]
    public void ASuspendedLease_IsReportedThroughTheBoundCheck()
    {
        LeasingExclusion.ResetLeaseLookup(LeasingExclusion.BindSuspendedCheck(() => typeof(SuspendedApi)));
        Assert.True(LeasingExclusion.IsLeaseSuspended(Station(RecyclerService.StationType)));
        Assert.False(LeasingExclusion.IsLeaseSuspended(null));
    }

    /// <summary>
    /// The tick, recruitment and routing hooks that OutpostLeasing cannot stop must consult the check, directly or
    /// through an IsActive method that does. Read from the compiled IL so a new hook that forgets it fails here.
    /// </summary>
    [Theory]
    [InlineData("CustomOutposts.Patches.OfficerAcademyPatches", "PlayerStation_UpdateJobs_Postfix")]
    [InlineData("CustomOutposts.Patches.CrewBarracksPatches", "PlayerStation_UpdateJobs_Postfix")]
    [InlineData("CustomOutposts.Patches.SupplyNetworkPatches", "SupplyNetwork_CountInDepot_Prefix")]
    [InlineData("CustomOutposts.Patches.SupplyNetworkPatches", "SupplyNetwork_SyncExportRoutes_Prefix")]
    [InlineData("CustomOutposts.Patches.SupplyNetworkPatches", "SupplyNetwork_PullForIdleOutposts_Prefix")]
    [InlineData("CustomOutposts.Patches.SupplyNetworkPatches", "SupplyNetwork_SendForWork_Prefix")]
    [InlineData("CustomOutposts.Patches.SupplyNetworkPatches", "Refinery_GetAvailableItems_Postfix")]
    [InlineData("CustomOutposts.Patches.SupplyNetworkPatches", "ForgeStockCap_CountStock_Postfix")]
    [InlineData("CustomOutposts.Recycler.RecyclerService", "IsActiveRecycler")]
    [InlineData("CustomOutposts.Academy.OfficerAcademyService", "IsActiveAcademy")]
    [InlineData("CustomOutposts.Barracks.CrewBarracksService", "IsActiveBarracks")]
    [InlineData("CustomOutposts.Depot.DepotOutpostService", "IsActiveDepotOutpost")]
    [InlineData("CustomOutposts.JumpGates.JumpGateService", "IsActive")]
    public void HookConsultsTheLeaseCheck(string typeName, string methodName)
    {
        var type = typeof(CustomOutposts.Plugin).Assembly.GetType(typeName, throwOnError: true);
        var method = type.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
            .Single(m => m.Name == methodName);
        Assert.Contains(CalledMethods(method), m => m.DeclaringType == typeof(LeasingExclusion) && m.Name == nameof(LeasingExclusion.IsLeaseSuspended));
    }

    [Fact]
    public void RecyclerTick_GatesOnIsActiveRecycler()
    {
        var tick = typeof(RecyclerService).GetMethod(nameof(RecyclerService.Tick));
        Assert.Contains(CalledMethods(tick), m => m.Name == nameof(RecyclerService.IsActiveRecycler));
    }

    private static IEnumerable<MethodBase> CalledMethods(MethodInfo method)
    {
        byte[] il = method.GetMethodBody()?.GetILAsByteArray() ?? Array.Empty<byte>();
        var found = new List<MethodBase>();
        for (int i = 0; i + 4 < il.Length; i++)
        {
            if (il[i] != 0x28 && il[i] != 0x6F) continue; // call / callvirt
            int token = BitConverter.ToInt32(il, i + 1);
            try
            {
                var m = method.Module.ResolveMethod(token);
                if (m != null) found.Add(m);
            }
            catch
            {
                // not a method token at this offset
            }
        }
        return found;
    }
}

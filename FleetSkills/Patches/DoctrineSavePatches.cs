using System;
using FleetSkills.Doctrine;
using HarmonyLib;
using LightJson;
using Source.Player;

namespace FleetSkills.Patches;

/// <summary>
/// Persists doctrine ranks inline in the vanilla <c>empireLevel</c> object. Always active, even when
/// Empire Doctrine is disabled in config, so ranks survive a disabled session (decision 3).
/// </summary>
[HarmonyPatch]
internal static class DoctrineSavePatches
{
    [HarmonyPatch(typeof(EmpireLevel), nameof(EmpireLevel.ToJson))]
    [HarmonyPostfix]
    private static void EmpireLevel_ToJson_Postfix(EmpireLevel __instance, ref JsonValue __result)
    {
        try
        {
            if (!__result.IsJsonObject) return;
            var state = DoctrineRuntime.For(__instance);
            if (state == null) return;
            __result.AsJsonObject[DoctrineState.JsonKey] = state.ToJson();
        }
        catch (Exception ex)
        {
            Plugin.Log?.LogError($"Could not write {DoctrineState.JsonKey}: {ex}");
        }
    }

    [HarmonyPatch(typeof(EmpireLevel), nameof(EmpireLevel.FromJson))]
    [HarmonyPostfix]
    private static void EmpireLevel_FromJson_Postfix(JsonValue val, EmpireLevel __result)
    {
        try
        {
            var state = DoctrineState.FromEmpireLevelJson(val);
            DoctrineRuntime.Attach(__result, state);
            DoctrineBattles.ClearSnapshots();
            Plugin.Debug($"Loaded {state.SpentPoints} spent Doctrine Points.");
        }
        catch (Exception ex)
        {
            DoctrineRuntime.Attach(__result, new DoctrineState());
            Plugin.Log?.LogError($"Could not read {DoctrineState.JsonKey}; starting with empty ranks. {ex}");
        }
    }

    [HarmonyPatch(typeof(GamePlayer), nameof(GamePlayer.CreateNewGamePlayer))]
    [HarmonyPrefix]
    private static void GamePlayer_CreateNewGamePlayer_Prefix()
    {
        DoctrineBattles.ClearSnapshots();
    }
}

using System;
using HarmonyLib;
using LightJson;
using Source.Personnel;
using Source.Player;
using WingCommander.Runtime;

namespace WingCommander.Patches;

/// <summary>
/// Save safety (agreed spec, decision 1a). Always installed, even with <c>EnableWingCommander = false</c>,
/// so the saved key is kept untouched and vanilla JSON never contains the tree.
/// </summary>
[HarmonyPatch]
internal static class WingCommanderSavePatches
{
    [HarmonyPatch(typeof(CaptainData), nameof(CaptainData.ToJson))]
    [HarmonyPostfix]
    private static void CaptainData_ToJson_Postfix(CaptainData __instance, JsonValue __result)
    {
        try
        {
            WingCommanderState.OnCaptainSaved(__instance, __result);
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"Wing Commander save hook failed. {ex}");
        }
    }

    [HarmonyPatch(typeof(GamePlayer), "LoadCrewSection")]
    [HarmonyPostfix]
    private static void GamePlayer_LoadCrewSection_Postfix(GamePlayer player, JsonValue val)
    {
        try
        {
            WingCommanderState.OnCommanderLoaded(player, val);
            WingCommanderEffects.Reset();
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"Wing Commander load hook failed; the saved key is kept for the next save. {ex}");
        }
    }

    [HarmonyPatch(typeof(CaptainData), nameof(CaptainData.CreateCommander))]
    [HarmonyPostfix]
    private static void CaptainData_CreateCommander_Postfix(CaptainData __result)
    {
        try
        {
            // A new commander starts at Level 1; the tree unlocks with Personal Fleet at Level 10.
            WingCommanderState.EnsureTree(__result, locked: true);
            WingCommanderEffects.Reset();
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"Wing Commander new-game hook failed. {ex}");
        }
    }
}

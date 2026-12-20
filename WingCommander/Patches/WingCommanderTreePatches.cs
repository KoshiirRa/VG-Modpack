using System.Collections.Generic;
using Behaviour.Crew;
using HarmonyLib;
using Source.Util;
using WingCommander.Runtime;

namespace WingCommander.Patches;

/// <summary>Registers the tree after vanilla loads its trees, and serves its strings.</summary>
[HarmonyPatch]
internal static class WingCommanderTreePatches
{
    private static Dictionary<string, string> _strings = new Dictionary<string, string>();

    public static void SetStrings(Dictionary<string, string> strings) => _strings = strings ?? new Dictionary<string, string>();

    [HarmonyPatch(typeof(Skilltree), nameof(Skilltree.LoadAll))]
    [HarmonyPostfix]
    private static void Skilltree_LoadAll_Postfix()
    {
        if (!Plugin.Active) return;
        try
        {
            WingCommanderTree.EnsureRegistered();
        }
        catch (System.Exception ex)
        {
            Plugin.Log.LogError($"Could not register the Wing Commander tree; it stays inactive. {ex}");
        }
    }

    [HarmonyPatch(typeof(Translation), nameof(Translation.Get))]
    [HarmonyPostfix]
    private static void Translation_Get_Postfix(string key, ref string __result)
    {
        if (__result != null || key == null || !Plugin.Active) return;
        if (_strings.TryGetValue(key, out var text)) __result = text;
    }
}

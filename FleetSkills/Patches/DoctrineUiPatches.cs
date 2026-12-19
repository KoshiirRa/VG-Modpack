using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using Behavior.UI.GalaxyMap;
using FleetSkills.Doctrine;
using FleetSkills.UI;
using HarmonyLib;
using Source.Player;
using Source.UI.Tooltip;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace FleetSkills.Patches;

/// <summary>
/// Adds the Doctrine tab to <c>EmpireWindow</c>. The tab uses a <see cref="CommandTab"/> value outside the
/// vanilla enum, so the tab-bar helpers that switch on the enum get a prefix for it. When Empire Doctrine
/// is disabled in config the tab is never created.
/// </summary>
[HarmonyPatch]
internal static class DoctrineUiPatches
{
    public const CommandTab DoctrineCommandTab = (CommandTab)2001;

    private static readonly ConditionalWeakTable<EmpireWindow, DoctrineTab> Tabs = new();

    private static readonly AccessTools.FieldRef<EmpireWindow, Button> FleetsTabButton = AccessTools.FieldRefAccess<EmpireWindow, Button>("fleetsTabButton");
    private static readonly AccessTools.FieldRef<EmpireWindow, GameObject> FleetsTabContent = AccessTools.FieldRefAccess<EmpireWindow, GameObject>("fleetsTabContent");
    private static readonly AccessTools.FieldRef<EmpireWindow, Transform> FleetRowParent = AccessTools.FieldRefAccess<EmpireWindow, Transform>("fleetRowParent");
    private static readonly AccessTools.FieldRef<EmpireWindow, TMP_Text> FleetsEmptyLabel = AccessTools.FieldRefAccess<EmpireWindow, TMP_Text>("fleetsEmptyLabel");
    private static readonly AccessTools.FieldRef<EmpireWindow, Sprite> CardFrameSprite = AccessTools.FieldRefAccess<EmpireWindow, Sprite>("cardFrameSprite");
    private static readonly AccessTools.FieldRef<EmpireWindow, CommandTab> CurrentTab = AccessTools.FieldRefAccess<EmpireWindow, CommandTab>("currentTab");
    private static readonly MethodInfo OpenTabMethod = AccessTools.Method(typeof(EmpireWindow), "OpenTab");

    private static DoctrineTab GetTab(EmpireWindow window)
    {
        return window != null && Tabs.TryGetValue(window, out var tab) ? tab : null;
    }

    // Create the tab right before vanilla builds the tab bar from this list, and slot it in after Ships.
    [HarmonyPatch(typeof(EmpireWindow), "GetTabButtons")]
    [HarmonyPostfix]
    private static void EmpireWindow_GetTabButtons_Postfix(EmpireWindow __instance, List<(CommandTab, Button)> __result)
    {
        if (!DoctrineRuntime.Enabled || __instance == null || __result == null) return;
        try
        {
            var tab = GetTab(__instance);
            if (tab == null)
            {
                tab = new DoctrineTab(FleetsTabButton(__instance), FleetsTabContent(__instance), FleetRowParent(__instance), FleetsEmptyLabel(__instance), CardFrameSprite(__instance));
                tab.content.SetActive(false);
                var window = __instance;
                tab.tabButton.onClick.AddListener(() => OpenTabMethod.Invoke(window, new object[] { DoctrineCommandTab }));
                Tabs.Add(__instance, tab);
            }

            if (__result.Exists(entry => entry.Item1 == DoctrineCommandTab)) return;
            int shipsIndex = __result.FindIndex(entry => entry.Item1 == CommandTab.Ships);
            __result.Insert(shipsIndex >= 0 ? shipsIndex + 1 : __result.Count, (DoctrineCommandTab, tab.tabButton));
        }
        catch (Exception ex)
        {
            Plugin.Log?.LogError($"Could not add the Empire Doctrine tab: {ex}");
        }
    }

    [HarmonyPatch(typeof(EmpireWindow), "CreateClonedTabs")]
    [HarmonyPostfix]
    private static void EmpireWindow_CreateClonedTabs_Postfix(EmpireWindow __instance)
    {
        var tab = GetTab(__instance);
        if (tab == null) return;
        try
        {
            EmpireTabBar.ShowNameTooltip(tab.tabButton, DoctrineCommandTab);
            tab.AttachBadge();
        }
        catch (Exception ex)
        {
            Plugin.Log?.LogError($"Could not finish the Empire Doctrine tab: {ex}");
        }
    }

    [HarmonyPatch(typeof(EmpireTabBar), nameof(EmpireTabBar.IsIconOnly))]
    [HarmonyPrefix]
    private static bool EmpireTabBar_IsIconOnly_Prefix(CommandTab tab, ref bool __result)
    {
        if (tab != DoctrineCommandTab) return true;
        __result = true;
        return false;
    }

    [HarmonyPatch(typeof(EmpireTabBar), nameof(EmpireTabBar.GetIconKey))]
    [HarmonyPrefix]
    private static bool EmpireTabBar_GetIconKey_Prefix(CommandTab tab, ref string __result)
    {
        if (tab != DoctrineCommandTab) return true;
        __result = PoiIconKeys.Captain("Command");
        return false;
    }

    [HarmonyPatch(typeof(EmpireTabBar), nameof(EmpireTabBar.GetNameKey))]
    [HarmonyPrefix]
    private static bool EmpireTabBar_GetNameKey_Prefix(CommandTab tab, ref string __result)
    {
        if (tab != DoctrineCommandTab) return true;
        // Translation passes text without a leading '@' through unchanged.
        __result = DoctrineTab.TabName;
        return false;
    }

    [HarmonyPatch(typeof(EmpireWindow), "ShowTabContent")]
    [HarmonyPostfix]
    private static void EmpireWindow_ShowTabContent_Postfix(EmpireWindow __instance, CommandTab tab)
    {
        GetTab(__instance)?.content.SetActive(tab == DoctrineCommandTab);
    }

    [HarmonyPatch(typeof(EmpireWindow), "BuildTab")]
    [HarmonyPostfix]
    private static void EmpireWindow_BuildTab_Postfix(EmpireWindow __instance, CommandTab tab)
    {
        if (tab != DoctrineCommandTab) return;
        try
        {
            GetTab(__instance)?.Refresh();
        }
        catch (Exception ex)
        {
            Plugin.Log?.LogError($"Empire Doctrine tab failed to build: {ex}");
        }
    }

    [HarmonyPatch(typeof(EmpireWindow), "RefreshLiveStatus")]
    [HarmonyPostfix]
    private static void EmpireWindow_RefreshLiveStatus_Postfix(EmpireWindow __instance)
    {
        var tab = GetTab(__instance);
        if (tab == null) return;
        try
        {
            tab.RefreshBadge();
            if (CurrentTab(__instance) == DoctrineCommandTab)
                tab.RefreshLive();
        }
        catch (Exception ex)
        {
            Plugin.Log?.LogError($"Empire Doctrine tab refresh failed: {ex}");
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using Behavior.UI.GalaxyMap;
using Behaviour.GalaxyMap;
using Behaviour.UI.Shared;
using Behaviour.UI.Spacestation.Location;
using Behaviour.UI.Spacestation.Location.StationWindow;
using CustomOutposts.Academy;
using CustomOutposts.AnomalyGenerator;
using CustomOutposts.Barracks;
using CustomOutposts.CommsBeacon;
using CustomOutposts.Core;
using CustomOutposts.Depot;
using CustomOutposts.JumpGates;
using CustomOutposts.Recycler;
using CustomOutposts.UI;
using HarmonyLib;
using Source.Galaxy;
using Source.Galaxy.POI;
using Source.Galaxy.Trade;
using Source.Player;
using Source.UI.Tooltip;
using Source.Util;
using TMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

namespace CustomOutposts.Patches;

/// <summary>
/// Integrates custom outposts and Depot Outposts into Vanguard Galaxy's UI:
/// - PlayerStationBuildPopup (lists registered custom types + enforces per-type placement caps)
/// - StationTierChanges (upgrade preview rows)
/// - StationSupplyRow (Depot Outpost status/toggle + normal outposts served by Depot Outposts)
/// - EmpireDepotsTab (lists Depot Outposts alongside ConquestStation depots)
/// - SupplyDepotMapHighlight (renders Galaxy Map rings for Depot Outpost systems)
/// </summary>
[HarmonyPatch]
internal static class CustomOutpostUiPatches
{
    private static readonly AccessTools.FieldRef<PlayerStationBuildPopup, SystemMapData> BuildPopupTargetSystem =
        AccessTools.FieldRefAccess<PlayerStationBuildPopup, SystemMapData>("targetSystem");

    private static readonly AccessTools.FieldRef<PlayerStationBuildPopup, PlayerStationType> BuildPopupSelectedType =
        AccessTools.FieldRefAccess<PlayerStationBuildPopup, PlayerStationType>("selectedType");

    private static readonly AccessTools.FieldRef<PlayerStationBuildPopup, Button> BuildPopupBuildButton =
        AccessTools.FieldRefAccess<PlayerStationBuildPopup, Button>("buildButton");

    private static readonly AccessTools.FieldRef<PlayerStationBuildPopup, RectTransform> BuildPopupDetailColumn =
        AccessTools.FieldRefAccess<PlayerStationBuildPopup, RectTransform>("detailColumn");

    private static readonly AccessTools.FieldRef<StationSupplyRow, RectTransform> SupplyRowRoot =
        AccessTools.FieldRefAccess<StationSupplyRow, RectTransform>("root");

    private static readonly AccessTools.FieldRef<StationSupplyRow, Toggle> SupplyRowCheckbox =
        AccessTools.FieldRefAccess<StationSupplyRow, Toggle>("checkbox");

    private static readonly AccessTools.FieldRef<StationSupplyRow, Button> SupplyRowKeepButton =
        AccessTools.FieldRefAccess<StationSupplyRow, Button>("keepButton");

    private static readonly AccessTools.FieldRef<StationSupplyRow, TMP_Text> SupplyRowStatus =
        AccessTools.FieldRefAccess<StationSupplyRow, TMP_Text>("status");

    private static readonly AccessTools.FieldRef<StationSupplyRow, PlayerStation> SupplyRowStation =
        AccessTools.FieldRefAccess<StationSupplyRow, PlayerStation>("station");

    private static readonly AccessTools.FieldRef<EmpireDepotsTab, EmpireRouteTabContext> DepotsTabContext =
        AccessTools.FieldRefAccess<EmpireDepotsTab, EmpireRouteTabContext>("context");

    private static readonly AccessTools.FieldRef<EmpireDepotsTab, List<Action>> DepotsTabLiveUpdates =
        AccessTools.FieldRefAccess<EmpireDepotsTab, List<Action>>("liveUpdates");

    private static readonly AccessTools.FieldRef<EmpireDepotsTab, string> DepotsTabSearchText =
        AccessTools.FieldRefAccess<EmpireDepotsTab, string>("searchText");

    private static readonly AccessTools.FieldRef<EmpireClonedTab, Transform> ClonedTabRowParent =
        AccessTools.FieldRefAccess<EmpireClonedTab, Transform>("rowParent");

    private static readonly AccessTools.FieldRef<StationOptionsWindow, Transform> OptionsWindowOperationsAnchor =
        AccessTools.FieldRefAccess<StationOptionsWindow, Transform>("operationsAnchor");

    private static int _lastKnownDepotOutpostCount = -1;

    // =========================================================================
    // 0. StationOptionsWindow (Attach CustomOutpostOperationsSection) + Rate/Alert Text
    // =========================================================================

    [HarmonyPatch(typeof(StationOptionsWindow), "Awake")]
    [HarmonyPrefix]
    private static void StationOptionsWindow_Awake_Prefix(StationOptionsWindow __instance)
    {
        if (__instance == null) return;
        Transform anchor = OptionsWindowOperationsAnchor(__instance);
        if (anchor == null) return;

        if (anchor.GetComponentInChildren<CustomOutpostOperationsSection>(includeInactive: true) == null)
        {
            var go = new GameObject("CustomOutpostOperations", typeof(RectTransform));
            go.transform.SetParent(anchor, worldPositionStays: false);
            go.AddComponent<CustomOutpostOperationsSection>();
            go.SetActive(false);
        }

        if (anchor.GetComponentInChildren<OfficerAcademyOperationsSection>(includeInactive: true) == null)
        {
            var academyGo = new GameObject("OfficerAcademyOperations", typeof(RectTransform));
            academyGo.transform.SetParent(anchor, worldPositionStays: false);
            academyGo.AddComponent<OfficerAcademyOperationsSection>();
            academyGo.SetActive(false);
        }

        if (anchor.GetComponentInChildren<CrewBarracksOperationsSection>(includeInactive: true) == null)
        {
            var barracksGo = new GameObject("CrewBarracksOperations", typeof(RectTransform));
            barracksGo.transform.SetParent(anchor, worldPositionStays: false);
            barracksGo.AddComponent<CrewBarracksOperationsSection>();
            barracksGo.SetActive(false);
        }

        if (anchor.GetComponentInChildren<RecyclerOperationsSection>(includeInactive: true) == null)
        {
            var recyclerGo = new GameObject("RecyclerOperations", typeof(RectTransform));
            recyclerGo.transform.SetParent(anchor, worldPositionStays: false);
            recyclerGo.AddComponent<RecyclerOperationsSection>();
            recyclerGo.SetActive(false);
        }

        if (anchor.GetComponentInChildren<AnomalyGeneratorOperationsSection>(includeInactive: true) == null)
        {
            var anomalyGo = new GameObject("AnomalyGeneratorOperations", typeof(RectTransform));
            anomalyGo.transform.SetParent(anchor, worldPositionStays: false);
            anomalyGo.AddComponent<AnomalyGeneratorOperationsSection>();
            anomalyGo.SetActive(false);
        }

        if (anchor.GetComponentInChildren<JumpGateOperationsSection>(includeInactive: true) == null)
        {
            var jumpGateGo = new GameObject("JumpGateOperations", typeof(RectTransform));
            jumpGateGo.transform.SetParent(anchor, worldPositionStays: false);
            jumpGateGo.AddComponent<JumpGateOperationsSection>();
            jumpGateGo.SetActive(false);
        }

        if (anchor.GetComponentInChildren<CommsBeaconOperationsSection>(includeInactive: true) == null)
        {
            var beaconGo = new GameObject("CommsBeaconOperations", typeof(RectTransform));
            beaconGo.transform.SetParent(anchor, worldPositionStays: false);
            beaconGo.AddComponent<CommsBeaconOperationsSection>();
            beaconGo.SetActive(false);
        }
    }

    [HarmonyPatch(typeof(StationRateText), nameof(StationRateText.Build))]
    [HarmonyPrefix]
    private static bool StationRateText_Build_Prefix(PlayerStation station, ref StationRate __result)
    {
        if (station == null) return true;

        if (CommsBeaconService.IsBeacon(station))
        {
            var cbCfg = Plugin.CommsBeaconConfig;
            var channels = CommsBeaconService.GetEffectiveChannels(station);
            string cbValue = channels.Count == 1
                ? CommsBeaconRules.DisplayName(channels[0])
                : $"{channels.Count}/{cbCfg?.GetMaxChannels(station.tier) ?? 0} Channels";
            string cbHint = CommsBeaconService.IsActive(station)
                ? CommsBeaconRules.DescribeRange(cbCfg?.GetRangeHops(station.tier) ?? 0)
                : CommsBeaconService.IsRaided(station) ? "Raided" : "Silent";
            __result = new StationRate("Comms Beacon", cbValue, cbHint);
            return false;
        }

        if (JumpGateService.IsJumpGate(station))
        {
            var jgCfg = Plugin.JumpGateConfig;
            int links = JumpGateService.GetOrCreateState(station).LinkCount;
            int maxLinks = jgCfg?.GetMaxLinks(station.tier) ?? 0;
            string jgHint = JumpGateService.IsRaided(station)
                ? "Raided"
                : JumpGateRules.DescribeRange(jgCfg?.GetRangeHops(station.tier) ?? 0);
            __result = new StationRate("Jump Gate", $"{links}/{maxLinks} Links", jgHint);
            return false;
        }

        if (AnomalyGeneratorService.IsGenerator(station))
        {
            string riftValue = AnomalyGeneratorService.FindRift(station) != null ? "Rift Open" : "Rift Ready";
            string riftHint = AnomalyGeneratorService.IsRaided(station)
                ? "Raided"
                : $"Level {AnomalyGeneratorService.GetSystemLevel(station)}";
            __result = new StationRate("Anomaly Generator", riftValue, riftHint);
            return false;
        }

        if (CrewBarracksService.IsBarracks(station))
        {
            var cfg = Plugin.BarracksConfig;
            int cap = cfg.GetReserveCapBonus(station.tier);
            int disc = Mathf.RoundToInt(cfg.GetHireDiscount(station.tier) * 100f);
            string bHint = CrewBarracksService.IsRaided(station)
                ? "Raided"
                : (CrewBarracksService.GetOrCreateState(station).PassiveEnabled ? "Recruiting" : "Manual");
            __result = new StationRate("Barracks", $"+{cap} Res | {disc}% Off", bHint);
            return false;
        }

        if (RecyclerService.IsRecycler(station))
        {
            var rCfg = Plugin.RecyclerConfig;
            var rState = RecyclerService.GetOrCreateState(station);
            string rHint = RecyclerService.IsRaided(station)
                ? "Raided"
                : (rState.Jobs.Count > 0 ? $"{rState.Jobs.Count} queued" : "Idle");
            __result = new StationRate("Recycler Yield", RecyclerDefinition.FormatPct(rCfg.GetYield(station.tier)), rHint);
            return false;
        }

        if (OfficerAcademyService.IsAcademy(station))
        {
            var cfg = Plugin.AcademyConfig;
            int offCap = cfg.GetOfficerCapBonus(station.tier);
            int capCap = cfg.GetCaptainCapBonus(station.tier);
            string academyValue = $"+{offCap} Off | +{capCap} Cap";
            string academyHint = OfficerAcademyService.IsRaided(station)
                ? "Raided"
                : $"Training {OfficerAcademyService.GetOrCreateState(station).TrainingOfficerGuids.Count}/{cfg.GetTrainingSlots(station.tier)}";
            __result = new StationRate("Academy Caps", academyValue, academyHint);
            return false;
        }

        if (!DepotOutpostService.IsDepotOutpost(station))
            return true;

        int hops = Plugin.DepotConfig.GetSectorHops(station.tier);
        string value = hops <= 0 ? "Home Sector" : $"+{hops} {(hops == 1 ? "Sector" : "Sectors")}";
        string hint = null;
        if (station.system?.sector != null && DepotOutpostService.IsActiveDepotOutpost(station))
        {
            int connected = DepotNetworkGraph.GetConnectedSectorCluster(station.system.sector).Count;
            if (connected > 1) hint = $"{connected} connected sectors";
        }
        else if (!DepotOutpostService.IsActiveDepotOutpost(station))
        {
            hint = station.useDepot ? "Paused" : "Disabled";
        }

        __result = new StationRate("Network Reach", value, hint);
        return false;
    }

    [HarmonyPatch(typeof(StationAlertText), nameof(StationAlertText.BuildMessage))]
    [HarmonyPrefix]
    private static bool StationAlertText_BuildMessage_Prefix(PlayerStation station, StationAlert alert, ref string __result)
    {
        if (station == null)
            return true;

        if (RecyclerService.IsRecycler(station))
        {
            var rState = RecyclerService.GetOrCreateState(station);
            if (alert.reason == StationAlertReason.Working)
            {
                __result = rState.PausedStorageFull
                    ? $"Recycling {rState.Jobs.Count} job(s) - waiting for output storage room."
                    : $"Recycling {rState.Jobs.Count} job(s).";
                return false;
            }
            if (alert.reason == StationAlertReason.Idle)
            {
                __result = rState.AnyAutoRuleEnabled
                    ? "Idle - auto-recycle rules are watching for new items."
                    : "Idle - queue gear, parts, salvage or ships in the Recycler section.";
                return false;
            }
            return true;
        }

        if (JumpGateService.IsJumpGate(station))
        {
            if (alert.reason == StationAlertReason.Working)
            {
                int links = JumpGateService.GetOrCreateState(station).LinkCount;
                __result = $"Holding {links} subspace link{(links == 1 ? string.Empty : "s")} open.";
                return false;
            }
            if (alert.reason == StationAlertReason.Idle)
            {
                __result = "Idle - link it to another Jump Gate Outpost from its operations panel.";
                return false;
            }
            return true;
        }

        if (AnomalyGeneratorService.IsGenerator(station))
        {
            if (alert.reason == StationAlertReason.Working)
            {
                __result = AnomalyGeneratorService.FindRift(station) != null
                    ? "Holding an artificial Rift Site open."
                    : "Holding an Expedition Wormhole open.";
                return false;
            }
            if (alert.reason == StationAlertReason.Idle)
            {
                __result = "Idle - open a Rift Site from the generator's operations panel.";
                return false;
            }
            return true;
        }

        if (OfficerAcademyService.IsAcademy(station))
        {
            var state = OfficerAcademyService.GetOrCreateState(station);
            int maxSlots = Plugin.AcademyConfig.GetTrainingSlots(station.tier);
            if (alert.reason == StationAlertReason.Working)
            {
                var parts = new List<string>();
                if (state.TrainingOfficerGuids.Count > 0)
                    parts.Add($"Training {state.TrainingOfficerGuids.Count}/{maxSlots}");
                if (state.ActiveRetrainingJob != null)
                    parts.Add("Retraining active");
                if (state.Candidates.Count > 0)
                    parts.Add($"{state.Candidates.Count} scouted");
                __result = parts.Count > 0
                    ? "Operational - " + string.Join(" | ", parts) + "."
                    : "Officer Academy operational.";
                return false;
            }
            if (alert.reason == StationAlertReason.Idle)
            {
                __result = "Idle - enroll unassigned personnel or wait for next headhunting cycle.";
                return false;
            }
            return true;
        }

        if (!DepotOutpostService.IsDepotOutpost(station))
            return true;

        if (alert.reason == StationAlertReason.Working)
        {
            int connected = station.system?.sector != null
                ? DepotNetworkGraph.GetConnectedSectorCluster(station.system.sector).Count
                : 1;
            __result = connected > 1
                ? $"Serving Supply Network across {connected} connected sectors."
                : "Serving sector Supply Network.";
            return false;
        }

        if (alert.reason == StationAlertReason.Idle)
        {
            __result = station.useDepot
                ? "Depot paused (sector network is turned off)."
                : "Depot disabled (enable Use Supply Depot to activate).";
            return false;
        }

        return true;
    }

    // =========================================================================
    // 1. PlayerStationBuildPopup
    // =========================================================================

    [HarmonyPatch(typeof(PlayerStationBuildPopup), "GetOfferedTypes")]
    [HarmonyPostfix]
    private static void PlayerStationBuildPopup_GetOfferedTypes_Postfix(ref IEnumerable<PlayerStationType> __result)
    {
        var list = __result.ToList();
        foreach (var def in CustomOutpostRegistry.All)
        {
            if (!list.Contains(def.StationType))
                list.Add(def.StationType);
        }
        __result = list;
    }

    [HarmonyPatch(typeof(PlayerStationBuildPopup), "RefreshBuildButton")]
    [HarmonyPostfix]
    private static void PlayerStationBuildPopup_RefreshBuildButton_Postfix(PlayerStationBuildPopup __instance)
    {
        if (__instance == null) return;

        var system = BuildPopupTargetSystem(__instance);
        var type = BuildPopupSelectedType(__instance);
        var button = BuildPopupBuildButton(__instance);
        if (system == null || button == null) return;

        var detailCol = BuildPopupDetailColumn(__instance);
        var existingNote = detailCol != null ? detailCol.Find("CustomOutpostRefusalNote") : null;

        string refusal = CustomOutpostRegistry.GetPlacementRefusal(system, type);
        if (string.IsNullOrEmpty(refusal))
        {
            if (existingNote != null)
                UnityEngine.Object.Destroy(existingNote.gameObject);
            return;
        }

        button.interactable = false;
        CardPopupFrame.SetButtonText(button, "Limit Reached");

        if (detailCol != null)
        {
            if (existingNote != null)
            {
                var existingTmp = existingNote.GetComponent<TextMeshProUGUI>();
                if (existingTmp != null) existingTmp.text = refusal;
            }
            else
            {
                var lbl = UiCards.AddLabel(detailCol, refusal, 13f, ColorHelper.reddish);
                lbl.gameObject.name = "CustomOutpostRefusalNote";
                lbl.alignment = TextAlignmentOptions.BottomRight;
            }
        }
    }

    // =========================================================================
    // 2. StationTierChanges (Upgrade Preview)
    // =========================================================================

    [HarmonyPatch(typeof(StationTierChanges), nameof(StationTierChanges.GetRows))]
    [HarmonyPrefix]
    private static bool StationTierChanges_GetRows_Prefix(PlayerStationType type, int tier, ref List<StationTierChangeRow> __result)
    {
        if (!CustomOutpostRegistry.TryGet(type, out var def))
            return true;

        var rows = new List<StationTierChangeRow>();
        def.AddTierChangeRows(rows, tier, tier + 1);
        __result = rows;
        return false;
    }

    // =========================================================================
    // 3. StationSupplyRow (Depot Outpost Info + Cross-Sector Depot Visibility)
    // =========================================================================

    [HarmonyPatch(typeof(StationSupplyRow), nameof(StationSupplyRow.Show))]
    [HarmonyPostfix]
    private static void StationSupplyRow_Show_Postfix(StationSupplyRow __instance, PlayerStation newStation)
    {
        if (__instance == null || newStation == null) return;

        var root = SupplyRowRoot(__instance);
        var checkbox = SupplyRowCheckbox(__instance);
        var keepBtn = SupplyRowKeepButton(__instance);
        var status = SupplyRowStatus(__instance);
        if (root == null) return;

        if (DepotOutpostService.IsDepotOutpost(newStation))
        {
            root.gameObject.SetActive(true);
            if (checkbox != null) checkbox.SetIsOnWithoutNotify(newStation.useDepot);
            if (keepBtn != null) keepBtn.gameObject.SetActive(false);

            if (status != null)
            {
                bool active = DepotOutpostService.IsActiveDepotOutpost(newStation);
                int hops = Plugin.DepotConfig.GetSectorHops(newStation.tier);
                string reachText = DepotOutpostDefinition.FormatHopReach(hops);

                if (DepotOutpostService.IsRaided(newStation))
                {
                    status.text = $"Depot Paused (Raided) • {reachText}";
                }
                else if (!newStation.useDepot)
                {
                    status.text = $"Depot Disabled • {reachText}";
                }
                else if (!active)
                {
                    status.text = $"Sector Network Off • {reachText}";
                }
                else
                {
                    var cluster = DepotNetworkGraph.GetConnectedSectorCluster(newStation.system?.sector);
                    string clusterText = cluster.Count > 1 ? $" ({cluster.Count} linked sectors)" : "";
                    status.text = $"Active Depot • {reachText}{clusterText}";
                }
            }
            return;
        }

        // For regular outposts: ensure keepButton is visible again if row was reused
        if (keepBtn != null) keepBtn.gameObject.SetActive(true);

        // If vanilla hid the row because there is no ConquestStation depot in this sector,
        // show it whenever a Depot Outpost (local or bridged from a neighbor sector) reaches this system!
        if (!root.gameObject.activeSelf && newStation.system != null)
        {
            var reachable = DepotNetworkGraph.GetReachableDepotsNearestFirst(newStation.system, excludeStation: newStation);
            if (reachable.Count > 0)
            {
                var nearest = reachable[0];
                root.gameObject.SetActive(true);
                if (checkbox != null) checkbox.SetIsOnWithoutNotify(newStation.useDepot);
                if (keepBtn != null)
                {
                    var btnLabel = keepBtn.GetComponentInChildren<TMP_Text>();
                    if (btnLabel != null)
                        btnLabel.text = Translation.Translate("@SupplyKeepButton", GameMath.FormatNumber(newStation.stockRules.Count));
                }
                if (status != null)
                {
                    if (SupplyNetwork.IsReceivingSupplies(newStation))
                        status.text = Translation.Translate("@SupplyStatusIncoming", nearest.name);
                    else if (SupplyExport.IsExporter(newStation))
                        status.text = Translation.Translate("@SupplyStatusExports", nearest.name, GameMath.FormatTime((int)SupplyNetwork.GetExportIntervalAtTier(newStation.tier)));
                    else
                        status.text = Translation.Translate(newStation.useDepot ? "@SupplyStatusDraws" : "@SupplyStatusOff", nearest.name);
                }
            }
        }
    }

    [HarmonyPatch(typeof(StationSupplyRow), "ToggleUseDepot")]
    [HarmonyPostfix]
    private static void StationSupplyRow_ToggleUseDepot_Postfix(StationSupplyRow __instance)
    {
        var st = SupplyRowStation(__instance);
        if (st != null && DepotOutpostService.IsDepotOutpost(st))
        {
            SupplyNetwork.SyncExportRoutes();
        }
    }

    // =========================================================================
    // 4. EmpireDepotsTab (List Depot Outposts Alongside ConquestStation Depots)
    // =========================================================================

    [HarmonyPatch(typeof(EmpireDepotsTab), nameof(EmpireDepotsTab.CountDepots))]
    [HarmonyPostfix]
    private static void EmpireDepotsTab_CountDepots_Postfix(ref int __result)
    {
        __result += DepotOutpostService.GetAllDepotOutposts().Count;
    }

    [HarmonyPatch(typeof(EmpireDepotsTab), nameof(EmpireDepotsTab.Refresh))]
    [HarmonyPostfix]
    private static void EmpireDepotsTab_Refresh_Postfix(EmpireDepotsTab __instance)
    {
        if (__instance == null) return;

        var depotOutposts = DepotOutpostService.GetAllDepotOutposts();
        _lastKnownDepotOutpostCount = depotOutposts.Count;
        if (depotOutposts.Count == 0) return;

        var rowParent = ClonedTabRowParent(__instance);
        var context = DepotsTabContext(__instance);
        var liveUpdates = DepotsTabLiveUpdates(__instance);
        string searchText = DepotsTabSearchText(__instance) ?? "";

        if (rowParent == null || context == null) return;

        // If vanilla added the "No depots" empty line because there were no ConquestStation depots, remove it
        if (SupplyNetwork.GetAllDepots().Count == 0 && rowParent.childCount == 1)
        {
            UnityEngine.Object.Destroy(rowParent.GetChild(0).gameObject);
        }

        foreach (var depot in depotOutposts)
        {
            if (!MatchesDepotSearch(depot, searchText)) continue;
            BuildDepotOutpostCard(rowParent, depot, context, liveUpdates);
        }
    }

    [HarmonyPatch(typeof(EmpireDepotsTab), nameof(EmpireDepotsTab.RefreshLive))]
    [HarmonyPostfix]
    private static void EmpireDepotsTab_RefreshLive_Postfix(EmpireDepotsTab __instance)
    {
        if (__instance == null) return;
        int currentCount = DepotOutpostService.GetAllDepotOutposts().Count;
        if (currentCount != _lastKnownDepotOutpostCount)
        {
            __instance.Refresh();
        }
    }

    private static bool MatchesDepotSearch(PlayerStation depot, string searchText)
    {
        if (string.IsNullOrWhiteSpace(searchText)) return true;
        string q = searchText.Trim();
        return (depot.name?.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0) ||
               (depot.system?.name?.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0) ||
               (depot.system?.sector?.name?.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0) ||
               ("depot outpost".IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0);
    }

    private static void BuildDepotOutpostCard(
        Transform parent,
        PlayerStation depot,
        EmpireRouteTabContext context,
        List<Action> liveUpdates)
    {
        RectTransform card = EmpireFleetCardParts.NewCard(parent, "DepotOutpost_" + depot.guid, context.frameSprite);
        UiCards.AddAccentStripe(card, ColorHelper.mapFilterIconSupplyDepots);

        // Header row (clickable to open station window)
        RectTransform header = FleetBarParts.AddRow(card, "Header", 10f);
        Button openBtn = header.gameObject.AddComponent<Button>();
        openBtn.targetGraphic = UiCards.AddBackground(header.gameObject, Color.clear);
        openBtn.onClick.AddListener((UnityAction)delegate
        {
            EmpireWindow.OpenStationWindow(depot);
        });
        UiRowHover.Add(header);

        FleetBarParts.AddIcon(header, PoiIconKeys.StationType(depot.stationType), ColorHelper.mapFilterIconSupplyDepots, 20f);
        FleetBarParts.AddFlexibleLine(header, $"{depot.name} (T{depot.tier} Depot Outpost)", 14f, ColorHelper.offWhite);

        string locText = $"{depot.system?.name ?? "?"} • {depot.system?.sector?.name ?? "?"}";
        FleetBarParts.AddLine(header, locText, 12f, ColorHelper.poiTooltipMuted, (TextAlignmentOptions)4100);

        // Metrics row (storage + reach + live status)
        RectTransform details = FleetBarParts.AddRow(card, "Details", 10f);
        TMP_Text storageLabel = FleetBarParts.AddFlexibleLine(details, "", 12f, ColorHelper.offWhite);
        TMP_Text reachLabel = FleetBarParts.AddLine(details, "", 12f, ColorHelper.mapFilterIconSupplyDepots, (TextAlignmentOptions)4100);
        TMP_Text stateLabel = FleetBarParts.AddLine(details, "", 12f, ColorHelper.greenish, (TextAlignmentOptions)4100);

        void UpdateCard()
        {
            if (storageLabel == null || depot == null) return;
            float used = depot.materialStorage?.spaceUsed ?? 0f;
            float cap = depot.materialStorage?.capacity ?? 0f;
            float pct = cap > 0f ? (used / cap * 100f) : 0f;
            storageLabel.text = $"Storage: {GameMath.FormatNumber(used)} / {GameMath.FormatNumber(cap)} m³ ({pct:0.#}%)";

            int hops = Plugin.DepotConfig.GetSectorHops(depot.tier);
            var cluster = depot.system?.sector != null
                ? DepotNetworkGraph.GetConnectedSectorCluster(depot.system.sector)
                : new HashSet<string>();
            string reach = DepotOutpostDefinition.FormatHopReach(hops);
            reachLabel.text = cluster.Count > 1 ? $"{reach} ({cluster.Count} sectors)" : reach;

            bool active = DepotOutpostService.IsActiveDepotOutpost(depot);
            if (DepotOutpostService.IsRaided(depot))
            {
                stateLabel.text = "Raided";
                stateLabel.color = ColorHelper.red90;
            }
            else if (!depot.useDepot)
            {
                stateLabel.text = "Disabled";
                stateLabel.color = ColorHelper.boringGrey;
            }
            else if (!active)
            {
                stateLabel.text = "Network Off";
                stateLabel.color = ColorHelper.boringGrey;
            }
            else if (depot.isUpgrading)
            {
                stateLabel.text = "Active (Upgrading)";
                stateLabel.color = ColorHelper.greenish;
            }
            else
            {
                stateLabel.text = "Active";
                stateLabel.color = ColorHelper.greenish;
            }
        }

        UpdateCard();
        if (liveUpdates != null)
        {
            EmpireFleetCardParts.AddLiveUpdate(liveUpdates, UpdateCard);
        }
    }

    // =========================================================================
    // 5. SupplyDepotMapHighlight (Galaxy Map Rings for Depot Outpost Systems)
    // =========================================================================

    [HarmonyPatch(typeof(SupplyDepotMapHighlight), "Collect")]
    [HarmonyPostfix]
    private static void SupplyDepotMapHighlight_Collect_Postfix(
        GalaxyMapData galaxy,
        List<(SystemMapData system, Color color)> systems)
    {
        if (galaxy == null || systems == null) return;

        var existing = new HashSet<SystemMapData>(systems.Select(s => s.system));
        foreach (var depot in DepotOutpostService.GetAllDepotOutposts())
        {
            if (depot?.system == null || existing.Contains(depot.system)) continue;

            Color ringColor = ColorHelper.mapSupplyDepotRing;
            if (!DepotOutpostService.IsActiveDepotOutpost(depot))
            {
                ringColor.a *= 0.35f;
            }

            systems.Add((depot.system, ringColor));
            existing.Add(depot.system);
        }
    }

    // =========================================================================
    // 6. SupplyNetworkGraph (Draw Outpost <-> Depot Outpost Lines & Animated Convoys)
    // =========================================================================

    private static readonly System.Reflection.FieldInfo GraphNodesField =
        AccessTools.Field(typeof(SupplyNetworkGraph), "nodes");

    private static readonly System.Reflection.FieldInfo GraphLineLayerField =
        AccessTools.Field(typeof(SupplyNetworkGraph), "lineLayer");

    private static readonly System.Reflection.FieldInfo GraphDepotField =
        AccessTools.Field(typeof(SupplyNetworkGraph), "depot");

    private static System.Reflection.FieldInfo _nodeOutpostsField;
    private static System.Reflection.FieldInfo _nodePositionField;

    private static bool TryGetNodePosition(SupplyNetworkGraph graph, SpaceStation station, out Vector2 position)
    {
        position = Vector2.zero;
        if (graph == null || station == null || GraphNodesField == null) return false;

        var depotCenter = GraphDepotField?.GetValue(graph) as SpaceStation;
        if (station == depotCenter)
        {
            position = Vector2.zero;
            return true;
        }

        if (station is not PlayerStation ps) return false;
        if (GraphNodesField.GetValue(graph) is not System.Collections.IList nodes) return false;

        foreach (object node in nodes)
        {
            if (node == null) continue;
            _nodeOutpostsField ??= AccessTools.Field(node.GetType(), "outposts");
            _nodePositionField ??= AccessTools.Field(node.GetType(), "position");
            if (_nodeOutpostsField == null || _nodePositionField == null) return false;

            if (_nodeOutpostsField.GetValue(node) is List<PlayerStation> outposts && outposts.Contains(ps))
            {
                position = (Vector2)_nodePositionField.GetValue(node);
                return true;
            }
        }
        return false;
    }

    [HarmonyPatch(typeof(SupplyNetworkGraph), "TryGetEnds")]
    [HarmonyPostfix]
    private static void SupplyNetworkGraph_TryGetEnds_Postfix(
        SupplyNetworkGraph __instance,
        CargoRoute route,
        ref Vector2 from,
        ref Vector2 to,
        ref Color color,
        ref bool __result)
    {
        if (__result || __instance == null || route == null) return;

        bool dstIsDepotOutpost = DepotOutpostService.IsDepotOutpost(route.destination);
        bool srcIsDepotOutpost = DepotOutpostService.IsDepotOutpost(route.source);
        if (!dstIsDepotOutpost && !srcIsDepotOutpost) return;

        if (!TryGetNodePosition(__instance, route.source, out var srcPos)) return;
        if (!TryGetNodePosition(__instance, route.destination, out var dstPos)) return;

        from = srcPos;
        to = dstPos;
        color = dstIsDepotOutpost ? ColorHelper.supplyDepot : ColorHelper.creditsColor;
        __result = true;
    }

    [HarmonyPatch(typeof(SupplyNetworkGraph), "Layout")]
    [HarmonyPostfix]
    private static void SupplyNetworkGraph_Layout_Postfix(SupplyNetworkGraph __instance)
    {
        if (__instance == null || GraphLineLayerField == null || GamePlayer.current?.supplyRoutes == null) return;
        if (GraphLineLayerField.GetValue(__instance) is not RectTransform lineLayer) return;

        // Clear any previously created custom depot links before rebuilding
        for (int i = lineLayer.childCount - 1; i >= 0; i--)
        {
            var child = lineLayer.GetChild(i);
            if (child != null && child.name.StartsWith("DepotOutpostLink_", StringComparison.Ordinal))
            {
                UnityEngine.Object.Destroy(child.gameObject);
            }
        }

        // Draw subtle teal lines between each outpost and any Depot Outpost it currently exports to
        var drawnPairs = new HashSet<string>();
        Color linkColor = ColorHelper.supplyDepot;
        linkColor.a = 0.35f;

        foreach (var route in GamePlayer.current.supplyRoutes.routes)
        {
            if (route == null || route.supplyKind != SupplyRunKind.Export) continue;
            if (!DepotOutpostService.IsDepotOutpost(route.destination)) continue;
            if (route.source is not PlayerStation srcOutpost) continue;

            if (!TryGetNodePosition(__instance, srcOutpost, out var srcPos)) continue;
            if (!TryGetNodePosition(__instance, route.destination, out var dstPos)) continue;

            string pairKey = $"{srcPos.x:0.#},{srcPos.y:0.#}->{dstPos.x:0.#},{dstPos.y:0.#}";
            if (!drawnPairs.Add(pairKey)) continue;

            Vector2 delta = dstPos - srcPos;
            float length = delta.magnitude;
            if (length < 1f) continue;

            var lineGo = new GameObject("DepotOutpostLink_" + drawnPairs.Count, typeof(RectTransform));
            var rt = (RectTransform)lineGo.transform;
            rt.SetParent(lineLayer, worldPositionStays: false);
            rt.anchorMin = new Vector2(0.5f, 0.5f);
            rt.anchorMax = new Vector2(0.5f, 0.5f);
            rt.pivot = new Vector2(0f, 0.5f);
            rt.anchoredPosition = srcPos;
            rt.sizeDelta = new Vector2(length, 2f);
            rt.localRotation = Quaternion.Euler(0f, 0f, Mathf.Atan2(delta.y, delta.x) * Mathf.Rad2Deg);

            var img = UiCards.AddBackground(lineGo, linkColor);
            img.raycastTarget = false;
        }
    }
}

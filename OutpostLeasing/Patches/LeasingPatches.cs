using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Behavior.UI.GalaxyMap;
using Behaviour.GalaxyMap;
using Behaviour.UI.Shared;
using Behaviour.UI.NotificationAlert;
using Behaviour.UI.Spacestation;
using Behaviour.UI.Spacestation.Location;
using Source.UI.Tooltip;
using Behaviour.Util;
using HarmonyLib;
using LightJson;
using OutpostLeasing.UI;
using Source.Galaxy;
using Source.Galaxy.POI;
using Source.Galaxy.Trade;
using Source.Player;
using Source.Simulation.Story;
using Source.Spacestation;
using Source.Util;
using TMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

namespace OutpostLeasing.Patches
{
    public static class LeasingPatches
    {
        private static readonly FieldInfo BuildPopupTargetSystemField = AccessTools.Field(typeof(PlayerStationBuildPopup), "targetSystem");
        private static readonly FieldInfo BuildPopupSelectedTypeField = AccessTools.Field(typeof(PlayerStationBuildPopup), "selectedType");
        private static readonly FieldInfo BuildPopupBuildButtonField = AccessTools.Field(typeof(PlayerStationBuildPopup), "buildButton");

        private static readonly FieldInfo AirlockBuildOutpostBtnField = AccessTools.Field(typeof(Airlock), "buildOutpostButton");
        private static readonly FieldInfo AirlockLayoutField = AccessTools.Field(typeof(Airlock), "layout");
        private static readonly MethodInfo AirlockAddTextButtonMethod = AccessTools.Method(typeof(Airlock), "AddTextButton");
        private static readonly MethodInfo AirlockSetButtonLabelMethod = AccessTools.Method(typeof(Airlock), "SetButtonLabel");
        private static readonly MethodInfo AirlockSetButtonStateMethod = AccessTools.Method(typeof(Airlock), "SetButtonState");
        private static readonly MethodInfo AirlockRefreshButtonStatesMethod = AccessTools.Method(typeof(Airlock), "RefreshButtonStates");

        private static readonly Dictionary<int, GameObject> AirlockLeasePanelButtons = new Dictionary<int, GameObject>();

        private static readonly FieldInfo EmpireTabRowParentField = AccessTools.Field(typeof(EmpireClonedTab), "rowParent");
        private static readonly MethodInfo EmpireTabNewContextMethod = AccessTools.Method(typeof(EmpireSystemsTab), "NewContext", new[] { typeof(List<SystemMapData>) });
        private static readonly MethodInfo EmpireTabMatchesSearchMethod = AccessTools.Method(typeof(EmpireSystemsTab), "MatchesSearch");
        private static readonly MethodInfo EmpireTabOpenSearchMatchesMethod = AccessTools.Method(typeof(EmpireSystemsTab), "OpenSearchMatches");
        private static readonly FieldInfo EmpireTabFocusedBlockField = AccessTools.Field(typeof(EmpireSystemsTab), "focusedBlock");

        private static readonly FieldInfo StationRowStationField = AccessTools.Field(typeof(EmpireStationRow), "station");
        private static readonly FieldInfo StationRowDetailLabelField = AccessTools.Field(typeof(EmpireStationRow), "detailLabel");
        private static readonly MethodInfo StationRowSetStatusMethod = AccessTools.Method(typeof(EmpireStationRow), "SetStatus");

        private static readonly FieldInfo OptionsWindowDecommissionBtnField = AccessTools.Field(typeof(StationOptionsWindow), "decommissionButton");
        private static readonly FieldInfo DecommPopupHeaderField = AccessTools.Field(typeof(StationDecommissionPopup), "headerLabel");
        private static readonly FieldInfo DecommPopupBodyField = AccessTools.Field(typeof(StationDecommissionPopup), "bodyLabel");
        private static readonly FieldInfo DecommPopupDetailField = AccessTools.Field(typeof(StationDecommissionPopup), "detailLabel");
        private static readonly FieldInfo DecommPopupConfirmBtnField = AccessTools.Field(typeof(StationDecommissionPopup), "confirmButton");

        public static void Apply(Harmony harmony)
        {
            harmony.PatchAll(typeof(LeasingPatches));
        }

        // 1. StationSiteRules.GetRefusal — allow building in eligible allied systems
        [HarmonyPatch(typeof(StationSiteRules), nameof(StationSiteRules.GetRefusal))]
        [HarmonyPostfix]
        private static void StationSiteRules_GetRefusal_Postfix(SystemMapData system, ref string __result)
        {
            if (__result == null || system == null || system.faction == Faction.player) return;
            if (!LeaseManager.IsAlliedLeasableSystem(system)) return;

            if (LeaseManager.CountPlayerLeasedInSystem(system) >= LeaseManager.GetAllowedLeasedSlots(system))
            {
                __result = "@PlayerStationBuildNoSlots";
                return;
            }

            if (StationSiteRules.CountUsedSlots(system) >= 2)
            {
                __result = "@PlayerStationBuildNoSlots";
                return;
            }

            __result = null;
        }

        // 2. PlayerStationBuildPopup — block disallowed types (Defense + OutpostLeasingApi) in allied systems
        [HarmonyPatch(typeof(PlayerStationBuildPopup), "RefreshBuildButton")]
        [HarmonyPostfix]
        private static void BuildPopup_RefreshBuildButton_Postfix(PlayerStationBuildPopup __instance)
        {
            var sys = BuildPopupTargetSystemField?.GetValue(__instance) as SystemMapData;
            if (sys == null || sys.faction == Faction.player) return;
            if (!(BuildPopupSelectedTypeField?.GetValue(__instance) is PlayerStationType selected)) return;

            var btn = BuildPopupBuildButtonField?.GetValue(__instance) as Button;
            if (btn == null) return;

            string refusal = OutpostLeasingApi.GetAlliedTypeRefusal(sys, selected);
            if (!string.IsNullOrEmpty(refusal))
            {
                CardPopupFrame.SetButtonText(btn, "Disallowed in Allied Space");
                btn.interactable = false;
            }
            else if (LeaseManager.IsAlliedLeasableSystem(sys))
            {
                long upkeepHr = Plugin.Settings?.GetSlotUpkeepPerHour(1) ?? 2500L;
                CardPopupFrame.SetButtonText(btn, $"Lease Outpost ({GameMath.FormatNumber(upkeepHr)}/hr)");
            }
        }

        [HarmonyPatch(typeof(StationConstruction), nameof(StationConstruction.Build))]
        [HarmonyPrefix]
        private static bool StationConstruction_Build_Prefix(SystemMapData system, PlayerStationType type)
        {
            if (system == null || system.faction == Faction.player) return true;

            string refusal = OutpostLeasingApi.GetAlliedTypeRefusal(system, type);
            if (!string.IsNullOrEmpty(refusal))
            {
                Singleton<NotificationManager>.Instance?
                    .CreateNotification(refusal)
                    .WithColor(ColorHelper.reddish)
                    .WithCustomTime(3f)
                    .Show();
                return false;
            }

            return true;
        }

        // 3. PlayerStation.UpdateJobs — bill recurring upkeep & pause all jobs if Lease Suspended
        [HarmonyPatch(typeof(PlayerStation), "UpdateJobs")]
        [HarmonyPrefix]
        private static bool PlayerStation_UpdateJobs_Prefix(PlayerStation __instance, float delta)
        {
            if (!LeaseManager.IsLeasedStation(__instance)) return true;
            return !LeaseManager.TickUpkeepAndCheckSuspended(__instance, delta);
        }

        // 4. PlayerStation.DataToJson / LoadFromJson — vanilla-safe turnkey lease persistence
        [HarmonyPatch(typeof(PlayerStation), nameof(PlayerStation.DataToJson))]
        [HarmonyPostfix]
        private static void PlayerStation_DataToJson_Postfix(PlayerStation __instance, JsonObject data)
        {
            LeaseManager.WriteLeaseJson(__instance, data);
        }

        [HarmonyPatch(typeof(PlayerStation), nameof(PlayerStation.LoadFromJson))]
        [HarmonyPostfix]
        private static void PlayerStation_LoadFromJson_Postfix(PlayerStation __instance, JsonObject data)
        {
            LeaseManager.ReadLeaseJson(__instance, data);
        }

        // 5. PlayerStation.DescribeTooltip — show Lease / Lease Suspended row on station tooltip card
        [HarmonyPatch(typeof(PlayerStation), nameof(PlayerStation.DescribeTooltip))]
        [HarmonyPostfix]
        private static void PlayerStation_DescribeTooltip_Postfix(PlayerStation __instance, TooltipCard card)
        {
            if (card == null || !LeaseManager.IsLeasedStation(__instance)) return;
            string hostName = LeaseManager.GetLocalizedHostFactionName(__instance);
            long upkeepHr = LeaseManager.GetUpkeepPerHour(__instance);
            string kind = LeaseManager.IsTurnkeyLeased(__instance) ? "Turnkey Lease" : "Slot Lease";

            if (LeaseManager.IsLeaseSuspended(__instance, out string reason))
            {
                card.AddRow("Lease Suspended", $"{reason} ({hostName})", ColorHelper.reddish);
            }
            else
            {
                card.AddRow(kind, $"{hostName} · {GameMath.FormatNumber(upkeepHr)} cr/hr", ColorHelper.greenish);
            }
        }

        // 6. PlayerStationStatus.Get — show Idle when Lease Suspended
        [HarmonyPatch(typeof(PlayerStationStatus), nameof(PlayerStationStatus.Get))]
        [HarmonyPrefix]
        private static bool PlayerStationStatus_Get_Prefix(PlayerStation station, ref PlayerStationState __result)
        {
            if (LeaseManager.IsLeaseSuspended(station, out _))
            {
                __result = PlayerStationState.Idle;
                return false;
            }
            return true;
        }

        // 7. SupplyNetwork — pause depot draws & exports when a leased outpost is suspended
        [HarmonyPatch(typeof(SupplyNetwork), nameof(SupplyNetwork.GetDrawableDepot))]
        [HarmonyPrefix]
        private static bool SupplyNetwork_GetDrawableDepot_Prefix(SpaceStation station, ref ConquestStation __result)
        {
            if (station is PlayerStation ps && LeaseManager.IsLeaseSuspended(ps, out _))
            {
                __result = null;
                return false;
            }
            return true;
        }

        [HarmonyPatch(typeof(SupplyNetwork), nameof(SupplyNetwork.GetExportDepot))]
        [HarmonyPrefix]
        private static bool SupplyNetwork_GetExportDepot_Prefix(SpaceStation station, ref ConquestStation __result)
        {
            if (station is PlayerStation ps && LeaseManager.IsLeaseSuspended(ps, out _))
            {
                __result = null;
                return false;
            }
            return true;
        }

        // 8. StationDecommission.Decommission — return turnkey-leased stations to host faction (no salvage exploit)
        [HarmonyPatch(typeof(StationDecommission), nameof(StationDecommission.Decommission))]
        [HarmonyPrefix]
        private static bool StationDecommission_Decommission_Prefix(PlayerStation station)
        {
            if (LeaseManager.IsTurnkeyLeased(station))
            {
                if (!StationDecommission.CanDecommission(station, out _)) return true;
                LeaseManager.TerminateTurnkeyLease(station);
                return false;
            }
            return true;
        }

        // 9. PlayerStationCapture.HandOver — protect leased outposts on system conquest (enter Lease Suspended instead)
        [HarmonyPatch(typeof(PlayerStationCapture), nameof(PlayerStationCapture.HandOver))]
        [HarmonyPrefix]
        private static bool PlayerStationCapture_HandOver_Prefix(SystemMapData system, Faction captor)
        {
            if (system == null) return true;
            // Only intercept if every PlayerStation in this system was leased (system wasn't previously owned by player).
            // Note: HandOver is called when a player-owned system is captured by an enemy, OR if an NPC system changes hands.
            // If the system is already non-player-owned, keep leased PlayerStations intact so they safely enter Lease Suspended.
            if (system.faction != Faction.player)
            {
                Plugin.Log?.LogInfo($"[OutpostLeasing] Protected leased outposts in '{system.name}' during system capture by '{captor?.name}' (now Lease Suspended).");
                return false;
            }
            return true;
        }

        // 10. NPC Build Planners — count leased PlayerStations toward the 2-slot cap so NPCs never overwrite/rebuild over leased slots
        [HarmonyPatch(typeof(FactionEconomicPlanner), "IsValidSite")]
        [HarmonyPostfix]
        private static void FactionEconomicPlanner_IsValidSite_Postfix(SystemMapData system, ref bool __result)
        {
            if (!__result || system == null) return;
            if (StationSiteRules.CountUsedSlots(system) >= 2)
            {
                __result = false;
            }
        }

        // 11. Automatic Host-Faction Raid Defense — host faction's defense patrols rally to defend raided leased outposts
        [HarmonyPatch(typeof(DefensePatrol), nameof(DefensePatrol.IsDefending))]
        [HarmonyPostfix]
        private static void DefensePatrol_IsDefending_Postfix(SystemMapData system, Faction owner, ref bool __result)
        {
            if (__result || Plugin.Settings == null || !Plugin.Settings.AllowAlliedRaidDefense.Value) return;
            if (system == null || owner == null || owner == Faction.player || system.faction != owner) return;
            if (owner.IsEnemy(Faction.player)) return;

            var bm = GamePlayer.current?.GetStoryteller<LivingUniverse>()?.battleManager;
            if (bm != null && bm.GetRaidOnOwnerIn(system.guid, Faction.player) != null)
            {
                __result = true;
            }
        }

        [HarmonyPatch(typeof(DefensePatrol), "GetBesiegedPosition")]
        [HarmonyPrefix]
        private static bool DefensePatrol_GetBesiegedPosition_Prefix(SystemMapData system, Faction owner, ref Vector2 __result)
        {
            if (Plugin.Settings == null || !Plugin.Settings.AllowAlliedRaidDefense.Value) return true;
            if (system == null || owner == null || owner == Faction.player || system.faction != owner) return true;
            if (owner.IsEnemy(Faction.player)) return true;

            var bm = GamePlayer.current?.GetStoryteller<LivingUniverse>()?.battleManager;
            var raid = bm?.GetRaidOnOwnerIn(system.guid, Faction.player);
            if (raid != null)
            {
                __result = BattleManager.GetRaidTarget(raid)?.position ?? ConquestFleetPlanner.GetSystemAnchorPosition(system);
                return false;
            }
            return true;
        }

        // 12. Airlock UI — single clean "Outpost Leasing (x/y)" button opening the dedicated OutpostLeasingPopup
        [HarmonyPatch(typeof(Airlock), "AddMissingSystemButtons")]
        [HarmonyPostfix]
        private static void Airlock_AddMissingSystemButtons_Postfix(Airlock __instance)
        {
            try
            {
                if (AirlockLayoutField?.GetValue(__instance) == null) return;
                var ss = SpaceStation.current;
                var sys = ss?.system;
                if (ss == null || sys == null || sys.faction == Faction.player) return;

                int instId = __instance.GetInstanceID();
                bool showLeasePanel = LeaseManager.IsAlliedLeasableSystem(sys)
                    || LeaseManager.CountPlayerLeasedInSystem(sys) > 0;

                if (!AirlockLeasePanelButtons.TryGetValue(instId, out var leaseBtn) || leaseBtn == null)
                {
                    if (showLeasePanel && AirlockAddTextButtonMethod != null)
                    {
                        int leased = LeaseManager.CountPlayerLeasedInSystem(sys);
                        int maxLease = LeaseManager.GetAllowedLeasedSlots(sys);
                        string tip = "Open the Outpost Leasing panel to lease open slots, turnkey-lease existing NPC outposts, buy out NPC slots, or manage leased outposts in this system.";
                        leaseBtn = AirlockAddTextButtonMethod.Invoke(__instance, new object[]
                        {
                            "OutpostLeasingPanelButton",
                            $"Outpost Leasing ({leased}/{maxLease})",
                            tip,
                            new UnityAction(() =>
                            {
                                var curSys = SpaceStation.current?.system;
                                if (curSys != null)
                                {
                                    OutpostLeasingPopup.Show(curSys, () => AirlockRefreshButtonStatesMethod?.Invoke(__instance, null));
                                }
                            }),
                            ButtonRole.Plain
                        }) as GameObject;
                        AirlockLeasePanelButtons[instId] = leaseBtn;
                    }
                }

                if (leaseBtn != null)
                {
                    leaseBtn.SetActive(showLeasePanel);
                    if (showLeasePanel)
                    {
                        int leased = LeaseManager.CountPlayerLeasedInSystem(sys);
                        int maxLease = LeaseManager.GetAllowedLeasedSlots(sys);
                        AirlockSetButtonLabelMethod?.Invoke(__instance, new object[] { leaseBtn, $"Outpost Leasing ({leased}/{maxLease})" });
                    }
                }
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogError($"[OutpostLeasing] Airlock button error: {ex.Message}");
            }
        }

        // 13. Empire Window — append "Leased Outposts" section to EmpireSystemsTab without consuming system capacity
        [HarmonyPatch(typeof(EmpireSystemsTab), "Rebuild")]
        [HarmonyPostfix]
        private static void EmpireSystemsTab_Rebuild_Postfix(EmpireSystemsTab __instance)
        {
            try
            {
                var leasedSystems = LeaseManager.GetAllSystemsWithLeasedOutposts();
                if (leasedSystems.Count == 0) return;

                var rowParent = EmpireTabRowParentField?.GetValue(__instance) as Transform;
                if (rowParent == null || EmpireTabNewContextMethod == null) return;

                // Pass empty gain-order list so leased systems are never marked over Empire system capacity
                var context = EmpireTabNewContextMethod.Invoke(__instance, new object[] { new List<SystemMapData>() }) as EmpireSystemsTabContext;
                if (context == null) return;

                var filtered = new List<SystemMapData>();
                for (int i = 0; i < leasedSystems.Count; i++)
                {
                    var sys = leasedSystems[i];
                    bool match = EmpireTabMatchesSearchMethod == null
                        || (EmpireTabMatchesSearchMethod.Invoke(__instance, new object[] { sys, context }) is bool b && b);
                    if (match) filtered.Add(sys);
                }

                if (filtered.Count == 0) return;

                EmpireTabOpenSearchMatchesMethod?.Invoke(__instance, new object[] { filtered });

                long totalUpkeepHr = LeaseManager.GetTotalLeasedUpkeepPerHour();
                var header = UiCards.AddLabel(
                    (RectTransform)rowParent,
                    $"Leased Outposts ({filtered.Count} system{(filtered.Count == 1 ? "" : "s")} | {GameMath.FormatNumber(totalUpkeepHr)} cr/hr)",
                    14f,
                    ColorHelper.stationCardTitle);
                header.fontStyle = FontStyles.Bold;

                foreach (var group in filtered.GroupBy(s => s.sector))
                {
                    EmpireSystemCards.BuildSectorCard(rowParent, group.Key, group.ToList(), context);
                }

                if (context.focusedBlock != null)
                {
                    EmpireTabFocusedBlockField?.SetValue(__instance, context.focusedBlock);
                }
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogError($"[OutpostLeasing] EmpireSystemsTab_Rebuild_Postfix error: {ex.Message}");
            }
        }

        // 14. EmpireStationRow — show Leased / Turnkey / Lease Suspended badge directly on Empire list rows
        [HarmonyPatch(typeof(EmpireStationRow), nameof(EmpireStationRow.RefreshStatus))]
        [HarmonyPostfix]
        private static void EmpireStationRow_RefreshStatus_Postfix(EmpireStationRow __instance)
        {
            try
            {
                var st = StationRowStationField?.GetValue(__instance) as PlayerStation;
                if (st == null || !LeaseManager.IsLeasedStation(st)) return;

                var detailLabel = StationRowDetailLabelField?.GetValue(__instance) as TMP_Text;
                if (detailLabel != null && !string.IsNullOrEmpty(detailLabel.text))
                {
                    string tag = LeaseManager.IsTurnkeyLeased(st) ? "Turnkey" : "Leased";
                    long upkeepHr = LeaseManager.GetUpkeepPerHour(st);
                    string suffix = $" [{tag} {GameMath.FormatNumber(upkeepHr)}/hr]";
                    if (!detailLabel.text.Contains("[Turnkey ") && !detailLabel.text.Contains("[Leased "))
                    {
                        detailLabel.text += suffix;
                    }
                }

                if (LeaseManager.IsLeaseSuspended(st, out string reason))
                {
                    StationRowSetStatusMethod?.Invoke(__instance, new object[] { $"Lease Suspended: {reason}", ColorHelper.reddish });
                }
            }
            catch { }
        }

        // 15. StationOptionsWindow & StationDecommissionPopup — relabel Decommission -> "End Lease" on turnkey-leased stations
        [HarmonyPatch(typeof(StationOptionsWindow), nameof(StationOptionsWindow.SetStation))]
        [HarmonyPostfix]
        private static void StationOptionsWindow_SetStation_Postfix(StationOptionsWindow __instance, PlayerStation newStation)
        {
            try
            {
                var btn = OptionsWindowDecommissionBtnField?.GetValue(__instance) as Button;
                if (btn == null) return;
                var label = btn.GetComponentInChildren<TMP_Text>();
                if (label == null) return;

                if (LeaseManager.IsTurnkeyLeased(newStation))
                {
                    label.text = "End Lease";
                }
                else
                {
                    label.text = Translation.Translate("@StationDecommissionButton");
                }
            }
            catch { }
        }

        [HarmonyPatch(typeof(StationDecommissionPopup), nameof(StationDecommissionPopup.Open))]
        [HarmonyPostfix]
        private static void StationDecommissionPopup_Open_Postfix(StationDecommissionPopup __instance, PlayerStation newStation)
        {
            try
            {
                if (!LeaseManager.IsTurnkeyLeased(newStation)) return;

                string hostName = LeaseManager.GetLocalizedHostFactionName(newStation);
                long upkeepHr = LeaseManager.GetUpkeepPerHour(newStation);

                if (DecommPopupHeaderField?.GetValue(__instance) is TMP_Text hdr)
                {
                    hdr.text = $"End Lease - {newStation.name}";
                }
                if (DecommPopupBodyField?.GetValue(__instance) is TMP_Text body)
                {
                    body.text = $"Ending this turnkey lease returns {newStation.name} to {hostName} and stops its recurring {GameMath.FormatNumber(upkeepHr)} cr/hr upkeep.";
                }
                if (DecommPopupDetailField?.GetValue(__instance) is TMP_Text detail)
                {
                    detail.text = "No salvage materials are refunded for turnkey-leased NPC stations. Remove any cargo you want to keep before ending the lease.";
                }
                if (DecommPopupConfirmBtnField?.GetValue(__instance) is Button confirmBtn)
                {
                    CardPopupFrame.SetButtonText(confirmBtn, "End Lease");
                }
            }
            catch { }
        }
    }
}

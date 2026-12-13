using System;
using System.Collections.Generic;
using System.Linq;
using Behavior.UI.GalaxyMap;
using Behaviour;
using Behaviour.UI;
using Behaviour.UI.Shared;
using Source.Galaxy;
using Source.Galaxy.POI;
using Source.Player;
using Source.Spacestation;
using Source.Util;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace OutpostLeasing.UI
{
    public sealed class OutpostLeasingPopup : MonoBehaviour
    {
        private static OutpostLeasingPopup _active;

        private SystemMapData _system;
        private Action _onChanged;
        private CardPopupFrame _frame;

        public static void Show(SystemMapData system, Action onChanged = null)
        {
            if (system == null) return;
            if (_active != null)
            {
                Destroy(_active.gameObject);
                _active = null;
            }

            var go = new GameObject("OutpostLeasingPopup", typeof(RectTransform));
            go.transform.SetParent(UITooltip.tooltipParent, false);
            var rt = (RectTransform)go.transform;
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;

            var popup = go.AddComponent<OutpostLeasingPopup>();
            _active = popup;
            popup.Open(system, onChanged);
        }

        private void Start()
        {
            GameManager.Pause();
        }

        private void OnDestroy()
        {
            if (_active == this) _active = null;
            GameManager.Unpause();
        }

        private void Open(SystemMapData system, Action onChanged)
        {
            _system = system;
            _onChanged = onChanged;

            _frame = CardPopupFrame.Build((RectTransform)transform, 760f, Close);
            _frame.title.text = $"Outpost Leasing - {_system.name}";
            _frame.AddButton(Translation.Translate("@UIClose"), Close, 120f, ButtonRole.Plain);

            RebuildBody();
        }

        private void RebuildBody()
        {
            if (_frame?.body == null || _system == null) return;

            for (int i = _frame.body.childCount - 1; i >= 0; i--)
            {
                Destroy(_frame.body.GetChild(i).gameObject);
            }

            var col = CardPopupFrame.BuildColumn("LeasingBody", _frame.body, new RectOffset(4, 4, 4, 4));
            var vlg = col.GetComponent<VerticalLayoutGroup>();
            if (vlg != null) vlg.spacing = 10f;

            string hostName = _system.faction?.name ?? "Unknown";
            if (hostName.StartsWith("@", StringComparison.Ordinal))
            {
                hostName = Translation.Translate(hostName) ?? hostName;
            }

            int usedSlots = StationSiteRules.CountUsedSlots(_system);
            int leasedCount = LeaseManager.CountPlayerLeasedInSystem(_system);
            int maxLeased = LeaseManager.GetAllowedLeasedSlots(_system);
            bool canAddMore = LeaseManager.IsAlliedLeasableSystem(_system) && leasedCount < maxLeased;

            // 1. Summary header card
            var summaryCard = UiCards.NewChild("SummaryCard", col);
            UiCards.MakeCard(summaryCard, new RectOffset(14, 14, 10, 10), null).spacing = 4f;
            UiCards.AddLabel(summaryCard, $"Host Faction: {hostName}   |   Leased Slots: {leasedCount}/{maxLeased}   |   System Outpost Slots: {usedSlots}/2", 14f, ColorHelper.stationCardTitle).fontStyle = FontStyles.Bold;
            UiCards.AddLabel(summaryCard, "Lease an open slot to build your own outpost, turnkey-lease an existing NPC outpost as-is, or buy out a non-Defense NPC slot.", 12f, ColorHelper.panelEmptyText);

            // 2. Open Slot section (if < 2/2 and player can lease another)
            if (canAddMore && usedSlots < 2)
            {
                long t1Upkeep = Plugin.Settings?.GetSlotUpkeepPerHour(1) ?? 2500L;
                var openCard = UiCards.NewChild("OpenSlotCard", col);
                UiCards.MakeCard(openCard, new RectOffset(14, 14, 10, 10), null).spacing = 6f;

                var row = MakeHorizontalRow("OpenSlotRow", openCard);
                var left = MakeFlexLabelColumn(row, "Open Outpost Slot Available", $"Build your own outpost here (Slot lease upkeep starts at {GameMath.FormatNumber(t1Upkeep)} cr/hr for T1).", ColorHelper.greenish);
                UiButton.Add(row, "Build New Leased Outpost", () =>
                {
                    var sys = _system;
                    var cb = _onChanged;
                    Close();
                    PlayerStationBuildPopup.Show(sys);
                    cb?.Invoke();
                }, ButtonRole.Confirm, 210f, null, null, 32f, 13f);
            }

            // 3. Existing NPC Outposts in System
            List<FactionStation> npcStations = _system.GetPointsOfInterest<FactionStation>()
                .Where(fs => fs != null && !fs.wrecked && fs.faction != Faction.player)
                .OrderBy(fs => fs.stationType == PlayerStationType.Defense ? 1 : 0)
                .ThenBy(fs => fs.tier)
                .ToList();

            var npcHeader = UiCards.AddLabel(col, $"NPC Faction Outposts in {_system.name} ({npcStations.Count})", 13f, ColorHelper.offWhite);
            npcHeader.fontStyle = FontStyles.Bold;

            if (npcStations.Count == 0)
            {
                UiCards.AddLabel(col, "No NPC faction outposts in this system.", 12f, ColorHelper.panelEmptyText);
            }
            else
            {
                foreach (var fs in npcStations)
                {
                    var card = UiCards.NewChild("NpcRowCard", col);
                    UiCards.MakeCard(card, new RectOffset(14, 14, 8, 8), null).spacing = 4f;
                    var row = MakeHorizontalRow("NpcRow", card);

                    bool isDefense = fs.stationType == PlayerStationType.Defense;
                    bool isDockedHere = ReferenceEquals(MapPointOfInterest.currentOrNext, fs);
                    string title = $"{fs.name} (T{fs.tier} {fs.stationType})";

                    if (isDefense)
                    {
                        MakeFlexLabelColumn(row, title, "Host Defense Station - protected (host faction defends your leased outposts).", ColorHelper.panelEmptyText);
                    }
                    else if (isDockedHere)
                    {
                        MakeFlexLabelColumn(row, title, "Currently docked at this outpost - dock at the main station to lease or buy out.", ColorHelper.panelEmptyText);
                    }
                    else
                    {
                        long turnkeyHr = LeaseManager.GetTurnkeyUpkeepPerHour(fs);
                        long buyoutFee = Plugin.Settings?.GetBuyoutFee(fs.tier) ?? 150000L;
                        MakeFlexLabelColumn(row, title, $"Turnkey: {GameMath.FormatNumber(turnkeyHr)} cr/hr   |   Slot Buyout: {GameMath.FormatNumber(buyoutFee)} cr", ColorHelper.offWhite);

                        var targetFs = fs;
                        var btnTurnkey = UiButton.Add(row, $"Turnkey ({GameMath.FormatNumber(turnkeyHr)}/hr)", () =>
                        {
                            if (LeaseManager.ExecuteTurnkeyLease(targetFs))
                            {
                                _onChanged?.Invoke();
                                RebuildBody();
                            }
                        }, ButtonRole.Confirm, 175f, null, null, 30f, 12f);
                        btnTurnkey.interactable = canAddMore;

                        var btnBuyout = UiButton.Add(row, $"Buy Out ({GameMath.FormatNumber(buyoutFee)})", () =>
                        {
                            var sys = _system;
                            var cb = _onChanged;
                            Close();
                            if (LeaseManager.ExecuteSlotBuyout(sys, targetFs))
                            {
                                cb?.Invoke();
                            }
                        }, ButtonRole.Plain, 155f, null, null, 30f, 12f);
                        btnBuyout.interactable = canAddMore && (GamePlayer.current?.CanAfford(buyoutFee) ?? false);
                    }
                }
            }

            // 4. Player's Leased Outposts in System
            List<PlayerStation> myLeased = _system.GetPointsOfInterest<PlayerStation>()
                .Where(ps => ps != null && LeaseManager.IsLeasedStation(ps))
                .ToList();

            if (myLeased.Count > 0)
            {
                var myHeader = UiCards.AddLabel(col, $"Your Leased Outposts in {_system.name} ({myLeased.Count})", 13f, ColorHelper.offWhite);
                myHeader.fontStyle = FontStyles.Bold;

                foreach (var ps in myLeased)
                {
                    var card = UiCards.NewChild("LeasedRowCard", col);
                    UiCards.MakeCard(card, new RectOffset(14, 14, 8, 8), null).spacing = 4f;
                    var row = MakeHorizontalRow("LeasedRow", card);

                    bool turnkey = LeaseManager.IsTurnkeyLeased(ps);
                    bool suspended = LeaseManager.IsLeaseSuspended(ps, out string reason);
                    long upkeepHr = LeaseManager.GetUpkeepPerHour(ps);
                    string kind = turnkey ? "Turnkey Lease" : "Slot Lease";
                    string subtitle = suspended
                        ? $"LEASE SUSPENDED: {reason}"
                        : $"{kind} - {GameMath.FormatNumber(upkeepHr)} cr/hr";
                    Color subColor = suspended ? ColorHelper.reddish : ColorHelper.greenish;

                    MakeFlexLabelColumn(row, $"{ps.name} (T{ps.tier} {ps.stationType})", subtitle, subColor);

                    if (turnkey && !ReferenceEquals(MapPointOfInterest.currentOrNext, ps))
                    {
                        var targetPs = ps;
                        UiButton.Add(row, "End Lease", () =>
                        {
                            if (LeaseManager.TerminateTurnkeyLease(targetPs))
                            {
                                _onChanged?.Invoke();
                                RebuildBody();
                            }
                        }, ButtonRole.Danger, 115f, null, null, 30f, 12f);
                    }
                }
            }
        }

        private static RectTransform MakeHorizontalRow(string name, RectTransform parent)
        {
            var row = UiCards.NewChild(name, parent);
            var hlg = row.gameObject.AddComponent<HorizontalLayoutGroup>();
            hlg.spacing = 8f;
            hlg.childControlWidth = true;
            hlg.childControlHeight = true;
            hlg.childForceExpandWidth = false;
            hlg.childForceExpandHeight = false;
            return row;
        }

        private static RectTransform MakeFlexLabelColumn(RectTransform parent, string title, string subtitle, Color subColor)
        {
            var col = UiCards.NewChild("Info", parent);
            var vlg = col.gameObject.AddComponent<VerticalLayoutGroup>();
            vlg.spacing = 2f;
            vlg.childControlWidth = true;
            vlg.childControlHeight = true;
            vlg.childForceExpandWidth = true;
            vlg.childForceExpandHeight = false;
            col.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1f;

            UiCards.AddLabel(col, title, 14f, ColorHelper.stationCardTitle).fontStyle = FontStyles.Bold;
            UiCards.AddLabel(col, subtitle, 12f, subColor);
            return col;
        }

        private void Close()
        {
            Destroy(gameObject);
        }
    }
}

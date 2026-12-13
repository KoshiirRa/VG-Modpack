using System;
using System.Collections.Generic;
using Behaviour.Crew;
using Behaviour.UI.Shared;
using Behaviour.UI.Spacestation.Location.StationWindow;
using CustomOutposts.Barracks;
using Source.Galaxy.POI;
using Source.Player;
using Source.Util;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace CustomOutposts.UI;

/// <summary>
/// Native 2-subtab operations section hosted inside StationOptionsWindow.operationsAnchor
/// for Crew Barracks outposts (Recruitment &amp; Auto-Replenish, Remote Hiring Hall).
/// </summary>
public sealed class CrewBarracksOperationsSection : StationOperationsSection
{
    private enum BarracksTab
    {
        Recruitment = 0,
        HiringHall = 1,
    }

    private BarracksTab _activeTab = BarracksTab.Recruitment;
    private bool _built;
    private RectTransform _tabBarRoot;
    private RectTransform _contentRoot;
    private TMP_Text _feedbackLine;
    private string _feedbackText = string.Empty;
    private Color _feedbackColor = ColorHelper.greenish;
    private float _liveAccumulator;

    public override bool AppliesTo(PlayerStation candidate)
        => CrewBarracksService.IsBarracks(candidate);

    public override string GetTitle(PlayerStation candidate)
        => "Crew Barracks Operations";

    public override string GetTitleMeta(PlayerStation candidate)
    {
        if (candidate == null || !CrewBarracksService.IsBarracks(candidate))
            return null;
        if (CrewBarracksService.IsRaided(candidate))
            return "Raided";

        var cfg = Plugin.BarracksConfig;
        int cap = cfg.GetReserveCapBonus(candidate.tier);
        int disc = Mathf.RoundToInt(cfg.GetHireDiscount(candidate.tier) * 100f);
        return $"+{cap} Reserve | {disc}% Discount";
    }

    private void EnsureUi()
    {
        if (_built) return;
        _built = true;

        var rect = transform as RectTransform ?? gameObject.AddComponent<RectTransform>();
        var vlg = gameObject.GetComponent<VerticalLayoutGroup>() ?? gameObject.AddComponent<VerticalLayoutGroup>();
        vlg.spacing = 6f;
        vlg.padding = new RectOffset(4, 4, 4, 4);
        vlg.childControlWidth = true;
        vlg.childControlHeight = true;
        vlg.childForceExpandWidth = true;
        vlg.childForceExpandHeight = false;

        _tabBarRoot = MakeRow(rect, "BarracksTabBar", 6f);
        UiButton.Add(_tabBarRoot, "Recruitment & Targets", () => { _activeTab = BarracksTab.Recruitment; Refresh(); }, ButtonRole.Plain, 185f, null, null, 28f, 12f);
        UiButton.Add(_tabBarRoot, "Remote Hiring Hall", () => { _activeTab = BarracksTab.HiringHall; Refresh(); }, ButtonRole.Plain, 170f, null, null, 28f, 12f);

        _feedbackLine = UiCards.AddLabel(rect, string.Empty, 12f, ColorHelper.greenish);
        _feedbackLine.gameObject.SetActive(false);

        _contentRoot = UiCards.NewChild("BarracksContent", rect);
        var cvlg = _contentRoot.gameObject.AddComponent<VerticalLayoutGroup>();
        cvlg.spacing = 6f;
        cvlg.childControlWidth = true;
        cvlg.childControlHeight = true;
        cvlg.childForceExpandWidth = true;
        cvlg.childForceExpandHeight = false;
    }

    protected override void Refresh()
    {
        EnsureUi();
        if (_contentRoot == null || station == null || !CrewBarracksService.IsBarracks(station))
            return;

        for (int i = _contentRoot.childCount - 1; i >= 0; i--)
        {
            Destroy(_contentRoot.GetChild(i).gameObject);
        }

        if (_feedbackLine != null)
        {
            bool hasFb = !string.IsNullOrEmpty(_feedbackText);
            _feedbackLine.gameObject.SetActive(hasFb);
            if (hasFb)
            {
                _feedbackLine.text = _feedbackText;
                _feedbackLine.color = _feedbackColor;
            }
        }

        var gp = GamePlayer.current;
        var cfg = Plugin.BarracksConfig;
        var state = CrewBarracksService.GetOrCreateState(station);
        int resUsed = gp?.unassignedCrew?.totalCrew ?? 0;
        int resMax = gp?.maxReserve ?? 0;
        int discPct = Mathf.RoundToInt(cfg.GetHireDiscount(station.tier) * 100f);

        UiCards.AddLabel(
            _contentRoot,
            $"Crew Reserve: {resUsed} / {resMax}   |   Hire Discount: {discPct}%   |   Recruited: {state.TotalRecruited}   |   Auto-Replenished: {state.TotalReplenished}",
            12f,
            ColorHelper.stationCardTitle).fontStyle = FontStyles.Bold;

        if (_activeTab == BarracksTab.Recruitment)
        {
            RenderRecruitmentTab(state, gp, cfg);
        }
        else
        {
            RenderHiringHallTab(gp);
        }
    }

    public override void RefreshLive()
    {
        _liveAccumulator += Time.unscaledDeltaTime;
        if (_liveAccumulator < 2.0f) return;
        _liveAccumulator = 0f;
        if (gameObject.activeInHierarchy && station != null && CrewBarracksService.IsBarracks(station))
        {
            Refresh();
        }
    }

    private void RenderRecruitmentTab(CrewBarracksState state, GamePlayer gp, CrewBarracksConfig cfg)
    {
        var togglesRow = MakeRow(_contentRoot, "BarracksToggles", 8f);
        UiButton.Add(
            togglesRow,
            state.PassiveEnabled ? "Passive Recruitment: ON" : "Passive Recruitment: OFF",
            () =>
            {
                state.PassiveEnabled = !state.PassiveEnabled;
                SetFeedback(state.PassiveEnabled ? "Passive recruitment enabled." : "Passive recruitment paused.", ColorHelper.greenish);
                Refresh();
            },
            state.PassiveEnabled ? ButtonRole.Confirm : ButtonRole.Plain,
            195f, null, null, 28f, 12f);

        UiButton.Add(
            togglesRow,
            state.AutoReplenishEnabled ? "Auto-Replenish Fleet: ON" : "Auto-Replenish Fleet: OFF",
            () =>
            {
                state.AutoReplenishEnabled = !state.AutoReplenishEnabled;
                SetFeedback(state.AutoReplenishEnabled ? "Auto-Replenish Fleet Crew enabled." : "Auto-Replenish Fleet Crew paused.", ColorHelper.greenish);
                Refresh();
            },
            state.AutoReplenishEnabled ? ButtonRole.Confirm : ButtonRole.Plain,
            205f, null, null, 28f, 12f);

        string statusLine = state.PausedLowCredits
            ? $"Paused: credits below {GameMath.FormatNumber(cfg.CreditReserve.Value)} cr reserve."
            : state.PausedReserveFull
                ? "Paused: Crew Reserve is full."
                : $"Recruits {cfg.GetRecruitBatch(station.tier)} crew every {GameMath.FormatTime((int)cfg.GetRecruitIntervalSec(station.tier))} toward targets below.";
        UiCards.AddLabel(_contentRoot, statusLine, 12f, state.PausedLowCredits ? ColorHelper.orange75 : ColorHelper.panelEmptyText);

        foreach (var crew in CrewBarracksService.GetHireableCrewTypes())
        {
            var row = MakeRow(_contentRoot, "TargetRow_" + crew.identifier, 6f);
            string name = CrewBarracksService.GetLocalizedCrewName(crew, plural: true);
            int inRes = gp?.unassignedCrew?.GetCrewCount(crew.identifier) ?? 0;
            int target = state.GetTarget(crew.identifier);
            long unitCost = CrewBarracksService.GetDiscountedUnitCost(crew, station);

            var lbl = UiCards.AddLabel(row, $"{name}:  {inRes} in Reserve   (Target: {(target > 0 ? target.ToString() : "Off")})   [{GameMath.FormatNumber(unitCost)} cr/ea]", 12f, ColorHelper.offWhite);
            lbl.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1f;

            var c = crew;
            UiButton.Add(row, "Off", () => { state.SetTarget(c.identifier, 0); Refresh(); }, ButtonRole.Plain, 48f, null, null, 26f, 11f);
            UiButton.Add(row, "-10", () => { state.SetTarget(c.identifier, state.GetTarget(c.identifier) - 10); Refresh(); }, ButtonRole.Plain, 48f, null, null, 26f, 11f);
            UiButton.Add(row, "+10", () => { state.SetTarget(c.identifier, state.GetTarget(c.identifier) + 10); Refresh(); }, ButtonRole.Plain, 48f, null, null, 26f, 11f);
            UiButton.Add(row, "+25", () => { state.SetTarget(c.identifier, state.GetTarget(c.identifier) + 25); Refresh(); }, ButtonRole.Plain, 48f, null, null, 26f, 11f);
        }
    }

    private void RenderHiringHallTab(GamePlayer gp)
    {
        UiCards.AddLabel(_contentRoot, "Hire non-officer crew remotely straight into your Crew Reserve at this Barracks' tier discount.", 12f, ColorHelper.panelEmptyText);

        foreach (var crew in CrewBarracksService.GetHireableCrewTypes())
        {
            var row = MakeRow(_contentRoot, "HireRow_" + crew.identifier, 6f);
            string name = CrewBarracksService.GetLocalizedCrewName(crew, plural: true);
            int inRes = gp?.unassignedCrew?.GetCrewCount(crew.identifier) ?? 0;
            long unitCost = CrewBarracksService.GetDiscountedUnitCost(crew, station);

            var lbl = UiCards.AddLabel(row, $"{name}  (In Reserve: {inRes})  -  {GameMath.FormatNumber(unitCost)} cr each", 12f, ColorHelper.offWhite);
            lbl.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1f;

            var c = crew;
            UiButton.Add(row, "+1", () => DoHire(c, 1), ButtonRole.Plain, 48f, null, null, 26f, 11f);
            UiButton.Add(row, "+10", () => DoHire(c, 10), ButtonRole.Plain, 54f, null, null, 26f, 11f);
            UiButton.Add(row, "+50", () => DoHire(c, 50), ButtonRole.Confirm, 54f, null, null, 26f, 11f);
        }
    }

    private void DoHire(CrewType crew, int count)
    {
        int hired = CrewBarracksService.HireBulk(station, crew, count, out string msg);
        SetFeedback(msg, hired > 0 ? ColorHelper.greenish : ColorHelper.orange75);
        Refresh();
    }

    private void SetFeedback(string text, Color color)
    {
        _feedbackText = text ?? string.Empty;
        _feedbackColor = color;
    }

    private static RectTransform MakeRow(RectTransform parent, string name, float spacing)
    {
        var row = UiCards.NewChild(name, parent);
        var hlg = row.gameObject.AddComponent<HorizontalLayoutGroup>();
        hlg.spacing = spacing;
        hlg.childControlWidth = true;
        hlg.childControlHeight = true;
        hlg.childForceExpandWidth = false;
        hlg.childForceExpandHeight = false;
        return row;
    }
}

using System.Linq;
using Behaviour.UI.Shared;
using Behaviour.UI.Spacestation.Location.StationWindow;
using CustomOutposts.AnomalyGenerator;
using Source.Galaxy.POI;
using Source.Player;
using Source.Util;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace CustomOutposts.UI;

/// <summary>
/// Operations section hosted inside StationOptionsWindow.operationsAnchor for Anomaly Generator outposts:
/// open / close a Rift Site, open an Expedition Wormhole (T4+), toggle the level boost, and see costs and cooldowns.
/// </summary>
public sealed class AnomalyGeneratorOperationsSection : StationOperationsSection
{
    private bool _built;
    private RectTransform _contentRoot;
    private TMP_Text _feedbackLine;
    private string _feedbackText = string.Empty;
    private Color _feedbackColor = ColorHelper.greenish;
    private float _liveAccumulator;

    public override bool AppliesTo(PlayerStation candidate)
        => AnomalyGeneratorService.IsGenerator(candidate);

    public override string GetTitle(PlayerStation candidate)
        => "Anomaly Generator Operations";

    public override string GetTitleMeta(PlayerStation candidate)
    {
        if (candidate == null || !AnomalyGeneratorService.IsGenerator(candidate))
            return null;
        if (AnomalyGeneratorService.IsRaided(candidate))
            return "Raided";
        return AnomalyGeneratorService.FindRift(candidate) != null ? "Rift Site Open" : "Rift Site Closed";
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

        _feedbackLine = UiCards.AddLabel(rect, string.Empty, 12f, ColorHelper.greenish);
        _feedbackLine.gameObject.SetActive(false);

        _contentRoot = UiCards.NewChild("AnomalyGeneratorContent", rect);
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
        if (_contentRoot == null || station == null || !AnomalyGeneratorService.IsGenerator(station))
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

        var cfg = Plugin.AnomalyConfig;
        if (cfg == null) return;

        AnomalyGeneratorService.Reconcile(station);
        var state = AnomalyGeneratorService.GetOrCreateState(station);
        int tier = station.tier;
        int boost = cfg.GetLevelBoost(tier);
        int systemLevel = AnomalyGeneratorService.GetSystemLevel(station);

        UiCards.AddLabel(
            _contentRoot,
            $"Tier {tier}   |   System Level {systemLevel}   |   Rifts opened: {state.TotalRiftsOpened}   |   Wormholes opened: {state.TotalWormholesOpened}",
            12f,
            ColorHelper.stationCardTitle).fontStyle = FontStyles.Bold;

        if (boost > 0)
        {
            var boostRow = MakeRow(_contentRoot, "AnomalyBoostRow", 8f);
            UiButton.Add(
                boostRow,
                state.BoostSelected ? $"Level Boost +{boost}: ON" : $"Level Boost +{boost}: OFF",
                () =>
                {
                    state.BoostSelected = !state.BoostSelected;
                    Refresh();
                },
                state.BoostSelected ? ButtonRole.Confirm : ButtonRole.Plain,
                190f, null, null, 28f, 12f);
            var note = UiCards.AddLabel(boostRow, $"Raises the level of the next Rift Site or Wormhole; costs x{cfg.GetBoostCostMultiplier():0.##}.", 11f, ColorHelper.panelEmptyText);
            note.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1f;
        }

        RenderRift(cfg, state);
        RenderWormhole(cfg, state);
    }

    public override void RefreshLive()
    {
        _liveAccumulator += Time.unscaledDeltaTime;
        if (_liveAccumulator < 2.0f) return;
        _liveAccumulator = 0f;
        if (gameObject.activeInHierarchy && station != null && AnomalyGeneratorService.IsGenerator(station))
        {
            Refresh();
        }
    }

    private void RenderRift(AnomalyGeneratorConfig cfg, AnomalyGeneratorState state)
    {
        UiCards.AddLabel(_contentRoot, "Rift Site", 13f, ColorHelper.stationCardTitle).fontStyle = FontStyles.Bold;

        double now = GamePlayer.current?.elapsedTime ?? 0.0;
        var rift = AnomalyGeneratorService.FindRift(station);
        if (rift != null)
        {
            var tag = AnomalyGeneratorService.GetTag(rift);
            string typeName = Translation.Translate(Rift.TypeKey(rift.riftType)) ?? rift.riftType.ToString();
            string left = tag != null ? AnomalyGeneratorService.FormatSeconds(tag.CollapseAt - now) : "?";
            string extra = rift.cacheWaiting ? "   Cache waiting at the entry rift." : string.Empty;
            UiCards.AddLabel(_contentRoot,
                $"{typeName} open: level {rift.level}, {rift.restriction.Describe()}, collapses in {left}.{extra}",
                12f, ColorHelper.greenish);
            var row = MakeRow(_contentRoot, "AnomalyRiftOpenRow", 6f);
            UiButton.Add(row, "Close Rift Site", () =>
            {
                bool ok = AnomalyGeneratorService.TryCloseRift(station, out string msg);
                SetFeedback(msg, ok ? ColorHelper.greenish : ColorHelper.orange75);
                Refresh();
            }, ButtonRole.Plain, 150f, null, null, 28f, 12f);
            return;
        }

        var quote = AnomalyGeneratorService.GetQuote(station, AnomalyKind.Rift, state.BoostSelected);
        UiCards.AddLabel(_contentRoot,
            $"Level {quote.Level}   |   Collapses after {cfg.GetRiftCollapseMinutes(station.tier):0} min   |   Cooldown {cfg.GetRiftCooldownMinutes(station.tier):0} min",
            12f, ColorHelper.offWhite);
        AddCostLines(quote);

        if (!quote.CanOpen)
        {
            UiCards.AddLabel(_contentRoot, AnomalyGeneratorService.Refused(quote.Refusal, quote.Detail), 12f, ColorHelper.orange75);
        }

        var buttons = MakeRow(_contentRoot, "AnomalyRiftButtons", 6f);
        bool canChoose = AnomalyGeneratorRules.CanChooseRiftType(station.tier, cfg.GetChooseTypeMinTier());
        ButtonRole role = quote.CanOpen ? ButtonRole.Confirm : ButtonRole.Plain;
        if (!canChoose)
        {
            UiButton.Add(buttons, "Open Random Rift Site", () => OpenRift(null), role, 190f, null, null, 28f, 12f);
            UiCards.AddLabel(_contentRoot, $"Choosing the Rift type unlocks at Tier {cfg.GetChooseTypeMinTier()}.", 11f, ColorHelper.panelEmptyText);
            return;
        }

        UiButton.Add(buttons, "Random", () => OpenRift(null), role, 90f, null, null, 28f, 12f);
        UiButton.Add(buttons, "Combat", () => OpenRift(RiftType.Combat), role, 90f, null, null, 28f, 12f);
        UiButton.Add(buttons, "Mining", () => OpenRift(RiftType.Mining), role, 90f, null, null, 28f, 12f);
        UiButton.Add(buttons, "Salvage", () => OpenRift(RiftType.Salvage), role, 90f, null, null, 28f, 12f);
    }

    private void RenderWormhole(AnomalyGeneratorConfig cfg, AnomalyGeneratorState state)
    {
        UiCards.AddLabel(_contentRoot, "Expedition Wormhole", 13f, ColorHelper.stationCardTitle).fontStyle = FontStyles.Bold;

        int minTier = cfg.GetWormholeMinTier();
        if (!AnomalyGeneratorRules.CanOpenWormhole(station.tier, minTier))
        {
            UiCards.AddLabel(_contentRoot, $"Unlocks at Tier {minTier}.", 12f, ColorHelper.panelEmptyText);
            return;
        }

        var wormhole = AnomalyGeneratorService.FindWormhole(station);
        if (wormhole != null)
        {
            double now = GamePlayer.current?.elapsedTime ?? 0.0;
            string when = wormhole.used
                ? "in use (stays open until the expedition ends)"
                : $"collapses in {AnomalyGeneratorService.FormatSeconds(wormhole.SecondsUntilCollapse(now))} unless entered";
            UiCards.AddLabel(_contentRoot, $"Open: level {wormhole.ExpeditionLevel}, {when}.", 12f, ColorHelper.greenish);
            return;
        }

        var quote = AnomalyGeneratorService.GetQuote(station, AnomalyKind.Wormhole, state.BoostSelected);
        UiCards.AddLabel(_contentRoot,
            $"Level {quote.Level}   |   Collapses after {cfg.GetWormholeCollapseMinutes(station.tier):0} min if unused   |   Cooldown {cfg.GetWormholeCooldownMinutes(station.tier):0} min",
            12f, ColorHelper.offWhite);
        AddCostLines(quote);
        if (!quote.CanOpen)
        {
            UiCards.AddLabel(_contentRoot, AnomalyGeneratorService.Refused(quote.Refusal, quote.Detail), 12f, ColorHelper.orange75);
        }

        var row = MakeRow(_contentRoot, "AnomalyWormholeButtons", 6f);
        UiButton.Add(row, "Open Expedition Wormhole", () =>
        {
            bool ok = AnomalyGeneratorService.TryOpenWormhole(station, state.BoostSelected, out string msg);
            SetFeedback(msg, ok ? ColorHelper.greenish : ColorHelper.orange75);
            Refresh();
        }, quote.CanOpen ? ButtonRole.Confirm : ButtonRole.Plain, 220f, null, null, 28f, 12f);
    }

    private void AddCostLines(AnomalyQuote quote)
    {
        string parts = quote.Materials.Count == 0
            ? "no parts"
            : string.Join(", ", quote.Materials.Select(kv =>
            {
                int have = quote.Available.TryGetValue(kv.Key, out int h) ? h : 0;
                return $"{kv.Value}x {AnomalyGeneratorService.GetItemName(kv.Key)} (have {have})";
            }));
        UiCards.AddLabel(_contentRoot, $"Cost: {GameMath.FormatNumber(quote.Credits)} cr + {parts}", 12f, ColorHelper.offWhite);
        UiCards.AddLabel(_contentRoot,
            station.useDepot
                ? "Parts come from this outpost's storage first, then connected Depots."
                : "Parts come from this outpost's storage only (Supply Network use is off).",
            11f, ColorHelper.panelEmptyText);
    }

    private void OpenRift(RiftType? type)
    {
        var state = AnomalyGeneratorService.GetOrCreateState(station);
        bool ok = AnomalyGeneratorService.TryOpenRift(station, type, state.BoostSelected, out string msg);
        SetFeedback(msg, ok ? ColorHelper.greenish : ColorHelper.orange75);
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

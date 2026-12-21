using Behaviour.UI.Shared;
using Behaviour.UI.Spacestation.Location.StationWindow;
using CustomOutposts.JumpGates;
using Source.Galaxy.POI;
using Source.Util;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace CustomOutposts.UI;

/// <summary>
/// Operations section hosted inside StationOptionsWindow.operationsAnchor for Jump Gate Outposts:
/// lists this gate's links (with Break Link), and every other Jump Gate Outpost you own with its distance,
/// whether it can be linked and why not, and a Link button.
/// </summary>
public sealed class JumpGateOperationsSection : StationOperationsSection
{
    private bool _built;
    private RectTransform _contentRoot;
    private TMP_Text _feedbackLine;
    private string _feedbackText = string.Empty;
    private Color _feedbackColor = ColorHelper.greenish;
    private float _liveAccumulator;

    public override bool AppliesTo(PlayerStation candidate)
        => JumpGateService.IsJumpGate(candidate);

    public override string GetTitle(PlayerStation candidate)
        => "Jump Gate Operations";

    public override string GetTitleMeta(PlayerStation candidate)
    {
        if (candidate == null || !JumpGateService.IsJumpGate(candidate))
            return null;
        if (JumpGateService.IsRaided(candidate))
            return "Raided";
        var cfg = Plugin.JumpGateConfig;
        int max = cfg?.GetMaxLinks(candidate.tier) ?? 0;
        return $"{JumpGateService.GetOrCreateState(candidate).LinkCount} / {max} Links";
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

        _contentRoot = UiCards.NewChild("JumpGateContent", rect);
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
        if (_contentRoot == null || station == null || !JumpGateService.IsJumpGate(station))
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

        var cfg = Plugin.JumpGateConfig;
        if (cfg == null) return;

        JumpGateService.Reconcile(station);
        var state = JumpGateService.GetOrCreateState(station);
        int tier = station.tier;
        int max = cfg.GetMaxLinks(tier);

        UiCards.AddLabel(
            _contentRoot,
            $"Tier {tier}   |   Links {state.LinkCount} / {max}   |   Range {JumpGateRules.DescribeRange(cfg.GetRangeHops(tier))}   |   Link cost {GameMath.FormatNumber(cfg.GetLinkCredits(tier))} cr",
            12f,
            ColorHelper.stationCardTitle).fontStyle = FontStyles.Bold;

        if (!JumpGateService.IsActive(station))
        {
            UiCards.AddLabel(_contentRoot, "This gate is locked while it is being raided. Its links stay and reopen when the raid ends.", 12f, ColorHelper.orange75);
        }

        RenderLinks(state);
        RenderCandidates();

        UiCards.AddLabel(_contentRoot,
            $"A link's range uses the {(cfg.RangeTier.Value == RangeTierRule.Higher ? "higher" : "lower")} tier of its two gates. " +
            "Your ships, wingmen, trade and supply convoys, Empire fleets" +
            (cfg.AllowAlliedTraffic.Value ? " and allied ships" : string.Empty) +
            " can use your gates; neutral and hostile ships cannot.",
            11f, ColorHelper.panelEmptyText);
    }

    public override void RefreshLive()
    {
        _liveAccumulator += Time.unscaledDeltaTime;
        if (_liveAccumulator < 2.0f) return;
        _liveAccumulator = 0f;
        if (gameObject.activeInHierarchy && station != null && JumpGateService.IsJumpGate(station))
        {
            Refresh();
        }
    }

    private void RenderLinks(JumpGateState state)
    {
        UiCards.AddLabel(_contentRoot, "Links", 13f, ColorHelper.stationCardTitle).fontStyle = FontStyles.Bold;
        if (state.LinkCount == 0)
        {
            UiCards.AddLabel(_contentRoot, "No links yet. Link this gate to another of your Jump Gate Outposts below.", 12f, ColorHelper.panelEmptyText);
            return;
        }

        foreach (var link in state.Links.ToArray())
        {
            var partner = JumpGateService.FindStation(link.PartnerStationGuid);
            var gate = JumpGateService.FindGate(station, link.PartnerStationGuid);
            string where = partner?.system != null
                ? $"{partner.system.name} ({partner.system.sector?.name ?? "?"}), Tier {partner.tier}"
                : "an outpost that no longer exists";
            string status = gate == null ? "rebuilding" : gate.IsOpen ? "open" : "locked";

            var row = MakeRow(_contentRoot, "JumpGateLinkRow", 8f);
            string partnerGuid = link.PartnerStationGuid;
            UiButton.Add(row, "Break Link", () =>
            {
                bool ok = JumpGateService.TryRemoveLink(station, partnerGuid, out string msg);
                SetFeedback(msg, ok ? ColorHelper.greenish : ColorHelper.orange75);
                Refresh();
            }, ButtonRole.Plain, 120f, null, null, 28f, 12f);
            var label = UiCards.AddLabel(row, $"{where} - {status}, {JumpGateService.DescribeHops(JumpGateService.GetSectorHops(station.system, partner?.system))}",
                12f, gate != null && gate.IsOpen ? ColorHelper.greenish : ColorHelper.orange75);
            label.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1f;
        }
    }

    private void RenderCandidates()
    {
        UiCards.AddLabel(_contentRoot, "Link to another Jump Gate Outpost", 13f, ColorHelper.stationCardTitle).fontStyle = FontStyles.Bold;

        var candidates = JumpGateService.GetCandidates(station);
        if (candidates.Count == 0)
        {
            UiCards.AddLabel(_contentRoot, "You have no other Jump Gate Outposts to link to. Build one in another system first.", 12f, ColorHelper.panelEmptyText);
            return;
        }

        foreach (var quote in candidates)
        {
            var partner = quote.Partner;
            if (partner?.system == null) continue;

            var row = MakeRow(_contentRoot, "JumpGateCandidateRow", 8f);
            UiButton.Add(row, "Link", () =>
            {
                bool ok = JumpGateService.TryCreateLink(station, partner, out string msg);
                SetFeedback(msg, ok ? ColorHelper.greenish : ColorHelper.orange75);
                Refresh();
            }, quote.CanLink ? ButtonRole.Confirm : ButtonRole.Plain, 80f, null, null, 28f, 12f);

            string text = $"{partner.system.name} ({partner.system.sector?.name ?? "?"}), Tier {partner.tier}, {JumpGateService.DescribeHops(quote.SectorHops)}";
            if (!quote.CanLink) text += " - " + JumpGateService.Refused(quote);
            var label = UiCards.AddLabel(row, text, 12f, quote.CanLink ? ColorHelper.offWhite : ColorHelper.panelEmptyText);
            label.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1f;
        }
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

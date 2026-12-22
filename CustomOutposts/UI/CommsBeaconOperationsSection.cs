using System.Linq;
using Behaviour.UI.Shared;
using Behaviour.UI.Spacestation.Location.StationWindow;
using CustomOutposts.CommsBeacon;
using Source.Galaxy.POI;
using Source.Util;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace CustomOutposts.UI;

/// <summary>
/// Operations section hosted inside StationOptionsWindow.operationsAnchor for Comms Beacon Outposts: the beacon's
/// range and status, and one row per channel with what it does at this tier and an On/Off button.
/// </summary>
public sealed class CommsBeaconOperationsSection : StationOperationsSection
{
    private bool _built;
    private RectTransform _contentRoot;
    private TMP_Text _feedbackLine;
    private string _feedbackText = string.Empty;
    private Color _feedbackColor = ColorHelper.greenish;
    private float _liveAccumulator;

    public override bool AppliesTo(PlayerStation candidate)
        => CommsBeaconService.IsBeacon(candidate);

    public override string GetTitle(PlayerStation candidate)
        => "Comms Beacon Operations";

    public override string GetTitleMeta(PlayerStation candidate)
    {
        if (candidate == null || !CommsBeaconService.IsBeacon(candidate))
            return null;
        if (CommsBeaconService.IsRaided(candidate))
            return "Raided";
        int max = Plugin.CommsBeaconConfig?.GetMaxChannels(candidate.tier) ?? 0;
        return $"{CommsBeaconService.GetEffectiveChannels(candidate).Count} / {max} Channels";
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

        _contentRoot = UiCards.NewChild("CommsBeaconContent", rect);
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
        if (_contentRoot == null || station == null || !CommsBeaconService.IsBeacon(station))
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

        var cfg = Plugin.CommsBeaconConfig;
        if (cfg == null) return;

        int tier = station.tier;
        int max = cfg.GetMaxChannels(tier);
        var channels = CommsBeaconService.GetEffectiveChannels(station);

        UiCards.AddLabel(
            _contentRoot,
            $"Tier {tier}   |   Channels {channels.Count} / {max}   |   Range {CommsBeaconRules.DescribeRange(cfg.GetRangeHops(tier))}",
            12f,
            ColorHelper.stationCardTitle).fontStyle = FontStyles.Bold;

        var sectors = CommsBeaconService.GetSectorNamesInRange(station);
        if (sectors.Count > 0)
            UiCards.AddLabel(_contentRoot, "Sectors in range: " + string.Join(", ", sectors), 12f, ColorHelper.offWhite);

        if (CommsBeaconService.IsRaided(station))
            UiCards.AddLabel(_contentRoot, "The beacon is silent while it is being raided. Its channels resume when the raid ends.", 12f, ColorHelper.orange75);
        else if (CommsBeaconService.IsLeaseSuspended(station))
            UiCards.AddLabel(_contentRoot, "The beacon is silent while its lease is suspended.", 12f, ColorHelper.orange75);

        UiCards.AddLabel(_contentRoot, "Channels", 13f, ColorHelper.stationCardTitle).fontStyle = FontStyles.Bold;
        var reach = CommsBeaconService.GetChannelReach(station);
        foreach (var channel in CommsBeaconRules.AllChannels)
        {
            bool on = channels.Contains(channel);
            var row = MakeRow(_contentRoot, "CommsBeaconChannelRow", 8f);
            var captured = channel;
            UiButton.Add(row, on ? "Turn Off" : "Turn On", () =>
            {
                var result = CommsBeaconService.ToggleChannel(station, captured, out string msg);
                bool ok = result != ChannelToggleResult.Full && result != ChannelToggleResult.NoSlots;
                SetFeedback(msg, ok ? ColorHelper.greenish : ColorHelper.orange75);
                Refresh();
            }, on ? ButtonRole.Plain : ButtonRole.Confirm, 90f, null, null, 28f, 12f);

            string text = $"{CommsBeaconRules.DisplayName(channel)}: {cfg.DescribeEffect(channel, tier)}";
            if (on && reach.TryGetValue(channel, out var r) && r.winning < r.total)
                text += r.winning == 0
                    ? " (a stronger beacon covers all of its range)"
                    : $" (counts in {r.winning} of {r.total} sectors; a stronger beacon covers the rest)";
            var label = UiCards.AddLabel(row, text, 12f, on ? ColorHelper.greenish : ColorHelper.offWhite);
            label.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1f;
        }

        UiCards.AddLabel(_contentRoot,
            (max > 1 ? $"Up to {max} channels broadcast at once. " : "One channel broadcasts at a time; turning on another switches to it. ") +
            "Changing channels is free. Beacons do not stack: in each sector the highest-tier beacon on a channel sets its strength. " +
            "Battle effects apply to fights simulated while you are elsewhere.",
            11f, ColorHelper.panelEmptyText);
    }

    public override void RefreshLive()
    {
        _liveAccumulator += Time.unscaledDeltaTime;
        if (_liveAccumulator < 2.0f) return;
        _liveAccumulator = 0f;
        if (gameObject.activeInHierarchy && station != null && CommsBeaconService.IsBeacon(station))
        {
            Refresh();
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

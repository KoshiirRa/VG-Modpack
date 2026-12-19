using System.Linq;
using System.Text;
using Behavior.UI.GalaxyMap;
using Behaviour.UI;
using Behaviour.UI.NotificationAlert;
using Behaviour.UI.Shared;
using Behaviour.UI.Tooltip;
using Behaviour.Util;
using FleetSkills.Doctrine;
using Source.Player;
using Source.Util;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace FleetSkills.UI;

/// <summary>
/// The Empire Doctrine tab: a header (Empire Level, spent / total points, Respec) and three branch
/// columns with tier rows, rank counters, buy buttons, lock indicators and tooltips. Built by cloning the
/// Fleets tab the same way vanilla builds its Ships, Systems and Depots tabs.
/// </summary>
public sealed class DoctrineTab : EmpireClonedTab
{
    public const string TabName = "Empire Doctrine";

    private Image _badge;
    private string _signature;

    public DoctrineTab(Button fleetsTabButton, GameObject fleetsContent, Transform fleetRowParent, TMP_Text fleetsEmptyLabel, Sprite cardFrameSprite)
        : base("Doctrine", TabName, fleetsTabButton, fleetsContent, fleetRowParent, fleetsEmptyLabel, cardFrameSprite)
    {
    }

    public void AttachBadge()
    {
        if (_badge == null && tabButton != null)
            _badge = UiAttentionBadge.Add(tabButton);
        RefreshBadge();
    }

    public void RefreshBadge()
    {
        if (_badge == null) return;
        var state = DoctrineRuntime.Current;
        int unspent = state?.AvailablePoints(DoctrineRuntime.CurrentEmpireLevelValue) ?? 0;
        UiAttentionBadge.Set(_badge, unspent > 0
            ? (unspent == 1 ? "1 unspent Doctrine Point" : $"{unspent} unspent Doctrine Points")
            : null);
    }

    public void RefreshLive()
    {
        if (BuildSignature() != _signature)
            Refresh();
    }

    private static string BuildSignature()
    {
        var state = DoctrineRuntime.Current;
        if (state == null) return "none";
        var cost = DoctrineRespec.GetCost(state);
        string block = DoctrineRespec.GetBlockCode(state, cost);
        return $"{DoctrineRuntime.CurrentEmpireLevelValue}|{state.Version}|{DoctrineRuntime.Scale}|{block}|{cost.Credits}|{cost.Marks}";
    }

    public void Refresh()
    {
        _signature = BuildSignature();
        rowParent.DestroyChildren();

        var state = DoctrineRuntime.Current;
        if (state == null)
        {
            AddMutedLine((RectTransform)rowParent, "Load a game to view Empire Doctrine.");
            return;
        }

        int level = DoctrineRuntime.CurrentEmpireLevelValue;
        BuildHeader(state, level);
        BuildBranches(state, level);
        RefreshBadge();
    }

    // ---------------------------------------------------------------- header

    private void BuildHeader(DoctrineState state, int level)
    {
        var card = NewCard((RectTransform)rowParent, "DoctrineHeader");

        var top = FleetBarParts.AddRow(card, "HeaderRow", 12f);
        var titleCol = FleetBarParts.AddColumn(top, "HeaderText", 2f, 0f);
        var titleLe = titleCol.gameObject.AddComponent<LayoutElement>();
        titleLe.flexibleWidth = 1f;
        titleLe.minWidth = 0f;

        int total = DoctrineMath.TotalPoints(level);
        int spent = state.SpentPoints;
        int unspent = state.AvailablePoints(level);

        FleetBarParts.AddLine(titleCol, $"Empire Level {level}", 16f, ColorHelper.stationCardTitle, TextAlignmentOptions.MidlineLeft);
        var points = FleetBarParts.AddLine(titleCol, $"Doctrine Points: {spent} / {total}", 13f, ColorHelper.offWhite, TextAlignmentOptions.MidlineLeft);
        if (unspent > 0)
            points.text += $"  <color=#{ColorUtility.ToHtmlStringRGB(ColorHelper.greenish)}>({unspent} unspent)</color>";

        var cost = DoctrineRespec.GetCost(state);
        string block = DoctrineRespec.GetBlockReason(state, cost);
        var respec = UiButton.Add(top, "Respec", OnRespecClicked, ButtonRole.Danger, 0f, null, null, 30f, 13f);
        respec.interactable = block == null;
        FleetBarParts.SetTooltip(respec, "Respec Empire Doctrine", BuildRespecTooltip(state, cost, block));

        var hint = AddMutedLine(card, $"You earn {DoctrineMath.PointsPerLevel} Doctrine Points per Empire Level, up to {DoctrineMath.TotalPoints(DoctrineMath.MaxEmpireLevel)} at level {DoctrineMath.MaxEmpireLevel}. Each tier unlocks after you spend enough points in its branch: Tier 1 at {DoctrineMath.TierRequirement(DoctrineTier.Tier1)}, Tier 2 at {DoctrineMath.TierRequirement(DoctrineTier.Tier2)}, Tier 3 at {DoctrineMath.TierRequirement(DoctrineTier.Tier3)}, Keystone at {DoctrineMath.TierRequirement(DoctrineTier.Keystone)}.");
        hint.fontSize = 11.5f;
    }

    private static string BuildRespecTooltip(DoctrineState state, RespecCost cost, string block)
    {
        var sb = new StringBuilder();
        sb.Append("Resets every doctrine rank to 0 and refunds all points.\n");
        sb.Append("Cost: ").Append(DoctrineRespec.DescribeCost(cost)).Append('\n');
        sb.Append(DoctrineRespec.LocationRule);
        if (block != null)
            sb.Append("\n\n<color=#").Append(ColorUtility.ToHtmlStringRGB(ColorHelper.red90)).Append('>').Append(block).Append("</color>");
        return sb.ToString();
    }

    private void OnRespecClicked()
    {
        var state = DoctrineRuntime.Current;
        var cost = DoctrineRespec.GetCost(state);
        string block = DoctrineRespec.GetBlockReason(state, cost);
        if (block != null)
        {
            Notify(block, ColorHelper.red90);
            Refresh();
            return;
        }

        string costText = cost.IsFree
            ? "This respec is free."
            : $"This costs {GameMath.FormatNumber(cost.Credits)} credits and {GameMath.FormatNumber(cost.Marks)} Vanguard Marks.";
        string message = $"Reset all Empire Doctrine ranks and refund {state.SpentPoints} Doctrine Points?\n{costText}";

        AlertPopup.ShowQuery(message, "@UIYes", "@UINo", () =>
        {
            bool ok = DoctrineRespec.TryExecute(out string result);
            Notify(result, ok ? ColorHelper.greenish : ColorHelper.red90);
            Refresh();
        })?.AsDanger();
    }

    // ---------------------------------------------------------------- branches

    private void BuildBranches(DoctrineState state, int level)
    {
        var row = UiCards.NewChild("DoctrineBranches", rowParent);
        var hlg = row.gameObject.AddComponent<HorizontalLayoutGroup>();
        hlg.spacing = 8f;
        hlg.childControlWidth = true;
        hlg.childControlHeight = true;
        hlg.childForceExpandWidth = true;
        hlg.childForceExpandHeight = false;

        foreach (DoctrineBranch branch in new[] { DoctrineBranch.Bastion, DoctrineBranch.Armada, DoctrineBranch.Admiralty })
            BuildBranchColumn(row, state, level, branch);
    }

    private void BuildBranchColumn(RectTransform parent, DoctrineState state, int level, DoctrineBranch branch)
    {
        var card = NewCard(parent, "Branch" + branch);
        var le = card.gameObject.AddComponent<LayoutElement>();
        le.flexibleWidth = 1f;
        le.minWidth = 0f;
        le.preferredWidth = 0f;

        int inBranch = state.PointsInBranch(branch);
        var header = FleetBarParts.AddRow(card, "BranchHeader", 6f);
        FleetBarParts.AddFlexibleLine(header, DoctrineCatalog.BranchName(branch), 15f, ColorHelper.stationCardTitle);
        FleetBarParts.AddLine(header, $"{inBranch} / {DoctrineCatalog.MaxPointsInBranch(branch)} pts", 12f, ColorHelper.offWhite, TextAlignmentOptions.MidlineRight);
        AddMutedLine(card, DoctrineCatalog.BranchBlurb(branch)).fontSize = 11f;

        foreach (var group in DoctrineCatalog.InBranch(branch).GroupBy(n => n.Tier).OrderBy(g => g.Key))
        {
            DoctrineTier tier = group.Key;
            int need = DoctrineMath.TierRequirement(tier);
            bool unlocked = inBranch >= need;

            UiCards.AddDivider(card);
            var tierRow = FleetBarParts.AddRow(card, "Tier" + (int)tier, 4f);
            if (!unlocked)
                FleetBarParts.AddIcon(tierRow, "Lock", ColorHelper.orange75, 12f);
            FleetBarParts.AddFlexibleLine(tierRow, DoctrineCatalog.TierName(tier), 12.5f, unlocked ? ColorHelper.offWhite : ColorHelper.fadedGrey);
            var req = FleetBarParts.AddLine(tierRow,
                unlocked ? (need > 0 ? $"{need} pts reached" : "Open") : $"Needs {need} pts ({need - inBranch} more)",
                11f, unlocked ? ColorHelper.poiTooltipMuted : ColorHelper.orange75, TextAlignmentOptions.MidlineRight);
            if (!unlocked)
            {
                req.raycastTarget = true;
                FleetBarParts.SetTooltip(req, DoctrineCatalog.TierName(tier) + " locked",
                    $"Spend {need} points in {DoctrineCatalog.BranchName(branch)} to unlock this tier. You have {inBranch}.");
            }

            foreach (var node in group)
                BuildNodeRow(card, state, level, node, unlocked);
        }
    }

    private void BuildNodeRow(RectTransform parent, DoctrineState state, int level, DoctrineNode node, bool tierUnlocked)
    {
        int rank = state.GetRank(node.Id);
        bool canBuy = state.CanBuy(node.Id, level, out string reason);
        float scale = DoctrineRuntime.Scale;

        var row = FleetBarParts.AddRow(parent, "Node_" + node.Id, 6f);
        row.GetComponent<HorizontalLayoutGroup>().padding = new RectOffset(6, 4, 3, 3);
        var bg = UiCards.AddBackground(row.gameObject, ColorHelper.stationTileBackground);
        bg.raycastTarget = true; // so the row receives hover for its tooltip
        var rowLe = row.gameObject.AddComponent<LayoutElement>();
        rowLe.minHeight = 30f;

        Color nameColor = !tierUnlocked ? ColorHelper.fadedGrey : rank > 0 ? ColorHelper.offWhite : ColorHelper.panelButtonLabel;
        var name = FleetBarParts.AddFlexibleLine(row, node.Name, 12f, nameColor);
        name.textWrappingMode = TextWrappingModes.Normal;
        name.overflowMode = TextOverflowModes.Overflow;

        Color rankColor = rank >= node.MaxRanks ? ColorHelper.greenish : rank > 0 ? ColorHelper.stationCardTitle : ColorHelper.fadedGrey;
        var rankLabel = FleetBarParts.AddLine(row, $"{rank}/{node.MaxRanks}", 12f, rankColor, TextAlignmentOptions.Center);
        var rankLe = rankLabel.gameObject.AddComponent<LayoutElement>();
        rankLe.minWidth = 30f;
        rankLe.preferredWidth = 30f;

        string nodeId = node.Id;
        var buy = UiButton.Add(row, "+", () => OnBuyClicked(nodeId), canBuy ? ButtonRole.Confirm : ButtonRole.Plain, 28f, null, null, 24f, 14f);
        buy.interactable = canBuy;

        string body = BuildNodeTooltip(node, rank, scale, canBuy ? null : reason);
        FleetBarParts.SetTooltip(row, node.Name, body);
        FleetBarParts.SetTooltip(buy, canBuy ? "Buy rank " + (rank + 1) : node.Name, canBuy ? node.Describe(rank + 1, scale) : reason);
    }

    private static string BuildNodeTooltip(DoctrineNode node, int rank, float scale, string reason)
    {
        var sb = new StringBuilder();
        sb.Append(DoctrineCatalog.BranchName(node.Branch)).Append(" - ").Append(DoctrineCatalog.TierName(node.Tier))
          .Append(" (needs ").Append(DoctrineMath.TierRequirement(node.Tier)).Append(" pts in branch)\n");
        sb.Append("Rank ").Append(rank).Append(" / ").Append(node.MaxRanks).Append("\n\n");
        if (rank > 0)
            sb.Append("Current: ").Append(node.Describe(rank, scale)).Append('\n');
        if (rank < node.MaxRanks)
            sb.Append(rank > 0 ? "Next rank: " : "Rank 1: ").Append(node.Describe(rank + 1, scale)).Append('\n');
        if (node.MaxRanks > 1 && rank < node.MaxRanks)
            sb.Append("Max rank: ").Append(node.Describe(node.MaxRanks, scale)).Append('\n');
        if (reason != null && rank < node.MaxRanks)
            sb.Append("\n<color=#").Append(ColorUtility.ToHtmlStringRGB(ColorHelper.orange75)).Append('>').Append(reason).Append("</color>");
        return sb.ToString().TrimEnd('\n');
    }

    private void OnBuyClicked(string nodeId)
    {
        var state = DoctrineRuntime.Current;
        if (state == null) return;
        if (state.TryBuy(nodeId, DoctrineRuntime.CurrentEmpireLevelValue, out string reason))
        {
            if (DoctrineCatalog.TryGet(nodeId, out var node))
                Plugin.Debug($"Bought {node.Id} rank {state.GetRank(nodeId)}/{node.MaxRanks}.");
        }
        else
        {
            Notify(reason, ColorHelper.red90);
        }
        Refresh();
    }

    // ---------------------------------------------------------------- helpers

    private RectTransform NewCard(RectTransform parent, string name)
    {
        var card = UiCards.NewChild(name, parent);
        UiCards.MakeCard(card, new RectOffset(10, 10, 8, 10), cardFrameSprite).spacing = 5f;
        return card;
    }

    private static TMP_Text AddMutedLine(RectTransform parent, string text)
    {
        var line = UiCards.AddLabel(parent, text, 12f, ColorHelper.poiTooltipMuted);
        line.textWrappingMode = TextWrappingModes.Normal;
        line.alignment = TextAlignmentOptions.TopLeft;
        return line;
    }

    private static void Notify(string text, Color color)
    {
        if (string.IsNullOrEmpty(text)) return;
        Singleton<NotificationManager>.Instance?.CreateNotification(text).WithColor(color).Show();
    }
}

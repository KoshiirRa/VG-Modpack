using System;
using System.Collections.Generic;
using System.Linq;
using Behaviour.UI.Shared;
using Behaviour.UI.Spacestation.Location.StationWindow;
using CustomOutposts.Recycler;
using Source.Galaxy.POI;
using Source.Item;
using Source.Util;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace CustomOutposts.UI;

/// <summary>
/// Native operations section inside StationOptionsWindow.operationsAnchor for Recycler Outposts:
/// the batch queue, Armory gear and storage pickers, the Shipbreaker Bay (T3+) and opt-in auto-recycle rules.
/// </summary>
public sealed class RecyclerOperationsSection : StationOperationsSection
{
    private enum RecyclerTab
    {
        Queue = 0,
        Gear = 1,
        Storage = 2,
        Shipbreaker = 3,
        AutoRules = 4,
    }

    private const int PageSize = 6;

    private RecyclerTab _activeTab = RecyclerTab.Queue;
    private bool _built;
    private RectTransform _tabBarRoot;
    private RectTransform _contentRoot;
    private TMP_Text _feedbackLine;
    private string _feedbackText = string.Empty;
    private Color _feedbackColor = ColorHelper.greenish;
    private float _liveAccumulator;
    private int _gearPage;
    private int _storagePage;
    private int _shipPage;
    private bool _showRefused;

    public override bool AppliesTo(PlayerStation candidate)
        => RecyclerService.IsRecycler(candidate);

    public override string GetTitle(PlayerStation candidate)
        => "Recycler Operations";

    public override string GetTitleMeta(PlayerStation candidate)
    {
        if (candidate == null || !RecyclerService.IsRecycler(candidate))
            return null;
        if (RecyclerService.IsRaided(candidate))
            return "Raided";

        var cfg = Plugin.RecyclerConfig;
        return $"{RecyclerDefinition.FormatPct(cfg.GetYield(candidate.tier))} Yield | {cfg.GetJobSlots(candidate.tier)} Slots";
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

        _tabBarRoot = MakeRow(rect, "RecyclerTabBar", 6f);
        AddTab("Queue", RecyclerTab.Queue, 80f);
        AddTab("Armory Gear", RecyclerTab.Gear, 110f);
        AddTab("Parts & Salvage", RecyclerTab.Storage, 130f);
        AddTab("Shipbreaker", RecyclerTab.Shipbreaker, 110f);
        AddTab("Auto Rules", RecyclerTab.AutoRules, 100f);

        _feedbackLine = UiCards.AddLabel(rect, string.Empty, 12f, ColorHelper.greenish);
        _feedbackLine.gameObject.SetActive(false);

        _contentRoot = UiCards.NewChild("RecyclerContent", rect);
        var cvlg = _contentRoot.gameObject.AddComponent<VerticalLayoutGroup>();
        cvlg.spacing = 6f;
        cvlg.childControlWidth = true;
        cvlg.childControlHeight = true;
        cvlg.childForceExpandWidth = true;
        cvlg.childForceExpandHeight = false;
    }

    private void AddTab(string label, RecyclerTab tab, float width)
    {
        UiButton.Add(_tabBarRoot, label, () =>
        {
            _activeTab = tab;
            SetFeedback(string.Empty, ColorHelper.greenish);
            Refresh();
        }, ButtonRole.Plain, width, null, null, 28f, 12f);
    }

    protected override void Refresh()
    {
        EnsureUi();
        if (_contentRoot == null || station == null || !RecyclerService.IsRecycler(station))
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

        var cfg = Plugin.RecyclerConfig;
        var state = RecyclerService.GetOrCreateState(station);

        UiCards.AddLabel(
            _contentRoot,
            $"Yield: {RecyclerDefinition.FormatPct(cfg.GetYield(station.tier))}   |   Jobs: {state.Jobs.Count}/{cfg.GetMaxQueuedJobs()} ({cfg.GetJobSlots(station.tier)} running, x{cfg.GetSpeed(station.tier):0.##} speed)   |   Recycled: {state.TotalItemsRecycled}   |   Ships: {state.TotalShipsBroken}   |   Canisters: {state.TotalCanistersProduced}",
            12f,
            ColorHelper.stationCardTitle).fontStyle = FontStyles.Bold;

        switch (_activeTab)
        {
            case RecyclerTab.Gear:
                RenderGearTab();
                break;
            case RecyclerTab.Storage:
                RenderStorageTab();
                break;
            case RecyclerTab.Shipbreaker:
                RenderShipbreakerTab(cfg);
                break;
            case RecyclerTab.AutoRules:
                RenderAutoRulesTab(state);
                break;
            default:
                RenderQueueTab(state, cfg);
                break;
        }
    }

    public override void RefreshLive()
    {
        _liveAccumulator += Time.unscaledDeltaTime;
        if (_liveAccumulator < 2.0f) return;
        _liveAccumulator = 0f;
        // Only the queue changes on its own; the pickers would lose their page on every redraw.
        if (_activeTab == RecyclerTab.Queue && gameObject.activeInHierarchy && station != null && RecyclerService.IsRecycler(station))
        {
            Refresh();
        }
    }

    // ---------------------------------------------------------------------
    // Queue
    // ---------------------------------------------------------------------

    private void RenderQueueTab(RecyclerState state, RecyclerConfig cfg)
    {
        if (RecyclerService.IsRaided(station))
        {
            UiCards.AddLabel(_contentRoot, "Paused: this outpost is being raided.", 12f, ColorHelper.red90);
        }
        else if (state.PausedStorageFull)
        {
            UiCards.AddLabel(_contentRoot, "Waiting for room: output storage (or Crew Reserve, for ships) is full.", 12f, ColorHelper.orange75);
        }

        if (!string.IsNullOrEmpty(state.LastNote))
        {
            UiCards.AddLabel(_contentRoot, state.LastNote, 12f, ColorHelper.panelEmptyText);
        }

        if (RecyclerService.IsPreparingForUninstall)
        {
            UiCards.AddLabel(_contentRoot, "Preparing for uninstall: held items are being returned and no new jobs are taken. Save once the queue is empty, then disable the mod.", 12f, ColorHelper.orange75);
        }
        else if (state.Jobs.Count > 0)
        {
            UiCards.AddLabel(_contentRoot, "Queued items exist only in this mod's save data. Return them all before you remove this outpost or disable CustomOutposts.", 12f, ColorHelper.panelEmptyText);
        }

        if (state.Jobs.Count > 0)
        {
            var drainRow = MakeRow(_contentRoot, "ReturnAllRow", 6f);
            UiButton.Add(drainRow, "Return All Held Items", () =>
            {
                bool ok = RecyclerService.ReturnAllHeld(station, out string msg);
                SetFeedback(msg, ok ? ColorHelper.greenish : ColorHelper.orange75);
                Refresh();
            }, ButtonRole.Plain, 180f, null, null, 26f, 11f);
        }

        if (state.Jobs.Count == 0)
        {
            UiCards.AddLabel(_contentRoot, "Queue is empty. Pick gear, parts, salvage or ships from the other tabs. Refined Materials land in this outpost's storage and export to your nearest depot.", 12f, ColorHelper.panelEmptyText);
            return;
        }

        int slots = cfg.GetJobSlots(station.tier);
        for (int i = 0; i < state.Jobs.Count; i++)
        {
            var job = state.Jobs[i];
            var row = MakeRow(_contentRoot, "Job_" + job.Id, 6f);
            string status;
            if (i >= slots) status = "Waiting";
            else if (job.WaitingForSpace) status = "Waiting for room";
            else status = $"{Mathf.RoundToInt(job.Progress * 100f)}%";

            string kind = job.Class switch
            {
                RecycleClass.Ship => "Ship",
                RecycleClass.Equipment => "Gear",
                RecycleClass.Part => "Parts",
                RecycleClass.Salvage => "Salvage",
                _ => "Item",
            };
            var lbl = UiCards.AddLabel(row, $"[{kind}] {job.Label}{(job.FromAutoRule ? " (auto)" : string.Empty)}  -  {status}", 12f, i < slots ? ColorHelper.offWhite : ColorHelper.boringGrey);
            lbl.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1f;

            string id = job.Id;
            UiButton.Add(row, "Cancel", () =>
            {
                bool ok = RecyclerService.CancelJob(station, id, out string msg);
                SetFeedback(msg, ok ? ColorHelper.greenish : ColorHelper.orange75);
                Refresh();
            }, ButtonRole.Danger, 70f, null, null, 26f, 11f);
        }
    }

    // ---------------------------------------------------------------------
    // Armory gear
    // ---------------------------------------------------------------------

    private void RenderGearTab()
    {
        UiCards.AddLabel(_contentRoot, "Armory equipment (turrets, modules, boosters, defensive turrets). Equipped, favourite and locked items are never recycled.", 12f, ColorHelper.panelEmptyText);
        AddRefusedToggle();

        var candidates = RecyclerService.GetArmoryCandidates(station)
            .Where(c => _showRefused || c.Refusal == RecycleRefusal.None)
            .OrderBy(c => c.Facts.Rarity)
            .ThenBy(c => c.Facts.Level)
            .ThenBy(c => RecyclerService.GetItemName(c.Entry.item), StringComparer.OrdinalIgnoreCase)
            .ToList();
        RenderItemCandidates(candidates, ref _gearPage, p => _gearPage = p, "No recyclable gear in the Armory.");
    }

    // ---------------------------------------------------------------------
    // Parts & salvage in this outpost's storage
    // ---------------------------------------------------------------------

    private void RenderStorageTab()
    {
        UiCards.AddLabel(_contentRoot, "Crafted parts and salvage in this Recycler's storage. Deliver them here by supply route or deposit them while docked.", 12f, ColorHelper.panelEmptyText);
        AddRefusedToggle();

        var candidates = RecyclerService.GetStorageCandidates(station)
            .Where(c => _showRefused || c.Refusal == RecycleRefusal.None)
            .OrderBy(c => c.Facts.Class)
            .ThenBy(c => RecyclerService.GetItemName(c.Entry.item), StringComparer.OrdinalIgnoreCase)
            .ToList();
        RenderItemCandidates(candidates, ref _storagePage, p => _storagePage = p, "No parts or salvage in this outpost's storage.");
    }

    private void RenderItemCandidates(List<RecyclerService.ItemCandidate> candidates, ref int page, Action<int> setPage, string emptyText)
    {
        if (candidates.Count == 0)
        {
            UiCards.AddLabel(_contentRoot, emptyText, 12f, ColorHelper.panelEmptyText);
            return;
        }

        var slice = SlicePage(candidates, ref page, out int totalPages);
        foreach (var cand in slice)
        {
            var entry = cand.Entry;
            var row = MakeRow(_contentRoot, "Cand", 6f);
            string name = RecyclerService.GetItemName(entry.item);
            string countText = entry.count > 1 ? $" x{entry.count}" : string.Empty;
            string detail;
            if (cand.Refusal == RecycleRefusal.None)
            {
                int est = RecyclerService.EstimateCanisters(station, entry.item, Math.Min(entry.count, MaxUnitsFor(cand)));
                detail = $"~{est} canister{(est == 1 ? string.Empty : "s")}";
            }
            else
            {
                detail = RecyclerRules.Describe(cand.Refusal);
            }

            var lbl = UiCards.AddLabel(row, $"{name}{countText}  [{cand.Facts.Rarity}, L{cand.Facts.Level}]  -  {detail}", 12f,
                cand.Refusal == RecycleRefusal.None ? ColorHelper.offWhite : ColorHelper.boringGrey);
            lbl.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1f;

            if (cand.Refusal != RecycleRefusal.None) continue;

            var e = entry;
            if (e.count > 1)
            {
                UiButton.Add(row, "x10", () => DoQueueItem(e, 10), ButtonRole.Plain, 48f, null, null, 26f, 11f);
                UiButton.Add(row, "All", () => DoQueueItem(e, e.count), ButtonRole.Plain, 48f, null, null, 26f, 11f);
            }
            UiButton.Add(row, "Recycle", () => DoQueueItem(e, 1), ButtonRole.Confirm, 80f, null, null, 26f, 11f);
        }

        if (totalPages > 1)
        {
            AddPager(page, totalPages, candidates.Count, setPage);
        }
    }

    private static int MaxUnitsFor(RecyclerService.ItemCandidate cand)
        => cand.Facts.Class == RecycleClass.Equipment ? 1 : Plugin.RecyclerConfig.GetMaxUnitsPerMaterialJob();

    private void DoQueueItem(Source.Item.Inventory.InventoryItem entry, int count)
    {
        bool ok = RecyclerService.QueueItem(station, entry, count, fromAutoRule: false, out string msg);
        SetFeedback(msg, ok ? ColorHelper.greenish : ColorHelper.orange75);
        Refresh();
    }

    // ---------------------------------------------------------------------
    // Shipbreaker Bay
    // ---------------------------------------------------------------------

    private void RenderShipbreakerTab(RecyclerConfig cfg)
    {
        int minTier = cfg.ShipbreakerMinTier.Value;
        if (station.tier < minTier)
        {
            UiCards.AddLabel(_contentRoot, $"The Shipbreaker Bay unlocks at Tier {minTier}.", 12f, ColorHelper.orange75);
            return;
        }

        UiCards.AddLabel(_contentRoot,
            "Break spare hangar ships and captured ships for Refined Materials. Fitted modules return to the Armory intact and hired crew return to the Crew Reserve. " +
            "Your flagship, Personal Fleet, assigned ships, ships with officers or a Ship Captain, and ships with cargo are never touched.",
            12f, ColorHelper.panelEmptyText);
        AddRefusedToggle();

        var candidates = RecyclerService.GetShipCandidates(station)
            .Where(c => _showRefused || c.Refusal == RecycleRefusal.None)
            .OrderBy(c => c.Facts.IsCaptured ? 0 : 1)
            .ThenBy(c => c.Ship.GetShipName(), StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (candidates.Count == 0)
        {
            UiCards.AddLabel(_contentRoot, "No spare or captured ships can be broken right now.", 12f, ColorHelper.panelEmptyText);
            return;
        }

        var slice = SlicePage(candidates, ref _shipPage, out int totalPages);
        foreach (var cand in slice)
        {
            var ship = cand.Ship;
            var row = MakeRow(_contentRoot, "Ship_" + ship.guid, 6f);
            string tag = cand.Facts.IsCaptured ? "Captured" : "Hangar";
            string detail = cand.Refusal == RecycleRefusal.None
                ? $"~{RecyclerService.EstimateHullCanisters(station, ship)} canisters + {ship.equippedItems.Count()} fitted items"
                : RecyclerRules.Describe(cand.Refusal);
            var lbl = UiCards.AddLabel(row, $"[{tag}] {ship.GetShipName()} (L{ship.level})  -  {detail}", 12f,
                cand.Refusal == RecycleRefusal.None ? ColorHelper.offWhite : ColorHelper.boringGrey);
            lbl.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1f;

            if (cand.Refusal != RecycleRefusal.None) continue;
            var s = ship;
            UiButton.Add(row, "Break", () =>
            {
                bool ok = RecyclerService.QueueShip(station, s, out string msg);
                SetFeedback(msg, ok ? ColorHelper.greenish : ColorHelper.orange75);
                Refresh();
            }, ButtonRole.Danger, 70f, null, null, 26f, 11f);
        }

        if (totalPages > 1)
        {
            AddPager(_shipPage, totalPages, candidates.Count, p => _shipPage = p);
        }
    }

    // ---------------------------------------------------------------------
    // Auto-recycle rules (opt-in)
    // ---------------------------------------------------------------------

    private void RenderAutoRulesTab(RecyclerState state)
    {
        UiCards.AddLabel(_contentRoot,
            "Auto-recycle rules are off until you switch them on here. They queue jobs every few seconds and still skip equipped, favourite and locked items.",
            12f, ColorHelper.panelEmptyText);

        // Rule 1: Armory gear
        var gearRow = MakeRow(_contentRoot, "AutoGear", 6f);
        UiButton.Add(gearRow, state.AutoGearEnabled ? "Armory Gear: ON" : "Armory Gear: OFF", () =>
        {
            state.AutoGearEnabled = !state.AutoGearEnabled;
            SetFeedback(state.AutoGearEnabled
                ? $"Armory gear rule on: recycles gear up to {state.AutoGearMaxRarity}{LevelText(state.AutoGearMaxLevel)} with no Aspect installed."
                : "Armory gear rule off.", ColorHelper.greenish);
            Refresh();
        }, state.AutoGearEnabled ? ButtonRole.Confirm : ButtonRole.Plain, 160f, null, null, 28f, 12f);
        var gearLbl = UiCards.AddLabel(gearRow, $"Up to {state.AutoGearMaxRarity}{LevelText(state.AutoGearMaxLevel)}, no Aspect", 12f, ColorHelper.offWhite);
        gearLbl.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1f;
        UiButton.Add(gearRow, "Rarity", () =>
        {
            int next = ((int)state.AutoGearMaxRarity + 1) % 5;
            state.AutoGearMaxRarity = (Rarity)next;
            Refresh();
        }, ButtonRole.Plain, 64f, null, null, 26f, 11f);
        UiButton.Add(gearRow, "Lvl -5", () => { state.AutoGearMaxLevel = Math.Max(0, state.AutoGearMaxLevel - 5); Refresh(); }, ButtonRole.Plain, 56f, null, null, 26f, 11f);
        UiButton.Add(gearRow, "Lvl +5", () => { state.AutoGearMaxLevel = Math.Min(200, state.AutoGearMaxLevel + 5); Refresh(); }, ButtonRole.Plain, 56f, null, null, 26f, 11f);

        // Rule 2: salvage in storage
        var salvageRow = MakeRow(_contentRoot, "AutoSalvage", 6f);
        UiButton.Add(salvageRow, state.AutoSalvageEnabled ? "Salvage: ON" : "Salvage: OFF", () =>
        {
            state.AutoSalvageEnabled = !state.AutoSalvageEnabled;
            SetFeedback(state.AutoSalvageEnabled ? "Salvage rule on: salvage delivered to this outpost is recycled." : "Salvage rule off.", ColorHelper.greenish);
            Refresh();
        }, state.AutoSalvageEnabled ? ButtonRole.Confirm : ButtonRole.Plain, 160f, null, null, 28f, 12f);
        var salvageLbl = UiCards.AddLabel(salvageRow, "All salvage in this outpost's storage", 12f, ColorHelper.offWhite);
        salvageLbl.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1f;

        // Rule 3: surplus crafted parts above a floor
        var partsRow = MakeRow(_contentRoot, "AutoParts", 6f);
        UiButton.Add(partsRow, state.AutoPartsEnabled ? "Surplus Parts: ON" : "Surplus Parts: OFF", () =>
        {
            state.AutoPartsEnabled = !state.AutoPartsEnabled;
            SetFeedback(state.AutoPartsEnabled ? $"Surplus parts rule on: keeps {state.AutoPartsFloor} of each part." : "Surplus parts rule off.", ColorHelper.greenish);
            Refresh();
        }, state.AutoPartsEnabled ? ButtonRole.Confirm : ButtonRole.Plain, 160f, null, null, 28f, 12f);
        var partsLbl = UiCards.AddLabel(partsRow, $"Keep {state.AutoPartsFloor} of each part (station construction parts are always kept)", 12f, ColorHelper.offWhite);
        partsLbl.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1f;
        UiButton.Add(partsRow, "-50", () => { state.AutoPartsFloor = Math.Max(0, state.AutoPartsFloor - 50); Refresh(); }, ButtonRole.Plain, 48f, null, null, 26f, 11f);
        UiButton.Add(partsRow, "+50", () => { state.AutoPartsFloor = Math.Min(100000, state.AutoPartsFloor + 50); Refresh(); }, ButtonRole.Plain, 48f, null, null, 26f, 11f);
    }

    private static string LevelText(int maxLevel) => maxLevel > 0 ? $", level {maxLevel} or lower" : ", any level";

    // ---------------------------------------------------------------------
    // Helpers
    // ---------------------------------------------------------------------

    private void AddRefusedToggle()
    {
        var row = MakeRow(_contentRoot, "RefusedToggle", 6f);
        UiButton.Add(row, _showRefused ? "Showing protected items" : "Show protected items", () =>
        {
            _showRefused = !_showRefused;
            Refresh();
        }, _showRefused ? ButtonRole.Confirm : ButtonRole.Plain, 200f, null, null, 24f, 11f);
    }

    private void AddPager(int page, int totalPages, int totalItems, Action<int> setPage)
    {
        var bar = MakeRow(_contentRoot, "Pager", 6f);
        if (page > 0)
            UiButton.Add(bar, "< Prev", () => { setPage(page - 1); Refresh(); }, ButtonRole.Plain, 70f, null, null, 24f, 11f);
        UiCards.AddLabel(bar, $"Page {page + 1}/{totalPages} ({totalItems})", 11f, ColorHelper.poiTooltipMuted);
        if (page + 1 < totalPages)
            UiButton.Add(bar, "Next >", () => { setPage(page + 1); Refresh(); }, ButtonRole.Plain, 70f, null, null, 24f, 11f);
    }

    private static List<T> SlicePage<T>(List<T> items, ref int pageIndex, out int totalPages)
    {
        totalPages = Math.Max(1, (items.Count + PageSize - 1) / PageSize);
        if (pageIndex < 0) pageIndex = 0;
        if (pageIndex >= totalPages) pageIndex = totalPages - 1;
        return items.Skip(pageIndex * PageSize).Take(PageSize).ToList();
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

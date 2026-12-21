using System.Collections.Generic;
using Behaviour.UI.Spacestation.Location.StationWindow;
using CustomOutposts.Core;
using LightJson;
using Source.Galaxy;
using Source.Galaxy.POI;
using Source.Spacestation;
using Source.UI.Tooltip;
using Source.Util;
using UnityEngine;

namespace CustomOutposts.Recycler;

/// <summary>
/// Declarative definition for the Recycler custom outpost type (enum 103).
/// </summary>
public sealed class RecyclerDefinition : CustomOutpostDefinition
{
    private readonly RecyclerConfig _config;

    public RecyclerDefinition(RecyclerConfig config)
    {
        _config = config;
    }

    public override string Id => RecyclerService.TypeId;
    public override PlayerStationType StationType => RecyclerService.StationType;
    public override PlayerStationType VanillaSaveFallback => PlayerStationType.ConstructionYard;
    public override PlayerStationType IconFallbackType => PlayerStationType.Salvage;

    public override string DisplayName => "Recycler";
    public override string BuildTitle => "Recycler Outpost";
    public override string BuildDescription =>
        "Breaks down unwanted Armory gear, surplus crafted parts and salvage into Refined Materials that export to your Supply Network. " +
        "Yield rises from 40% (T1) to 80% (T5) of recipe or hull value. T3 unlocks the Shipbreaker Bay for spare and captured ships " +
        "(fitted modules return to the Armory intact); T4-T5 can recover Aspects from high-rarity gear. Never touches equipped, " +
        "favourite or locked items or active fleet ships, and grants no Workshop Credit.";

    // Recycling-symbol green (#00A651), deeper than the Crew Barracks mint so the two stay apart.
    public override Color AccentColor => new Color(0f, 0.651f, 0.318f, 1f);
    public override string SignaturePart => "Tungsten Carbide";
    public override int MaxPerSystem => 1;
    public override bool HasDedicatedOperationsSection => true;

    public override float? GetMaterialCapacityAtTier(int tier) => _config.GetStorageM3(tier);

    public override string GetPlacementRefusal(SystemMapData system)
    {
        if (system == null) return null;

        int maxPerSector = _config.MaxRecyclersPerSector.Value;
        if (maxPerSector > 0 && system.sector != null && RecyclerService.CountInSector(system.sector) >= maxPerSector)
        {
            return $"Limit reached: at most {maxPerSector} Recycler Outpost{(maxPerSector == 1 ? string.Empty : "s")} per sector.";
        }

        int maxEmpire = _config.MaxRecyclersEmpireWide.Value;
        if (maxEmpire > 0 && RecyclerService.CountEmpireWide() >= maxEmpire)
        {
            return $"Empire limit reached: at most {maxEmpire} Recycler Outpost{(maxEmpire == 1 ? string.Empty : "s")} empire-wide.";
        }

        return null;
    }

    public override void AddTierChangeRows(List<StationTierChangeRow> rows, int currentTier, int nextTier)
    {
        rows.Add(new StationTierChangeRow
        {
            label = "Material Yield",
            now = FormatPct(_config.GetYield(currentTier)),
            next = FormatPct(_config.GetYield(nextTier))
        });
        rows.Add(new StationTierChangeRow
        {
            label = "Job Slots / Speed",
            now = $"{_config.GetJobSlots(currentTier)} / x{_config.GetSpeed(currentTier):0.##}",
            next = $"{_config.GetJobSlots(nextTier)} / x{_config.GetSpeed(nextTier):0.##}"
        });

        int shipTier = _config.ShipbreakerMinTier.Value;
        if (currentTier < shipTier)
        {
            rows.Add(new StationTierChangeRow
            {
                label = "Shipbreaker Bay",
                now = "Locked",
                next = nextTier >= shipTier ? "Unlocked" : $"Tier {shipTier}"
            });
        }

        float aspectNow = _config.GetAspectChance(currentTier);
        float aspectNext = _config.GetAspectChance(nextTier);
        if (aspectNow > 0f || aspectNext > 0f)
        {
            rows.Add(new StationTierChangeRow
            {
                label = "Aspect Recovery",
                now = aspectNow > 0f ? FormatPct(aspectNow) : "None",
                next = FormatPct(aspectNext)
            });
        }
    }

    public override void AddTooltipRows(PlayerStation station, TooltipCard card)
    {
        if (station == null || card == null) return;

        bool active = RecyclerService.IsActiveRecycler(station);
        var state = RecyclerService.GetOrCreateState(station);
        card.AddRow("Recycler Status", active ? "Active" : "Paused (Raided)", active ? ColorHelper.greenish : ColorHelper.red90);
        card.AddRow("Yield", $"{FormatPct(_config.GetYield(station.tier))} of recipe / hull value", ColorHelper.offWhite);
        card.AddRow("Queue", $"{state.Jobs.Count} job{(state.Jobs.Count == 1 ? string.Empty : "s")} ({_config.GetJobSlots(station.tier)} slots)", ColorHelper.offWhite);
        if (state.PausedStorageFull)
        {
            card.AddRow("Output", "Waiting for storage room", ColorHelper.orange75);
        }
        if (state.AnyAutoRuleEnabled)
        {
            card.AddRow("Auto-Recycle", "On", ColorHelper.greenish);
        }
    }

    public override PlayerStationState? EvaluateStatus(PlayerStation station)
    {
        if (station == null) return null;
        if (RecyclerService.IsRaided(station)) return PlayerStationState.Raided;
        if (station.isUpgrading) return PlayerStationState.Upgrading;

        var state = RecyclerService.GetOrCreateState(station);
        return state.Jobs.Count > 0 ? PlayerStationState.Working : PlayerStationState.Idle;
    }

    public override void OnStationRemoved(PlayerStation station)
    {
        RecyclerService.OnStationRemoved(station);
    }

    public override void WriteCustomData(PlayerStation station, JsonObject data)
    {
        if (station == null || data == null) return;
        data[RecyclerState.JsonKey] = RecyclerService.GetOrCreateState(station).ToJson();
    }

    public override void ReadCustomData(PlayerStation station, JsonObject data)
    {
        if (station == null || data == null) return;
        if (data[RecyclerState.JsonKey].IsJsonObject)
        {
            RecyclerService.SetLoadedStateForSession(
                Source.Player.GamePlayer.current,
                station.guid,
                RecyclerState.FromJson(data[RecyclerState.JsonKey].AsJsonObject));
        }
    }

    public static string FormatPct(float fraction) => $"{Mathf.RoundToInt(fraction * 100f)}%";
}

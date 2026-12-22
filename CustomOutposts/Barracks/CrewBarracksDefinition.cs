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

namespace CustomOutposts.Barracks;

public sealed class CrewBarracksDefinition : CustomOutpostDefinition
{
    private readonly CrewBarracksConfig _config;

    public CrewBarracksDefinition(CrewBarracksConfig config)
    {
        _config = config;
    }

    public override string Id => CrewBarracksService.TypeId;
    public override PlayerStationType StationType => CrewBarracksService.StationType;
    public override PlayerStationType VanillaSaveFallback => PlayerStationType.ConstructionYard;
    public override PlayerStationType IconFallbackType => PlayerStationType.Recruitment;

    public override string DisplayName => "Crew Barracks";
    public override string BuildTitle => "Crew Barracks";
    public override string BuildDescription =>
        "A dedicated non-officer crew recruitment & reserve hub. Expands your Crew Reserve capacity, " +
        "passively recruits Gunners, Marines, Miners, Salvagers, Pilots, and Deckhands toward your target stockpile at a tier discount, " +
        "provides a remote bulk hiring hall accessible from anywhere, and optionally auto-replenishes lost fleet crew from Reserve.";

    public override Color AccentColor => new Color(0.32f, 0.85f, 0.58f, 1f);
    public override string SignaturePart => "Bulkhead";
    public override int MaxPerSystem => 1;
    public override bool HasDedicatedOperationsSection => true;

    public override float? GetMaterialCapacityAtTier(int tier) => _config.GetStorageM3(tier);

    public override string GetPlacementRefusal(SystemMapData system)
    {
        if (system == null) return null;

        int maxPerSector = _config.MaxBarracksPerSector.Value;
        if (maxPerSector > 0 && system.sector != null &&
            CrewBarracksService.CountBarracksInSector(system.sector) >= maxPerSector)
        {
            return $"Limit reached: at most {maxPerSector} Crew Barracks per sector.";
        }

        int maxEmpire = _config.MaxBarracksEmpireWide.Value;
        if (maxEmpire > 0 && CrewBarracksService.CountBarracksEmpireWide() >= maxEmpire)
        {
            return $"Empire limit reached: at most {maxEmpire} Crew Barracks empire-wide.";
        }

        return null;
    }

    public override void AddTierChangeRows(List<StationTierChangeRow> rows, int currentTier, int nextTier)
    {
        rows.Add(new StationTierChangeRow
        {
            label = "Crew Reserve Cap",
            now = $"+{_config.GetReserveCapBonus(currentTier)}",
            next = $"+{_config.GetReserveCapBonus(nextTier)}"
        });
        rows.Add(new StationTierChangeRow
        {
            label = "Hiring Discount",
            now = $"{Mathf.RoundToInt(_config.GetHireDiscount(currentTier) * 100f)}%",
            next = $"{Mathf.RoundToInt(_config.GetHireDiscount(nextTier) * 100f)}%"
        });
        rows.Add(new StationTierChangeRow
        {
            label = "Recruit Cadence",
            now = $"{_config.GetRecruitBatch(currentTier)} / {GameMath.FormatTime((int)_config.GetRecruitIntervalSec(currentTier))}",
            next = $"{_config.GetRecruitBatch(nextTier)} / {GameMath.FormatTime((int)_config.GetRecruitIntervalSec(nextTier))}"
        });
    }

    public override void AddTooltipRows(PlayerStation station, TooltipCard card)
    {
        if (station == null || card == null) return;

        bool active = CrewBarracksService.IsActiveBarracks(station);
        var state = CrewBarracksService.GetOrCreateState(station);
        int capBonus = _config.GetReserveCapBonus(station.tier);
        int discPct = Mathf.RoundToInt(_config.GetHireDiscount(station.tier) * 100f);

        card.AddRow("Barracks Status", active ? "Active" : "Paused (Raided)", active ? ColorHelper.greenish : ColorHelper.red90);
        card.AddRow("Reserve Cap Bonus", $"+{capBonus} Crew ({discPct}% hire discount)", ColorHelper.offWhite);

        if (state.PausedLowCredits)
        {
            card.AddRow("Recruitment", "Paused (Low Credits)", ColorHelper.orange75);
        }
        else if (state.PausedReserveFull)
        {
            card.AddRow("Recruitment", "Reserve Full", ColorHelper.boringGrey);
        }
        else if (state.PassiveEnabled)
        {
            card.AddRow("Recruitment", $"Active ({state.TotalRecruited} hired)", ColorHelper.greenish);
        }
    }

    public override PlayerStationState? EvaluateStatus(PlayerStation station)
    {
        if (station == null) return null;
        if (CrewBarracksService.IsRaided(station)) return PlayerStationState.Raided;
        if (station.isUpgrading) return PlayerStationState.Upgrading;

        var state = CrewBarracksService.GetOrCreateState(station);
        if (state.PassiveEnabled || state.AutoReplenishEnabled)
        {
            return PlayerStationState.Working;
        }
        return PlayerStationState.Idle;
    }

    public override void OnStationRemoved(PlayerStation station)
    {
        CrewBarracksService.RemoveState(station);
    }

    public override void WriteCustomData(PlayerStation station, JsonObject data)
    {
        if (station == null || data == null) return;
        var state = CrewBarracksService.GetOrCreateState(station);
        data[CrewBarracksState.JsonKey] = state.ToJson();
    }

    public override void ReadCustomData(PlayerStation station, JsonObject data)
    {
        if (station == null || data == null) return;
        if (data[CrewBarracksState.JsonKey].IsJsonObject)
        {
            CrewBarracksService.SetLoadedStateForSession(
                Source.Player.GamePlayer.current,
                station.guid,
                CrewBarracksState.FromJson(data[CrewBarracksState.JsonKey].AsJsonObject));
        }
    }
}

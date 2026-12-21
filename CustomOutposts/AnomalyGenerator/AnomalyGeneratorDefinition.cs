using System.Collections.Generic;
using Behaviour.UI.Spacestation.Location.StationWindow;
using CustomOutposts.Core;
using LightJson;
using Source.Galaxy;
using Source.Galaxy.POI;
using Source.Player;
using Source.UI.Tooltip;
using Source.Util;
using UnityEngine;

namespace CustomOutposts.AnomalyGenerator;

/// <summary>
/// Declarative definition for the Anomaly Generator custom outpost type (enum 104, id "anomaly_generator").
/// </summary>
public sealed class AnomalyGeneratorDefinition : CustomOutpostDefinition
{
    public const string LeasingRefusal =
        "Anomaly Generators cannot be built in allied leased systems (the host faction will not allow artificial Rifts in its space).";

    private readonly AnomalyGeneratorConfig _config;

    public AnomalyGeneratorDefinition(AnomalyGeneratorConfig config)
    {
        _config = config;
    }

    public override string Id => AnomalyGeneratorService.TypeId;
    public override PlayerStationType StationType => AnomalyGeneratorService.StationType;
    public override PlayerStationType VanillaSaveFallback => PlayerStationType.ConstructionYard;
    public override PlayerStationType IconFallbackType => PlayerStationType.Trading;
    public override string CustomIconKey => PoiIconKeys.JumpGate;

    public override string DisplayName => "Anomaly Generator";
    public override string BuildTitle => "Anomaly Generator Outpost";
    public override string BuildDescription =>
        "Tears open artificial Rift Sites in this system on demand, paid for with credits and station parts from the outpost's " +
        "storage or connected Depots. T1 opens a random combat, mining or salvage Rift; T2+ lets you choose the type, with larger " +
        "Rifts, longer collapse times and shorter cooldowns as it upgrades. T4-T5 can also open an Expedition Wormhole. " +
        "Rifts match the system level, with an optional level boost from T3. One Rift Site at a time (plus one Wormhole at T4-T5). " +
        "Needs a level 40+ system; cannot be built in allied leased space.";

    // Rift violet, distinct from the Academy, Barracks and Depot accents.
    public override Color AccentColor => new Color(0.62f, 0.36f, 0.95f, 1f);
    public override string SignaturePart => "Signal Array";
    public override int MaxPerSystem => 1;
    public override bool HasDedicatedOperationsSection => true;

    public override float? GetMaterialCapacityAtTier(int tier) => _config.GetStorageM3(tier);

    public override string GetPlacementRefusal(SystemMapData system)
    {
        if (system == null) return null;

        if (AnomalyGeneratorRules.IsRiftLevelTooLow(system.level))
        {
            return $"Rift Sites only form in systems of level {AnomalyGeneratorRules.RiftOpenLevel} or higher (this system is level {system.level}).";
        }

        int maxPerSector = _config.MaxPerSector.Value;
        if (maxPerSector > 0 && system.sector != null && AnomalyGeneratorService.CountInSector(system.sector) >= maxPerSector)
        {
            return $"Limit reached: at most {maxPerSector} Anomaly Generator{(maxPerSector == 1 ? string.Empty : "s")} per sector.";
        }

        int maxEmpire = _config.MaxEmpireWide.Value;
        if (maxEmpire > 0 && AnomalyGeneratorService.CountEmpireWide() >= maxEmpire)
        {
            return $"Empire limit reached: at most {maxEmpire} Anomaly Generator{(maxEmpire == 1 ? string.Empty : "s")} empire-wide.";
        }

        return null;
    }

    public override void AddTierChangeRows(List<StationTierChangeRow> rows, int currentTier, int nextTier)
    {
        int chooseTier = _config.GetChooseTypeMinTier();
        rows.Add(new StationTierChangeRow
        {
            label = "Rift Type",
            now = currentTier >= chooseTier ? "Choose" : "Random",
            next = nextTier >= chooseTier ? "Choose" : "Random"
        });
        rows.Add(new StationTierChangeRow
        {
            label = "Minimum Rift Size",
            now = FormatSizeFloor(currentTier),
            next = FormatSizeFloor(nextTier)
        });
        rows.Add(new StationTierChangeRow
        {
            label = "Collapse / Cooldown",
            now = $"{_config.GetRiftCollapseMinutes(currentTier):0}m / {_config.GetRiftCooldownMinutes(currentTier):0}m",
            next = $"{_config.GetRiftCollapseMinutes(nextTier):0}m / {_config.GetRiftCooldownMinutes(nextTier):0}m"
        });

        int boostNow = _config.GetLevelBoost(currentTier);
        int boostNext = _config.GetLevelBoost(nextTier);
        if (boostNow > 0 || boostNext > 0)
        {
            rows.Add(new StationTierChangeRow
            {
                label = "Level Boost",
                now = boostNow > 0 ? $"+{boostNow}" : "None",
                next = boostNext > 0 ? $"+{boostNext}" : "None"
            });
        }

        int wormholeTier = _config.GetWormholeMinTier();
        if (currentTier < wormholeTier || nextTier >= wormholeTier)
        {
            rows.Add(new StationTierChangeRow
            {
                label = "Expedition Wormhole",
                now = currentTier >= wormholeTier ? "Available" : "Locked",
                next = nextTier >= wormholeTier ? "Available" : $"Tier {wormholeTier}"
            });
        }
    }

    public override void AddTooltipRows(PlayerStation station, TooltipCard card)
    {
        if (station == null || card == null) return;

        bool active = AnomalyGeneratorService.IsActiveGenerator(station);
        card.AddRow("Generator Status", active ? "Active" : "Paused (Raided)", active ? ColorHelper.greenish : ColorHelper.red90);

        double now = GamePlayer.current?.elapsedTime ?? 0.0;
        var rift = AnomalyGeneratorService.FindRift(station);
        if (rift != null)
        {
            var tag = AnomalyGeneratorService.GetTag(rift);
            string left = tag != null ? AnomalyGeneratorService.FormatSeconds(tag.CollapseAt - now) : "?";
            card.AddRow("Rift Site", $"Open (level {rift.level}, collapses in {left})", ColorHelper.greenish);
        }
        else
        {
            var state = AnomalyGeneratorService.GetOrCreateState(station);
            card.AddRow("Rift Site", now < state.RiftCooldownUntil
                ? $"Recharging ({AnomalyGeneratorService.FormatSeconds(state.RiftCooldownUntil - now)})"
                : "Ready", ColorHelper.offWhite);
        }

        if (AnomalyGeneratorRules.CanOpenWormhole(station.tier, _config.GetWormholeMinTier()))
        {
            var wormhole = AnomalyGeneratorService.FindWormhole(station);
            card.AddRow("Expedition Wormhole", wormhole != null ? $"Open (level {wormhole.ExpeditionLevel})" : "Closed", ColorHelper.offWhite);
        }
    }

    public override PlayerStationState? EvaluateStatus(PlayerStation station)
    {
        if (station == null) return null;
        if (AnomalyGeneratorService.IsRaided(station)) return PlayerStationState.Raided;
        if (station.isUpgrading) return PlayerStationState.Upgrading;

        bool anyOpen = AnomalyGeneratorService.FindRift(station) != null || AnomalyGeneratorService.FindWormhole(station) != null;
        return anyOpen ? PlayerStationState.Working : PlayerStationState.Idle;
    }

    public override void OnStationRemoved(PlayerStation station)
    {
        AnomalyGeneratorService.OnStationRemoved(station);
    }

    public override IEnumerable<KeyValuePair<string, string>> GetLocalizationEntries()
    {
        yield return new KeyValuePair<string, string>("AutopilotStatCreditsSpent" + AnomalyGeneratorService.CreditCategory, "Spent on Rift Generation");
    }

    public override void WriteCustomData(PlayerStation station, JsonObject data)
    {
        if (station == null || data == null) return;
        data[AnomalyGeneratorState.JsonKey] = AnomalyGeneratorService.GetOrCreateState(station).ToJson();
    }

    public override void ReadCustomData(PlayerStation station, JsonObject data)
    {
        if (station == null || data == null) return;
        if (data[AnomalyGeneratorState.JsonKey].IsJsonObject)
        {
            AnomalyGeneratorService.SetLoadedStateForSession(
                GamePlayer.current,
                station.guid,
                AnomalyGeneratorState.FromJson(data[AnomalyGeneratorState.JsonKey].AsJsonObject));
        }
    }

    private string FormatSizeFloor(int tier)
    {
        int ships = _config.GetRiftMinShips(tier);
        int size = _config.GetRiftMinSize(tier);
        if (ships <= 1 && size <= 1) return "Game roll";
        return $"{ships} ships / Size {size}";
    }
}

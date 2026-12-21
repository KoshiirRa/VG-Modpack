using System.Collections.Generic;
using System.Linq;
using Behaviour.UI.Spacestation.Location.StationWindow;
using CustomOutposts.Core;
using LightJson;
using Source.Galaxy;
using Source.Galaxy.POI;
using Source.Player;
using Source.UI.Tooltip;
using Source.Util;
using UnityEngine;

namespace CustomOutposts.JumpGates;

/// <summary>
/// Declarative definition for the Jump Gate Outpost custom outpost type (enum 105, id "jump_gate").
/// </summary>
public sealed class JumpGateDefinition : CustomOutpostDefinition
{
    private readonly JumpGateConfig _config;

    public JumpGateDefinition(JumpGateConfig config)
    {
        _config = config;
    }

    public override string Id => JumpGateService.TypeId;
    public override PlayerStationType StationType => JumpGateService.StationType;
    public override PlayerStationType VanillaSaveFallback => PlayerStationType.ConstructionYard;
    public override PlayerStationType IconFallbackType => PlayerStationType.Trading;
    public override string CustomIconKey => PoiIconKeys.JumpGate;

    public override string DisplayName => "Jump Gate";
    public override string BuildTitle => "Jump Gate Outpost";
    public override string BuildDescription =>
        "Builds a subspace jump gate linked to another of your Jump Gate Outposts. Your ships, wingmen, personal ships, " +
        "trade and supply convoys, Empire fleets and allied ships can jump between linked gates; neutral and hostile NPC " +
        "traffic cannot. T1-T3 hold one link, T4 two and T5 three. Range grows from the same sector at T1 to the whole " +
        "galaxy at T5. Links can be made or broken at any time from the Station Window; a raided gate locks until the raid ends.";

    // Subspace teal, distinct from the Academy, Barracks, Depot, Recycler and Anomaly Generator accents.
    public override Color AccentColor => new Color(0.22f, 0.78f, 0.86f, 1f);
    public override string SignaturePart => "Conduit Cell";
    public override int MaxPerSystem => 1;
    public override bool HasDedicatedOperationsSection => true;

    public override float? GetMaterialCapacityAtTier(int tier) => _config.GetStorageM3(tier);

    public override string GetPlacementRefusal(SystemMapData system)
    {
        if (system == null) return null;

        int maxPerSector = _config.MaxPerSector.Value;
        if (maxPerSector > 0 && system.sector != null && JumpGateService.CountInSector(system.sector) >= maxPerSector)
        {
            return $"Limit reached: at most {maxPerSector} Jump Gate Outpost{(maxPerSector == 1 ? string.Empty : "s")} per sector.";
        }

        int maxEmpire = _config.MaxEmpireWide.Value;
        if (maxEmpire > 0 && JumpGateService.CountEmpireWide() >= maxEmpire)
        {
            return $"Empire limit reached: at most {maxEmpire} Jump Gate Outpost{(maxEmpire == 1 ? string.Empty : "s")} empire-wide.";
        }

        return null;
    }

    public override void AddTierChangeRows(List<StationTierChangeRow> rows, int currentTier, int nextTier)
    {
        rows.Add(new StationTierChangeRow
        {
            label = "Links",
            now = _config.GetMaxLinks(currentTier).ToString(),
            next = _config.GetMaxLinks(nextTier).ToString()
        });
        rows.Add(new StationTierChangeRow
        {
            label = "Link Range",
            now = JumpGateRules.DescribeRange(_config.GetRangeHops(currentTier)),
            next = JumpGateRules.DescribeRange(_config.GetRangeHops(nextTier))
        });
        rows.Add(new StationTierChangeRow
        {
            label = "Link Cost",
            now = GameMath.FormatNumber(_config.GetLinkCredits(currentTier)) + " cr",
            next = GameMath.FormatNumber(_config.GetLinkCredits(nextTier)) + " cr"
        });
    }

    public override void AddTooltipRows(PlayerStation station, TooltipCard card)
    {
        if (station == null || card == null) return;

        bool active = JumpGateService.IsActive(station);
        card.AddRow("Gate Status", active ? "Active" : "Locked (Raided)", active ? ColorHelper.greenish : ColorHelper.red90);

        var state = JumpGateService.GetOrCreateState(station);
        int max = _config.GetMaxLinks(station.tier);
        card.AddRow("Links", $"{state.LinkCount} / {max}", ColorHelper.offWhite);
        foreach (var link in state.Links)
        {
            var partner = JumpGateService.FindStation(link.PartnerStationGuid);
            card.AddRow("Linked to", partner?.system?.name ?? "?", ColorHelper.offWhite);
        }
        card.AddRow("Range", JumpGateRules.DescribeRange(_config.GetRangeHops(station.tier)), ColorHelper.offWhite);
    }

    public override PlayerStationState? EvaluateStatus(PlayerStation station)
    {
        if (station == null) return null;
        if (JumpGateService.IsRaided(station)) return PlayerStationState.Raided;
        if (station.isUpgrading) return PlayerStationState.Upgrading;
        return JumpGateService.GetOrCreateState(station).LinkCount > 0 ? PlayerStationState.Working : PlayerStationState.Idle;
    }

    public override void OnStationRemoved(PlayerStation station)
    {
        JumpGateService.OnStationRemoved(station);
    }

    public override IEnumerable<KeyValuePair<string, string>> GetLocalizationEntries()
    {
        yield return new KeyValuePair<string, string>("AutopilotStatCreditsSpent" + JumpGateService.CreditCategory, "Spent on Jump Gate Links");
    }

    public override void WriteCustomData(PlayerStation station, JsonObject data)
    {
        if (station == null || data == null) return;
        data[JumpGateState.JsonKey] = JumpGateService.GetOrCreateState(station).ToJson();
    }

    public override void ReadCustomData(PlayerStation station, JsonObject data)
    {
        if (station == null || data == null) return;
        if (data[JumpGateState.JsonKey].IsJsonObject)
        {
            JumpGateService.SetLoadedStateForSession(
                GamePlayer.current,
                station.guid,
                JumpGateState.FromJson(data[JumpGateState.JsonKey].AsJsonObject));
        }
    }
}

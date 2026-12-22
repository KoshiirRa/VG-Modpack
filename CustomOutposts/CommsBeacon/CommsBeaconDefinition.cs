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

namespace CustomOutposts.CommsBeacon;

/// <summary>
/// Declarative definition for the Comms Beacon Outpost custom outpost type (enum 106, id "comms_beacon").
/// </summary>
public sealed class CommsBeaconDefinition : CustomOutpostDefinition
{
    private readonly CommsBeaconConfig _config;

    public CommsBeaconDefinition(CommsBeaconConfig config)
    {
        _config = config;
    }

    public override string Id => CommsBeaconService.TypeId;
    public override PlayerStationType StationType => CommsBeaconService.StationType;
    public override PlayerStationType VanillaSaveFallback => PlayerStationType.ConstructionYard;
    public override PlayerStationType IconFallbackType => PlayerStationType.Trading;
    public override string CustomIconKey => PoiIconKeys.Transponder;

    public override string DisplayName => "Comms Beacon";
    public override string BuildTitle => "Comms Beacon Outpost";
    public override string BuildDescription =>
        "A subspace broadcast array. Broadcasts one channel at T1-T3 and two at T4-T5, across its home sector " +
        "(+1 neighbouring sector at T4, +2 at T5): Early Warning (stronger station defence, slower hull loss in sieges " +
        "and raids, attack alerts), Trade (extra Trade Bay income), Propaganda (weaker attackers, reputation with " +
        "non-hostile factions) or Fleet Telemetry (stronger Empire fleets). Beacons do not stack; the highest tier " +
        "on each channel counts. Change channels at any time from the Station Window.";

    // Signal amber, distinct from the Academy, Barracks, Depot, Recycler, Anomaly Generator and Jump Gate accents.
    public override Color AccentColor => new Color(1f, 0.72f, 0.25f, 1f);
    public override string SignaturePart => "Signal Array";
    public override int MaxPerSystem => 1;
    public override bool HasDedicatedOperationsSection => true;

    public override float? GetMaterialCapacityAtTier(int tier) => _config.GetStorageM3(tier);

    public override string GetPlacementRefusal(SystemMapData system)
    {
        if (system == null) return null;

        int maxPerSector = _config.MaxPerSector.Value;
        if (maxPerSector > 0 && system.sector != null && CommsBeaconService.CountInSector(system.sector) >= maxPerSector)
        {
            return $"Limit reached: at most {maxPerSector} Comms Beacon Outpost{(maxPerSector == 1 ? string.Empty : "s")} per sector.";
        }

        int maxEmpire = _config.MaxEmpireWide.Value;
        if (maxEmpire > 0 && CommsBeaconService.CountEmpireWide() >= maxEmpire)
        {
            return $"Empire limit reached: at most {maxEmpire} Comms Beacon Outpost{(maxEmpire == 1 ? string.Empty : "s")} empire-wide.";
        }

        return null;
    }

    public override void AddTierChangeRows(List<StationTierChangeRow> rows, int currentTier, int nextTier)
    {
        rows.Add(Row("Channels", _config.GetMaxChannels(currentTier).ToString(), _config.GetMaxChannels(nextTier).ToString()));
        rows.Add(Row("Broadcast Range",
            CommsBeaconRules.DescribeRange(_config.GetRangeHops(currentTier)),
            CommsBeaconRules.DescribeRange(_config.GetRangeHops(nextTier))));
        rows.Add(Row("Early Warning Firepower",
            CommsBeaconRules.FormatPct(_config.GetEarlyWarningFirepowerPct(currentTier)),
            CommsBeaconRules.FormatPct(_config.GetEarlyWarningFirepowerPct(nextTier))));
        rows.Add(Row("Early Warning Hull Hold",
            CommsBeaconRules.FormatPct(_config.GetEarlyWarningDrainSlowPct(currentTier)),
            CommsBeaconRules.FormatPct(_config.GetEarlyWarningDrainSlowPct(nextTier))));
        rows.Add(Row("Trade Income",
            CommsBeaconRules.FormatPct(_config.GetTradeRevenuePct(currentTier)),
            CommsBeaconRules.FormatPct(_config.GetTradeRevenuePct(nextTier))));
        rows.Add(Row("Propaganda",
            $"-{_config.GetPropagandaAttackerPct(currentTier):0.#}%, +{_config.GetPropagandaReputation(currentTier)} rep/h",
            $"-{_config.GetPropagandaAttackerPct(nextTier):0.#}%, +{_config.GetPropagandaReputation(nextTier)} rep/h"));
        rows.Add(Row("Fleet Telemetry",
            CommsBeaconRules.FormatPct(_config.GetTelemetryFleetPct(currentTier)),
            CommsBeaconRules.FormatPct(_config.GetTelemetryFleetPct(nextTier))));
    }

    private static StationTierChangeRow Row(string label, string now, string next)
        => new StationTierChangeRow { label = label, now = now, next = next };

    public override void AddTooltipRows(PlayerStation station, TooltipCard card)
    {
        if (station == null || card == null) return;

        bool active = CommsBeaconService.IsActive(station);
        string status = active ? "Broadcasting"
            : CommsBeaconService.IsRaided(station) ? "Silent (Raided)"
            : CommsBeaconService.IsLeaseSuspended(station) ? "Silent (Lease suspended)"
            : "Silent";
        card.AddRow("Beacon Status", status, active ? ColorHelper.greenish : ColorHelper.red90);

        var channels = CommsBeaconService.GetEffectiveChannels(station);
        string text = channels.Count == 0 ? "None" : string.Join(", ", channels.Select(CommsBeaconRules.DisplayName));
        card.AddRow("Channels", $"{text} ({channels.Count} / {_config.GetMaxChannels(station.tier)})", ColorHelper.offWhite);
        card.AddRow("Range", CommsBeaconRules.DescribeRange(_config.GetRangeHops(station.tier)), ColorHelper.offWhite);
    }

    public override PlayerStationState? EvaluateStatus(PlayerStation station)
    {
        if (station == null) return null;
        if (CommsBeaconService.IsRaided(station)) return PlayerStationState.Raided;
        if (station.isUpgrading) return PlayerStationState.Upgrading;
        return CommsBeaconService.IsActive(station) && CommsBeaconService.GetEffectiveChannels(station).Count > 0
            ? PlayerStationState.Working
            : PlayerStationState.Idle;
    }

    public override void OnStationRemoved(PlayerStation station)
    {
        CommsBeaconService.OnStationRemoved(station);
    }

    public override IEnumerable<KeyValuePair<string, string>> GetLocalizationEntries()
    {
        yield return new KeyValuePair<string, string>(CommsBeaconService.AlertAttackKey,
            "Comms Beacon early warning: {0} ({1}) is on its way to attack #{2}#, arriving in about {3}.");
        yield return new KeyValuePair<string, string>(CommsBeaconService.AlertRaidKey,
            "Comms Beacon early warning: {0} ({1}) is on its way to raid {3} in #{2}#, arriving in about {4}.");
    }

    public override void WriteCustomData(PlayerStation station, JsonObject data)
    {
        if (station == null || data == null) return;
        data[CommsBeaconState.JsonKey] = CommsBeaconService.GetOrCreateState(station).ToJson();
    }

    public override void ReadCustomData(PlayerStation station, JsonObject data)
    {
        if (station == null || data == null) return;
        if (data[CommsBeaconState.JsonKey].IsJsonObject)
        {
            CommsBeaconService.SetLoadedStateForSession(
                GamePlayer.current,
                station.guid,
                CommsBeaconState.FromJson(data[CommsBeaconState.JsonKey].AsJsonObject));
        }
    }
}

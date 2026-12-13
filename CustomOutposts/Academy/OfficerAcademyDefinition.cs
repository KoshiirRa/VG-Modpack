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

namespace CustomOutposts.Academy;

/// <summary>
/// Declarative definition for the Officer Academy custom outpost type (enum 101).
/// </summary>
public sealed class OfficerAcademyDefinition : CustomOutpostDefinition
{
    private readonly OfficerAcademyConfig _config;

    public OfficerAcademyDefinition(OfficerAcademyConfig config)
    {
        _config = config;
    }

    public override string Id => OfficerAcademyService.TypeId;
    public override PlayerStationType StationType => OfficerAcademyService.StationType;
    public override PlayerStationType VanillaSaveFallback => PlayerStationType.ConstructionYard;
    public override PlayerStationType IconFallbackType => PlayerStationType.Recruitment;

    public override string DisplayName => "Officer Academy";
    public override string BuildTitle => "Officer Academy";
    public override string BuildDescription =>
        "A dedicated Officer & Ship Captain training facility. Expands your Officer Roster and Ship Captain caps, " +
        "passively trains unassigned personnel in bench slots, scouts hireable officer candidates with Profession Focus (T2+), " +
        "reduces Ship Captain promotion costs, and unlocks timed Skill Retraining (T2+), Captain Tree Retraining (T3+), " +
        "and Ship Captain Implant Upgrades (T4/T5).";

    public override Color AccentColor => new Color(0.45f, 0.78f, 1f, 1f);
    public override string SignaturePart => "Computing Unit";
    public override int MaxPerSystem => 1;
    public override bool HasDedicatedOperationsSection => true;

    public override float? GetMaterialCapacityAtTier(int tier) => _config.GetStorageM3(tier);

    public override string GetPlacementRefusal(SystemMapData system)
    {
        if (system == null) return null;

        int maxPerSector = _config.MaxAcademiesPerSector.Value;
        if (maxPerSector > 0 && system.sector != null &&
            OfficerAcademyService.CountAcademiesInSector(system.sector) >= maxPerSector)
        {
            return $"Limit reached: at most {maxPerSector} Officer {(maxPerSector == 1 ? "Academy" : "Academies")} per sector.";
        }

        int maxEmpire = _config.MaxAcademiesEmpireWide.Value;
        if (maxEmpire > 0 && OfficerAcademyService.CountAcademiesEmpireWide() >= maxEmpire)
        {
            return $"Empire limit reached: at most {maxEmpire} Officer {(maxEmpire == 1 ? "Academy" : "Academies")} empire-wide.";
        }

        return null;
    }

    public override void AddTierChangeRows(List<StationTierChangeRow> rows, int currentTier, int nextTier)
    {
        AddIntRow(rows, "Officer Roster Cap", _config.GetOfficerCapBonus(currentTier), _config.GetOfficerCapBonus(nextTier), "+");
        AddIntRow(rows, "Ship Captain Cap", _config.GetCaptainCapBonus(currentTier), _config.GetCaptainCapBonus(nextTier), "+");
        AddIntRow(rows, "Bench Training Slots", _config.GetTrainingSlots(currentTier), _config.GetTrainingSlots(nextTier));
        AddIntRow(rows, "Bench XP / Min", Mathf.RoundToInt(_config.GetTrainingXpPerMin(currentTier)), Mathf.RoundToInt(_config.GetTrainingXpPerMin(nextTier)));
        AddIntRow(rows, "Headhunt Slots", _config.GetHeadhuntSlots(currentTier), _config.GetHeadhuntSlots(nextTier));

        int curDisc = Mathf.RoundToInt(_config.GetPromoteDiscount(currentTier) * 100f);
        int nxtDisc = Mathf.RoundToInt(_config.GetPromoteDiscount(nextTier) * 100f);
        if (curDisc != nxtDisc)
        {
            rows.Add(new StationTierChangeRow
            {
                label = "Captain Promo Discount",
                now = $"{curDisc}%",
                next = $"{nxtDisc}%"
            });
        }

        string unlock = nextTier switch
        {
            2 => "Profession Focus + Skill Retraining",
            3 => "Captain Tree Retraining",
            4 => "Captain Implant Upgrade (Exotic)",
            5 => "Captain Implant Upgrade (Legendary)",
            _ => null
        };
        if (!string.IsNullOrEmpty(unlock))
        {
            rows.Add(new StationTierChangeRow
            {
                label = "New Academy Service",
                now = "Locked",
                next = unlock
            });
        }
    }

    public override void AddTooltipRows(PlayerStation station, TooltipCard card)
    {
        if (station == null || card == null) return;

        bool active = OfficerAcademyService.IsActiveAcademy(station);
        card.AddRow(
            "Academy Status",
            active ? "Active" : "Paused (Raided)",
            active ? ColorHelper.greenish : ColorHelper.red90);

        int offCap = _config.GetOfficerCapBonus(station.tier);
        int capCap = _config.GetCaptainCapBonus(station.tier);
        card.AddRow("Cap Expansion", $"+{offCap} Officers / +{capCap} Captains", null);

        var state = OfficerAcademyService.GetOrCreateState(station);
        int maxSlots = _config.GetTrainingSlots(station.tier);
        card.AddRow("Bench Training", $"{state.TrainingOfficerGuids.Count}/{maxSlots} slots", null);

        if (state.ActiveRetrainingJob != null)
        {
            string kind = state.ActiveRetrainingJob.Kind == RetrainingJobKind.CaptainTreeRetrain
                ? "Captain Tree"
                : "Skill Reroll";
            card.AddRow("Retraining Job", $"{kind} ({OfficerAcademyService.FormatSeconds(state.ActiveRetrainingJob.RemainingSeconds)})", AccentColor);
        }
    }

    public override PlayerStationState? EvaluateStatus(PlayerStation station)
    {
        if (OfficerAcademyService.IsRaided(station))
            return PlayerStationState.Raided;
        if (station.isUpgrading)
            return PlayerStationState.Upgrading;

        var state = OfficerAcademyService.GetOrCreateState(station);
        if (state.TrainingOfficerGuids.Count > 0 || state.ActiveRetrainingJob != null || state.Candidates.Count > 0)
            return PlayerStationState.Working;

        return PlayerStationState.Idle;
    }

    public override void WriteCustomData(PlayerStation station, JsonObject data)
    {
        OfficerAcademyService.WriteStateToJson(station, data);
    }

    public override void ReadCustomData(PlayerStation station, JsonObject data)
    {
        OfficerAcademyService.ReadStateFromJson(station, data);
    }

    public override void OnStationRemoved(PlayerStation station)
    {
        if (station != null)
        {
            OfficerAcademyService.RemoveState(station.guid);
        }
    }

    private static void AddIntRow(List<StationTierChangeRow> rows, string label, int cur, int nxt, string prefix = "")
    {
        if (cur == nxt) return;
        rows.Add(new StationTierChangeRow
        {
            label = label,
            now = prefix + GameMath.FormatNumber(cur),
            next = prefix + GameMath.FormatNumber(nxt)
        });
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using Source.Galaxy;

namespace FleetSkills.Doctrine;

public enum DoctrineBranch
{
    Bastion = 0,
    Armada = 1,
    Admiralty = 2
}

/// <summary>Tier rows inside a branch. Keystone is tier 4.</summary>
public enum DoctrineTier
{
    Tier1 = 1,
    Tier2 = 2,
    Tier3 = 3,
    Keystone = 4
}

/// <summary>Static definition of one Empire Doctrine node (spec section 4.2).</summary>
public sealed class DoctrineNode
{
    public string Id { get; }
    public DoctrineBranch Branch { get; }
    public DoctrineTier Tier { get; }
    public int MaxRanks { get; }
    public string Name { get; }

    /// <summary>Builds the effect text for a given rank (0..MaxRanks) at a given global scale.</summary>
    public Func<int, float, string> Describe { get; }

    public DoctrineNode(string id, DoctrineBranch branch, DoctrineTier tier, int maxRanks, string name, Func<int, float, string> describe)
    {
        Id = id;
        Branch = branch;
        Tier = tier;
        MaxRanks = maxRanks;
        Name = name;
        Describe = describe;
    }
}

/// <summary>
/// All Empire Doctrine nodes. Node IDs are the persisted keys under <c>fleetSkillsDoctrine.ranks</c>,
/// so never rename one without a migration.
/// </summary>
public static class DoctrineCatalog
{
    public const string HomeTurf = "bastion_home_turf";
    public const string StationHulls = "bastion_station_hulls";
    public const string Deterrence = "bastion_deterrence";
    public const string GarrisonReadiness = "bastion_garrison_repairs";
    public const string RapidResponse = "bastion_keystone_rapid_response";

    public const string FleetBudget = "armada_fleet_budget";
    public const string Shipyards = "armada_shipyards";
    public const string AcceleratedSlots = "armada_accelerated_slots";
    public const string YardSpeed = "armada_yard_speed";
    // Rapid Deployment replaced the spec's Standing Reserves effect (vanilla replenishment and loadouts are
    // switched off in this game build). The node ID is kept so saved ranks carry over. Provisional: to be
    // revisited once vanilla reinforcements settle.
    public const string RapidDeployment = "armada_replenish_cadence";
    public const string CombinedArms = "armada_keystone_combined_arms";

    public const string OfficerAcademy = "admiralty_officer_academy";
    public const string Logistics = "admiralty_logistics";
    public const string Spearhead = "admiralty_spearhead";
    public const string ImperialSpoils = "admiralty_war_chest";
    public const string GrandAdmiral = "admiralty_keystone_grand_admiral";

    public static readonly IReadOnlyList<DoctrineNode> All = new List<DoctrineNode>
    {
        // Bastion
        new(HomeTurf, DoctrineBranch.Bastion, DoctrineTier.Tier1, 5, "Home Turf Advantage",
            (r, s) => $"+{Pct(DoctrineEffects.HomeTurfPerRank * r * s)} Empire Fleet battle strength when defending friendly systems."),
        new(StationHulls, DoctrineBranch.Bastion, DoctrineTier.Tier1, 5, "Reinforced Station Hulls",
            (r, s) => $"+{Pct(DoctrineEffects.StationHullPerRank * r * s)} station hull in sieges and raids on your stations."),
        new(Deterrence, DoctrineBranch.Bastion, DoctrineTier.Tier2, 5, "Deterrence Protocol",
            (r, s) => $"+{Pct(DoctrineEffects.DeterrencePerRank * r * s)} longer enemy cooldown between attacks on your stations."),
        new(GarrisonReadiness, DoctrineBranch.Bastion, DoctrineTier.Tier3, 5, "Garrison Readiness",
            (r, s) => $"-{Pct(DoctrineEffects.ClampedReduction(DoctrineEffects.GarrisonPerRank * r * s, DoctrineEffects.MinDamageFactor))} damage taken by your Empire Fleets while defending."),
        new(RapidResponse, DoctrineBranch.Bastion, DoctrineTier.Keystone, 1, "Keystone: Rapid Response",
            (r, s) => $"Empire Fleets heading to a siege or raid in friendly space travel {Pct(DoctrineEffects.RapidResponseSpeed * s)} faster and reach +{DoctrineEffects.ScaledCount(1, DoctrineEffects.RapidResponseHops, s)} more hops."),

        // Armada
        new(FleetBudget, DoctrineBranch.Armada, DoctrineTier.Tier1, 5, "Expanded Fleet Budget",
            (r, s) => $"+{Pct(DoctrineEffects.FleetBudgetPerRank * r * s)} Empire Fleet point and ship caps."),
        new(Shipyards, DoctrineBranch.Armada, DoctrineTier.Tier1, 5, "Wartime Shipyards",
            (r, s) => $"-{Pct(DoctrineEffects.ClampedReduction(DoctrineEffects.ShipyardPerRank * r * s, DoctrineEffects.MinCostFactor))} ship construction credit cost at your Construction Yards."),
        new(AcceleratedSlots, DoctrineBranch.Armada, DoctrineTier.Tier2, 2, "Accelerated Expansion",
            (r, s) => $"+{DoctrineEffects.ScaledCount(r, 1f, s)} Empire Fleet slot(s), once your first slot is unlocked."),
        new(YardSpeed, DoctrineBranch.Armada, DoctrineTier.Tier2, 3, "Rapid Drydocks",
            (r, s) => $"+{Pct(DoctrineEffects.YardSpeedPerRank * r * s)} Construction Yard ship build speed."),
        new(RapidDeployment, DoctrineBranch.Armada, DoctrineTier.Tier3, 5, "Rapid Deployment",
            (r, s) => $"-{Pct(DoctrineEffects.ClampedReduction(DoctrineEffects.DeliveryTimePerRank * r * s, DoctrineEffects.MinDeliveryTimeFactor))} travel time for new and assigned ships heading to your Empire Fleets."),
        new(CombinedArms, DoctrineBranch.Armada, DoctrineTier.Keystone, 1, "Keystone: Combined Arms",
            (r, s) => $"+{Pct(DoctrineEffects.CombinedArmsPerRank * s)} to the Fleet Mix bonus.\n\n"
                + "Fleet Mix boosts Empire Fleet battle strength with at least 2 distinct ship sizes. "
                + $"Each distinct size adds {Pct(FleetMixBonus.BaseRatePerSize)} at Empire Levels 1–4, "
                + $"{Pct(FleetMixBonus.MidRatePerSize)} at Levels 5–9, and {Pct(FleetMixBonus.TopRatePerSize)} at Level 10+.\n"
                + $"Example: 3 sizes at Level 10 go from +{Pct(3 * FleetMixBonus.TopRatePerSize)} to "
                + $"+{Pct(3 * FleetMixBonus.TopRatePerSize * (1f + DoctrineEffects.CombinedArmsPerRank * s))} battle strength from Fleet Mix."),

        // Admiralty
        new(OfficerAcademy, DoctrineBranch.Admiralty, DoctrineTier.Tier1, 5, "Officer Corps",
            (r, s) => (DoctrineEffects.OfficerDiscountPerRank * r * s >= 1f
                ? "Ship Captain promotions cost the 1-credit minimum"
                : $"-{Pct(DoctrineEffects.OfficerDiscountPerRank * r * s)} Ship Captain promotion cost")
                + $" and +{DoctrineEffects.ScaledCount(r, 1f, s)} max Ship Captains."),
        new(Logistics, DoctrineBranch.Admiralty, DoctrineTier.Tier1, 5, "Forward Logistics",
            (r, s) => $"+{DoctrineEffects.ScaledCount(r, DoctrineEffects.LogisticsHopsPerRank, s)} Empire Fleet order hops and -{Pct(DoctrineEffects.ClampedReduction(DoctrineEffects.UpkeepPerRank * r * s, DoctrineEffects.MinCostFactor))} empire upkeep."),
        new(Spearhead, DoctrineBranch.Admiralty, DoctrineTier.Tier2, 5, "Spearhead Doctrine",
            (r, s) => $"+{Pct(DoctrineEffects.SpearheadPerRank * r * s)} Empire Fleet battle strength when attacking enemy systems."),
        new(ImperialSpoils, DoctrineBranch.Admiralty, DoctrineTier.Tier3, 5, "Imperial Spoils",
            (r, s) => $"+{Pct(DoctrineEffects.SpoilsPerRank * r * s)} raid spoils and Empire XP from battles and conquest."),
        new(GrandAdmiral, DoctrineBranch.Admiralty, DoctrineTier.Keystone, 1, "Keystone: Grand Admiral",
            (r, s) => $"Empire Fleets with 3 or more ship size classes gain +{Pct(DoctrineEffects.GrandAdmiralBonus * s)} battle strength in offense and defense."),
    };

    private static readonly Dictionary<string, DoctrineNode> ById = All.ToDictionary(n => n.Id, StringComparer.Ordinal);

    public static bool TryGet(string id, out DoctrineNode node)
    {
        if (id == null)
        {
            node = null;
            return false;
        }
        return ById.TryGetValue(id, out node);
    }

    public static IEnumerable<DoctrineNode> InBranch(DoctrineBranch branch) => All.Where(n => n.Branch == branch);

    public static int MaxPointsInBranch(DoctrineBranch branch) => InBranch(branch).Sum(n => n.MaxRanks);

    public static string BranchName(DoctrineBranch branch) => branch switch
    {
        DoctrineBranch.Bastion => "Bastion",
        DoctrineBranch.Armada => "Armada",
        DoctrineBranch.Admiralty => "Admiralty",
        _ => branch.ToString()
    };

    public static string BranchBlurb(DoctrineBranch branch) => branch switch
    {
        DoctrineBranch.Bastion => "Siege defense and station hulls",
        DoctrineBranch.Armada => "Fleet slots, budget, shipyards and replacements",
        DoctrineBranch.Admiralty => "Offense, logistics and the Ship Captain academy",
        _ => string.Empty
    };

    public static string TierName(DoctrineTier tier) => tier == DoctrineTier.Keystone ? "Keystone" : $"Tier {(int)tier}";

    internal static string Pct(float fraction)
    {
        float pct = fraction * 100f;
        return Math.Abs(pct - (float)Math.Round(pct)) < 0.05f
            ? $"{Math.Round(pct):0}%"
            : $"{pct:0.#}%";
    }
}

using System;
using System.Collections.Generic;
using System.Linq;

namespace WingCommander.Core;

public sealed class WingCommanderNodeDef
{
    public WingCommanderNodeDef(string id, string name, int tier, int row, int maxRanks, float perRank, bool isPercent, params string[] iconSources)
    {
        Id = id;
        Name = name;
        Tier = tier;
        Row = row;
        MaxRanks = maxRanks;
        PerRank = perRank;
        IsPercent = isPercent;
        IconSources = iconSources;
    }

    /// <summary>Node GameObject name. The vanilla identifier is <c>"WingCommander" + Id</c>.</summary>
    public string Id { get; }
    public string Name { get; }
    public int Tier { get; }
    public int Row { get; }
    public int MaxRanks { get; }

    /// <summary>Primary per-rank value shown in the tooltip (<c>customIncrease</c> before scaling).</summary>
    public float PerRank { get; }
    public bool IsPercent { get; }

    /// <summary>Vanilla node identifiers whose icon is borrowed, in order of preference.</summary>
    public IReadOnlyList<string> IconSources { get; }

    public int RequiredPoints => WingCommanderMath.RequiredPointsForTier(Tier);
    public bool IsKeystone => Tier >= 7;
    public string Identifier => WingCommanderCatalog.TreeId + Id;
}

/// <summary>The Wing Commander node list (agreed spec: 11 nodes, 46 ranks, gates 0 / 5 / 10 / 20).</summary>
public static class WingCommanderCatalog
{
    public const string TreeId = "WingCommander";
    public const string SaveKey = "fleetSkillsWingCommander";
    public const int SaveVersion = 1;

    public const string WingmanCommandBudget = "WingmanCommandBudget";
    public const string ExpandedEscortWing = "ExpandedEscortWing";
    public const string FormationDrives = "FormationDrives";
    public const string FleetShieldHarmonics = "FleetShieldHarmonics";
    public const string CoordinatedFire = "CoordinatedFire";
    public const string FieldLogistics = "FieldLogistics";
    public const string FlagshipPresence = "FlagshipPresence";
    public const string OfficerMentorship = "OfficerMentorship";
    public const string BoardingSupport = "BoardingSupport";
    public const string TaskForceDoctrine = "T7TaskForceDoctrine";
    public const string CommandersOversight = "T8CommandersOversight";

    public static readonly IReadOnlyList<WingCommanderNodeDef> Nodes = new[]
    {
        new WingCommanderNodeDef(WingmanCommandBudget, "Wingman Command Budget", 1, 0, 5, WingCommanderMath.BudgetPerRank, true,
            "LeadershipShipCrewCapacityIncrease", "LeadershipOfficerIdleIncome"),
        new WingCommanderNodeDef(ExpandedEscortWing, "Expanded Escort Wing", 1, 2, 4, WingCommanderMath.EscortShipsPerRank, false,
            "T3HangarBayStella", "DronesAmount"),
        new WingCommanderNodeDef(FormationDrives, "Formation Drives", 2, 1, 5, WingCommanderMath.FormationDrivesPerRank, true,
            "DronesSpeed", "IndustrialTravelSpeedBonus"),
        new WingCommanderNodeDef(FleetShieldHarmonics, "Fleet Shield Harmonics", 2, 3, 5, WingCommanderMath.ShieldHarmonicsPerRank, true,
            "DronesDefenses", "DefenseHordeDefense"),
        new WingCommanderNodeDef(CoordinatedFire, "Coordinated Fire", 3, 0, 5, WingCommanderMath.CoordinatedFirePerRank, true,
            "Combat - OffensiveLoneTurret", "Combat - OffensiveMegaCrit"),
        new WingCommanderNodeDef(FieldLogistics, "Field Logistics", 4, 2, 5, WingCommanderMath.FieldLogisticsPerRank, true,
            "DronesHullRepair", "EconomyCargoTravelSpeed"),
        new WingCommanderNodeDef(FlagshipPresence, "Flagship Presence", 5, 1, 5, WingCommanderMath.FlagshipPresencePerRank, true,
            "LeadershipCrewEffectiveness", "PromptEngineeringFleetStrengthBoost"),
        new WingCommanderNodeDef(OfficerMentorship, "Officer Mentorship", 5, 3, 5, WingCommanderMath.OfficerMentorshipPerRank, true,
            "LeadershipOfficerPassiveBonus", "LeadershipOfficerBonusesIncrease"),
        new WingCommanderNodeDef(BoardingSupport, "Boarding Support", 6, 2, 5, WingCommanderMath.BoardingChancePerRank, true,
            "LeadershipCrewBoardingPowerIncrease", "LeadershipT7NotMyFirstBoarding"),
        new WingCommanderNodeDef(TaskForceDoctrine, "Keystone: Task Force Doctrine", 7, 1, 1, WingCommanderMath.TaskForceBonus, true,
            "PromptEngineeringFleetStrengthBoost", "Combat - OffensiveT8Execute"),
        new WingCommanderNodeDef(CommandersOversight, "Keystone: Commander's Oversight", 8, 2, 1, WingCommanderMath.DefaultOversightShare, true,
            "MiningT8YieldStacks", "SalvagingT8ScrapGang"),
    };

    private static readonly Dictionary<string, WingCommanderNodeDef> ById = Nodes.ToDictionary(n => n.Id, StringComparer.Ordinal);

    public static int TotalRanks => Nodes.Sum(n => n.MaxRanks);

    public static WingCommanderNodeDef Get(string id)
    {
        if (id == null) return null;
        ById.TryGetValue(id, out var node);
        return node;
    }

    /// <summary>Maps a vanilla node identifier (<c>"WingCommanderFormationDrives"</c>) or a bare id to the node id.</summary>
    public static string ToNodeId(string identifierOrId)
    {
        if (string.IsNullOrEmpty(identifierOrId)) return null;
        if (ById.ContainsKey(identifierOrId)) return identifierOrId;
        if (identifierOrId.StartsWith(TreeId, StringComparison.Ordinal))
        {
            string id = identifierOrId.Substring(TreeId.Length);
            if (ById.ContainsKey(id)) return id;
        }
        return null;
    }

    public static int TotalPoints(IReadOnlyDictionary<string, int> ranks)
    {
        if (ranks == null) return 0;
        int total = 0;
        foreach (var kv in ranks)
            if (kv.Value > 0) total += kv.Value;
        return total;
    }

    /// <summary>Points in tiers strictly below <paramref name="tier"/> (what vanilla checks before letting a rank go).</summary>
    public static int PointsBelowTier(IReadOnlyDictionary<string, int> ranks, int tier)
    {
        int total = 0;
        foreach (var node in Nodes)
            if (node.Tier < tier && ranks.TryGetValue(node.Id, out int r) && r > 0) total += r;
        return total;
    }

    /// <summary>Whether one more rank can go into <paramref name="nodeId"/> under the tier gates and rank caps.</summary>
    public static bool CanInvest(IReadOnlyDictionary<string, int> ranks, string nodeId)
    {
        var node = Get(nodeId);
        if (node == null) return false;
        ranks.TryGetValue(nodeId, out int current);
        if (current >= node.MaxRanks) return false;
        // Vanilla SkilltreeNode.CanInvestSkillPoints compares requiredPointsInTree with all points in the tree.
        return TotalPoints(ranks) >= node.RequiredPoints;
    }

    /// <summary>
    /// Normalises saved ranks and fits them into the points the commander has available:
    /// unknown nodes are dropped, ranks clamp to 0..max, nodes whose tier gate is not met by lower tiers lose
    /// their ranks, and while the total exceeds <paramref name="availablePoints"/> one rank at a time comes off
    /// the highest-tier node. The result never needs more points than are available, so the commander's
    /// remaining points never go negative.
    /// </summary>
    public static Dictionary<string, int> ClampToBudget(IReadOnlyDictionary<string, int> ranks, int availablePoints, out int refunded)
    {
        var result = new Dictionary<string, int>(StringComparer.Ordinal);
        int before = 0;
        if (ranks != null)
        {
            foreach (var kv in ranks)
            {
                if (kv.Value > 0) before += kv.Value;
                var node = Get(ToNodeId(kv.Key));
                if (node == null || kv.Value <= 0) continue;
                result.TryGetValue(node.Id, out int existing);
                result[node.Id] = Math.Min(node.MaxRanks, existing + kv.Value);
            }
        }

        EnforceGates(result);

        int budget = Math.Max(0, availablePoints);
        while (TotalPoints(result) > budget)
        {
            WingCommanderNodeDef highest = null;
            foreach (var node in Nodes)
            {
                if (result.TryGetValue(node.Id, out int r) && r > 0 && (highest == null || node.Tier >= highest.Tier))
                    highest = node;
            }
            if (highest == null) break;
            result[highest.Id]--;
            if (result[highest.Id] <= 0) result.Remove(highest.Id);
            EnforceGates(result);
        }

        refunded = before - TotalPoints(result);
        return result;
    }

    private static void EnforceGates(Dictionary<string, int> ranks)
    {
        // Ascending tiers: removing a higher-tier node never changes the points below a lower tier.
        foreach (var node in Nodes.OrderBy(n => n.Tier))
        {
            if (!ranks.TryGetValue(node.Id, out int r) || r <= 0) continue;
            if (PointsBelowTier(ranks, node.Tier) < node.RequiredPoints)
                ranks.Remove(node.Id);
        }
    }
}

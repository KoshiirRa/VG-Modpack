using System;
using System.Collections.Generic;
using System.Linq;
using LightJson;

namespace FleetSkills.Doctrine;

/// <summary>
/// Per-save Empire Doctrine ranks. Persisted inline in the vanilla <c>empireLevel</c> JSON object as
/// <c>"fleetSkillsDoctrine": { "version": 1, "ranks": { "&lt;nodeId&gt;": &lt;int&gt; } }</c>.
/// Vanilla <c>EmpireLevel.FromJson</c> ignores unknown keys, so a save stays loadable without the mod.
/// </summary>
public sealed class DoctrineState
{
    public const string JsonKey = "fleetSkillsDoctrine";
    public const int JsonVersion = 1;

    private readonly Dictionary<string, int> _ranks = new(StringComparer.Ordinal);

    /// <summary>Ranks for IDs this build does not know (kept so a newer save round-trips untouched).</summary>
    private readonly Dictionary<string, int> _unknownRanks = new(StringComparer.Ordinal);

    /// <summary>Top-level fields this build does not use, written back unchanged.</summary>
    private readonly Dictionary<string, JsonValue> _extraFields = new(StringComparer.Ordinal);

    /// <summary>
    /// The saved block, untouched, when a newer Empire Doctrine wrote it (issue #44, M8). The ranks are then neither
    /// applied nor changeable, and the block is saved back exactly as it was read until a build that understands it loads.
    /// </summary>
    public JsonValue UnsupportedSave { get; private set; } = JsonValue.Null;

    public bool IsUnsupported => !UnsupportedSave.IsNull;

    public const string UnsupportedReason = "These Doctrine ranks were saved by a newer Empire Doctrine. Update the mod to use or change them.";

    /// <summary>Bumped on every change so callers can cache derived values.</summary>
    public int Version { get; private set; }

    public IReadOnlyDictionary<string, int> Ranks => _ranks;

    public int GetRank(string nodeId)
    {
        return nodeId != null && _ranks.TryGetValue(nodeId, out int r) ? r : 0;
    }

    public int SpentPoints => _ranks.Values.Sum();

    public int PointsInBranch(DoctrineBranch branch)
    {
        int total = 0;
        foreach (var kv in _ranks)
        {
            if (DoctrineCatalog.TryGet(kv.Key, out var node) && node.Branch == branch)
                total += kv.Value;
        }
        return total;
    }

    public int AvailablePoints(int empireLevel) => Math.Max(0, DoctrineMath.TotalPoints(empireLevel) - SpentPoints);

    public bool IsTierUnlocked(DoctrineBranch branch, DoctrineTier tier)
    {
        return PointsInBranch(branch) >= DoctrineMath.TierRequirement(tier);
    }

    /// <summary>Checks whether one more rank of <paramref name="nodeId"/> can be bought. <paramref name="reason"/> explains a refusal.</summary>
    public bool CanBuy(string nodeId, int empireLevel, out string reason)
    {
        if (IsUnsupported)
        {
            reason = UnsupportedReason;
            return false;
        }
        if (!DoctrineCatalog.TryGet(nodeId, out var node))
        {
            reason = "Unknown doctrine.";
            return false;
        }
        int rank = GetRank(nodeId);
        if (rank >= node.MaxRanks)
        {
            reason = "Already at max rank.";
            return false;
        }
        int have = PointsInBranch(node.Branch);
        int need = DoctrineMath.TierRequirement(node.Tier);
        if (have < need)
        {
            reason = $"Locked: needs {need} points in {DoctrineCatalog.BranchName(node.Branch)} ({have}/{need}, {need - have} more).";
            return false;
        }
        if (AvailablePoints(empireLevel) <= 0)
        {
            reason = "No unspent Doctrine Points. Raise your Empire Level to earn more.";
            return false;
        }
        reason = null;
        return true;
    }

    public bool TryBuy(string nodeId, int empireLevel, out string reason)
    {
        if (!CanBuy(nodeId, empireLevel, out reason))
            return false;
        _ranks[nodeId] = GetRank(nodeId) + 1;
        Version++;
        return true;
    }

    /// <summary>Clears every rank (respec). Returns the number of points refunded.</summary>
    public int ResetAll()
    {
        if (IsUnsupported) return 0;
        int refunded = SpentPoints;
        _ranks.Clear();
        Version++;
        return refunded;
    }

    public JsonValue ToJson()
    {
        if (IsUnsupported) return UnsupportedSave;
        var ranks = new JsonObject();
        foreach (var kv in _unknownRanks)
        {
            if (kv.Value > 0) ranks[kv.Key] = kv.Value;
        }
        foreach (var kv in _ranks.OrderBy(k => k.Key, StringComparer.Ordinal))
        {
            if (kv.Value > 0) ranks[kv.Key] = kv.Value;
        }
        var obj = new JsonObject();
        foreach (var kv in _extraFields) obj[kv.Key] = kv.Value;
        obj["version"] = JsonVersion;
        obj["ranks"] = ranks;
        return obj;
    }

    /// <summary>
    /// Reads the doctrine block out of an <c>empireLevel</c> JSON value. A missing key, a non-object
    /// value or malformed entries all yield an empty state; known ranks are clamped to each node's max.
    /// </summary>
    public static DoctrineState FromEmpireLevelJson(JsonValue empireLevelJson)
    {
        if (!empireLevelJson.IsJsonObject)
            return new DoctrineState();
        return FromJson(empireLevelJson[JsonKey]);
    }

    public static DoctrineState FromJson(JsonValue doctrineJson)
    {
        var state = new DoctrineState();
        if (!doctrineJson.IsJsonObject)
            return state;

        if (doctrineJson["version"].IsNumber && doctrineJson["version"].AsNumber > JsonVersion)
        {
            state.UnsupportedSave = doctrineJson;
            return state;
        }
        foreach (var kv in doctrineJson.AsJsonObject)
        {
            if (kv.Key != "version" && kv.Key != "ranks") state._extraFields[kv.Key] = kv.Value;
        }

        JsonValue ranks = doctrineJson["ranks"];
        if (!ranks.IsJsonObject)
            return state;

        foreach (KeyValuePair<string, JsonValue> kv in ranks.AsJsonObject)
        {
            if (string.IsNullOrEmpty(kv.Key) || !kv.Value.IsNumber)
                continue;
            int value = (int)Math.Round(kv.Value.AsNumber);
            if (value <= 0)
                continue;
            if (DoctrineCatalog.TryGet(kv.Key, out var node))
                state._ranks[kv.Key] = Math.Min(value, node.MaxRanks);
            else
                state._unknownRanks[kv.Key] = value;
        }
        return state;
    }
}

/// <summary>Pure point-pool, gating and respec-cost math.</summary>
public static class DoctrineMath
{
    public const int PointsPerLevel = 2;
    public const int MaxEmpireLevel = 20;

    /// <summary>Respec grace: free (no credits, no Marks) while spent points are at or below this.</summary>
    public const int FreeRespecMaxSpentPoints = 10;

    public const double RespecCreditsPerPoint = 3_000_000d;
    public const long RespecMarksPerPoint = 50;
    public const int RespecReferenceLevel = 60;

    public static int TotalPoints(int empireLevel)
    {
        return Math.Max(1, Math.Min(MaxEmpireLevel, empireLevel)) * PointsPerLevel;
    }

    public static int TierRequirement(DoctrineTier tier) => tier switch
    {
        DoctrineTier.Tier1 => 0,
        DoctrineTier.Tier2 => 5,
        DoctrineTier.Tier3 => 10,
        DoctrineTier.Keystone => 15,
        _ => int.MaxValue
    };

    /// <summary>
    /// Respec price (agreed spec, decisions 7 and 8):
    /// <c>3,000,000 x spent x CostMultiplier(level) / CostMultiplier(60) x configMultiplier</c> credits,
    /// plus 50 Vanguard Marks per spent point. Free while spent &lt;= 10, or when the config multiplier is 0.
    /// </summary>
    /// <param name="costMultiplierAtLevel"><c>GameMath.CostMultiplier(player.effectiveLevel)</c>.</param>
    /// <param name="costMultiplierAtReference"><c>GameMath.CostMultiplier(60)</c>.</param>
    public static RespecCost ComputeRespecCost(int spentPoints, float costMultiplierAtLevel, float costMultiplierAtReference, float configMultiplier)
    {
        if (spentPoints <= 0)
            return new RespecCost(0, 0, isGrace: false, isFreeByConfig: false);
        if (spentPoints <= FreeRespecMaxSpentPoints)
            return new RespecCost(0, 0, isGrace: true, isFreeByConfig: false);
        if (!(configMultiplier > 0f))
            return new RespecCost(0, 0, isGrace: false, isFreeByConfig: true);

        double ratio = costMultiplierAtReference > 0f ? costMultiplierAtLevel / (double)costMultiplierAtReference : 1d;
        double credits = RespecCreditsPerPoint * spentPoints * ratio * configMultiplier;
        long creditCost = credits >= long.MaxValue ? long.MaxValue : Math.Max(0L, (long)Math.Round(credits));
        return new RespecCost(creditCost, RespecMarksPerPoint * spentPoints, isGrace: false, isFreeByConfig: false);
    }
}

public readonly struct RespecCost
{
    public long Credits { get; }
    public long Marks { get; }
    public bool IsGrace { get; }
    public bool IsFreeByConfig { get; }
    public bool IsFree => Credits <= 0 && Marks <= 0;

    public RespecCost(long credits, long marks, bool isGrace, bool isFreeByConfig)
    {
        Credits = credits;
        Marks = marks;
        IsGrace = isGrace;
        IsFreeByConfig = isFreeByConfig;
    }
}

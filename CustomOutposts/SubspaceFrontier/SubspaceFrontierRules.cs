using System;
using System.Collections.Generic;

namespace CustomOutposts.SubspaceFrontier;

/// <summary>What a charted Frontier system is good for.</summary>
public enum FrontierSpecialty
{
    RichMining = 0,
    RichSalvage = 1,
    HighLevelCombat = 2,
    QuietIndustrial = 3,
}

/// <summary>Which level a new Frontier system is scaled from.</summary>
public enum FrontierLevelBase
{
    /// <summary>The level of the Anomaly Generator's host system.</summary>
    Host = 0,
    /// <summary>Your commander level.</summary>
    Commander = 1,
}

/// <summary>Why a chart cannot be started right now. <see cref="None"/> means it can.</summary>
public enum FrontierRefusal
{
    None = 0,
    Inactive,
    NotMaxTier,
    OtherAnchor,
    HostNotOwned,
    CapReached,
    ChartRunning,
    UnknownMaterial,
    NotEnoughCredits,
    NotEnoughMaterials,
}

/// <summary>Everything <see cref="SubspaceFrontierRules.CheckChart"/> needs to decide whether a chart may start.</summary>
public struct FrontierChartCheck
{
    public bool Active;
    public int Tier;
    public int RequiredTier;
    /// <summary>True when another generator (or a system other than this one's) already anchors the Frontier.</summary>
    public bool AnchoredElsewhere;
    public bool HostOwned;
    public int SystemsCharted;
    public int MaxSystems;
    public bool ChartRunning;
    public bool UnknownMaterial;
    public long Credits;
    public long Cost;
    public bool MaterialsAvailable;
}

/// <summary>How many points of interest a specialty gets, rolled from a seeded random source.</summary>
public readonly struct FrontierContentPlan
{
    public readonly int MiningFields;
    public readonly int SalvageSites;
    public readonly int CombatSites;
    /// <summary>True for the Quiet Industrial specialty: no hostile content at all.</summary>
    public readonly bool Quiet;

    public FrontierContentPlan(int miningFields, int salvageSites, int combatSites, bool quiet)
    {
        MiningFields = miningFields;
        SalvageSites = salvageSites;
        CombatSites = combatSites;
        Quiet = quiet;
    }
}

/// <summary>
/// Pure Subspace Frontier rules: the cost and time curves, level choice, the link plan, the hex placement of
/// systems and the content a specialty rolls. Nothing here touches Unity or game state.
/// </summary>
public static class SubspaceFrontierRules
{
    public const double SecondsPerHour = 3600.0;

    /// <summary>Largest credit cost the curve will return (keeps a wild config value from overflowing).</summary>
    public const long MaxCredits = 4_000_000_000_000_000_000L;

    /// <summary>Credits for the next chart when <paramref name="owned"/> systems are already charted: base × step^owned.</summary>
    public static long CreditCost(int owned, long baseCredits, double step)
    {
        if (baseCredits <= 0L) return 0L;
        double value = baseCredits * Math.Pow(SafeStep(step), Math.Max(0, owned));
        if (double.IsNaN(value) || double.IsInfinity(value) || value >= MaxCredits) return MaxCredits;
        return (long)Math.Round(value, MidpointRounding.AwayFromZero);
    }

    /// <summary>Credit value of the parts for the next chart: base × step^owned (split into parts by weight).</summary>
    public static float PartsValue(int owned, float baseValue, double step)
    {
        if (baseValue <= 0f || float.IsNaN(baseValue)) return 0f;
        double value = baseValue * Math.Pow(SafeStep(step), Math.Max(0, owned));
        if (double.IsNaN(value) || double.IsInfinity(value) || value > float.MaxValue) return float.MaxValue;
        return (float)value;
    }

    /// <summary>Seconds the next chart takes: base hours plus extra hours for every system already charted.</summary>
    public static double ChartSeconds(int owned, float baseHours, float extraHoursPerSystem)
    {
        double hours = Math.Max(0.0, baseHours) + Math.Max(0.0, extraHoursPerSystem) * Math.Max(0, owned);
        return hours * SecondsPerHour;
    }

    private static double SafeStep(double step) => double.IsNaN(step) || step < 1.0 ? 1.0 : step;

    /// <summary>
    /// The level a new Frontier system gets: the chosen base level plus the offset (clamped to
    /// ±<paramref name="maxOffset"/>), never below 1 and never above <paramref name="maxLevel"/>.
    /// </summary>
    public static int ResolveLevel(FrontierLevelBase levelBase, int offset, int hostLevel, int commanderLevel, int maxOffset, int maxLevel)
    {
        int limit = Math.Max(0, maxOffset);
        int clamped = Math.Max(-limit, Math.Min(limit, offset));
        int basis = levelBase == FrontierLevelBase.Commander ? commanderLevel : hostLevel;
        int level = Math.Max(1, basis) + clamped;
        return Math.Max(1, Math.Min(Math.Max(1, maxLevel), level));
    }

    /// <summary>The offset after clamping to ±<paramref name="maxOffset"/>.</summary>
    public static int ClampOffset(int offset, int maxOffset)
    {
        int limit = Math.Max(0, maxOffset);
        return Math.Max(-limit, Math.Min(limit, offset));
    }

    public static FrontierRefusal CheckChart(FrontierChartCheck c)
    {
        if (!c.Active) return FrontierRefusal.Inactive;
        if (c.Tier < c.RequiredTier) return FrontierRefusal.NotMaxTier;
        if (c.AnchoredElsewhere) return FrontierRefusal.OtherAnchor;
        if (!c.HostOwned) return FrontierRefusal.HostNotOwned;
        if (c.SystemsCharted >= Math.Max(0, c.MaxSystems)) return FrontierRefusal.CapReached;
        if (c.ChartRunning) return FrontierRefusal.ChartRunning;
        if (c.UnknownMaterial) return FrontierRefusal.UnknownMaterial;
        if (c.Credits < c.Cost) return FrontierRefusal.NotEnoughCredits;
        if (!c.MaterialsAvailable) return FrontierRefusal.NotEnoughMaterials;
        return FrontierRefusal.None;
    }

    public static string Describe(FrontierRefusal refusal) => refusal switch
    {
        FrontierRefusal.None => "ready",
        FrontierRefusal.Inactive => "the generator is not operating (upgrading, raided or paused)",
        FrontierRefusal.NotMaxTier => "needs a Tier 5 generator",
        FrontierRefusal.OtherAnchor => "the Frontier is anchored to another generator",
        FrontierRefusal.HostNotOwned => "you no longer own the host system",
        FrontierRefusal.CapReached => "the Frontier is at its system cap",
        FrontierRefusal.ChartRunning => "a system is already being charted",
        FrontierRefusal.UnknownMaterial => "a configured part does not exist",
        FrontierRefusal.NotEnoughCredits => "not enough credits",
        FrontierRefusal.NotEnoughMaterials => "not enough parts in storage or connected Depots",
        _ => "unavailable",
    };

    public static string Describe(FrontierSpecialty specialty) => specialty switch
    {
        FrontierSpecialty.RichMining => "Rich Mining",
        FrontierSpecialty.RichSalvage => "Rich Salvage",
        FrontierSpecialty.HighLevelCombat => "High-Level Combat",
        FrontierSpecialty.QuietIndustrial => "Quiet Industrial",
        _ => specialty.ToString(),
    };

    public static string Describe(FrontierLevelBase levelBase) => levelBase == FrontierLevelBase.Commander ? "Commander level" : "Host system level";

    /// <summary>"Host system level +10", "Commander level -2" or just "Host system level".</summary>
    public static string DescribeLevel(FrontierLevelBase levelBase, int offset)
    {
        string text = Describe(levelBase);
        if (offset > 0) return text + " +" + offset.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (offset < 0) return text + " " + offset.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return text;
    }

    // =====================================================================
    // Links
    // =====================================================================

    /// <summary>Marks the host system (the Anomaly Generator's system) in a link plan.</summary>
    public const int HostIndex = 0;

    /// <summary>
    /// The link a newly charted system gets, as (from, to) where 0 is the host system and 1..n are charted systems
    /// by order. System 1 links to the host; every later system links to system 1 (a hub).
    /// </summary>
    public static (int from, int to) LinkFor(int newIndex)
    {
        if (newIndex <= 1) return (HostIndex, 1);
        return (1, newIndex);
    }

    // =====================================================================
    // Placement
    // =====================================================================

    /// <summary>
    /// Map position of charted system <paramref name="index"/> (1-based): system 1 in the middle, the rest spiralling
    /// out over a hex lattice with <paramref name="pitch"/> between neighbours.
    /// </summary>
    public static (float x, float y) SystemPosition(int index, float pitch)
    {
        if (index <= 1) return (0f, 0f);

        // Hex spiral in axial coordinates, ring by ring (the usual "start at direction 4, walk each side" order).
        var directions = new (int dq, int dr)[] { (1, 0), (1, -1), (0, -1), (-1, 0), (-1, 1), (0, 1) };
        int remaining = index - 1; // system 1 is the centre; this is the 1-based tile number outside it
        for (int ring = 1; ring <= 64; ring++)
        {
            int q = directions[4].dq * ring;
            int r = directions[4].dr * ring;
            for (int side = 0; side < 6; side++)
            {
                for (int step = 0; step < ring; step++)
                {
                    remaining--;
                    if (remaining == 0) return AxialToPosition(q, r, pitch);
                    q += directions[side].dq;
                    r += directions[side].dr;
                }
            }
        }
        return (0f, 0f);
    }

    private static (float x, float y) AxialToPosition(int q, int r, float pitch)
    {
        float x = pitch * (q + r * 0.5f);
        float y = pitch * (float)(Math.Sqrt(3.0) / 2.0) * r;
        return (x, y);
    }

    // =====================================================================
    // Content
    // =====================================================================

    /// <summary>
    /// Rolls what a specialty puts in a system. <paramref name="range"/> returns a number in [min, max] inclusive
    /// from the system's own seeded random, so the same seed always gives the same system.
    /// </summary>
    public static FrontierContentPlan RollContent(FrontierSpecialty specialty, Func<int, int, int> range)
    {
        range ??= (min, _) => min;
        switch (specialty)
        {
            case FrontierSpecialty.RichMining:
                return new FrontierContentPlan(range(4, 5), range(0, 1), range(0, 1), quiet: false);
            case FrontierSpecialty.RichSalvage:
                return new FrontierContentPlan(range(1, 1), range(4, 5), range(1, 1), quiet: false);
            case FrontierSpecialty.HighLevelCombat:
                return new FrontierContentPlan(range(1, 1), range(1, 2), range(4, 5), quiet: false);
            default:
                return new FrontierContentPlan(range(1, 2), range(0, 1), 0, quiet: true);
        }
    }

    /// <summary>Parses an enum name (any case) or integer, falling back when it is not a defined value.</summary>
    public static T ParseEnum<T>(string text, T fallback) where T : struct, Enum
    {
        if (string.IsNullOrWhiteSpace(text)) return fallback;
        if (Enum.TryParse(text.Trim(), ignoreCase: true, out T value) && Enum.IsDefined(typeof(T), value)) return value;
        return fallback;
    }
}

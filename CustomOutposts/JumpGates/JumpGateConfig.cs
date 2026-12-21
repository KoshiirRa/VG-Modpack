using System;
using BepInEx.Configuration;
using CustomOutposts.Academy;
using Source.Galaxy;

namespace CustomOutposts.JumpGates;

/// <summary>
/// BepInEx configuration for the Jump Gate Outpost: placement caps, storage, links per tier, range per tier,
/// link cost and which NPC traffic may use player gates. Every per-tier list is a comma-separated value for Tiers 1-5.
/// </summary>
public sealed class JumpGateConfig
{
    public static readonly float[] DefaultStorageM3ByTier = { 10000f, 20000f, 30000f, 40000f, 50000f };
    public static readonly int[] DefaultMaxLinksByTier = { 1, 1, 1, 2, 3 };
    public static readonly int[] DefaultRangeHopsByTier = { 0, 1, 2, 4, JumpGateRules.GalaxyWide };
    public static readonly long[] DefaultLinkCreditsByTier = { 100000L, 150000L, 200000L, 300000L, 400000L };

    public const string DefaultStorageCsv = "10000,20000,30000,40000,50000";
    public const string DefaultMaxLinksCsv = "1,1,1,2,3";
    public const string DefaultRangeHopsCsv = "0,1,2,4,-1";
    public const string DefaultLinkCreditsCsv = "100000,150000,200000,300000,400000";

    public const int DefaultMaxPerSector = 3;
    public const int DefaultMaxEmpireWide = 10;

    public ConfigEntry<int> MaxPerSector { get; }
    public ConfigEntry<int> MaxEmpireWide { get; }
    public ConfigEntry<string> StorageM3ByTier { get; }

    public ConfigEntry<string> MaxLinksByTier { get; }
    public ConfigEntry<string> RangeSectorHopsByTier { get; }
    public ConfigEntry<RangeTierRule> RangeTier { get; }
    public ConfigEntry<string> LinkCreditsByTier { get; }

    public ConfigEntry<bool> AllowAlliedTraffic { get; }
    public ConfigEntry<ReputationLevel> AlliedMinReputation { get; }

    public ConfigEntry<bool> VerboseLog { get; }

    public JumpGateConfig(ConfigFile config)
    {
        MaxPerSector = config.Bind("JumpGate.Placement", "MaxPerSector", DefaultMaxPerSector,
            "Maximum number of Jump Gate Outposts allowed per sector (0 = no per-sector cap beyond 1 per system).");
        MaxEmpireWide = config.Bind("JumpGate.Placement", "MaxEmpireWide", DefaultMaxEmpireWide,
            "Maximum number of Jump Gate Outposts allowed across your entire empire (0 = unlimited).");
        StorageM3ByTier = config.Bind("JumpGate.Storage", "StorageM3ByTier", DefaultStorageCsv,
            "Comma-separated material storage capacity (m³) for Tiers 1-5.");

        MaxLinksByTier = config.Bind("JumpGate.Links", "MaxLinksByTier", DefaultMaxLinksCsv,
            "Comma-separated number of simultaneous links a Jump Gate Outpost can hold for Tiers 1-5 " +
            "(1-to-1 at T1-T3, a hub of 2 at T4 and 3 at T5 by default).");
        RangeSectorHopsByTier = config.Bind("JumpGate.Links", "RangeSectorHopsByTier", DefaultRangeHopsCsv,
            "Comma-separated link range in sector hops for Tiers 1-5: 0 = same sector only, 1 = neighbouring sectors, " +
            "and so on; -1 = anywhere in the galaxy. Sector hops follow the game's own jump gates between sectors.");
        RangeTier = config.Bind("JumpGate.Links", "RangeTierRule", RangeTierRule.Lower,
            "Which gate's tier sets a link's range: Lower (both gates must reach) or Higher (the stronger gate carries the link).");
        LinkCreditsByTier = config.Bind("JumpGate.Cost", "LinkCreditsByTier", DefaultLinkCreditsCsv,
            "Comma-separated credit cost to open a link, by the tier of the gate you open it from (Tiers 1-5). " +
            "Breaking a link is free and refunds nothing.");

        AllowAlliedTraffic = config.Bind("JumpGate.Traffic", "AllowAlliedTraffic", true,
            "When true, NPC ships and fleets of factions allied with you may route through your gates. " +
            "Your own ships, wingmen, personal ships, trade and supply convoys and Empire fleets always may; " +
            "neutral and hostile NPC traffic never may.");
        AlliedMinReputation = config.Bind("JumpGate.Traffic", "AlliedMinReputation", ReputationLevel.Friendly,
            "Lowest standing a faction needs with you to count as allied for gate traffic (it must also not be at war with you).");

        VerboseLog = config.Bind("JumpGate.Debug", "VerboseLog", false,
            "Log every link made, broken and rebuilt.");
    }

    public float GetStorageM3(int tier) => Math.Max(5000f, OfficerAcademyConfig.ParseFloatTier(StorageM3ByTier.Value, tier, DefaultStorageM3ByTier));
    public int GetMaxLinks(int tier) => Math.Max(0, OfficerAcademyConfig.ParseIntTier(MaxLinksByTier.Value, tier, DefaultMaxLinksByTier));

    /// <summary>Range in sector hops at <paramref name="tier"/>; <see cref="JumpGateRules.GalaxyWide"/> (negative) means unlimited.</summary>
    public int GetRangeHops(int tier)
    {
        int hops = OfficerAcademyConfig.ParseIntTier(RangeSectorHopsByTier.Value, tier, DefaultRangeHopsByTier);
        return hops < 0 ? JumpGateRules.GalaxyWide : hops;
    }

    public long GetLinkCredits(int tier) => Math.Max(0L, OfficerAcademyConfig.ParseLongTier(LinkCreditsByTier.Value, tier, DefaultLinkCreditsByTier));

    /// <summary>Range of a link between gates of <paramref name="tierA"/> and <paramref name="tierB"/>.</summary>
    public int GetLinkRangeHops(int tierA, int tierB) => GetRangeHops(JumpGateRules.RangeTier(tierA, tierB, RangeTier.Value));
}

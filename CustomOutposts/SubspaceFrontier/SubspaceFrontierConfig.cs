using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using CustomOutposts.AnomalyGenerator;

namespace CustomOutposts.SubspaceFrontier;

/// <summary>
/// BepInEx configuration for the Subspace Frontier: the system cap, the credit and parts cost curve, chart time,
/// outpost slots per Frontier system and the default level choice for each specialty.
/// </summary>
public sealed class SubspaceFrontierConfig
{
    public const int DefaultMaxSystems = 12;
    public const int DefaultRequiredTier = 5;
    public const long DefaultBaseCredits = 10_000_000L;
    public const double DefaultCostStep = 1.5;
    public const float DefaultBasePartsValue = 2_500_000f;
    public const string DefaultPartsCsv = "Signal Array:0.3,Computing Unit:0.3,Durable Alloy:0.2,Conduit Cell:0.2";
    public const float DefaultBaseChartHours = 6f;
    public const float DefaultExtraChartHoursPerSystem = 2f;
    public const int DefaultOutpostSlots = 4;
    public const int DefaultMaxLevelOffset = 20;
    public const int DefaultMaxSystemLevel = 1000;

    public ConfigEntry<bool> Enabled { get; }
    public ConfigEntry<int> MaxSystems { get; }
    public ConfigEntry<int> RequiredTier { get; }
    public ConfigEntry<int> OutpostSlots { get; }
    public ConfigEntry<bool> CountsTowardUpkeep { get; }
    public ConfigEntry<bool> OutpostsCanBeHome { get; }

    public ConfigEntry<long> BaseCredits { get; }
    public ConfigEntry<double> CostStep { get; }
    public ConfigEntry<float> BasePartsValue { get; }
    public ConfigEntry<string> Parts { get; }

    public ConfigEntry<float> BaseChartHours { get; }
    public ConfigEntry<float> ExtraChartHoursPerSystem { get; }

    public ConfigEntry<int> MaxLevelOffset { get; }
    public ConfigEntry<int> MaxSystemLevel { get; }
    public ConfigEntry<FrontierLevelBase> MiningLevelBase { get; }
    public ConfigEntry<int> MiningLevelOffset { get; }
    public ConfigEntry<FrontierLevelBase> SalvageLevelBase { get; }
    public ConfigEntry<int> SalvageLevelOffset { get; }
    public ConfigEntry<FrontierLevelBase> CombatLevelBase { get; }
    public ConfigEntry<int> CombatLevelOffset { get; }
    public ConfigEntry<FrontierLevelBase> IndustrialLevelBase { get; }
    public ConfigEntry<int> IndustrialLevelOffset { get; }

    public ConfigEntry<bool> VerboseLog { get; }

    public SubspaceFrontierConfig(ConfigFile config)
    {
        Enabled = config.Bind("SubspaceFrontier", "Enabled", true,
            "Offer Subspace Frontier charting on Tier 5 Anomaly Generators. Turning it off hides the panel and blocks new charts; " +
            "an existing Frontier stays.");
        MaxSystems = config.Bind("SubspaceFrontier", "MaxSystems", DefaultMaxSystems,
            "Most systems the Frontier can hold. Lowering it only blocks new charts; systems you already charted stay.");
        RequiredTier = config.Bind("SubspaceFrontier", "RequiredGeneratorTier", DefaultRequiredTier,
            "Anomaly Generator tier needed to chart a Frontier system.");
        OutpostSlots = config.Bind("SubspaceFrontier", "OutpostSlotsPerSystem", DefaultOutpostSlots,
            "Outposts you can build in each Frontier system (the game allows 2 everywhere else). There are no NPC stations here, so you build them all.");
        CountsTowardUpkeep = config.Bind("SubspaceFrontier", "CountsTowardEmpireUpkeep", false,
            "When false (default), Frontier systems do not count as held systems for the empire's system capacity and hourly upkeep. " +
            "Turn it on to charge them like any other system you hold.");
        OutpostsCanBeHome = config.Bind("SubspaceFrontier", "OutpostsCanBeHome", true,
            "Lets you set an outpost in a Frontier system as your home station (the game never allows it for outposts, and Frontier systems have no other stations). " +
            "Outposts everywhere else are unchanged.");

        BaseCredits = config.Bind("SubspaceFrontier.Cost", "BaseCredits", DefaultBaseCredits,
            "Credit cost of the first system. Each further system costs BaseCredits x CostStep ^ (systems already charted).");
        CostStep = config.Bind("SubspaceFrontier.Cost", "CostStep", DefaultCostStep,
            "Growth of the cost per system already charted (1.5 matches buying systems in the player sector).");
        BasePartsValue = config.Bind("SubspaceFrontier.Cost", "BasePartsValue", DefaultBasePartsValue,
            "Credit value of the parts for the first system. It grows by CostStep per system like the credits do, " +
            "and is split across Parts by weight and divided by each part's base value, like vanilla outpost costs.");
        Parts = config.Bind("SubspaceFrontier.Cost", "Parts", DefaultPartsCsv,
            "Parts consumed to chart a system, as 'Item Id:weight' pairs separated by commas. Taken from the generator's storage first, then connected Depots.");

        BaseChartHours = config.Bind("SubspaceFrontier.Time", "BaseChartHours", DefaultBaseChartHours,
            "Game-time hours the first system takes to chart.");
        ExtraChartHoursPerSystem = config.Bind("SubspaceFrontier.Time", "ExtraHoursPerSystem", DefaultExtraChartHoursPerSystem,
            "Extra game-time hours added for every system already charted. One system is charted at a time.");

        MaxLevelOffset = config.Bind("SubspaceFrontier.Level", "MaxLevelOffset", DefaultMaxLevelOffset,
            "The level offset you can choose at chart time runs from -MaxLevelOffset to +MaxLevelOffset.");
        MaxSystemLevel = config.Bind("SubspaceFrontier.Level", "MaxSystemLevel", DefaultMaxSystemLevel,
            "A Frontier system never gets a level above this. The default is high enough to never apply: the game has systems above level 100 and Vanguard levels push them higher.");
        MiningLevelBase = config.Bind("SubspaceFrontier.Level", "RichMiningBase", FrontierLevelBase.Host,
            "Default level base offered for Rich Mining systems: Host (the generator's system level) or Commander.");
        MiningLevelOffset = config.Bind("SubspaceFrontier.Level", "RichMiningOffset", 0, "Default level offset offered for Rich Mining systems.");
        SalvageLevelBase = config.Bind("SubspaceFrontier.Level", "RichSalvageBase", FrontierLevelBase.Host,
            "Default level base offered for Rich Salvage systems.");
        SalvageLevelOffset = config.Bind("SubspaceFrontier.Level", "RichSalvageOffset", 0, "Default level offset offered for Rich Salvage systems.");
        CombatLevelBase = config.Bind("SubspaceFrontier.Level", "HighLevelCombatBase", FrontierLevelBase.Host,
            "Default level base offered for High-Level Combat systems.");
        CombatLevelOffset = config.Bind("SubspaceFrontier.Level", "HighLevelCombatOffset", 10, "Default level offset offered for High-Level Combat systems.");
        IndustrialLevelBase = config.Bind("SubspaceFrontier.Level", "QuietIndustrialBase", FrontierLevelBase.Host,
            "Default level base offered for Quiet Industrial systems.");
        IndustrialLevelOffset = config.Bind("SubspaceFrontier.Level", "QuietIndustrialOffset", 0, "Default level offset offered for Quiet Industrial systems.");

        VerboseLog = config.Bind("SubspaceFrontier.Debug", "VerboseLog", false,
            "Log every chart started, finished and every link and rebuild.");
    }

    public int GetMaxSystems() => Math.Max(0, MaxSystems.Value);
    public int GetRequiredTier() => Math.Max(1, Math.Min(5, RequiredTier.Value));
    public int GetOutpostSlots() => Math.Max(2, OutpostSlots.Value);
    public int GetMaxLevelOffset() => Math.Max(0, MaxLevelOffset.Value);
    public int GetMaxSystemLevel() => Math.Max(1, MaxSystemLevel.Value);

    public long GetCredits(int owned) => SubspaceFrontierRules.CreditCost(owned, Math.Max(0L, BaseCredits.Value), CostStep.Value);
    public float GetPartsValue(int owned) => SubspaceFrontierRules.PartsValue(owned, Math.Max(0f, BasePartsValue.Value), CostStep.Value);
    public double GetChartSeconds(int owned) => SubspaceFrontierRules.ChartSeconds(owned, BaseChartHours.Value, ExtraChartHoursPerSystem.Value);
    public List<(string itemId, float weight)> GetParts() => AnomalyGeneratorRules.ParseParts(Parts.Value, DefaultPartsCsv);

    /// <summary>The level base and offset the chart dialog starts with for <paramref name="specialty"/>.</summary>
    public (FrontierLevelBase levelBase, int offset) GetDefaultLevel(FrontierSpecialty specialty)
    {
        var (levelBase, offset) = specialty switch
        {
            FrontierSpecialty.RichMining => (MiningLevelBase.Value, MiningLevelOffset.Value),
            FrontierSpecialty.RichSalvage => (SalvageLevelBase.Value, SalvageLevelOffset.Value),
            FrontierSpecialty.HighLevelCombat => (CombatLevelBase.Value, CombatLevelOffset.Value),
            _ => (IndustrialLevelBase.Value, IndustrialLevelOffset.Value),
        };
        return (levelBase, SubspaceFrontierRules.ClampOffset(offset, GetMaxLevelOffset()));
    }
}

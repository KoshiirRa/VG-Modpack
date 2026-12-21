using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using CustomOutposts.Academy;

namespace CustomOutposts.AnomalyGenerator;

/// <summary>
/// BepInEx configuration for the Anomaly Generator Outpost: placement caps, storage, per-tier
/// Rift Site size floors, collapse times, cooldowns, level boost, Expedition Wormhole settings and costs.
/// Every per-tier list is a comma-separated value for Tiers 1-5.
/// </summary>
public sealed class AnomalyGeneratorConfig
{
    public static readonly float[] DefaultStorageM3ByTier = { 25000f, 50000f, 75000f, 100000f, 150000f };

    public static readonly int[] DefaultRiftMinShipsByTier = { 1, 2, 2, 3, 4 };
    public static readonly int[] DefaultRiftMinSizeByTier = { 1, 3, 4, 5, 6 };
    public static readonly float[] DefaultRiftCollapseMinutesByTier = { 30f, 45f, 60f, 75f, 90f };
    public static readonly float[] DefaultRiftCooldownMinutesByTier = { 60f, 45f, 30f, 20f, 15f };
    public static readonly long[] DefaultRiftCreditsByTier = { 250000L, 300000L, 350000L, 400000L, 450000L };
    public static readonly float[] DefaultRiftMaterialValueByTier = { 200000f, 250000f, 300000f, 350000f, 400000f };

    public static readonly int[] DefaultLevelBoostByTier = { 0, 0, 2, 4, 6 };

    public static readonly float[] DefaultWormholeCollapseMinutesByTier = { 0f, 0f, 0f, 120f, 180f };
    public static readonly float[] DefaultWormholeCooldownMinutesByTier = { 0f, 0f, 0f, 360f, 240f };
    public static readonly long[] DefaultWormholeCreditsByTier = { 0L, 0L, 0L, 2000000L, 1750000L };
    public static readonly float[] DefaultWormholeMaterialValueByTier = { 0f, 0f, 0f, 1500000f, 1250000f };

    public const string DefaultStorageCsv = "25000,50000,75000,100000,150000";
    public const string DefaultRiftMinShipsCsv = "1,2,2,3,4";
    public const string DefaultRiftMinSizeCsv = "1,3,4,5,6";
    public const string DefaultRiftCollapseCsv = "30,45,60,75,90";
    public const string DefaultRiftCooldownCsv = "60,45,30,20,15";
    public const string DefaultRiftCreditsCsv = "250000,300000,350000,400000,450000";
    public const string DefaultRiftMaterialValueCsv = "200000,250000,300000,350000,400000";
    public const string DefaultRiftPartsCsv = "Conduit Cell:0.4,Signal Array:0.35,Circuit Board:0.25";
    public const string DefaultLevelBoostCsv = "0,0,2,4,6";
    public const string DefaultWormholeCollapseCsv = "0,0,0,120,180";
    public const string DefaultWormholeCooldownCsv = "0,0,0,360,240";
    public const string DefaultWormholeCreditsCsv = "0,0,0,2000000,1750000";
    public const string DefaultWormholeMaterialValueCsv = "0,0,0,1500000,1250000";
    public const string DefaultWormholePartsCsv = "Signal Array:0.4,Computing Unit:0.35,Durable Alloy:0.25";

    public const int DefaultChooseTypeMinTier = 2;
    public const int DefaultWormholeMinTier = 4;
    public const float DefaultBoostCostMultiplier = 1.25f;
    public const float DefaultCacheGraceMinutes = 60f;

    public ConfigEntry<int> MaxPerSector { get; }
    public ConfigEntry<int> MaxEmpireWide { get; }
    public ConfigEntry<string> StorageM3ByTier { get; }

    public ConfigEntry<int> ChooseTypeMinTier { get; }
    public ConfigEntry<string> RiftMinShipsByTier { get; }
    public ConfigEntry<string> RiftMinSizeByTier { get; }
    public ConfigEntry<string> RiftCollapseMinutesByTier { get; }
    public ConfigEntry<string> RiftCooldownMinutesByTier { get; }
    public ConfigEntry<float> CacheGraceMinutes { get; }
    public ConfigEntry<string> RiftCreditsByTier { get; }
    public ConfigEntry<string> RiftMaterialValueByTier { get; }
    public ConfigEntry<string> RiftParts { get; }

    public ConfigEntry<string> LevelBoostByTier { get; }
    public ConfigEntry<float> BoostCostMultiplier { get; }
    public ConfigEntry<bool> CapBoostAtCommanderLevel { get; }

    public ConfigEntry<int> WormholeMinTier { get; }
    public ConfigEntry<string> WormholeCollapseMinutesByTier { get; }
    public ConfigEntry<string> WormholeCooldownMinutesByTier { get; }
    public ConfigEntry<string> WormholeCreditsByTier { get; }
    public ConfigEntry<string> WormholeMaterialValueByTier { get; }
    public ConfigEntry<string> WormholeParts { get; }

    public ConfigEntry<bool> VerboseLog { get; }

    public AnomalyGeneratorConfig(ConfigFile config)
    {
        MaxPerSector = config.Bind("AnomalyGenerator.Placement", "MaxPerSector", 1,
            "Maximum number of Anomaly Generator Outposts allowed per sector (0 = no per-sector cap beyond 1 per system).");
        MaxEmpireWide = config.Bind("AnomalyGenerator.Placement", "MaxEmpireWide", 3,
            "Maximum number of Anomaly Generator Outposts allowed across your entire empire (0 = unlimited).");
        StorageM3ByTier = config.Bind("AnomalyGenerator.Storage", "StorageM3ByTier", DefaultStorageCsv,
            "Comma-separated material storage capacity (m³) for Tiers 1-5. Parts stocked here pay for Rifts and Wormholes first.");

        ChooseTypeMinTier = config.Bind("AnomalyGenerator.Rift", "ChooseTypeMinTier", DefaultChooseTypeMinTier,
            "Tier from which you choose the Rift type (combat, mining or salvage). Below it the type is random.");
        RiftMinShipsByTier = config.Bind("AnomalyGenerator.Rift", "MinShipsByTier", DefaultRiftMinShipsCsv,
            "Comma-separated minimum fleet size (ships allowed in) of a generated Rift Site for Tiers 1-5. " +
            "The game's own roll is raised to this floor, but never above what the Rift's level allows (and never above 4).");
        RiftMinSizeByTier = config.Bind("AnomalyGenerator.Rift", "MinSizeByTier", DefaultRiftMinSizeCsv,
            "Comma-separated minimum ship size class (1-6) allowed into a generated Rift Site for Tiers 1-5. " +
            "Raised from the game's roll, capped by the Rift's level (Size 6 at level 60+).");
        RiftCollapseMinutesByTier = config.Bind("AnomalyGenerator.Rift", "CollapseMinutesByTier", DefaultRiftCollapseCsv,
            "Comma-separated minutes a generated Rift Site stays open for Tiers 1-5. It never collapses while you are inside it.");
        RiftCooldownMinutesByTier = config.Bind("AnomalyGenerator.Rift", "CooldownMinutesByTier", DefaultRiftCooldownCsv,
            "Comma-separated minutes after a generated Rift Site closes before the next one can be opened, for Tiers 1-5.");
        CacheGraceMinutes = config.Bind("AnomalyGenerator.Rift", "CacheGraceMinutes", DefaultCacheGraceMinutes,
            "Extra minutes a Rift Site stays open past its collapse time while its earned cache is still waiting to be collected.");
        RiftCreditsByTier = config.Bind("AnomalyGenerator.Cost", "RiftCreditsByTier", DefaultRiftCreditsCsv,
            "Comma-separated credit cost to open a Rift Site for Tiers 1-5.");
        RiftMaterialValueByTier = config.Bind("AnomalyGenerator.Cost", "RiftMaterialValueByTier", DefaultRiftMaterialValueCsv,
            "Comma-separated credit value of station parts consumed to open a Rift Site for Tiers 1-5. " +
            "Split across RiftParts by weight and divided by each part's base value, like vanilla outpost costs.");
        RiftParts = config.Bind("AnomalyGenerator.Cost", "RiftParts", DefaultRiftPartsCsv,
            "Parts consumed to open a Rift Site, as 'Item Id:weight' pairs separated by commas.");

        LevelBoostByTier = config.Bind("AnomalyGenerator.Level", "LevelBoostByTier", DefaultLevelBoostCsv,
            "Comma-separated optional level boost above the host system level for Tiers 1-5 (0 = no boost offered). " +
            "You choose whether to apply it each time you open a Rift Site or Wormhole.");
        BoostCostMultiplier = config.Bind("AnomalyGenerator.Level", "BoostCostMultiplier", DefaultBoostCostMultiplier,
            "Cost multiplier (credits and parts) when the level boost is applied.");
        CapBoostAtCommanderLevel = config.Bind("AnomalyGenerator.Level", "CapBoostAtCommanderLevel", true,
            "When true, the level boost never lifts a Rift Site or Wormhole above your commander level (it never goes below the system level).");

        WormholeMinTier = config.Bind("AnomalyGenerator.Wormhole", "WormholeMinTier", DefaultWormholeMinTier,
            "Tier from which the generator can also open one Expedition Wormhole (needs Expeditions unlocked).");
        WormholeCollapseMinutesByTier = config.Bind("AnomalyGenerator.Wormhole", "CollapseMinutesByTier", DefaultWormholeCollapseCsv,
            "Comma-separated minutes a generated Expedition Wormhole stays open if unused, for Tiers 1-5. " +
            "Once you enter it, the game keeps it open until the expedition ends.");
        WormholeCooldownMinutesByTier = config.Bind("AnomalyGenerator.Wormhole", "CooldownMinutesByTier", DefaultWormholeCooldownCsv,
            "Comma-separated minutes after a generated Wormhole closes before the next one can be opened, for Tiers 1-5.");
        WormholeCreditsByTier = config.Bind("AnomalyGenerator.Cost", "WormholeCreditsByTier", DefaultWormholeCreditsCsv,
            "Comma-separated credit cost to open an Expedition Wormhole for Tiers 1-5.");
        WormholeMaterialValueByTier = config.Bind("AnomalyGenerator.Cost", "WormholeMaterialValueByTier", DefaultWormholeMaterialValueCsv,
            "Comma-separated credit value of station parts consumed to open an Expedition Wormhole for Tiers 1-5.");
        WormholeParts = config.Bind("AnomalyGenerator.Cost", "WormholeParts", DefaultWormholePartsCsv,
            "Parts consumed to open an Expedition Wormhole, as 'Item Id:weight' pairs separated by commas.");

        VerboseLog = config.Bind("AnomalyGenerator.Debug", "VerboseLog", false,
            "Log every Rift Site / Wormhole opened, collapsed and paid for.");
    }

    public float GetStorageM3(int tier) => Math.Max(5000f, OfficerAcademyConfig.ParseFloatTier(StorageM3ByTier.Value, tier, DefaultStorageM3ByTier));

    public int GetChooseTypeMinTier() => Math.Max(1, ChooseTypeMinTier.Value);
    public int GetWormholeMinTier() => Math.Max(1, WormholeMinTier.Value);

    public int GetRiftMinShips(int tier) => Math.Max(1, OfficerAcademyConfig.ParseIntTier(RiftMinShipsByTier.Value, tier, DefaultRiftMinShipsByTier));
    public int GetRiftMinSize(int tier) => Math.Max(1, OfficerAcademyConfig.ParseIntTier(RiftMinSizeByTier.Value, tier, DefaultRiftMinSizeByTier));
    public float GetRiftCollapseMinutes(int tier) => Math.Max(1f, OfficerAcademyConfig.ParseFloatTier(RiftCollapseMinutesByTier.Value, tier, DefaultRiftCollapseMinutesByTier));
    public float GetRiftCooldownMinutes(int tier) => Math.Max(0f, OfficerAcademyConfig.ParseFloatTier(RiftCooldownMinutesByTier.Value, tier, DefaultRiftCooldownMinutesByTier));
    public float GetCacheGraceMinutes() => Math.Max(0f, CacheGraceMinutes.Value);
    public long GetRiftCredits(int tier) => Math.Max(0L, OfficerAcademyConfig.ParseLongTier(RiftCreditsByTier.Value, tier, DefaultRiftCreditsByTier));
    public float GetRiftMaterialValue(int tier) => Math.Max(0f, OfficerAcademyConfig.ParseFloatTier(RiftMaterialValueByTier.Value, tier, DefaultRiftMaterialValueByTier));
    public List<(string itemId, float weight)> GetRiftParts() => AnomalyGeneratorRules.ParseParts(RiftParts.Value, DefaultRiftPartsCsv);

    public int GetLevelBoost(int tier) => Math.Max(0, OfficerAcademyConfig.ParseIntTier(LevelBoostByTier.Value, tier, DefaultLevelBoostByTier));
    public float GetBoostCostMultiplier() => Math.Max(1f, float.IsNaN(BoostCostMultiplier.Value) ? 1f : BoostCostMultiplier.Value);

    public float GetWormholeCollapseMinutes(int tier) => Math.Max(10f, OfficerAcademyConfig.ParseFloatTier(WormholeCollapseMinutesByTier.Value, tier, DefaultWormholeCollapseMinutesByTier));
    public float GetWormholeCooldownMinutes(int tier) => Math.Max(0f, OfficerAcademyConfig.ParseFloatTier(WormholeCooldownMinutesByTier.Value, tier, DefaultWormholeCooldownMinutesByTier));
    public long GetWormholeCredits(int tier) => Math.Max(0L, OfficerAcademyConfig.ParseLongTier(WormholeCreditsByTier.Value, tier, DefaultWormholeCreditsByTier));
    public float GetWormholeMaterialValue(int tier) => Math.Max(0f, OfficerAcademyConfig.ParseFloatTier(WormholeMaterialValueByTier.Value, tier, DefaultWormholeMaterialValueByTier));
    public List<(string itemId, float weight)> GetWormholeParts() => AnomalyGeneratorRules.ParseParts(WormholeParts.Value, DefaultWormholePartsCsv);

    public float GetCollapseMinutes(AnomalyKind kind, int tier)
        => kind == AnomalyKind.Wormhole ? GetWormholeCollapseMinutes(tier) : GetRiftCollapseMinutes(tier);

    public float GetCooldownMinutes(AnomalyKind kind, int tier)
        => kind == AnomalyKind.Wormhole ? GetWormholeCooldownMinutes(tier) : GetRiftCooldownMinutes(tier);

    /// <summary>The base (unboosted) price of opening <paramref name="kind"/> at <paramref name="tier"/>.</summary>
    public AnomalyPrice GetBasePrice(AnomalyKind kind, int tier) => kind == AnomalyKind.Wormhole
        ? new AnomalyPrice(GetWormholeCredits(tier), GetWormholeMaterialValue(tier))
        : new AnomalyPrice(GetRiftCredits(tier), GetRiftMaterialValue(tier));

    public List<(string itemId, float weight)> GetParts(AnomalyKind kind)
        => kind == AnomalyKind.Wormhole ? GetWormholeParts() : GetRiftParts();
}

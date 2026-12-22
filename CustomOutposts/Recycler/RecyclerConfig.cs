using System;
using BepInEx.Configuration;
using CustomOutposts.Academy;
using Source.Item;

namespace CustomOutposts.Recycler;

/// <summary>
/// BepInEx configuration for the Recycler Outpost (T1-T5 yield, throughput, Shipbreaker Bay,
/// Aspect recovery and auto-recycle rule defaults).
/// </summary>
public sealed class RecyclerConfig
{
    public static readonly float[] DefaultYieldByTier = { 0.40f, 0.50f, 0.60f, 0.70f, 0.80f };
    public static readonly int[] DefaultJobSlotsByTier = { 1, 2, 3, 4, 5 };
    public static readonly float[] DefaultSpeedByTier = { 1.0f, 1.25f, 1.5f, 1.75f, 2.0f };
    public static readonly float[] DefaultAspectChanceByTier = { 0f, 0f, 0f, 0.05f, 0.10f };
    public static readonly float[] DefaultStorageM3ByTier = { 50000f, 100000f, 150000f, 200000f, 300000f };

    public const string DefaultYieldCsv = "0.40,0.50,0.60,0.70,0.80";
    public const string DefaultJobSlotsCsv = "1,2,3,4,5";
    public const string DefaultSpeedCsv = "1.0,1.25,1.5,1.75,2.0";
    public const string DefaultAspectChanceCsv = "0,0,0,0.05,0.10";
    public const string DefaultStorageCsv = "50000,100000,150000,200000,300000";
    public const int DefaultShipbreakerMinTier = 3;

    public ConfigEntry<int> MaxRecyclersPerSector { get; }
    public ConfigEntry<int> MaxRecyclersEmpireWide { get; }
    public ConfigEntry<string> StorageM3ByTier { get; }

    public ConfigEntry<string> YieldByTier { get; }
    public ConfigEntry<string> JobSlotsByTier { get; }
    public ConfigEntry<string> SpeedByTier { get; }
    public ConfigEntry<int> MaxQueuedJobs { get; }
    public ConfigEntry<int> MaxUnitsPerMaterialJob { get; }
    public ConfigEntry<float> EquipmentSecondsPerUnit { get; }
    public ConfigEntry<float> MaterialSecondsPerUnit { get; }
    public ConfigEntry<float> MinJobSeconds { get; }

    public ConfigEntry<int> ShipbreakerMinTier { get; }
    public ConfigEntry<float> ShipSecondsPerSize { get; }

    public ConfigEntry<string> AspectChanceByTier { get; }
    public ConfigEntry<Rarity> AspectMinRarity { get; }

    public ConfigEntry<float> AutoRuleIntervalSec { get; }
    public ConfigEntry<Rarity> DefaultGearMaxRarity { get; }
    public ConfigEntry<int> DefaultGearMaxLevel { get; }
    public ConfigEntry<int> DefaultPartsFloor { get; }
    public ConfigEntry<bool> VerboseLog { get; }
    public ConfigEntry<bool> PrepareForUninstall { get; }

    public RecyclerConfig(ConfigFile config)
    {
        MaxRecyclersPerSector = config.Bind("Recycler.Placement", "MaxPerSector", 1,
            "Maximum number of Recycler Outposts allowed per sector (0 = no per-sector cap beyond 1 per system).");
        MaxRecyclersEmpireWide = config.Bind("Recycler.Placement", "MaxEmpireWide", 3,
            "Maximum number of Recycler Outposts allowed across your entire empire (0 = unlimited).");
        StorageM3ByTier = config.Bind("Recycler.Storage", "StorageM3ByTier", DefaultStorageCsv,
            "Comma-separated material storage capacity (m³) for Tiers 1-5. Parts and salvage to recycle and the Refined Materials produced share this storage.");

        YieldByTier = config.Bind("Recycler.Yield", "YieldByTier", DefaultYieldCsv,
            "Comma-separated share (0.0-1.0) of an item's recipe value, or a ship's hull value, returned as Refined Materials for Tiers 1-5.");
        JobSlotsByTier = config.Bind("Recycler.Throughput", "JobSlotsByTier", DefaultJobSlotsCsv,
            "Comma-separated number of recycling jobs that run at the same time for Tiers 1-5.");
        SpeedByTier = config.Bind("Recycler.Throughput", "SpeedByTier", DefaultSpeedCsv,
            "Comma-separated processing speed multiplier for Tiers 1-5.");
        MaxQueuedJobs = config.Bind("Recycler.Throughput", "MaxQueuedJobs", 30,
            "Maximum number of jobs (running + waiting) one Recycler can hold.");
        MaxUnitsPerMaterialJob = config.Bind("Recycler.Throughput", "MaxUnitsPerMaterialJob", 100,
            "Largest stack of parts or salvage one job takes; bigger stacks are split across several jobs.");
        EquipmentSecondsPerUnit = config.Bind("Recycler.Throughput", "EquipmentSecondsPerUnit", 60f,
            "Base seconds to break down one piece of equipment (before tier speed).");
        MaterialSecondsPerUnit = config.Bind("Recycler.Throughput", "MaterialSecondsPerUnit", 3f,
            "Base seconds to break down one unit of parts or salvage (before tier speed).");
        MinJobSeconds = config.Bind("Recycler.Throughput", "MinJobSeconds", 20f,
            "Shortest base job length in seconds.");

        ShipbreakerMinTier = config.Bind("Recycler.Shipbreaker", "ShipbreakerMinTier", DefaultShipbreakerMinTier,
            "Recycler tier that unlocks the Shipbreaker Bay for spare and captured ships.");
        ShipSecondsPerSize = config.Bind("Recycler.Shipbreaker", "ShipSecondsPerSize", 180f,
            "Base seconds to break a ship, multiplied by its hull size class (1-7), before tier speed.");

        AspectChanceByTier = config.Bind("Recycler.Aspects", "AspectChanceByTier", DefaultAspectChanceCsv,
            "Comma-separated chance (0.0-1.0) per broken-down item to recover one of its installed Aspects, for Tiers 1-5.");
        AspectMinRarity = config.Bind("Recycler.Aspects", "AspectMinRarity", Rarity.Exotic,
            "Lowest item rarity that can yield an Aspect.");

        AutoRuleIntervalSec = config.Bind("Recycler.AutoRules", "AutoRuleIntervalSec", 30f,
            "How often (seconds) a Recycler checks its auto-recycle rules. Rules are off by default on every Recycler.");
        DefaultGearMaxRarity = config.Bind("Recycler.AutoRules", "DefaultGearMaxRarity", Rarity.Standard,
            "Starting highest rarity for a new Recycler's Armory gear rule.");
        DefaultGearMaxLevel = config.Bind("Recycler.AutoRules", "DefaultGearMaxLevel", 0,
            "Starting highest item level for a new Recycler's Armory gear rule (0 = any level).");
        DefaultPartsFloor = config.Bind("Recycler.AutoRules", "DefaultPartsFloor", 100,
            "Starting stock floor for a new Recycler's surplus parts rule: only units above this count are recycled.");
        VerboseLog = config.Bind("Recycler.Debug", "VerboseLog", false,
            "Log every Recycler job start, completion and auto-rule pass.");
        PrepareForUninstall = config.Bind("Recycler.Safety", "PrepareForUninstall", false,
            "Turn on before disabling or removing CustomOutposts. Every Recycler hands its held items back to the Armory or storage they came from, " +
            "drops ship jobs (ships never leave the hangar until a job finishes) and takes no new jobs. Load your save, wait for the queues to empty, " +
            "save, then disable the mod. Queued items exist only in this mod's save data, so the game cannot return them without the mod.");
    }

    public float GetYield(int tier) => Clamp(OfficerAcademyConfig.ParseFloatTier(YieldByTier.Value, tier, DefaultYieldByTier), 0f, 1f);
    public int GetJobSlots(int tier) => Math.Max(1, OfficerAcademyConfig.ParseIntTier(JobSlotsByTier.Value, tier, DefaultJobSlotsByTier));
    public float GetSpeed(int tier) => Math.Max(0.1f, OfficerAcademyConfig.ParseFloatTier(SpeedByTier.Value, tier, DefaultSpeedByTier));
    public float GetAspectChance(int tier) => Clamp(OfficerAcademyConfig.ParseFloatTier(AspectChanceByTier.Value, tier, DefaultAspectChanceByTier), 0f, 1f);
    public float GetStorageM3(int tier) => Math.Max(5000f, OfficerAcademyConfig.ParseFloatTier(StorageM3ByTier.Value, tier, DefaultStorageM3ByTier));
    public int GetMaxQueuedJobs() => Math.Max(1, MaxQueuedJobs.Value);
    public int GetMaxUnitsPerMaterialJob() => Math.Max(1, MaxUnitsPerMaterialJob.Value);

    private static float Clamp(float value, float min, float max)
    {
        if (float.IsNaN(value)) return min;
        return value < min ? min : (value > max ? max : value);
    }
}

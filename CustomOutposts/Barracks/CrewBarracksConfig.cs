using BepInEx.Configuration;

namespace CustomOutposts.Barracks;

public sealed class CrewBarracksConfig
{
    public ConfigEntry<int> MaxBarracksPerSector { get; }
    public ConfigEntry<int> MaxBarracksEmpireWide { get; }

    public ConfigEntry<int> ReserveCapT1 { get; }
    public ConfigEntry<int> ReserveCapT2 { get; }
    public ConfigEntry<int> ReserveCapT3 { get; }
    public ConfigEntry<int> ReserveCapT4 { get; }
    public ConfigEntry<int> ReserveCapT5 { get; }

    public ConfigEntry<float> HireDiscountT1 { get; }
    public ConfigEntry<float> HireDiscountT2 { get; }
    public ConfigEntry<float> HireDiscountT3 { get; }
    public ConfigEntry<float> HireDiscountT4 { get; }
    public ConfigEntry<float> HireDiscountT5 { get; }

    public ConfigEntry<float> RecruitIntervalSecT1 { get; }
    public ConfigEntry<float> RecruitIntervalSecT2 { get; }
    public ConfigEntry<float> RecruitIntervalSecT3 { get; }
    public ConfigEntry<float> RecruitIntervalSecT4 { get; }
    public ConfigEntry<float> RecruitIntervalSecT5 { get; }

    public ConfigEntry<int> RecruitBatchT1 { get; }
    public ConfigEntry<int> RecruitBatchT2 { get; }
    public ConfigEntry<int> RecruitBatchT3 { get; }
    public ConfigEntry<int> RecruitBatchT4 { get; }
    public ConfigEntry<int> RecruitBatchT5 { get; }

    public ConfigEntry<float> StorageM3T1 { get; }
    public ConfigEntry<float> StorageM3T2 { get; }
    public ConfigEntry<float> StorageM3T3 { get; }
    public ConfigEntry<float> StorageM3T4 { get; }
    public ConfigEntry<float> StorageM3T5 { get; }

    public ConfigEntry<long> CreditReserve { get; }
    public ConfigEntry<float> AutoReplenishIntervalSec { get; }
    public ConfigEntry<bool> VerboseLog { get; }

    public CrewBarracksConfig(ConfigFile config)
    {
        MaxBarracksPerSector = config.Bind("CrewBarracks", "MaxBarracksPerSector", 1,
            "Maximum Crew Barracks outposts allowed per sector (0 = unlimited).");
        MaxBarracksEmpireWide = config.Bind("CrewBarracks", "MaxBarracksEmpireWide", 3,
            "Maximum Crew Barracks outposts allowed empire-wide (0 = unlimited).");

        ReserveCapT1 = config.Bind("CrewBarracks", "ReserveCapT1", 25, "Crew Reserve capacity bonus at Tier 1.");
        ReserveCapT2 = config.Bind("CrewBarracks", "ReserveCapT2", 50, "Crew Reserve capacity bonus at Tier 2.");
        ReserveCapT3 = config.Bind("CrewBarracks", "ReserveCapT3", 100, "Crew Reserve capacity bonus at Tier 3.");
        ReserveCapT4 = config.Bind("CrewBarracks", "ReserveCapT4", 175, "Crew Reserve capacity bonus at Tier 4.");
        ReserveCapT5 = config.Bind("CrewBarracks", "ReserveCapT5", 250, "Crew Reserve capacity bonus at Tier 5.");

        HireDiscountT1 = config.Bind("CrewBarracks", "HireDiscountT1", 0.10f, "Crew hiring cost discount (0..0.9) at Tier 1.");
        HireDiscountT2 = config.Bind("CrewBarracks", "HireDiscountT2", 0.20f, "Crew hiring cost discount (0..0.9) at Tier 2.");
        HireDiscountT3 = config.Bind("CrewBarracks", "HireDiscountT3", 0.30f, "Crew hiring cost discount (0..0.9) at Tier 3.");
        HireDiscountT4 = config.Bind("CrewBarracks", "HireDiscountT4", 0.40f, "Crew hiring cost discount (0..0.9) at Tier 4.");
        HireDiscountT5 = config.Bind("CrewBarracks", "HireDiscountT5", 0.50f, "Crew hiring cost discount (0..0.9) at Tier 5.");

        RecruitIntervalSecT1 = config.Bind("CrewBarracks", "RecruitIntervalSecT1", 300f, "Passive recruitment cadence (seconds) at Tier 1.");
        RecruitIntervalSecT2 = config.Bind("CrewBarracks", "RecruitIntervalSecT2", 240f, "Passive recruitment cadence (seconds) at Tier 2.");
        RecruitIntervalSecT3 = config.Bind("CrewBarracks", "RecruitIntervalSecT3", 180f, "Passive recruitment cadence (seconds) at Tier 3.");
        RecruitIntervalSecT4 = config.Bind("CrewBarracks", "RecruitIntervalSecT4", 120f, "Passive recruitment cadence (seconds) at Tier 4.");
        RecruitIntervalSecT5 = config.Bind("CrewBarracks", "RecruitIntervalSecT5", 60f, "Passive recruitment cadence (seconds) at Tier 5.");

        RecruitBatchT1 = config.Bind("CrewBarracks", "RecruitBatchT1", 1, "Crew recruited per passive tick at Tier 1.");
        RecruitBatchT2 = config.Bind("CrewBarracks", "RecruitBatchT2", 1, "Crew recruited per passive tick at Tier 2.");
        RecruitBatchT3 = config.Bind("CrewBarracks", "RecruitBatchT3", 2, "Crew recruited per passive tick at Tier 3.");
        RecruitBatchT4 = config.Bind("CrewBarracks", "RecruitBatchT4", 3, "Crew recruited per passive tick at Tier 4.");
        RecruitBatchT5 = config.Bind("CrewBarracks", "RecruitBatchT5", 5, "Crew recruited per passive tick at Tier 5.");

        StorageM3T1 = config.Bind("CrewBarracks", "StorageM3T1", 25000f, "Material storage capacity (m3) at Tier 1.");
        StorageM3T2 = config.Bind("CrewBarracks", "StorageM3T2", 50000f, "Material storage capacity (m3) at Tier 2.");
        StorageM3T3 = config.Bind("CrewBarracks", "StorageM3T3", 75000f, "Material storage capacity (m3) at Tier 3.");
        StorageM3T4 = config.Bind("CrewBarracks", "StorageM3T4", 100000f, "Material storage capacity (m3) at Tier 4.");
        StorageM3T5 = config.Bind("CrewBarracks", "StorageM3T5", 150000f, "Material storage capacity (m3) at Tier 5.");

        CreditReserve = config.Bind("CrewBarracks", "CreditReserve", 500000L,
            "Minimum credits to keep in reserve; passive recruitment pauses cleanly instead of draining credits below this floor.");
        AutoReplenishIntervalSec = config.Bind("CrewBarracks", "AutoReplenishIntervalSec", 30f,
            "How often (in seconds) an active Barracks with Auto-Replenish enabled checks fleet ships for missing crew.");
        VerboseLog = config.Bind("CrewBarracks", "VerboseLog", false,
            "Log detailed Crew Barracks recruitment and auto-replenish activity.");
    }

    public int GetReserveCapBonus(int tier) => tier switch
    {
        <= 1 => ReserveCapT1.Value,
        2 => ReserveCapT2.Value,
        3 => ReserveCapT3.Value,
        4 => ReserveCapT4.Value,
        _ => ReserveCapT5.Value,
    };

    public float GetHireDiscount(int tier) => tier switch
    {
        <= 1 => HireDiscountT1.Value,
        2 => HireDiscountT2.Value,
        3 => HireDiscountT3.Value,
        4 => HireDiscountT4.Value,
        _ => HireDiscountT5.Value,
    };

    public float GetRecruitIntervalSec(int tier) => tier switch
    {
        <= 1 => RecruitIntervalSecT1.Value,
        2 => RecruitIntervalSecT2.Value,
        3 => RecruitIntervalSecT3.Value,
        4 => RecruitIntervalSecT4.Value,
        _ => RecruitIntervalSecT5.Value,
    };

    public int GetRecruitBatch(int tier) => tier switch
    {
        <= 1 => RecruitBatchT1.Value,
        2 => RecruitBatchT2.Value,
        3 => RecruitBatchT3.Value,
        4 => RecruitBatchT4.Value,
        _ => RecruitBatchT5.Value,
    };

    public float GetStorageM3(int tier) => tier switch
    {
        <= 1 => StorageM3T1.Value,
        2 => StorageM3T2.Value,
        3 => StorageM3T3.Value,
        4 => StorageM3T4.Value,
        _ => StorageM3T5.Value,
    };
}

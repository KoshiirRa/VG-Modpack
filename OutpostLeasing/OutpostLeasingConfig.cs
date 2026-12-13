using BepInEx.Configuration;
using Source.Galaxy;

namespace OutpostLeasing
{
    public sealed class OutpostLeasingConfig
    {
        public ConfigEntry<bool> Enabled { get; }
        public ConfigEntry<ReputationLevel> MinReputationOneSlot { get; }
        public ConfigEntry<ReputationLevel> MinReputationTwoSlots { get; }
        public ConfigEntry<long> LeaseCreditReserve { get; }
        public ConfigEntry<float> UpkeepBillingIntervalSeconds { get; }
        public ConfigEntry<long> UpkeepPerHourT1 { get; }
        public ConfigEntry<long> UpkeepPerHourT2 { get; }
        public ConfigEntry<long> UpkeepPerHourT3 { get; }
        public ConfigEntry<long> UpkeepPerHourT4 { get; }
        public ConfigEntry<long> UpkeepPerHourT5 { get; }
        public ConfigEntry<float> TurnkeyLeaseMultiplier { get; }
        public ConfigEntry<long> BuyoutFeeT1 { get; }
        public ConfigEntry<long> BuyoutFeeT2 { get; }
        public ConfigEntry<long> BuyoutFeeT3 { get; }
        public ConfigEntry<long> BuyoutFeeT4 { get; }
        public ConfigEntry<long> BuyoutFeeT5 { get; }
        public ConfigEntry<bool> AllowAlliedRaidDefense { get; }
        public ConfigEntry<bool> VerboseLog { get; }

        public OutpostLeasingConfig(ConfigFile config)
        {
            Enabled = config.Bind("General", "Enabled", true,
                "Master switch for Outpost Leasing.");

            MinReputationOneSlot = config.Bind("Standing", "MinReputationOneSlot", ReputationLevel.Distinguished,
                "Minimum standing with a system's owning faction to lease 1 outpost slot.");
            MinReputationTwoSlots = config.Bind("Standing", "MinReputationTwoSlots", ReputationLevel.Exalted,
                "Minimum standing with a system's owning faction to lease 2 outpost slots.");

            LeaseCreditReserve = config.Bind("Economy", "LeaseCreditReserve", 10000000L,
                "Minimum credits kept in reserve; leased outposts pause cleanly instead of draining credits below this floor.");
            UpkeepBillingIntervalSeconds = config.Bind("Economy", "UpkeepBillingIntervalSeconds", 900f,
                "How often (in in-game seconds) recurring lease upkeep is billed (default 900 = every 15 minutes).");

            UpkeepPerHourT1 = config.Bind("Economy", "UpkeepPerHourT1", 50000L, "Slot lease upkeep per hour for a Tier 1 leased outpost.");
            UpkeepPerHourT2 = config.Bind("Economy", "UpkeepPerHourT2", 150000L, "Slot lease upkeep per hour for a Tier 2 leased outpost.");
            UpkeepPerHourT3 = config.Bind("Economy", "UpkeepPerHourT3", 400000L, "Slot lease upkeep per hour for a Tier 3 leased outpost.");
            UpkeepPerHourT4 = config.Bind("Economy", "UpkeepPerHourT4", 1000000L, "Slot lease upkeep per hour for a Tier 4 leased outpost.");
            UpkeepPerHourT5 = config.Bind("Economy", "UpkeepPerHourT5", 2500000L, "Slot lease upkeep per hour for a Tier 5 leased outpost.");

            TurnkeyLeaseMultiplier = config.Bind("Economy", "TurnkeyLeaseMultiplier", 2.5f,
                "Upkeep multiplier for turnkey-leased NPC stations (leasing an existing NPC FactionStation directly instead of buying out the slot and building your own).");

            BuyoutFeeT1 = config.Bind("Buyout", "BuyoutFeeT1", 2500000L, "One-time credit fee to buy out a Tier 1 non-Defense NPC FactionStation slot.");
            BuyoutFeeT2 = config.Bind("Buyout", "BuyoutFeeT2", 7500000L, "One-time credit fee to buy out a Tier 2 non-Defense NPC FactionStation slot.");
            BuyoutFeeT3 = config.Bind("Buyout", "BuyoutFeeT3", 20000000L, "One-time credit fee to buy out a Tier 3 non-Defense NPC FactionStation slot.");
            BuyoutFeeT4 = config.Bind("Buyout", "BuyoutFeeT4", 50000000L, "One-time credit fee to buy out a Tier 4 non-Defense NPC FactionStation slot.");
            BuyoutFeeT5 = config.Bind("Buyout", "BuyoutFeeT5", 100000000L, "One-time credit fee to buy out a Tier 5 non-Defense NPC FactionStation slot.");

            AllowAlliedRaidDefense = config.Bind("Defense", "AllowAlliedRaidDefense", true,
                "When true, the allied faction that owns the system automatically rallies its defense patrols to defend your raided leased outposts.");

            VerboseLog = config.Bind("Debug", "VerboseLog", false,
                "Log detailed lease upkeep, suspension, buyout, and turnkey conversion events.");
        }

        public long GetSlotUpkeepPerHour(int tier)
        {
            return tier switch
            {
                <= 1 => UpkeepPerHourT1.Value,
                2 => UpkeepPerHourT2.Value,
                3 => UpkeepPerHourT3.Value,
                4 => UpkeepPerHourT4.Value,
                _ => UpkeepPerHourT5.Value
            };
        }

        public long GetBuyoutFee(int tier)
        {
            return tier switch
            {
                <= 1 => BuyoutFeeT1.Value,
                2 => BuyoutFeeT2.Value,
                3 => BuyoutFeeT3.Value,
                4 => BuyoutFeeT4.Value,
                _ => BuyoutFeeT5.Value
            };
        }
    }
}

using System;
using BepInEx.Configuration;
using CustomOutposts.Academy;
using Source.Galaxy;

namespace CustomOutposts.CommsBeacon;

/// <summary>
/// BepInEx configuration for the Comms Beacon Outpost: placement caps, storage, channel slots and range by tier,
/// and what each channel does at each tier. Every per-tier list is a comma-separated value for Tiers 1-5.
/// </summary>
public sealed class CommsBeaconConfig
{
    public static readonly float[] DefaultStorageM3ByTier = { 5000f, 10000f, 15000f, 20000f, 25000f };
    public static readonly int[] DefaultMaxChannelsByTier = { 1, 1, 1, 2, 2 };
    public static readonly int[] DefaultRangeHopsByTier = { 0, 0, 0, 1, 2 };

    public static readonly float[] DefaultTradeRevenuePctByTier = { 5f, 7f, 9f, 12f, 15f };
    public static readonly float[] DefaultPropagandaAttackerPctByTier = { 5f, 8f, 11f, 14f, 18f };
    public static readonly int[] DefaultPropagandaReputationByTier = { 20, 30, 40, 60, 80 };
    public static readonly float[] DefaultTelemetryFleetPctByTier = { 5f, 8f, 11f, 14f, 18f };
    public static readonly float[] DefaultEarlyWarningFirepowerPctByTier = { 15f, 25f, 35f, 45f, 60f };
    public static readonly float[] DefaultEarlyWarningDrainSlowPctByTier = { 20f, 30f, 45f, 60f, 75f };

    public const string DefaultStorageCsv = "5000,10000,15000,20000,25000";
    public const string DefaultMaxChannelsCsv = "1,1,1,2,2";
    public const string DefaultRangeHopsCsv = "0,0,0,1,2";
    public const string DefaultTradeRevenueCsv = "5,7,9,12,15";
    public const string DefaultPropagandaAttackerCsv = "5,8,11,14,18";
    public const string DefaultPropagandaReputationCsv = "20,30,40,60,80";
    public const string DefaultTelemetryFleetCsv = "5,8,11,14,18";
    public const string DefaultEarlyWarningFirepowerCsv = "15,25,35,45,60";
    public const string DefaultEarlyWarningDrainSlowCsv = "20,30,45,60,75";

    public const int DefaultMaxPerSector = 2;
    public const int DefaultMaxEmpireWide = 0;
    public const float DefaultAlertCooldownMinutes = 10f;

    public ConfigEntry<int> MaxPerSector { get; }
    public ConfigEntry<int> MaxEmpireWide { get; }
    public ConfigEntry<string> StorageM3ByTier { get; }

    public ConfigEntry<string> MaxChannelsByTier { get; }
    public ConfigEntry<string> RangeSectorHopsByTier { get; }
    public ConfigEntry<BeaconChannel> DefaultChannel { get; }

    public ConfigEntry<string> TradeRevenueBonusPctByTier { get; }

    public ConfigEntry<string> PropagandaAttackerWeakenPctByTier { get; }
    public ConfigEntry<string> PropagandaReputationPerHourByTier { get; }
    public ConfigEntry<ReputationLevel> PropagandaReputationCap { get; }

    public ConfigEntry<string> TelemetryFleetStrengthPctByTier { get; }

    public ConfigEntry<string> EarlyWarningFirepowerPctByTier { get; }
    public ConfigEntry<string> EarlyWarningDrainSlowPctByTier { get; }
    public ConfigEntry<bool> EarlyWarningAlerts { get; }
    public ConfigEntry<float> EarlyWarningAlertCooldownMinutes { get; }

    public ConfigEntry<bool> VerboseLog { get; }

    public CommsBeaconConfig(ConfigFile config)
    {
        MaxPerSector = config.Bind("CommsBeacon.Placement", "MaxPerSector", DefaultMaxPerSector,
            "Maximum number of Comms Beacon Outposts allowed per sector (0 = no per-sector cap beyond 1 per system). " +
            "Beacons do not stack, but two in one sector can run different channels.");
        MaxEmpireWide = config.Bind("CommsBeacon.Placement", "MaxEmpireWide", DefaultMaxEmpireWide,
            "Maximum number of Comms Beacon Outposts allowed across your entire empire (0 = unlimited).");
        StorageM3ByTier = config.Bind("CommsBeacon.Storage", "StorageM3ByTier", DefaultStorageCsv,
            "Comma-separated material storage capacity (m³) for Tiers 1-5.");

        MaxChannelsByTier = config.Bind("CommsBeacon.Channels", "MaxChannelsByTier", DefaultMaxChannelsCsv,
            "Comma-separated number of channels a beacon broadcasts at once for Tiers 1-5.");
        RangeSectorHopsByTier = config.Bind("CommsBeacon.Channels", "RangeSectorHopsByTier", DefaultRangeHopsCsv,
            "Comma-separated broadcast range in sector hops for Tiers 1-5: 0 = home sector only, 1 = home sector and its " +
            "neighbours, and so on. Hops follow the game's own gates between sectors (like Depot Outpost reach). " +
            "Beacons do not stack: in each sector the highest-tier beacon on a channel sets that channel's strength.");
        DefaultChannel = config.Bind("CommsBeacon.Channels", "DefaultChannel", BeaconChannel.EarlyWarning,
            "Channel a newly built beacon starts broadcasting on. Channels can be changed at any time, for free, from the Station Window.");

        TradeRevenueBonusPctByTier = config.Bind("CommsBeacon.Trade", "TradeRevenueBonusPctByTier", DefaultTradeRevenueCsv,
            "Trade channel: comma-separated extra credits (% of the sale) your Trading outposts in range earn whenever " +
            "a Trade Bay ship sells cargo, for Tiers 1-5.");

        PropagandaAttackerWeakenPctByTier = config.Bind("CommsBeacon.Propaganda", "AttackerWeakenPctByTier", DefaultPropagandaAttackerCsv,
            "Propaganda channel: comma-separated cut (%) to the strength of hostile fleets besieging or raiding your systems " +
            "and outposts in range, in battles fought while you are elsewhere, for Tiers 1-5 (capped at 90%).");
        PropagandaReputationPerHourByTier = config.Bind("CommsBeacon.Propaganda", "ReputationPerHourByTier", DefaultPropagandaReputationCsv,
            "Propaganda channel: comma-separated reputation gained per hour (of game time) with every faction that is not at " +
            "war with you and owns a system in range, for Tiers 1-5. Each faction gains it once, from its strongest beacon.");
        PropagandaReputationCap = config.Bind("CommsBeacon.Propaganda", "ReputationCap", ReputationLevel.Respected,
            "Propaganda channel: reputation stops rising once a faction regards you this well.");

        TelemetryFleetStrengthPctByTier = config.Bind("CommsBeacon.Telemetry", "FleetStrengthPctByTier", DefaultTelemetryFleetCsv,
            "Fleet Telemetry channel: comma-separated extra battle strength (% of fleet points) for your Empire fleets " +
            "stationed in a system in range, for Tiers 1-5. Applies to the Conquest battle simulation and strength " +
            "estimates, not to ships you fight beside in person.");

        EarlyWarningFirepowerPctByTier = config.Bind("CommsBeacon.EarlyWarning", "StationFirepowerPctByTier", DefaultEarlyWarningFirepowerCsv,
            "Early Warning channel: comma-separated extra station firepower (%) for your systems under siege and your " +
            "outposts under raid in range, for Tiers 1-5.");
        EarlyWarningDrainSlowPctByTier = config.Bind("CommsBeacon.EarlyWarning", "SiegeDrainSlowPctByTier", DefaultEarlyWarningDrainSlowCsv,
            "Early Warning channel: comma-separated percentage longer your stations' hull holds out in sieges and raids " +
            "fought while you are elsewhere, for Tiers 1-5 (e.g. 50 = hull drains at 1/1.5 of the normal rate).");
        EarlyWarningAlerts = config.Bind("CommsBeacon.EarlyWarning", "Alerts", true,
            "Early Warning channel: post an Empire Log alert (and a notification) when a hostile Conquest fleet sets out " +
            "to attack or raid a system of yours in range.");
        EarlyWarningAlertCooldownMinutes = config.Bind("CommsBeacon.EarlyWarning", "AlertCooldownMinutes", DefaultAlertCooldownMinutes,
            "Minutes before the same fleet heading for the same system is reported again.");

        VerboseLog = config.Bind("CommsBeacon.Debug", "VerboseLog", false,
            "Log channel changes, alerts, trade bonuses and reputation ticks.");
    }

    public float GetStorageM3(int tier) => Math.Max(1000f, OfficerAcademyConfig.ParseFloatTier(StorageM3ByTier.Value, tier, DefaultStorageM3ByTier));
    public int GetMaxChannels(int tier) => Math.Max(0, Math.Min(CommsBeaconRules.ChannelCount, OfficerAcademyConfig.ParseIntTier(MaxChannelsByTier.Value, tier, DefaultMaxChannelsByTier)));
    public int GetRangeHops(int tier) => Math.Max(0, OfficerAcademyConfig.ParseIntTier(RangeSectorHopsByTier.Value, tier, DefaultRangeHopsByTier));

    public float GetTradeRevenuePct(int tier) => Pct(TradeRevenueBonusPctByTier.Value, tier, DefaultTradeRevenuePctByTier);
    public float GetPropagandaAttackerPct(int tier) => Math.Min(90f, Pct(PropagandaAttackerWeakenPctByTier.Value, tier, DefaultPropagandaAttackerPctByTier));
    public int GetPropagandaReputation(int tier) => Math.Max(0, OfficerAcademyConfig.ParseIntTier(PropagandaReputationPerHourByTier.Value, tier, DefaultPropagandaReputationByTier));
    public float GetTelemetryFleetPct(int tier) => Pct(TelemetryFleetStrengthPctByTier.Value, tier, DefaultTelemetryFleetPctByTier);
    public float GetEarlyWarningFirepowerPct(int tier) => Pct(EarlyWarningFirepowerPctByTier.Value, tier, DefaultEarlyWarningFirepowerPctByTier);
    public float GetEarlyWarningDrainSlowPct(int tier) => Pct(EarlyWarningDrainSlowPctByTier.Value, tier, DefaultEarlyWarningDrainSlowPctByTier);

    public double GetAlertCooldownSeconds()
    {
        float minutes = EarlyWarningAlertCooldownMinutes.Value;
        if (float.IsNaN(minutes) || minutes < 0f) minutes = DefaultAlertCooldownMinutes;
        return minutes * 60.0;
    }

    /// <summary>One line on what <paramref name="channel"/> does at <paramref name="tier"/>.</summary>
    public string DescribeEffect(BeaconChannel channel, int tier) => channel switch
    {
        BeaconChannel.Trade => $"Trade Bay sales {CommsBeaconRules.FormatPct(GetTradeRevenuePct(tier))} credits",
        BeaconChannel.Propaganda => $"Attackers {FormatCut(GetPropagandaAttackerPct(tier))} strength, +{GetPropagandaReputation(tier)} rep/h (to {PropagandaReputationCap.Value})",
        BeaconChannel.Telemetry => $"Empire fleets {CommsBeaconRules.FormatPct(GetTelemetryFleetPct(tier))} battle strength",
        BeaconChannel.EarlyWarning => $"Station firepower {CommsBeaconRules.FormatPct(GetEarlyWarningFirepowerPct(tier))}, hull holds {CommsBeaconRules.FormatPct(GetEarlyWarningDrainSlowPct(tier))} longer" +
                                      (EarlyWarningAlerts.Value ? ", attack alerts" : string.Empty),
        _ => channel.ToString(),
    };

    private static string FormatCut(float pct) => "-" + CommsBeaconRules.FormatPct(pct).Substring(1);

    private static float Pct(string csv, int tier, float[] defaults)
    {
        float value = OfficerAcademyConfig.ParseFloatTier(csv, tier, defaults);
        return float.IsNaN(value) || float.IsInfinity(value) ? 0f : Math.Max(0f, value);
    }
}

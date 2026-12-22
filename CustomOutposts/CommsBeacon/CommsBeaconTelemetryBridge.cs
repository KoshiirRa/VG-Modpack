using System;
using System.Collections.Generic;
using Source.Galaxy.POI;

namespace CustomOutposts.CommsBeacon;

/// <summary>Plain facts about one broadcasting channel of a beacon, gathered from the game for the telemetry bridge.</summary>
public struct BeaconChannelTelemetryInfo
{
    public BeaconChannel Channel;
    public string Effect;
    /// <summary>Sectors in range where this beacon is the one that counts on this channel.</summary>
    public int WinningSectors;
    public int TotalSectors;
}

/// <summary>
/// Zero-dependency reflection bridge queried by EchoMonitor to show Comms Beacon Outposts on the Empire &amp;
/// Refining tab. Read-only: it never creates state or changes channels.
/// </summary>
public static class CommsBeaconTelemetryBridge
{
    public static Dictionary<string, object> GetCommsBeaconTelemetry(PlayerStation station)
    {
        if (station == null || !CommsBeaconService.IsBeacon(station))
            return null;

        var cfg = Plugin.CommsBeaconConfig;
        if (cfg == null) return null;

        int tier = station.tier;
        CommsBeaconService.TryGetState(station.guid, out var state);
        var channels = new List<BeaconChannelTelemetryInfo>();
        if (state != null)
        {
            var reach = CommsBeaconService.GetChannelReach(station);
            foreach (var channel in CommsBeaconRules.EffectiveChannels(state.Channels, cfg.GetMaxChannels(tier)))
            {
                reach.TryGetValue(channel, out var r);
                channels.Add(new BeaconChannelTelemetryInfo
                {
                    Channel = channel,
                    Effect = cfg.DescribeEffect(channel, tier),
                    WinningSectors = r.winning,
                    TotalSectors = r.total,
                });
            }
        }

        return BuildTelemetry(
            state,
            CommsBeaconService.IsActive(station),
            tier,
            cfg.GetMaxChannels(tier),
            cfg.GetRangeHops(tier),
            CommsBeaconService.GetSectorNamesInRange(station),
            channels);
    }

    /// <summary>Builds the telemetry dictionary from plain values, so it can be tested without a game.</summary>
    public static Dictionary<string, object> BuildTelemetry(
        CommsBeaconState state,
        bool active,
        int tier,
        int maxChannels,
        int rangeHops,
        IReadOnlyList<string> sectorsInRange,
        IReadOnlyList<BeaconChannelTelemetryInfo> channels)
    {
        state ??= new CommsBeaconState();
        channels ??= Array.Empty<BeaconChannelTelemetryInfo>();
        sectorsInRange ??= Array.Empty<string>();

        var rows = new List<Dictionary<string, object>>();
        foreach (var info in channels)
        {
            rows.Add(new Dictionary<string, object>
            {
                { "channel", info.Channel.ToString() },
                { "name", CommsBeaconRules.DisplayName(info.Channel) },
                { "effect", info.Effect ?? string.Empty },
                { "winningSectors", info.WinningSectors },
                { "totalSectors", info.TotalSectors },
                { "overridden", info.TotalSectors > 0 && info.WinningSectors < info.TotalSectors },
            });
        }

        int max = Math.Max(0, maxChannels);
        return new Dictionary<string, object>
        {
            { "active", active },
            { "tier", tier },
            { "maxChannels", max },
            { "channelCount", rows.Count },
            { "rangeHops", Math.Max(0, rangeHops) },
            { "rangeText", CommsBeaconRules.DescribeRange(rangeHops) },
            { "sectorsInRange", new List<string>(sectorsInRange) },
            { "slotsUsedPct", max > 0 ? Math.Round(Math.Min(100.0, rows.Count * 100.0 / max), 1) : 0.0 },
            { "totalAlerts", state.TotalAlertsPosted },
            { "totalTradeBonus", (double)state.TotalTradeBonusCredits },
            { "totalReputation", (double)state.TotalReputationGranted },
            { "channels", rows },
        };
    }
}

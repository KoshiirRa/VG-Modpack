using System;
using System.Collections.Generic;
using System.Globalization;

namespace CustomOutposts.CommsBeacon;

/// <summary>The broadcast channels a Comms Beacon Outpost can run. Stored by name in the save.</summary>
public enum BeaconChannel
{
    /// <summary>Trade Bay sales by your outposts in range earn more.</summary>
    Trade = 0,
    /// <summary>Hostile fleets attacking you in range fight weaker; slow reputation gain with non-hostile local factions.</summary>
    Propaganda = 1,
    /// <summary>Your Empire fleets in range fight stronger.</summary>
    Telemetry = 2,
    /// <summary>Your stations in range defend harder, lose hull slower in off-screen sieges and raids, and you are warned of attacks.</summary>
    EarlyWarning = 3,
}

/// <summary>What happened when the player clicked a channel.</summary>
public enum ChannelToggleResult
{
    Enabled = 0,
    Disabled,
    /// <summary>The only slot was taken: the new channel replaced the old one.</summary>
    Replaced,
    /// <summary>Every slot is taken (and there is more than one): turn a channel off first.</summary>
    Full,
    /// <summary>The beacon has no channel slots at all.</summary>
    NoSlots,
}

/// <summary>One beacon as the coverage builder sees it.</summary>
public sealed class BeaconSource
{
    public string StationGuid = string.Empty;
    public string SectorGuid = string.Empty;
    public int Tier;
    /// <summary>Range in sector hops (0 = home sector only).</summary>
    public int RangeHops;
    public int MaxChannels;
    public bool Active;
    public IReadOnlyList<BeaconChannel> Channels = Array.Empty<BeaconChannel>();
}

/// <summary>The beacon that covers a sector for one channel: its tier and station.</summary>
public readonly struct BeaconHit
{
    public readonly int Tier;
    public readonly string StationGuid;

    public BeaconHit(int tier, string stationGuid)
    {
        Tier = tier;
        StationGuid = stationGuid ?? string.Empty;
    }

    public bool Covered => Tier > 0;

    public static readonly BeaconHit None = new BeaconHit(0, string.Empty);
}

/// <summary>
/// Which beacon covers which sector, per channel. Built from every active beacon; the highest tier wins a sector
/// (ties go to the lower station guid, so the answer never flickers between equal beacons).
/// </summary>
public sealed class BeaconCoverage
{
    private readonly Dictionary<string, BeaconHit>[] _byChannel;

    public BeaconCoverage()
    {
        _byChannel = new Dictionary<string, BeaconHit>[CommsBeaconRules.ChannelCount];
        for (int i = 0; i < _byChannel.Length; i++) _byChannel[i] = new Dictionary<string, BeaconHit>(StringComparer.Ordinal);
    }

    public static readonly BeaconCoverage Empty = new BeaconCoverage();

    public BeaconHit Get(BeaconChannel channel, string sectorGuid)
    {
        if (string.IsNullOrEmpty(sectorGuid) || !CommsBeaconRules.IsKnown(channel)) return BeaconHit.None;
        return _byChannel[(int)channel].TryGetValue(sectorGuid, out var hit) ? hit : BeaconHit.None;
    }

    /// <summary>Every sector covered on <paramref name="channel"/>, with the beacon that wins it.</summary>
    public IReadOnlyDictionary<string, BeaconHit> Sectors(BeaconChannel channel)
        => CommsBeaconRules.IsKnown(channel) ? _byChannel[(int)channel] : new Dictionary<string, BeaconHit>();

    internal void Offer(BeaconChannel channel, string sectorGuid, BeaconHit hit)
    {
        var map = _byChannel[(int)channel];
        if (!map.TryGetValue(sectorGuid, out var current) || CommsBeaconRules.Beats(hit, current))
            map[sectorGuid] = hit;
    }
}

/// <summary>
/// Pure Comms Beacon rules: channel slots and toggling, range coverage with highest-tier-wins, and the numbers each
/// effect applies. Nothing here touches Unity or game state.
/// </summary>
public static class CommsBeaconRules
{
    public const int ChannelCount = 4;

    public static readonly BeaconChannel[] AllChannels =
    {
        BeaconChannel.EarlyWarning, BeaconChannel.Trade, BeaconChannel.Propaganda, BeaconChannel.Telemetry,
    };

    public static bool IsKnown(BeaconChannel channel) => (int)channel >= 0 && (int)channel < ChannelCount;

    public static string DisplayName(BeaconChannel channel) => channel switch
    {
        BeaconChannel.Trade => "Trade",
        BeaconChannel.Propaganda => "Propaganda",
        BeaconChannel.Telemetry => "Fleet Telemetry",
        BeaconChannel.EarlyWarning => "Early Warning",
        _ => channel.ToString(),
    };

    public static bool TryParse(string text, out BeaconChannel channel)
    {
        channel = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        if (!Enum.TryParse(text.Trim(), ignoreCase: true, out BeaconChannel parsed) || !IsKnown(parsed)) return false;
        // Enum.TryParse accepts numbers too; only names are saved, so only names are read.
        if (int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out _)) return false;
        channel = parsed;
        return true;
    }

    /// <summary>
    /// The channels that actually broadcast: known, without repeats, and no more than <paramref name="maxChannels"/>
    /// (the first ones chosen win, e.g. after the slot count was lowered in the config).
    /// </summary>
    public static List<BeaconChannel> EffectiveChannels(IEnumerable<BeaconChannel> chosen, int maxChannels)
    {
        var result = new List<BeaconChannel>();
        if (chosen == null || maxChannels <= 0) return result;
        foreach (var channel in chosen)
        {
            if (result.Count >= maxChannels) break;
            if (IsKnown(channel) && !result.Contains(channel)) result.Add(channel);
        }
        return result;
    }

    /// <summary>
    /// Turns <paramref name="channel"/> on or off in <paramref name="channels"/> (changed in place). With one slot a
    /// new channel replaces the old one; with several slots all taken the click is refused.
    /// </summary>
    public static ChannelToggleResult Toggle(List<BeaconChannel> channels, BeaconChannel channel, int maxChannels)
    {
        if (channels == null || !IsKnown(channel)) return ChannelToggleResult.NoSlots;

        var effective = EffectiveChannels(channels, maxChannels);
        channels.Clear();
        channels.AddRange(effective);

        if (channels.Remove(channel)) return ChannelToggleResult.Disabled;
        if (maxChannels <= 0) return ChannelToggleResult.NoSlots;
        if (channels.Count < maxChannels)
        {
            channels.Add(channel);
            return ChannelToggleResult.Enabled;
        }
        if (maxChannels == 1)
        {
            channels.Clear();
            channels.Add(channel);
            return ChannelToggleResult.Replaced;
        }
        return ChannelToggleResult.Full;
    }

    /// <summary>True when <paramref name="a"/> should cover a sector instead of <paramref name="b"/>.</summary>
    public static bool Beats(BeaconHit a, BeaconHit b)
    {
        if (a.Tier != b.Tier) return a.Tier > b.Tier;
        return string.CompareOrdinal(a.StationGuid, b.StationGuid) < 0;
    }

    /// <summary>
    /// Builds the coverage map. <paramref name="sectorsWithin"/> returns every sector guid within the given number of
    /// sector hops of a sector guid (including itself). Inactive beacons and beacons with no sector cover nothing.
    /// </summary>
    public static BeaconCoverage BuildCoverage(IEnumerable<BeaconSource> beacons, Func<string, int, IEnumerable<string>> sectorsWithin)
    {
        var coverage = new BeaconCoverage();
        if (beacons == null || sectorsWithin == null) return coverage;

        foreach (var beacon in beacons)
        {
            if (beacon == null || !beacon.Active || beacon.Tier <= 0 || string.IsNullOrEmpty(beacon.SectorGuid)) continue;
            var channels = EffectiveChannels(beacon.Channels, beacon.MaxChannels);
            if (channels.Count == 0) continue;

            var sectors = sectorsWithin(beacon.SectorGuid, Math.Max(0, beacon.RangeHops));
            if (sectors == null) continue;
            var hit = new BeaconHit(beacon.Tier, beacon.StationGuid);
            bool homeSeen = false;
            foreach (var sector in sectors)
            {
                if (string.IsNullOrEmpty(sector)) continue;
                if (string.Equals(sector, beacon.SectorGuid, StringComparison.Ordinal)) homeSeen = true;
                foreach (var channel in channels) coverage.Offer(channel, sector, hit);
            }
            // A beacon always covers its own sector, whatever the graph says.
            if (!homeSeen)
            {
                foreach (var channel in channels) coverage.Offer(channel, beacon.SectorGuid, hit);
            }
        }
        return coverage;
    }

    /// <summary>
    /// For reputation: which beacon wins each faction. <paramref name="candidates"/> lists, for every covered system a
    /// faction owns, the beacon covering it. The highest tier wins the faction (ties: lower station guid), so a
    /// faction only gains reputation once, from its strongest beacon.
    /// </summary>
    public static Dictionary<string, BeaconHit> ResolveFactionWinners(IEnumerable<(string factionId, BeaconHit hit)> candidates)
    {
        var winners = new Dictionary<string, BeaconHit>(StringComparer.Ordinal);
        if (candidates == null) return winners;
        foreach (var (factionId, hit) in candidates)
        {
            if (string.IsNullOrEmpty(factionId) || !hit.Covered) continue;
            if (!winners.TryGetValue(factionId, out var current) || Beats(hit, current))
                winners[factionId] = hit;
        }
        return winners;
    }

    /// <summary>
    /// Reputation to add this tick: <paramref name="rate"/>, but never past <paramref name="capThreshold"/>, and nothing
    /// when the standing is already there or above.
    /// </summary>
    public static int ReputationGain(int current, int rate, int capThreshold)
    {
        if (rate <= 0 || current >= capThreshold) return 0;
        long room = (long)capThreshold - current;
        return (int)Math.Min(rate, room);
    }

    /// <summary>Multiplier for hull lost per off-screen round when the station holds out <paramref name="slowPct"/>% longer.</summary>
    public static float DrainMultiplier(float slowPct)
    {
        if (slowPct <= 0f || float.IsNaN(slowPct)) return 1f;
        return 1f / (1f + slowPct / 100f);
    }

    /// <summary>Station hull after a round when only <paramref name="multiplier"/> of the hull it lost is kept lost.</summary>
    public static float SlowDrain(float hullBefore, float hullAfter, float multiplier)
    {
        if (hullAfter >= hullBefore) return hullAfter;
        if (multiplier >= 1f || float.IsNaN(multiplier)) return hullAfter;
        float m = Math.Max(0f, multiplier);
        return Math.Max(0f, hullBefore - (hullBefore - hullAfter) * m);
    }

    /// <summary><paramref name="value"/> raised by <paramref name="pct"/> percent (negative percentages are ignored).</summary>
    public static float Boost(float value, float pct) => pct > 0f ? value * (1f + pct / 100f) : value;

    /// <summary><paramref name="value"/> cut by <paramref name="pct"/> percent, capped at 90% so an attacker never fights at zero.</summary>
    public static float Weaken(float value, float pct)
    {
        if (pct <= 0f) return value;
        return value * (1f - Math.Min(90f, pct) / 100f);
    }

    /// <summary>Extra credits for a sale of <paramref name="earned"/> at <paramref name="pct"/> percent, rounded down.</summary>
    public static long TradeBonus(long earned, float pct)
    {
        if (earned <= 0 || pct <= 0f) return 0L;
        return (long)Math.Floor(earned * (double)pct / 100.0);
    }

    /// <summary>
    /// Whether to post an early-warning alert for <paramref name="key"/> at <paramref name="now"/>. Remembers the time
    /// in <paramref name="lastAlerts"/> when it says yes; a repeat inside <paramref name="cooldownSeconds"/> is skipped.
    /// </summary>
    public static bool ShouldAlert(Dictionary<string, double> lastAlerts, string key, double now, double cooldownSeconds)
    {
        if (lastAlerts == null || string.IsNullOrEmpty(key)) return false;
        if (lastAlerts.TryGetValue(key, out double last) && now >= last && now - last < Math.Max(0.0, cooldownSeconds))
            return false;
        lastAlerts[key] = now;
        return true;
    }

    /// <summary>Drops remembered alerts older than <paramref name="cooldownSeconds"/> so the memo stays small.</summary>
    public static void PruneAlerts(Dictionary<string, double> lastAlerts, double now, double cooldownSeconds)
    {
        if (lastAlerts == null || lastAlerts.Count == 0) return;
        var stale = new List<string>();
        foreach (var kv in lastAlerts)
        {
            if (now < kv.Value || now - kv.Value >= Math.Max(0.0, cooldownSeconds)) stale.Add(kv.Key);
        }
        foreach (var key in stale) lastAlerts.Remove(key);
    }

    public static string DescribeRange(int rangeHops)
    {
        if (rangeHops <= 0) return "Home sector";
        return rangeHops == 1 ? "Home sector +1 sector hop" : $"Home sector +{rangeHops.ToString(CultureInfo.InvariantCulture)} sector hops";
    }

    public static string FormatPct(float pct) => "+" + pct.ToString("0.#", CultureInfo.InvariantCulture) + "%";

    public static string FormatMinutes(double seconds)
    {
        if (seconds <= 0 || double.IsNaN(seconds) || double.IsInfinity(seconds)) return "moments";
        int minutes = (int)Math.Ceiling(seconds / 60.0);
        return minutes == 1 ? "1 minute" : $"{minutes.ToString(CultureInfo.InvariantCulture)} minutes";
    }
}

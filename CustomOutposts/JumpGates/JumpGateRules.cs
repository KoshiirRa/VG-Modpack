using System;
using System.Collections.Generic;
using System.Globalization;

namespace CustomOutposts.JumpGates;

/// <summary>Why two Jump Gate Outposts cannot be linked right now. <see cref="None"/> means they can.</summary>
public enum JumpLinkRefusal
{
    None = 0,
    SameStation,
    Inactive,
    PartnerInactive,
    AlreadyLinked,
    NoFreeLink,
    PartnerNoFreeLink,
    OutOfRange,
    NotEnoughCredits,
}

/// <summary>Which of the two linked gates' tiers sets the link's range.</summary>
public enum RangeTierRule
{
    /// <summary>The lower tier of the two gates decides (both ends must reach).</summary>
    Lower = 0,
    /// <summary>The higher tier of the two gates decides (the stronger gate carries the link).</summary>
    Higher = 1,
}

/// <summary>How a traveller stands with the player, for deciding who may use a player-built gate.</summary>
public enum TravellerStanding
{
    /// <summary>No traveller is known (NPC route planning outside a faction context).</summary>
    Unknown = 0,
    Player,
    Allied,
    Neutral,
    Hostile,
}

/// <summary>Everything <see cref="JumpGateRules.CheckLink"/> needs to decide whether a link may be made.</summary>
public struct JumpLinkCheck
{
    public bool SameStation;
    public bool Active;
    public bool PartnerActive;
    public bool AlreadyLinked;
    public int Links;
    public int MaxLinks;
    public int PartnerLinks;
    public int PartnerMaxLinks;
    /// <summary>Sector hops between the two gates' sectors; negative when no path of sectors connects them.</summary>
    public int SectorHops;
    /// <summary>Allowed range in sector hops; negative means galaxy-wide.</summary>
    public int RangeHops;
    public long Credits;
    public long Cost;
}

/// <summary>One link to rebuild: two stations that list each other, with the gate guid stored at each end.</summary>
public readonly struct JumpLinkPair
{
    public readonly string StationA;
    public readonly string StationB;
    public readonly JumpLinkRecord LinkA;
    public readonly JumpLinkRecord LinkB;

    public JumpLinkPair(string stationA, string stationB, JumpLinkRecord linkA, JumpLinkRecord linkB)
    {
        StationA = stationA;
        StationB = stationB;
        LinkA = linkA;
        LinkB = linkB;
    }
}

/// <summary>
/// Pure Jump Gate Outpost rules: link caps, range by tier, sector-hop search, traffic permissions and the
/// load-time rebuild plan. Nothing here touches Unity or game state.
/// </summary>
public static class JumpGateRules
{
    /// <summary>Range value meaning "anywhere in the galaxy".</summary>
    public const int GalaxyWide = -1;

    /// <summary>Tier whose range applies to a link between gates of <paramref name="tierA"/> and <paramref name="tierB"/>.</summary>
    public static int RangeTier(int tierA, int tierB, RangeTierRule rule)
        => rule == RangeTierRule.Higher ? Math.Max(tierA, tierB) : Math.Min(tierA, tierB);

    /// <summary>
    /// True when two gates <paramref name="sectorHops"/> sector hops apart (negative = not connected) are within
    /// <paramref name="rangeHops"/> (negative = galaxy-wide).
    /// </summary>
    public static bool IsInRange(int sectorHops, int rangeHops)
    {
        if (rangeHops < 0) return true;
        return sectorHops >= 0 && sectorHops <= rangeHops;
    }

    public static string DescribeRange(int rangeHops)
    {
        if (rangeHops < 0) return "Galaxy-wide";
        if (rangeHops == 0) return "Same sector";
        return rangeHops == 1 ? "+1 sector hop" : $"+{rangeHops.ToString(CultureInfo.InvariantCulture)} sector hops";
    }

    public static JumpLinkRefusal CheckLink(JumpLinkCheck c)
    {
        if (c.SameStation) return JumpLinkRefusal.SameStation;
        if (!c.Active) return JumpLinkRefusal.Inactive;
        if (!c.PartnerActive) return JumpLinkRefusal.PartnerInactive;
        if (c.AlreadyLinked) return JumpLinkRefusal.AlreadyLinked;
        if (c.Links >= Math.Max(0, c.MaxLinks)) return JumpLinkRefusal.NoFreeLink;
        if (c.PartnerLinks >= Math.Max(0, c.PartnerMaxLinks)) return JumpLinkRefusal.PartnerNoFreeLink;
        if (!IsInRange(c.SectorHops, c.RangeHops)) return JumpLinkRefusal.OutOfRange;
        if (c.Credits < c.Cost) return JumpLinkRefusal.NotEnoughCredits;
        return JumpLinkRefusal.None;
    }

    public static string Describe(JumpLinkRefusal refusal) => refusal switch
    {
        JumpLinkRefusal.None => "ready",
        JumpLinkRefusal.SameStation => "a gate cannot link to itself",
        JumpLinkRefusal.Inactive => "this gate is not operating (raided or not yours)",
        JumpLinkRefusal.PartnerInactive => "the other gate is not operating (raided or not yours)",
        JumpLinkRefusal.AlreadyLinked => "already linked",
        JumpLinkRefusal.NoFreeLink => "no free link on this gate",
        JumpLinkRefusal.PartnerNoFreeLink => "no free link on the other gate",
        JumpLinkRefusal.OutOfRange => "out of range",
        JumpLinkRefusal.NotEnoughCredits => "not enough credits",
        _ => refusal.ToString(),
    };

    /// <summary>
    /// Breadth-first sector distance from <paramref name="from"/> to <paramref name="to"/> over
    /// <paramref name="neighbours"/>. Returns 0 for the same node, -1 when <paramref name="to"/> is not reached
    /// within <paramref name="maxHops"/> (negative = no limit).
    /// </summary>
    public static int SectorHops<T>(T from, T to, Func<T, IEnumerable<T>> neighbours, int maxHops, IEqualityComparer<T> comparer = null)
        where T : class
    {
        if (from == null || to == null || neighbours == null) return -1;
        comparer ??= EqualityComparer<T>.Default;
        if (comparer.Equals(from, to)) return 0;

        var seen = new HashSet<T>(comparer) { from };
        var queue = new Queue<(T node, int depth)>();
        queue.Enqueue((from, 0));
        while (queue.Count > 0)
        {
            var (node, depth) = queue.Dequeue();
            if (maxHops >= 0 && depth >= maxHops) continue;
            IEnumerable<T> next = neighbours(node);
            if (next == null) continue;
            foreach (var n in next)
            {
                if (n == null || !seen.Add(n)) continue;
                if (comparer.Equals(n, to)) return depth + 1;
                queue.Enqueue((n, depth + 1));
            }
        }
        return -1;
    }

    /// <summary>Sorts a traveller into a <see cref="TravellerStanding"/> from plain facts about its faction.</summary>
    public static TravellerStanding Classify(bool known, bool isPlayer, bool isEnemy, bool meetsAlliedReputation)
    {
        if (!known) return TravellerStanding.Unknown;
        if (isPlayer) return TravellerStanding.Player;
        if (isEnemy) return TravellerStanding.Hostile;
        return meetsAlliedReputation ? TravellerStanding.Allied : TravellerStanding.Neutral;
    }

    /// <summary>
    /// Whether NPC-routed traffic of <paramref name="standing"/> may use a player gate. Player traffic always may;
    /// allied traffic may when <paramref name="allowAllied"/>; neutral, hostile and unknown traffic may not.
    /// </summary>
    public static bool IsNpcTrafficAllowed(TravellerStanding standing, bool allowAllied) => standing switch
    {
        TravellerStanding.Player => true,
        TravellerStanding.Allied => allowAllied,
        _ => false,
    };

    /// <summary>
    /// Plans the load-time rebuild: every link listed by both of its stations becomes one <see cref="JumpLinkPair"/>
    /// (each unordered pair once). Links whose partner does not list them back (or is missing) go to
    /// <paramref name="orphans"/> as (station guid, partner guid) so the caller can forget them.
    /// </summary>
    public static List<JumpLinkPair> PlanRebuild(
        IReadOnlyDictionary<string, IReadOnlyList<JumpLinkRecord>> linksByStation,
        out List<(string station, string partner)> orphans)
    {
        var pairs = new List<JumpLinkPair>();
        orphans = new List<(string station, string partner)>();
        if (linksByStation == null) return pairs;

        var done = new HashSet<string>(StringComparer.Ordinal);
        foreach (var kv in linksByStation)
        {
            string a = kv.Key;
            if (string.IsNullOrEmpty(a) || kv.Value == null) continue;
            foreach (var linkA in kv.Value)
            {
                if (linkA == null || string.IsNullOrEmpty(linkA.PartnerStationGuid)) continue;
                string b = linkA.PartnerStationGuid;
                if (string.Equals(a, b, StringComparison.Ordinal))
                {
                    orphans.Add((a, b));
                    continue;
                }

                JumpLinkRecord linkB = null;
                if (linksByStation.TryGetValue(b, out var bLinks) && bLinks != null)
                {
                    foreach (var candidate in bLinks)
                    {
                        if (candidate != null && string.Equals(candidate.PartnerStationGuid, a, StringComparison.Ordinal))
                        {
                            linkB = candidate;
                            break;
                        }
                    }
                }

                if (linkB == null)
                {
                    orphans.Add((a, b));
                    continue;
                }

                string key = string.CompareOrdinal(a, b) < 0 ? a + "|" + b : b + "|" + a;
                if (!done.Add(key)) continue;
                pairs.Add(new JumpLinkPair(a, b, linkA, linkB));
            }
        }
        return pairs;
    }
}

using System.Collections.Generic;
using System.Linq;
using CustomOutposts.JumpGates;
using Source.Galaxy;
using Source.Galaxy.POI;
using Source.Galaxy.Trade;
using Source.Player;
using UnityEngine;

namespace CustomOutposts.Depot;

/// <summary>
/// Resolves sector adjacency, Depot Outpost hop reach, transitive depot relay clusters,
/// and nearest-first depot selection across both ConquestStation depots and Depot Outposts.
/// </summary>
public static class DepotNetworkGraph
{
    public const int MaxRouteJumps = 200;

    /// <summary>
    /// How long a computed cluster or depot list is reused. The vanilla Forge window asks for depot stock once per
    /// ingredient of every recipe row twice a second, and each answer used to rebuild the relay cluster and sort
    /// depots by jump distance from scratch. A one-second reuse keeps the answers effectively live.
    /// </summary>
    public const long LookupCacheMs = 1000;

    private static readonly TimedLookupCache<string, HashSet<string>> ClusterCache =
        new TimedLookupCache<string, HashSet<string>>(LookupCacheMs, comparer: System.StringComparer.Ordinal);

    private static readonly TimedLookupCache<(SystemMapData Origin, SpaceStation Exclude), List<SpaceStation>> ReachableCache =
        new TimedLookupCache<(SystemMapData Origin, SpaceStation Exclude), List<SpaceStation>>(LookupCacheMs);

    /// <summary>Forget cached clusters and depot lists, e.g. when a Depot Outpost is removed.</summary>
    public static void InvalidateLookups()
    {
        ClusterCache.Clear();
        ReachableCache.Clear();
    }

    /// <summary>Forget the sector adjacency too (a sector or a Subspace Frontier link was added or removed).</summary>
    public static void InvalidateSectorGraph()
    {
        _sectorAdjacency = null;
        InvalidateLookups();
    }

    private static GalaxyMapData _cachedGalaxy;
    private static Dictionary<string, HashSet<string>> _sectorAdjacency;
    private static Dictionary<string, SectorMapData> _sectorsByGuid;

    private static void EnsureSectorGraph()
    {
        var galaxy = GalaxyMapData.current;
        if (galaxy == null) return;
        if (ReferenceEquals(galaxy, _cachedGalaxy) && _sectorAdjacency != null) return;

        _cachedGalaxy = galaxy;
        _sectorAdjacency = new Dictionary<string, HashSet<string>>();
        _sectorsByGuid = new Dictionary<string, SectorMapData>();

        foreach (var sector in galaxy.allSectors)
        {
            if (sector == null || string.IsNullOrEmpty(sector.guid)) continue;
            _sectorsByGuid[sector.guid] = sector;
            if (!_sectorAdjacency.ContainsKey(sector.guid))
                _sectorAdjacency[sector.guid] = new HashSet<string>();
        }

        foreach (var system in galaxy.allSystems)
        {
            var fromSector = system?.sector;
            if (fromSector == null || string.IsNullOrEmpty(fromSector.guid)) continue;

            if (!_sectorAdjacency.TryGetValue(fromSector.guid, out var neighbors))
            {
                neighbors = new HashSet<string>();
                _sectorAdjacency[fromSector.guid] = neighbors;
            }

            foreach (var poi in system.pointsOfInterest)
            {
                // Player-built Jump Gate Outpost links do not extend depot reach; the Subspace Frontier's own links do.
                if (poi is not JumpGate gate || (gate is PlayerJumpGate playerGate && !playerGate.IsFrontierLink)) continue;
                var toSector = gate.targetSystem?.sector;
                if (toSector == null || string.IsNullOrEmpty(toSector.guid) || toSector.guid == fromSector.guid)
                    continue;

                neighbors.Add(toSector.guid);
                if (!_sectorAdjacency.TryGetValue(toSector.guid, out var rev))
                {
                    rev = new HashSet<string>();
                    _sectorAdjacency[toSector.guid] = rev;
                }
                rev.Add(fromSector.guid);
            }
        }
    }

    /// <summary>
    /// Returns all sector GUIDs reachable from <paramref name="originSectorGuid"/> within <paramref name="maxHops"/>
    /// sector-adjacency steps (0 = home sector only).
    /// </summary>
    public static HashSet<string> GetSectorsWithinHops(string originSectorGuid, int maxHops)
    {
        var result = new HashSet<string>();
        if (string.IsNullOrEmpty(originSectorGuid)) return result;

        EnsureSectorGraph();
        result.Add(originSectorGuid);
        if (maxHops <= 0 || _sectorAdjacency == null) return result;

        var queue = new Queue<(string guid, int depth)>();
        queue.Enqueue((originSectorGuid, 0));

        while (queue.Count > 0)
        {
            var (curr, depth) = queue.Dequeue();
            if (depth >= maxHops) continue;
            if (!_sectorAdjacency.TryGetValue(curr, out var neighbors)) continue;

            foreach (var next in neighbors)
            {
                if (result.Add(next))
                {
                    queue.Enqueue((next, depth + 1));
                }
            }
        }

        return result;
    }

    public static SectorMapData GetSectorByGuid(string guid)
    {
        if (string.IsNullOrEmpty(guid)) return null;
        EnsureSectorGraph();
        return _sectorsByGuid != null && _sectorsByGuid.TryGetValue(guid, out var sector) ? sector : null;
    }

    /// <summary>
    /// Returns all sector GUIDs directly covered by a specific active Depot Outpost based on its current tier.
    /// </summary>
    public static HashSet<string> GetDirectCoveredSectors(PlayerStation depotOutpost)
    {
        if (!DepotOutpostService.IsActiveDepotOutpost(depotOutpost))
            return new HashSet<string>();

        int hops = Plugin.DepotConfig.GetSectorHops(depotOutpost.tier);
        return GetSectorsWithinHops(depotOutpost.system.sector.guid, hops);
    }

    /// <summary>
    /// Computes the full set of sector GUIDs in the same connected supply cluster as <paramref name="originSector"/>.
    /// When <c>EnableTransitiveBridging</c> is true, overlapping T4/T5 Depot Outpost reaches chain transitively.
    /// </summary>
    public static HashSet<string> GetConnectedSectorCluster(SectorMapData originSector)
    {
        if (originSector == null || string.IsNullOrEmpty(originSector.guid)) return new HashSet<string>();
        // Callers get their own copy, so changing it can't affect the cache.
        return new HashSet<string>(ClusterCache.GetOrAdd(GalaxyMapData.current, originSector.guid, _ => ComputeConnectedSectorCluster(originSector)));
    }

    private static HashSet<string> ComputeConnectedSectorCluster(SectorMapData originSector)
    {
        var cluster = new HashSet<string>();

        cluster.Add(originSector.guid);

        var activeRelays = new List<HashSet<string>>();
        foreach (var depot in DepotOutpostService.GetActiveDepotOutposts())
        {
            int hops = Plugin.DepotConfig.GetSectorHops(depot.tier);
            if (hops <= 0) continue;
            activeRelays.Add(GetDirectCoveredSectors(depot));
        }

        if (activeRelays.Count == 0) return cluster;

        bool transitive = Plugin.DepotConfig.EnableTransitiveBridging.Value;
        if (!transitive)
        {
            foreach (var reach in activeRelays)
            {
                if (reach.Contains(originSector.guid))
                {
                    foreach (var s in reach) cluster.Add(s);
                }
            }
            return cluster;
        }

        // Fixed-point union over overlapping relay coverage sets
        bool changed = true;
        while (changed)
        {
            changed = false;
            foreach (var reach in activeRelays)
            {
                bool intersects = false;
                foreach (var s in reach)
                {
                    if (cluster.Contains(s))
                    {
                        intersects = true;
                        break;
                    }
                }
                if (!intersects) continue;

                foreach (var s in reach)
                {
                    if (cluster.Add(s)) changed = true;
                }
            }
        }

        return cluster;
    }

    /// <summary>
    /// Returns all active depot stations (both ConquestStation sector depots and active Depot Outposts)
    /// reachable from <paramref name="originSystem"/>, sorted nearest-first by jump distance.
    /// Optionally excludes <paramref name="excludeStation"/> (so a Depot Outpost doesn't pull from itself).
    /// </summary>
    public static List<SpaceStation> GetReachableDepotsNearestFirst(SystemMapData originSystem, SpaceStation excludeStation = null)
    {
        if (originSystem?.sector == null || GalaxyMapData.current == null || GamePlayer.current == null)
            return new List<SpaceStation>();
        // Callers get their own copy, so changing it can't affect the cache.
        return new List<SpaceStation>(ReachableCache.GetOrAdd(GalaxyMapData.current, (originSystem, excludeStation),
            key => ComputeReachableDepotsNearestFirst(key.Origin, key.Exclude)));
    }

    private static List<SpaceStation> ComputeReachableDepotsNearestFirst(SystemMapData originSystem, SpaceStation excludeStation)
    {
        var result = new List<SpaceStation>();

        var clusterSectors = GetConnectedSectorCluster(originSystem.sector);
        var seen = new HashSet<SpaceStation>();

        // 1. Add active ConquestStation depots in every sector of the connected cluster
        foreach (var sectorGuid in clusterSectors)
        {
            var sector = GetSectorByGuid(sectorGuid);
            if (sector == null) continue;
            var conquestDepot = SupplyNetwork.GetActiveDepot(sector);
            if (conquestDepot != null && conquestDepot != excludeStation && seen.Add(conquestDepot))
            {
                result.Add(conquestDepot);
            }
        }

        // 2. Add active Depot Outposts located in any sector of the connected cluster
        foreach (var depotOutpost in DepotOutpostService.GetActiveDepotOutposts())
        {
            if (depotOutpost == excludeStation) continue;
            var secGuid = depotOutpost.system?.sector?.guid;
            if (secGuid != null && clusterSectors.Contains(secGuid) && seen.Add(depotOutpost))
            {
                result.Add(depotOutpost);
            }
        }

        // Filter out unreachable (jumpDistance < 0) and sort nearest-first (ties prefer same sector, then GUID).
        // Each depot's jump distance is looked up once, not again in every comparison.
        var jumps = new Dictionary<SpaceStation, int>();
        foreach (var d in result) jumps[d] = GetJumpDistanceSafe(originSystem, d.system);
        result.RemoveAll(d => jumps[d] < 0);
        result.Sort((a, b) =>
        {
            int cmp = jumps[a].CompareTo(jumps[b]);
            if (cmp != 0) return cmp;

            bool aSame = a.system?.sector == originSystem.sector;
            bool bSame = b.system?.sector == originSystem.sector;
            if (aSame != bSame) return aSame ? -1 : 1;

            return string.CompareOrdinal(a.guid, b.guid);
        });

        return result;
    }

    /// <summary>
    /// Selects the best export depot for <paramref name="outpost"/>: nearest reachable depot with free space
    /// (automatic spillover to the next-nearest depot when the closest is full).
    /// Falls back to the nearest reachable depot even if all are full, or null if none exist.
    /// </summary>
    public static SpaceStation SelectExportDepot(PlayerStation outpost, float minFreeM3 = 1f)
    {
        if (outpost?.system == null) return null;
        var candidates = GetReachableDepotsNearestFirst(outpost.system, excludeStation: outpost);
        if (candidates.Count == 0) return null;

        foreach (var depot in candidates)
        {
            if (depot.materialStorage != null && depot.materialStorage.GetSpaceAvailable() >= minFreeM3)
                return depot;
        }

        // All reachable depots are full; return the nearest one so export route stays registered
        return candidates[0];
    }

    public static int GetJumpDistanceSafe(SystemMapData from, SystemMapData to)
    {
        if (from == null || to == null || GalaxyMapData.current == null) return -1;
        if (from == to) return 0;
        return GalaxyMapData.current.GetJumpDistance(from, to, MaxRouteJumps);
    }
}

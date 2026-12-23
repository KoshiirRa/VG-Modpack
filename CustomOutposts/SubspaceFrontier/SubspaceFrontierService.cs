using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Behaviour.UI.NotificationAlert;
using Behaviour.Item;
using Behaviour.Util;
using CustomOutposts.AnomalyGenerator;
using CustomOutposts.Depot;
using CustomOutposts.JumpGates;
using LightJson;
using Source.Galaxy;
using Source.Galaxy.POI;
using Source.Item;
using Source.Mining;
using Source.Player;
using Source.Simulation.World;
using Source.Simulation.World.Util;
using Source.Util;
using UnityEngine;

namespace CustomOutposts.SubspaceFrontier;

/// <summary>What charting the next Frontier system would cost right now, and whether it is allowed.</summary>
public sealed class FrontierQuote
{
    public int Index;
    public long Credits;
    public Dictionary<string, int> Materials = new(StringComparer.Ordinal);
    public Dictionary<string, int> Available = new(StringComparer.Ordinal);
    public double Seconds;
    public int Level;
    /// <summary>The level of the chosen base before the offset (the host system's level or your effective commander level).</summary>
    public int BaseLevel;
    /// <summary>The highest level a system may get (<c>MaxSystemLevel</c>); <see cref="Capped"/> is true when it cut the result.</summary>
    public int LevelCap;
    public bool Capped;
    public FrontierSpecialty Specialty;
    public FrontierLevelBase LevelBase;
    public int LevelOffset;
    public FrontierRefusal Refusal;
    public string Detail;

    public bool CanChart => Refusal == FrontierRefusal.None;
}

/// <summary>
/// Game-side logic for the Subspace Frontier: charting systems from a Tier 5 Anomaly Generator, building the Frontier
/// sector and its systems, the permanent "Subspace Wormhole" links, and keeping all of it out of the vanilla save
/// (the sector is moved into <c>frontierData</c> when a save is written and put back when it loads).
/// </summary>
public static class SubspaceFrontierService
{
    public const string CreditCategory = "SubspaceFrontier";

    /// <summary>
    /// The Frontier sector lives in the game's expedition quadrant (a quadrant of its own would be the eighth, and the
    /// backdrop shader only holds seven plus the expedition one: <c>BackdropQuadrantAnchors</c> throws on more). The
    /// sector is not flagged as an expedition sector, so the expedition code never removes it.
    /// </summary>
    public static readonly int QuadrantId = SectorMapData.quadrantExpedition;
    public const string SectorName = "Subspace Frontier";
    public const string SharedQuadrantName = "Expeditions & Subspace Frontier";

    private const float LinkIntervalSec = 2f;

    private static SubspaceFrontierState _state;
    private static object _session;

    /// <summary>
    /// The raw <c>frontierData</c> of a save whose Frontier could not be restored. Written back unchanged on the next
    /// save so a failed load never overwrites the last good copy.
    /// </summary>
    private static JsonValue _preservedPayload = JsonValue.Null;

    /// <summary>The Frontier sector JSON read at load, saved again if the live map ever lacks the sector.</summary>
    private static JsonValue _lastGoodSector = JsonValue.Null;
    private static double _nextLinkCheck;

    private static SubspaceFrontierConfig Cfg => Plugin.FrontierConfig;

    // =====================================================================
    // Session and state
    // =====================================================================

    public static void ClearAll()
    {
        _state = null;
        _session = null;
        _nextLinkCheck = 0;
        _preservedPayload = JsonValue.Null;
        _lastGoodSector = JsonValue.Null;
    }

    public static void EnsureSession(object player)
    {
        if (player != null && !ReferenceEquals(player, _session))
        {
            _state = null;
            _session = player;
            _nextLinkCheck = 0;
            _preservedPayload = JsonValue.Null;
            _lastGoodSector = JsonValue.Null;
        }
    }

    /// <summary>The empire's Frontier record, or null when none has been started.</summary>
    public static SubspaceFrontierState State
    {
        get
        {
            EnsureSession(GamePlayer.current);
            return _state;
        }
    }

    private static SubspaceFrontierState GetOrCreateState()
    {
        EnsureSession(GamePlayer.current);
        return _state ??= new SubspaceFrontierState();
    }

    public static bool IsFrontierSector(SectorMapData sector)
    {
        var state = State;
        return sector != null && state != null && !string.IsNullOrEmpty(state.SectorGuid) && sector.guid == state.SectorGuid;
    }

    public static bool IsFrontierSystem(SystemMapData system) => IsFrontierSector(system?.sector);

    public static SectorMapData FindSector(GalaxyMapData map)
    {
        var state = State;
        if (map == null || state == null || string.IsNullOrEmpty(state.SectorGuid)) return null;
        return map.allSectors.FirstOrDefault(s => s.guid == state.SectorGuid);
    }

    public static SystemMapData FindHostSystem(GalaxyMapData map)
    {
        var state = State;
        return map == null || state == null || string.IsNullOrEmpty(state.HostSystemGuid) ? null : map.GetSystem(state.HostSystemGuid);
    }

    public static PlayerStation FindAnchorStation()
    {
        var state = State;
        if (state == null || string.IsNullOrEmpty(state.AnchorStationGuid)) return null;
        // The anchor stands in the host system, so look there instead of scanning every outpost in the galaxy.
        var host = GalaxyMapData.current?.GetSystem(state.HostSystemGuid);
        return host?.pointsOfInterest.OfType<PlayerStation>().FirstOrDefault(st => st.guid == state.AnchorStationGuid);
    }

    /// <summary>How many charted Frontier systems you currently hold (for the empire upkeep count).</summary>
    public static int CountHeldFrontierSystems()
    {
        var state = State;
        var map = GalaxyMapData.current;
        if (state == null || map == null || state.Systems.Count == 0) return 0;
        int count = 0;
        foreach (var record in state.Systems)
        {
            var system = map.GetSystem(record.Guid);
            if (system != null && system.faction == Faction.player) count++;
        }
        return count;
    }

    /// <summary>System record for a system, or null if it is not a charted Frontier system.</summary>
    public static FrontierSystemRecord RecordFor(SystemMapData system) => State?.FindSystem(system?.guid);

    /// <summary>Outposts allowed in <paramref name="system"/>: the Frontier's own cap inside the Frontier, the vanilla 2 elsewhere.</summary>
    public static int OutpostCap(SystemMapData system) => IsFrontierSystem(system) ? Cfg?.GetOutpostSlots() ?? 2 : 2;

    // =====================================================================
    // Anchoring
    // =====================================================================

    /// <summary>
    /// A generator may chart when it already anchors the Frontier, when nothing is anchored yet, or when the anchoring
    /// generator is gone and this one stands in the host system (it takes over the anchor).
    /// </summary>
    public static bool CanAnchor(PlayerStation station)
    {
        var state = State;
        if (station == null) return false;
        if (state == null || string.IsNullOrEmpty(state.AnchorStationGuid)) return true;
        if (state.AnchorStationGuid == station.guid) return true;

        var anchor = FindAnchorStation();
        bool anchorUsable = anchor != null && AnomalyGeneratorService.IsGenerator(anchor);
        if (anchorUsable) return false;
        return station.system != null && station.system.guid == state.HostSystemGuid;
    }

    // =====================================================================
    // Quotes and payment
    // =====================================================================

    public static FrontierQuote GetQuote(PlayerStation station, FrontierSpecialty specialty, FrontierLevelBase levelBase, int offset)
    {
        var cfg = Cfg;
        var state = State;
        var gp = GamePlayer.current;
        var quote = new FrontierQuote { Specialty = specialty, LevelBase = levelBase };
        if (station == null || cfg == null)
        {
            quote.Refusal = FrontierRefusal.Inactive;
            return quote;
        }

        int owned = state?.ChartedCount ?? 0;
        quote.Index = owned + 1;
        quote.Credits = cfg.GetCredits(owned);
        quote.Seconds = cfg.GetChartSeconds(owned);
        quote.LevelOffset = SubspaceFrontierRules.ClampOffset(offset, cfg.GetMaxLevelOffset());
        int hostLevel = station.system?.level ?? 1;
        int commanderLevel = gp?.effectiveLevel ?? 1;
        quote.BaseLevel = Math.Max(1, levelBase == FrontierLevelBase.Commander ? commanderLevel : hostLevel);
        quote.LevelCap = cfg.GetMaxSystemLevel();
        quote.Level = SubspaceFrontierRules.ResolveLevel(levelBase, quote.LevelOffset, hostLevel, commanderLevel,
            cfg.GetMaxLevelOffset(), quote.LevelCap);
        quote.Capped = quote.BaseLevel + quote.LevelOffset > quote.Level && quote.Level >= quote.LevelCap;

        string unknown = null;
        quote.Materials = AnomalyGeneratorRules.MaterialCounts(cfg.GetPartsValue(owned), cfg.GetParts(), id =>
        {
            if (InventoryItemType.TryGet(id, out var item) && item != null) return item.baseValue;
            unknown ??= id;
            return float.NaN;
        });

        var sources = AnomalyGeneratorService.GetMaterialSources(station);
        foreach (var kv in quote.Materials)
        {
            quote.Available[kv.Key] = InventoryItemType.TryGet(kv.Key, out var item) ? sources.Sum(inv => inv.GetCount(item)) : 0;
        }
        var missing = quote.Materials
            .Where(kv => (quote.Available.TryGetValue(kv.Key, out int have) ? have : 0) < kv.Value)
            .Select(kv => $"{kv.Value - (quote.Available.TryGetValue(kv.Key, out int h) ? h : 0)}x {AnomalyGeneratorService.GetItemName(kv.Key)}")
            .ToList();

        var check = new FrontierChartCheck
        {
            Active = cfg.Enabled.Value && AnomalyGeneratorService.IsActiveGenerator(station),
            Tier = station.tier,
            RequiredTier = cfg.GetRequiredTier(),
            AnchoredElsewhere = !CanAnchor(station),
            HostOwned = station.system != null && station.system.faction == Faction.player,
            SystemsCharted = owned,
            MaxSystems = cfg.GetMaxSystems(),
            ChartRunning = state?.Job != null,
            UnknownMaterial = unknown != null,
            Credits = gp?.credits ?? 0L,
            Cost = quote.Credits,
            MaterialsAvailable = missing.Count == 0,
        };
        quote.Refusal = SubspaceFrontierRules.CheckChart(check);
        switch (quote.Refusal)
        {
            case FrontierRefusal.UnknownMaterial:
                quote.Detail = $"'{unknown}'";
                break;
            case FrontierRefusal.NotEnoughCredits:
                quote.Detail = $"need {GameMath.FormatNumber(quote.Credits)} cr";
                break;
            case FrontierRefusal.NotEnoughMaterials:
                quote.Detail = "short " + string.Join(", ", missing);
                break;
            case FrontierRefusal.CapReached:
                quote.Detail = $"{owned}/{cfg.GetMaxSystems()}";
                break;
        }
        return quote;
    }

    public static string Refused(FrontierRefusal refusal, string detail)
    {
        string text = "Cannot chart: " + SubspaceFrontierRules.Describe(refusal);
        if (!string.IsNullOrEmpty(detail)) text += $" ({detail})";
        return text + ".";
    }

    /// <summary>Pays for and starts charting the next Frontier system. Charges nothing unless the chart starts.</summary>
    public static bool TryStartChart(PlayerStation station, FrontierSpecialty specialty, FrontierLevelBase levelBase, int offset, out string message)
    {
        var cfg = Cfg;
        var gp = GamePlayer.current;
        if (station?.system == null || cfg == null || gp == null)
        {
            message = "The generator is not ready.";
            return false;
        }

        var quote = GetQuote(station, specialty, levelBase, offset);
        if (!quote.CanChart)
        {
            message = Refused(quote.Refusal, quote.Detail);
            return false;
        }

        if (!AnomalyGeneratorService.TryTakeMaterials(station, quote.Materials, out var taken, out string error))
        {
            message = error;
            return false;
        }

        double now = gp.elapsedTime;
        var state = GetOrCreateState();
        state.AnchorStationGuid = station.guid;
        state.HostSystemGuid = station.system.guid;
        state.Job = new FrontierChartJob
        {
            Index = quote.Index,
            Specialty = specialty,
            LevelBase = levelBase,
            LevelOffset = quote.LevelOffset,
            Level = quote.Level,
            StartedAt = now,
            EndsAt = now + quote.Seconds,
            LastTickAt = now,
        };
        gp.RemoveCredits(quote.Credits, CreditCategory);
        state.TotalCreditsSpent += quote.Credits;

        message = $"Charting Frontier system {quote.Index} ({SubspaceFrontierRules.Describe(specialty)}, level {quote.Level}): ready in {AnomalyGeneratorService.FormatSeconds(quote.Seconds)}.";
        state.LastNote = message;
        Verbose($"'{station.name}' started charting system {quote.Index} for {quote.Credits} cr + {AnomalyGeneratorService.DescribeMaterials(quote.Materials)}.");
        Notify(message, ColorHelper.greenish);
        return true;
    }

    // =====================================================================
    // Ticks
    // =====================================================================

    /// <summary>
    /// False while the host system is not yours or the anchoring generator is raided: a chart waits and the links lock.
    /// </summary>
    public static bool IsHostOperating(SubspaceFrontierState state, GalaxyMapData map)
    {
        var host = map?.GetSystem(state.HostSystemGuid);
        if (host == null || host.faction != Faction.player) return false;
        var anchor = FindAnchorStation();
        return anchor == null || !AnomalyGeneratorService.IsRaided(anchor);
    }

    /// <summary>Galaxy-wide tick (from <c>RiftShifts.Tick</c>): runs the chart in progress and keeps the links open or locked.</summary>
    public static void GalaxyTick(GamePlayer player)
    {
        EnsureSession(player);
        var state = _state;
        var map = player?.map;
        if (state == null || map == null || Cfg == null) return;

        double now = player.elapsedTime;
        bool operating = IsHostOperating(state, map);

        var job = state.Job;
        if (job != null)
        {
            // Paused (host raided or lost): the chart's end moves out by the time it waited.
            if (!operating && job.LastTickAt >= 0 && now > job.LastTickAt)
                job.EndsAt += now - job.LastTickAt;
            job.LastTickAt = now;

            if (operating && now >= job.EndsAt)
            {
                try
                {
                    CompleteChart(player, state, job);
                }
                catch (Exception ex)
                {
                    // Retry in two game minutes rather than every tick; the chart is already paid for.
                    job.EndsAt = now + 120.0;
                    state.LastNote = "The chart hit a problem and will retry shortly.";
                    Plugin.Log?.LogError($"[SubspaceFrontier] Charting system {job.Index} failed; retrying in 2 minutes: {ex}");
                }
            }
        }

        if (now >= _nextLinkCheck)
        {
            _nextLinkCheck = now + LinkIntervalSec;
            ApplyLinkState(map, state);
        }
    }

    /// <summary>Opens every link while the host operates and locks them while it does not.</summary>
    private static void ApplyLinkState(GalaxyMapData map, SubspaceFrontierState state)
    {
        if (!state.HasFrontier) return;
        bool open = IsHostOperating(state, map);
        foreach (var link in state.Links)
        {
            var from = GateFor(map, state, link.FromIndex, link.FromGateGuid);
            var to = GateFor(map, state, link.ToIndex, link.ToGateGuid);
            if (from == null || to == null) continue;
            if (from.IsOpen != open) from.SetOpen(open);
            if (to.IsOpen != open) to.SetOpen(open);
        }
    }

    // =====================================================================
    // Charting
    // =====================================================================

    private static void CompleteChart(GamePlayer player, SubspaceFrontierState state, FrontierChartJob job)
    {
        var map = player.map;
        var host = map.GetSystem(state.HostSystemGuid)
            ?? throw new InvalidOperationException("the host system is missing");

        bool newSector = !state.HasFrontier;
        var sector = FindSector(map);
        SystemMapData system = null;
        try
        {
            if (sector == null)
            {
                sector = CreateSector(map, host);
                state.SectorGuid = sector.guid;
                state.LayoutVersion = SubspaceFrontierState.CurrentLayoutVersion;
            }

            var (fromIndex, toIndex) = SubspaceFrontierRules.LinkFor(job.Index);
            system = CreateSystem(sector, job, state);

            var record = new FrontierSystemRecord
            {
                Guid = system.guid,
                Index = job.Index,
                Specialty = job.Specialty,
                LevelBase = job.LevelBase,
                LevelOffset = job.LevelOffset,
                Level = job.Level,
                ChartedAt = player.elapsedTime,
            };
            state.Systems.Add(record);

            var link = new FrontierLinkRecord { FromIndex = fromIndex, ToIndex = toIndex };
            state.Links.Add(link);
            BuildLink(map, state, link);
        }
        catch
        {
            // Undo the half-made system (and a sector made just now) so the retry starts clean.
            state.Systems.RemoveAll(s => s.Index == job.Index);
            state.Links.RemoveAll(l => l.ToIndex == job.Index);
            if (system != null)
            {
                RetireGatesIn(system);
                sector?.RemoveSystem(system);
            }
            if (newSector && sector != null)
            {
                map.RemoveSector(sector);
                state.SectorGuid = string.Empty;
            }
            GalaxyMapData.MarkSystemsChanged();
            throw;
        }

        state.TotalSystemsCharted++;
        state.Job = null;
        DepotNetworkGraph.InvalidateSectorGraph();
        map.MarkLayoutDirty();

        string message = $"Frontier system {system.name} charted ({SubspaceFrontierRules.Describe(job.Specialty)}, level {job.Level}).";
        state.LastNote = message;
        Verbose(message);
        Notify(message, ColorHelper.greenish);
    }

    // =====================================================================
    // Sector and systems
    // =====================================================================

    private static SectorMapData CreateSector(GalaxyMapData map, SystemMapData host)
    {
        EnsureQuadrant(map);
        var sector = new SectorMapData(Vector2.zero)
        {
            name = SectorName,
            quadrant = QuadrantId,
            isDiscovered = true,
        };
        // Positioned beyond the rightmost real quadrant, the way the game places expedition sectors.
        sector.position = SectorPosition(map, host);
        map.AddSector(sector);
        map.MarkLayoutDirty();
        return sector;
    }

    private static Vector2 SectorPosition(GalaxyMapData map, SystemMapData host)
    {
        if (TrySectorPosition(map, host, out var position)) return position;
        return new Vector2(4000f, 0f);
    }

    /// <summary>
    /// The spot the game gives an expedition sector: just past the rightmost real quadrant, with room for the Frontier's
    /// full cluster, at the height of the host system.
    /// </summary>
    private static bool TrySectorPosition(GalaxyMapData map, SystemMapData host, out Vector2 position)
    {
        try
        {
            var layout = GalaxyLayout.Of(map);
            var rects = layout.quadrantContentRects
                .Where(pair => pair.Key != SectorMapData.quadrantExpedition && pair.Key != QuadrantId)
                .ToList();
            var expansion = rects.Where(pair => SectorMapData.IsExpansionQuadrant(pair.Key)).Select(pair => pair.Value).ToList();
            if (expansion.Count == 0) expansion = rects.Select(pair => pair.Value).ToList();
            float right = expansion.Count > 0 ? expansion.Max(r => r.xMax) : 0f;
            float reach = SystemHexPlacement.ClusterReachFromAnchor(Mathf.Max(1, Cfg?.GetMaxSystems() ?? 12));
            float y = host?.sector != null ? layout.GetSectorOffset(host.sector).y + host.position.y : 0f;
            position = new Vector2(right + 150f + reach, y);
            return true;
        }
        catch (Exception ex)
        {
            Plugin.Log?.LogWarning($"[SubspaceFrontier] Could not place the Frontier sector from the galaxy layout ({ex.Message}).");
            position = default;
            return false;
        }
    }

    private static void EnsureQuadrant(GalaxyMapData map)
    {
        if (map.GetQuadrantObject(QuadrantId) != null) return;
        // Same shape the game gives its expedition quadrant (shared frame, grid 10 + id). An empty quadrant is fine: the
        // game leaves it behind after an expedition ends too.
        map.AddQuadrant(new Quadrant(QuadrantId, SharedQuadrantName, new Vector2Int(10 + QuadrantId, 0), isDiscovered: true)
        {
            inSharedFrame = true,
        });
    }

    private static SystemMapData CreateSystem(SectorMapData sector, FrontierChartJob job, SubspaceFrontierState state)
    {
        var (x, y) = SubspaceFrontierRules.SystemPosition(job.Index, SystemHexPlacement.HexGridPitch);
        var system = SandboxWorld.CreateEmptySystem(sector, job.Level, Faction.player, new Vector2(x, y));
        system.oreLevel = Mathf.Max(1, job.Level);
        system.isDiscovered = true;
        system.storyId = string.Empty;
        PopulateSystem(system, job.Specialty, job.Level, state.SectorGuid, job.Index);
        GalaxyMapData.MarkSystemsChanged();
        return system;
    }

    /// <summary>
    /// Fills a new system with the content its specialty calls for, using the game's own builders (the ones expedition
    /// systems use) and a random source seeded from the sector and the system's number, so the same chart always rolls
    /// the same counts.
    /// </summary>
    private static void PopulateSystem(SystemMapData system, FrontierSpecialty specialty, int level, string sectorGuid, int index)
    {
        var random = new SeedGenerator().Add(sectorGuid).Add("frontier").Add(index).CreateRandom();
        var plan = SubspaceFrontierRules.RollContent(specialty, (min, max) => random.RandomRange(min, max + 1));
        bool rich = specialty == FrontierSpecialty.RichMining;

        for (int i = 0; i < plan.MiningFields; i++)
        {
            var ore = system.systemOreData;
            var field = new AsteroidFieldData(rich ? random.RandomRange(16, 23) : random.RandomRange(12, 17),
                ore.density, rich ? ore.wealth * 1.35f : ore.wealth, ore.surfaceOres, ore.coreOres, ore.coreChanceOverride);
            system.AddMiningPoi(Faction.independent, SandboxWorld.GetFreeOrbit(system), field, 0f, pirateChance: false, 0.5f, ambientMiners: false);
        }

        for (int i = 0; i < plan.SalvageSites; i++)
        {
            system.AddAncientWreckPoi(Faction.independent, SandboxWorld.GetFreeOrbit(system));
        }

        for (int i = 0; i < plan.CombatSites; i++)
        {
            var combat = system.AddCombat(Faction.marauders, SandboxWorld.GetFreeOrbit(system), level);
            combat.AddGuardsFromUnitPayload(1.25f, GameplayType.Combat, Faction.marauders, 0, 0, 1, 5, null, null, null, null,
                atEdge: false, alwaysHostile: false, playerHostile: true);
        }
    }

    // =====================================================================
    // Links ("Subspace Wormholes")
    // =====================================================================

    private static SystemMapData SystemByIndex(GalaxyMapData map, SubspaceFrontierState state, int index)
    {
        if (index == SubspaceFrontierRules.HostIndex) return map.GetSystem(state.HostSystemGuid);
        var record = state.FindSystem(index);
        return record == null ? null : map.GetSystem(record.Guid);
    }

    private static PlayerJumpGate GateFor(GalaxyMapData map, SubspaceFrontierState state, int index, string gateGuid)
    {
        if (string.IsNullOrEmpty(gateGuid)) return null;
        return SystemByIndex(map, state, index)?.GetPoiWithId(gateGuid) as PlayerJumpGate;
    }

    /// <summary>Creates (or restores) both gates of <paramref name="link"/> and wires them together.</summary>
    private static void BuildLink(GalaxyMapData map, SubspaceFrontierState state, FrontierLinkRecord link)
    {
        var fromSystem = SystemByIndex(map, state, link.FromIndex)
            ?? throw new InvalidOperationException($"link end {link.FromIndex} has no system");
        var toSystem = SystemByIndex(map, state, link.ToIndex)
            ?? throw new InvalidOperationException($"link end {link.ToIndex} has no system");

        if (!link.HasPositions)
        {
            Vector2 a = link.FromIndex == SubspaceFrontierRules.HostIndex && FindAnchorStation() is { } anchor && anchor.system == fromSystem
                ? fromSystem.GetRandomPosition(anchor.position.x - 4.5f, anchor.position.x + 4.5f, anchor.position.y - 3.5f, anchor.position.y + 3.5f)
                : fromSystem.GetRandomPosition();
            Vector2 b = toSystem.GetRandomPosition();
            link.FromX = a.x; link.FromY = a.y; link.ToX = b.x; link.ToY = b.y;
            link.HasPositions = true;
        }

        var fromGate = GateFor(map, state, link.FromIndex, link.FromGateGuid);
        var toGate = GateFor(map, state, link.ToIndex, link.ToGateGuid);
        PlayerJumpGate madeFrom = null, madeTo = null;
        try
        {
            string fromGuid = link.FromGateGuid;
            string toGuid = link.ToGateGuid;
            if (fromGate == null)
            {
                fromGate = madeFrom = MakeGate(map, fromSystem, toSystem, ref fromGuid, link.FromX, link.FromY);
                link.FromGateGuid = fromGuid;
            }
            if (toGate == null)
            {
                toGate = madeTo = MakeGate(map, toSystem, fromSystem, ref toGuid, link.ToX, link.ToY);
                link.ToGateGuid = toGuid;
            }
        }
        catch
        {
            RetireGate(madeFrom);
            RetireGate(madeTo);
            throw;
        }

        fromGate.targetSystemGuid = toSystem.guid;
        fromGate.targetPoiGuid = toGate.guid;
        toGate.targetSystemGuid = fromSystem.guid;
        toGate.targetPoiGuid = fromGate.guid;

        bool open = IsHostOperating(state, map);
        fromGate.SetOpen(open);
        toGate.SetOpen(open);
    }

    private static PlayerJumpGate MakeGate(GalaxyMapData map, SystemMapData system, SystemMapData target, ref string gateGuid, float x, float y)
    {
        if (string.IsNullOrEmpty(gateGuid) || system.GetPoiWithId(gateGuid) != null || map.GetPointOfInterest(gateGuid) != null)
            gateGuid = Guid.NewGuid().ToString();

        var gate = new PlayerJumpGate { IsFrontierLink = true };
        gate.SetIdentifier(gateGuid);
        gate.system = system;
        gate.level = system.level;
        gate.name = $"Subspace Wormhole to {target.name}";
        gate.position = new Vector2(x, y);
        gate.hidden = false;
        gate.sectorJumpgate = false;
        system.pointsOfInterest.Add(gate);
        map.RegisterPointOfInterest(gate);
        return gate;
    }

    private static void RetireGate(PlayerJumpGate gate)
    {
        if (gate?.system == null) return;
        gate.SetOpen(false);
        gate.system.RemovePointOfInterest(gate);
    }

    private static void RetireGatesIn(SystemMapData system)
    {
        foreach (var gate in system.pointsOfInterest.OfType<PlayerJumpGate>().Where(g => g.IsFrontierLink).ToList())
            RetireGate(gate);
    }

    // =====================================================================
    // Saving
    // =====================================================================

    /// <summary>
    /// Postfix of <c>GamePlayer.ToJson</c>: moves the Frontier sector out of the vanilla <c>map</c> into
    /// <c>frontierData</c>, and points the player's saved location at the host system if they are inside the Frontier,
    /// so a save made with this mod loads in a game without it.
    /// </summary>
    public static void WriteSave(GamePlayer player, JsonObject data)
    {
        if (player == null || data == null) return;
        var state = State;
        if (state == null)
        {
            // A Frontier that failed to load is written back exactly as it was read.
            if (ReferenceEquals(player, _session) && !_preservedPayload.IsNull)
            {
                data[SubspaceFrontierState.JsonKey] = _preservedPayload;
                Plugin.Log?.LogWarning("[SubspaceFrontier] The Frontier could not be restored this session; its saved data was kept unchanged.");
            }
            return;
        }
        if (!state.HasFrontier && state.Job == null) return;

        var outcome = SubspaceFrontierSaveJson.MoveSectorToPayload(
            data, SubspaceFrontierState.JsonKey, state.HasFrontier ? state.SectorGuid : null, QuadrantId, _lastGoodSector,
            () => RewriteReferencesForSave(player, data, state),
            sector => state.ToJson(sector),
            out var error);

        switch (outcome)
        {
            case SubspaceFrontierSaveJson.MoveOutcome.SectorMissing:
                Plugin.Log?.LogError(_lastGoodSector.IsJsonObject
                    ? "[SubspaceFrontier] The Frontier sector is missing from the galaxy; the copy read at load was saved instead."
                    : "[SubspaceFrontier] The Frontier sector is missing from the galaxy and no saved copy exists.");
                break;
            case SubspaceFrontierSaveJson.MoveOutcome.RolledBack:
                Plugin.Log?.LogError($"[SubspaceFrontier] Moving the Frontier out of the vanilla map failed, so it was left in the map for this save: {error}");
                break;
        }
    }

    private static void RewriteReferencesForSave(GamePlayer player, JsonObject data, SubspaceFrontierState state)
    {
        state.SavedLocationSystemGuid = string.Empty;
        state.SavedLocationPoiGuid = string.Empty;
        state.SavedNavigation = JsonValue.Null;
        state.SavedHomeStationGuid = state.HasFrontier && InFrontier(player.homeStation) ? player.homeStation.guid : string.Empty;
        if (!state.HasFrontier) return;

        bool inside = IsFrontierSystem(player.currentSystem);
        // One mapping, applied to the final JSON after the Jump Gate rewrite, so a Frontier outpost standing in for a
        // gate is caught too. What it removes is kept in the payload and put back on load.
        state.SavedNavigation = SubspaceFrontierSaveJson.StripFrontierNavigation(data, FrontierGuids(state), inside);
        if (inside)
        {
            state.SavedLocationSystemGuid = player.currentSystem.guid;
            state.SavedLocationPoiGuid = player.currentPointOfInterest?.guid ?? string.Empty;
            RewriteLocation(data, state);
        }
        if (InFrontier(player.homeStation)) data["homeStation"] = JsonValue.Null;
    }

    /// <summary>The GUIDs of the Frontier's systems and of every place in them.</summary>
    private static HashSet<string> FrontierGuids(SubspaceFrontierState state)
    {
        var guids = new HashSet<string>(StringComparer.Ordinal);
        var map = GalaxyMapData.current;
        foreach (var record in state.Systems)
        {
            if (string.IsNullOrEmpty(record.Guid)) continue;
            guids.Add(record.Guid);
            var system = map?.GetSystem(record.Guid);
            if (system?.pointsOfInterest == null) continue;
            foreach (var poi in system.pointsOfInterest)
                if (poi != null && !string.IsNullOrEmpty(poi.guid)) guids.Add(poi.guid);
        }
        return guids;
    }

    private static bool InFrontier(MapPointOfInterest poi) => poi != null && IsFrontierSystem(poi.system);

    private static MapPointOfInterest HostStandIn(SubspaceFrontierState state)
    {
        var host = GalaxyMapData.current?.GetSystem(state.HostSystemGuid);
        if (host == null) return null;
        var anchor = FindAnchorStation();
        if (anchor != null && anchor.system == host) return anchor;
        return host.pointsOfInterest.FirstOrDefault(p => p != null && p.persistent && p is SpaceStation);
    }

    private static void RewriteLocation(JsonObject data, SubspaceFrontierState state)
    {
        var standIn = HostStandIn(state);
        data["currentSystem"] = state.HostSystemGuid;
        data["currentPointOfInterest"] = standIn != null ? (JsonValue)standIn.guid : JsonValue.Null;
        if (standIn != null) data["mapPosition"] = JsonUtil.Vector2ToJson(standIn.GetWorldPosition());
    }

    // =====================================================================
    // Loading
    // =====================================================================

    private static readonly MethodInfo RegisterSystemMethod =
        typeof(GalaxyMapData).GetMethod("RegisterSystem", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);

    /// <summary>
    /// Prefix of <c>GamePlayer.LoadGalaxyReferences</c>: puts the saved Frontier sector back into the loaded galaxy and
    /// rebuilds its links, before the player's own references (location, routes, waypoints) are resolved.
    /// </summary>
    public static void RebuildFromSave(GamePlayer player, JsonValue val)
    {
        EnsureSession(player);
        _state = null;
        _preservedPayload = JsonValue.Null;
        _lastGoodSector = JsonValue.Null;
        if (player?.map == null || !val.IsJsonObject) return;

        JsonValue raw = val[SubspaceFrontierState.JsonKey];
        if (raw.IsNull) return;
        // Until the restore succeeds, the next save writes this payload back unchanged.
        _preservedPayload = raw;

        var state = SubspaceFrontierState.FromJson(raw);
        if (state == null)
        {
            Plugin.Log?.LogError("[SubspaceFrontier] The saved Frontier data could not be read; it is kept unchanged in the save.");
            return;
        }

        var map = player.map;
        if (state.HasFrontier)
        {
            // A save whose Frontier move was rolled back still has the sector in the vanilla map: adopt it.
            var sector = map.allSectors.FirstOrDefault(s => s != null && s.guid == state.SectorGuid);
            bool adopted = sector != null;
            if (adopted)
            {
                Plugin.Log?.LogWarning("[SubspaceFrontier] The Frontier sector was saved in the vanilla map; adopting it.");
            }
            else
            {
                if (!state.SectorJson.IsJsonObject)
                {
                    Plugin.Log?.LogError("[SubspaceFrontier] The save has Frontier data but no Frontier sector; it is kept unchanged in the save.");
                    return;
                }

                sector = SectorMapData.FromJson(state.SectorJson);
                if (sector == null)
                {
                    Plugin.Log?.LogError("[SubspaceFrontier] The saved Frontier sector could not be read; it is kept unchanged in the save.");
                    return;
                }
                _lastGoodSector = state.SectorJson;
            }
            state.SectorJson = JsonValue.Null;
            state.SectorGuid = sector.guid;

            // A Frontier saved with an older map spot is moved once to the current one (the position is only layout).
            if (state.LayoutVersion < SubspaceFrontierState.CurrentLayoutVersion)
            {
                if (TrySectorPosition(map, map.GetSystem(state.HostSystemGuid), out var spot))
                {
                    sector.position = spot;
                    Verbose($"Moved the Frontier sector to the current map spot ({spot.x:0}, {spot.y:0}).");
                }
                state.LayoutVersion = SubspaceFrontierState.CurrentLayoutVersion;
            }

            EnsureQuadrant(map);
            if (!adopted) map.AddSector(sector);
            map.MarkLayoutDirty();
            GalaxyMapData.MarkSystemsChanged();
            if (!adopted)
            {
                foreach (var system in sector.allSystems)
                {
                    try { RegisterSystemMethod?.Invoke(map, new object[] { system }); } catch { /* only flushes deferred lookups */ }
                    foreach (var poi in system.pointsOfInterest) map.RegisterPointOfInterest(poi);
                }
            }
        }
        state.SectorJson = JsonValue.Null;
        _state = state;
        _preservedPayload = JsonValue.Null;

        int built = 0;
        foreach (var link in state.Links.ToList())
        {
            try
            {
                BuildLink(map, state, link);
                built++;
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogError($"[SubspaceFrontier] Could not rebuild the link {link.FromIndex} -> {link.ToIndex}: {ex.Message}");
            }
        }
        if (state.Job != null) state.Job.LastTickAt = -1;
        DepotNetworkGraph.InvalidateSectorGraph();

        // The vanilla save points at the host system if the player was inside the Frontier: put them back.
        bool locationRestored = false;
        if (!string.IsNullOrEmpty(state.SavedLocationSystemGuid) && state.HasFrontier && map.GetSystem(state.SavedLocationSystemGuid) != null)
        {
            val["currentSystem"] = state.SavedLocationSystemGuid;
            val["currentPointOfInterest"] = string.IsNullOrEmpty(state.SavedLocationPoiGuid) ? JsonValue.Null : (JsonValue)state.SavedLocationPoiGuid;
            locationRestored = true;
        }
        state.SavedLocationSystemGuid = string.Empty;
        state.SavedLocationPoiGuid = string.Empty;

        // Waypoints, last mining site, last station and map position that pointed into the Frontier.
        if (state.HasFrontier && val.IsJsonObject)
        {
            SubspaceFrontierSaveJson.RestoreFrontierNavigation(val.AsJsonObject, state.SavedNavigation,
                guid => map.GetPointOfInterest(guid) != null, locationRestored);
        }
        state.SavedNavigation = JsonValue.Null;

        // The vanilla save has no home station when it was an outpost in the Frontier: put it back if it still exists.
        if (!string.IsNullOrEmpty(state.SavedHomeStationGuid))
        {
            if (state.HasFrontier && !val["homeStation"].IsString && map.GetPointOfInterest(state.SavedHomeStationGuid) is SpaceStation)
                val["homeStation"] = state.SavedHomeStationGuid;
            state.SavedHomeStationGuid = string.Empty;
        }

        Plugin.Log?.LogInfo($"[SubspaceFrontier] Restored the Frontier: {state.Systems.Count} system(s), {built}/{state.Links.Count} link(s){(state.Job != null ? ", a chart in progress" : string.Empty)}.");
    }

    // =====================================================================
    // Text helpers
    // =====================================================================

    private static void Notify(string text, Color color)
    {
        try
        {
            var manager = Singleton<NotificationManager>.Instance;
            if (manager != null) manager.CreateNotification(text).WithColor(color).WithCustomTime(4f);
        }
        catch
        {
            // Notifications are cosmetic; the panel shows the outcome too.
        }
    }

    private static void Verbose(string text)
    {
        if (Cfg?.VerboseLog.Value == true) Plugin.Log?.LogInfo("[SubspaceFrontier] " + text);
    }
}

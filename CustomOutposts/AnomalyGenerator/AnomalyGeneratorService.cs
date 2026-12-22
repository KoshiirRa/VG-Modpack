using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Behaviour.Item;
using Behaviour.UI.NotificationAlert;
using Behaviour.Util;
using CustomOutposts.Depot;
using LightJson;
using Source.Galaxy;
using Source.Galaxy.POI;
using Source.Item;
using Source.Player;
using Source.Simulation.Expeditions;
using Source.Simulation.Story;
using Source.Simulation.World;
using Source.SpaceShip;
using Source.Util;
using UnityEngine;

namespace CustomOutposts.AnomalyGenerator;

/// <summary>What opening a Rift Site or Wormhole would cost right now, and whether it is allowed.</summary>
public sealed class AnomalyQuote
{
    public AnomalyKind Kind;
    public bool Boosted;
    /// <summary>Levels actually added above the system level (after the commander-level cap).</summary>
    public int LevelBoost;
    public int Level;
    public long Credits;
    public Dictionary<string, int> Materials = new(StringComparer.Ordinal);
    /// <summary>How many of each required part the outpost storage and connected Depots hold together.</summary>
    public Dictionary<string, int> Available = new(StringComparer.Ordinal);
    public AnomalyRefusal Refusal;
    public string Detail = string.Empty;

    public bool CanOpen => Refusal == AnomalyRefusal.None;
}

/// <summary>
/// Game-side logic for the Anomaly Generator Outpost: opens artificial Rift Sites and Expedition Wormholes in the
/// host system through the game's own <see cref="RiftSpawner.Place"/> and <see cref="ExpeditionSpawner.Place"/>,
/// pays for them from credits plus parts in the outpost's storage or connected Depots, and collapses them on time.
/// </summary>
public static class AnomalyGeneratorService
{
    public const string TypeId = "anomaly_generator";
    public const PlayerStationType StationType = (PlayerStationType)104;
    public const string CreditCategory = "AnomalyGenerator";

    private const float ReconcileIntervalSec = 5f;
    private const double CollapseCheckSeconds = 5.0;

    private static readonly Dictionary<string, AnomalyGeneratorState> StatesByStationGuid = new(StringComparer.Ordinal);
    private static object _lastKnownSession;

    // Tags live with the POI object itself, so they follow it across loads and vanish with it; no session bookkeeping.
    private static readonly ConditionalWeakTable<MapPointOfInterest, AnomalyTag> Tags = new();

    private static double _nextCollapseCheck = double.NegativeInfinity;

    private static AnomalyGeneratorConfig Cfg => Plugin.AnomalyConfig;

    // =====================================================================
    // Identity, placement counts and session
    // =====================================================================

    public static bool IsGenerator(PlayerStation station) => station != null && station.stationType == StationType;

    public static bool IsRaided(PlayerStation station)
    {
        if (station == null) return false;
        if (station.productionPausedFor > 0f) return true;
        var bm = GamePlayer.current?.GetStoryteller<LivingUniverse>()?.battleManager;
        return bm?.GetRaidAt(station.guid) != null;
    }

    public static bool IsActiveGenerator(PlayerStation station)
        => IsGenerator(station) && station.faction == Faction.player && !IsRaided(station);

    public static int CountInSector(SectorMapData sector)
    {
        if (sector == null) return 0;
        int owned = PlayerStation.GetAllOwned().Count(st => IsGenerator(st) && st.system?.sector == sector);
        int pending = GamePlayer.current?.pendingStationConstructions?
            .Count(p => p != null && p.stationType == StationType && GalaxyMapData.current?.GetSystem(p.systemGuid)?.sector == sector) ?? 0;
        return owned + pending;
    }

    public static int CountEmpireWide()
    {
        int owned = PlayerStation.GetAllOwned().Count(IsGenerator);
        int pending = GamePlayer.current?.pendingStationConstructions?
            .Count(p => p != null && p.stationType == StationType) ?? 0;
        return owned + pending;
    }

    public static void EnsurePlayerSession(GamePlayer player) => EnsureSessionToken(player);

    public static void EnsureSessionToken(object session)
    {
        if (session != null && !ReferenceEquals(session, _lastKnownSession))
        {
            StatesByStationGuid.Clear();
            _lastKnownSession = session;
            _nextCollapseCheck = double.NegativeInfinity;
        }
    }

    public static void ClearAllStates()
    {
        StatesByStationGuid.Clear();
        _lastKnownSession = null;
        _nextCollapseCheck = double.NegativeInfinity;
    }

    public static AnomalyGeneratorState GetOrCreateState(PlayerStation station)
    {
        if (station == null || string.IsNullOrEmpty(station.guid))
            return new AnomalyGeneratorState();

        EnsurePlayerSession(GamePlayer.current);
        if (!StatesByStationGuid.TryGetValue(station.guid, out var state))
        {
            state = new AnomalyGeneratorState();
            StatesByStationGuid[station.guid] = state;
        }
        return state;
    }

    /// <summary>Read-only lookup (never creates state), for telemetry.</summary>
    public static bool TryGetState(string stationGuid, out AnomalyGeneratorState state)
    {
        if (string.IsNullOrEmpty(stationGuid))
        {
            state = null;
            return false;
        }
        return StatesByStationGuid.TryGetValue(stationGuid, out state);
    }

    public static void SetLoadedStateForSession(object session, string stationGuid, AnomalyGeneratorState state)
    {
        if (string.IsNullOrEmpty(stationGuid)) return;
        EnsureSessionToken(session);
        StatesByStationGuid[stationGuid] = state ?? new AnomalyGeneratorState();
    }

    /// <summary>
    /// A dismantled or destroyed generator forgets its state. Anything it opened stays until it collapses on its own
    /// (Rifts by their tag's collapse time, Wormholes by the game's), so a fleet inside is never stranded.
    /// </summary>
    public static void OnStationRemoved(PlayerStation station)
    {
        if (station == null || string.IsNullOrEmpty(station.guid)) return;
        StatesByStationGuid.Remove(station.guid);
    }

    // =====================================================================
    // POI tags
    // =====================================================================

    public static AnomalyTag GetTag(MapPointOfInterest poi)
        => poi != null && Tags.TryGetValue(poi, out var tag) ? tag : null;

    public static bool IsGenerated(MapPointOfInterest poi) => GetTag(poi) != null;

    public static void SetTag(MapPointOfInterest poi, AnomalyTag tag)
    {
        if (poi == null) return;
        Tags.Remove(poi);
        if (tag != null) Tags.Add(poi, tag);
    }

    public static void WriteTag(MapPointOfInterest poi, JsonObject data)
    {
        var tag = GetTag(poi);
        if (tag != null && data != null) data[AnomalyTag.JsonKey] = tag.ToJson();
    }

    public static void ReadTag(MapPointOfInterest poi, JsonObject data)
    {
        if (poi == null || data == null) return;
        SetTag(poi, AnomalyTag.FromJson(data[AnomalyTag.JsonKey]));
    }

    public static Rift FindRift(PlayerStation station) => FindOpen<Rift>(station, AnomalyKind.Rift);

    public static ExpeditionWormhole FindWormhole(PlayerStation station) => FindOpen<ExpeditionWormhole>(station, AnomalyKind.Wormhole);

    private static T FindOpen<T>(PlayerStation station, AnomalyKind kind) where T : MapPointOfInterest
    {
        var map = GalaxyMapData.current;
        if (station == null || map == null) return null;
        foreach (var poi in map.allPointsOfInterest)
        {
            if (poi is T typed)
            {
                var tag = GetTag(poi);
                if (tag != null && tag.Kind == kind && tag.StationGuid == station.guid) return typed;
            }
        }
        return null;
    }

    public static int CountOpen(PlayerStation station, AnomalyKind kind)
    {
        var map = GalaxyMapData.current;
        if (station == null || map == null) return 0;
        int count = 0;
        foreach (var poi in map.allPointsOfInterest)
        {
            if (kind == AnomalyKind.Rift ? poi is not Rift : poi is not ExpeditionWormhole) continue;
            var tag = GetTag(poi);
            if (tag != null && tag.Kind == kind && tag.StationGuid == station.guid) count++;
        }
        return count;
    }

    // =====================================================================
    // Ticks
    // =====================================================================

    /// <summary>Per-station tick: notices when a Rift / Wormhole closed so its cooldown starts.</summary>
    public static void Tick(PlayerStation station, float delta)
    {
        var state = GetOrCreateState(station);
        state.ReconcileTimer -= delta;
        if (state.ReconcileTimer > 0f) return;
        state.ReconcileTimer = ReconcileIntervalSec;
        Reconcile(station, state);
    }

    public static void Reconcile(PlayerStation station, AnomalyGeneratorState state = null)
    {
        if (station == null || Cfg == null) return;
        state ??= GetOrCreateState(station);
        double now = GamePlayer.current?.elapsedTime ?? 0.0;
        int tier = station.tier;

        if (state.Reconcile(AnomalyKind.Rift, FindRift(station)?.guid ?? string.Empty, now, Cfg.GetRiftCooldownMinutes(tier)))
            Verbose($"Rift Site from '{station.name}' closed; next one in {Cfg.GetRiftCooldownMinutes(tier):0} min.");
        if (state.Reconcile(AnomalyKind.Wormhole, FindWormhole(station)?.guid ?? string.Empty, now, Cfg.GetWormholeCooldownMinutes(tier)))
            Verbose($"Expedition Wormhole from '{station.name}' closed; next one in {Cfg.GetWormholeCooldownMinutes(tier):0} min.");
    }

    /// <summary>
    /// Galaxy-wide tick (from <c>RiftShifts.Tick</c>): collapses generated Rift Sites that are past their time,
    /// including ones whose generator is gone. Wormholes collapse through the game's own expedition tick.
    /// </summary>
    public static void CollapseDueRifts(GamePlayer player)
    {
        var map = GalaxyMapData.current;
        if (player == null || map == null || Cfg == null) return;

        double now = player.elapsedTime;
        if (now < _nextCollapseCheck - CollapseCheckSeconds || now >= _nextCollapseCheck)
        {
            _nextCollapseCheck = now + CollapseCheckSeconds;
        }
        else
        {
            return;
        }

        double grace = Cfg.GetCacheGraceMinutes() * AnomalyGeneratorRules.SecondsPerMinute;
        List<Rift> due = null;
        foreach (var poi in map.allPointsOfInterest)
        {
            if (poi is not Rift rift) continue;
            var tag = GetTag(rift);
            if (tag == null || tag.Kind != AnomalyKind.Rift) continue;
            if (AnomalyGeneratorRules.ShouldCollapseRift(now, tag.CollapseAt, RiftShifts.IsInUse(rift, player), rift.cacheWaiting, grace))
                (due ??= new List<Rift>()).Add(rift);
        }

        if (due == null) return;
        foreach (var rift in due)
        {
            string systemName = rift.system?.name ?? "?";
            CollapseRift(rift);
            Notify($"Artificial Rift Site in {systemName} collapsed.", ColorHelper.orange75);
        }
    }

    /// <summary>Removes a Rift and its site from the galaxy, like <c>RiftSpawner</c> does for natural ones.</summary>
    private static void CollapseRift(Rift rift)
    {
        if (rift?.system == null) return;
        var site = RiftSites.Find(rift);
        if (site != null) rift.system.RemovePointOfInterest(site);
        rift.system.RemovePointOfInterest(rift);
        Verbose($"Collapsed generated Rift Site {rift.guid} in '{rift.system.name}'.");
        Tags.Remove(rift);
    }

    /// <summary>Closes this generator's Rift Site early (not while a fleet is in or at it).</summary>
    public static bool TryCloseRift(PlayerStation station, out string message)
    {
        var rift = FindRift(station);
        if (rift == null)
        {
            message = "No Rift Site is open.";
            return false;
        }
        var gp = GamePlayer.current;
        if (gp != null && RiftShifts.IsInUse(rift, gp))
        {
            message = "Leave the Rift Site before closing it.";
            return false;
        }
        CollapseRift(rift);
        Reconcile(station);
        message = "Rift Site closed. The generator is recharging.";
        return true;
    }

    // =====================================================================
    // Quotes and payment
    // =====================================================================

    public static int GetSystemLevel(PlayerStation station) => station?.system?.level ?? 0;

    public static AnomalyQuote GetQuote(PlayerStation station, AnomalyKind kind, bool boost)
    {
        var cfg = Cfg;
        var quote = new AnomalyQuote { Kind = kind };
        if (station == null || cfg == null)
        {
            quote.Refusal = AnomalyRefusal.Inactive;
            return quote;
        }

        int tier = station.tier;
        int systemLevel = GetSystemLevel(station);
        int levelCap = cfg.CapBoostAtCommanderLevel.Value ? (GamePlayer.current?.level ?? 0) : 0;
        int appliedBoost = boost ? AnomalyGeneratorRules.AppliedBoost(systemLevel, cfg.GetLevelBoost(tier), levelCap) : 0;
        quote.Boosted = appliedBoost > 0;
        quote.LevelBoost = appliedBoost;
        quote.Level = kind == AnomalyKind.Wormhole
            ? AnomalyGeneratorRules.WormholeLevel(systemLevel, appliedBoost)
            : AnomalyGeneratorRules.EffectiveLevel(systemLevel, appliedBoost, boostRequested: true);

        var price = AnomalyGeneratorRules.ApplyBoost(cfg.GetBasePrice(kind, tier), quote.Boosted, cfg.GetBoostCostMultiplier());
        quote.Credits = price.Credits;

        string unknown = null;
        quote.Materials = AnomalyGeneratorRules.MaterialCounts(price.MaterialValue, cfg.GetParts(kind), id =>
        {
            if (InventoryItemType.TryGet(id, out var item) && item != null) return item.baseValue;
            unknown ??= id;
            return float.NaN;
        });

        var sources = GetMaterialSources(station);
        foreach (var kv in quote.Materials)
        {
            quote.Available[kv.Key] = InventoryItemType.TryGet(kv.Key, out var item) ? sources.Sum(inv => inv.GetCount(item)) : 0;
        }

        var gp = GamePlayer.current;
        double now = gp?.elapsedTime ?? 0.0;
        var state = GetOrCreateState(station);

        if (!IsActiveGenerator(station))
        {
            quote.Refusal = AnomalyRefusal.Inactive;
            return quote;
        }

        quote.Refusal = AnomalyGeneratorRules.CheckSlot(kind, tier, CountOpen(station, kind), now, state.GetCooldownUntil(kind), cfg.GetWormholeMinTier());
        if (quote.Refusal == AnomalyRefusal.OnCooldown)
        {
            quote.Detail = $"ready in {FormatSeconds(state.GetCooldownUntil(kind) - now)}";
            return quote;
        }
        if (quote.Refusal != AnomalyRefusal.None) return quote;

        if (kind == AnomalyKind.Wormhole && gp != null && !gp.expeditionsUnlocked)
        {
            quote.Refusal = AnomalyRefusal.ExpeditionsLocked;
            return quote;
        }

        if (kind == AnomalyKind.Rift && AnomalyGeneratorRules.IsRiftLevelTooLow(quote.Level))
        {
            quote.Refusal = AnomalyRefusal.LevelTooLow;
            quote.Detail = $"level {quote.Level}";
            return quote;
        }

        if (unknown != null)
        {
            quote.Refusal = AnomalyRefusal.UnknownMaterial;
            quote.Detail = $"'{unknown}'";
            return quote;
        }

        if (gp == null || gp.credits < quote.Credits)
        {
            quote.Refusal = AnomalyRefusal.NotEnoughCredits;
            quote.Detail = $"need {GameMath.FormatNumber(quote.Credits)} cr";
            return quote;
        }

        var missing = quote.Materials.Where(kv => quote.Available.TryGetValue(kv.Key, out int have) ? have < kv.Value : kv.Value > 0)
            .Select(kv => $"{kv.Value - (quote.Available.TryGetValue(kv.Key, out int h) ? h : 0)}x {GetItemName(kv.Key)}")
            .ToList();
        if (missing.Count > 0)
        {
            quote.Refusal = AnomalyRefusal.NotEnoughMaterials;
            quote.Detail = "short " + string.Join(", ", missing);
        }
        return quote;
    }

    /// <summary>The outpost's own storage, then (if the outpost uses the Supply Network) reachable Depots nearest first.</summary>
    public static List<Inventory> GetMaterialSources(PlayerStation station)
    {
        var list = new List<Inventory>();
        if (station == null) return list;
        if (station.materialStorage != null) list.Add(station.materialStorage);
        if (!station.useDepot || station.system == null) return list;

        foreach (var depot in DepotNetworkGraph.GetReachableDepotsNearestFirst(station.system, excludeStation: station))
        {
            var inv = depot?.materialStorage;
            if (inv != null && !list.Contains(inv)) list.Add(inv);
        }
        return list;
    }

    internal readonly struct TakenStack
    {
        public readonly Inventory Inventory;
        public readonly InventoryItemType Item;
        public readonly int Count;

        public TakenStack(Inventory inventory, InventoryItemType item, int count)
        {
            Inventory = inventory;
            Item = item;
            Count = count;
        }
    }

    /// <summary>
    /// Takes every required part or nothing: plans the whole draw first, then removes it, and puts everything back
    /// if any removal comes up short.
    /// </summary>
    internal static bool TryTakeMaterials(PlayerStation station, Dictionary<string, int> required, out List<TakenStack> taken, out string error)
    {
        taken = new List<TakenStack>();
        error = null;
        if (required == null || required.Count == 0) return true;

        var sources = GetMaterialSources(station);
        var items = new Dictionary<string, InventoryItemType>(StringComparer.Ordinal);
        foreach (var id in required.Keys)
        {
            if (!InventoryItemType.TryGet(id, out var item) || item == null)
            {
                error = $"Unknown part '{id}' in the Anomaly Generator config.";
                return false;
            }
            items[id] = item;
        }

        var availability = sources
            .Select(inv => (IReadOnlyDictionary<string, int>)items.ToDictionary(kv => kv.Key, kv => inv.GetCount(kv.Value), StringComparer.Ordinal))
            .ToList();
        if (!AnomalyGeneratorRules.TryPlanDraw(required, availability, out var plan, out var shortfall))
        {
            error = "Not enough parts: short " + string.Join(", ", shortfall.Select(kv => $"{kv.Value}x {GetItemName(kv.Key)}")) + ".";
            return false;
        }

        for (int i = 0; i < sources.Count; i++)
        {
            foreach (var kv in plan[i])
            {
                int removed = RemoveStackable(sources[i], items[kv.Key], kv.Value, taken);
                if (removed < kv.Value)
                {
                    RestoreMaterials(taken);
                    taken.Clear();
                    error = $"Could not take {kv.Value}x {GetItemName(kv.Key)} from storage.";
                    return false;
                }
            }
        }
        return true;
    }

    /// <summary>Removes up to <paramref name="amount"/> of stacks matching <paramref name="item"/> (same match as <c>Inventory.GetCount</c>).</summary>
    private static int RemoveStackable(Inventory inventory, InventoryItemType item, int amount, List<TakenStack> taken)
    {
        int removed = 0;
        foreach (var entry in inventory.items.Where(e => e?.item != null && e.item.CanStackWith(item)).ToList())
        {
            if (removed >= amount) break;
            int take = Math.Min(amount - removed, entry.count);
            if (take <= 0) continue;
            var entryItem = entry.item;
            if (!inventory.Remove(entry, take)) continue;
            taken.Add(new TakenStack(inventory, entryItem, take));
            removed += take;
        }
        return removed;
    }

    internal static void RestoreMaterials(List<TakenStack> taken)
    {
        if (taken == null) return;
        foreach (var t in taken)
        {
            try
            {
                t.Inventory.Add(t.Item, t.Count);
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogError($"[AnomalyGenerator] Could not return {t.Count}x {t.Item?.identifier}: {ex.Message}");
            }
        }
    }

    // =====================================================================
    // Opening
    // =====================================================================

    /// <summary>
    /// Opens a Rift Site in the host system. <paramref name="chosenType"/> null means random (the only option below
    /// the type-choice tier). Charges nothing unless the Rift is created.
    /// </summary>
    public static bool TryOpenRift(PlayerStation station, RiftType? chosenType, bool boost, out string message)
    {
        var cfg = Cfg;
        var gp = GamePlayer.current;
        if (station?.system == null || cfg == null || gp == null)
        {
            message = "The generator is not ready.";
            return false;
        }

        Reconcile(station);
        if (chosenType.HasValue && !AnomalyGeneratorRules.CanChooseRiftType(station.tier, cfg.GetChooseTypeMinTier()))
        {
            message = Refused(AnomalyRefusal.TypeChoiceLocked, null);
            return false;
        }

        var quote = GetQuote(station, AnomalyKind.Rift, boost);
        if (!quote.CanOpen)
        {
            message = Refused(quote.Refusal, quote.Detail);
            return false;
        }

        if (!TryTakeMaterials(station, quote.Materials, out var taken, out string error))
        {
            message = error;
            return false;
        }

        int tier = station.tier;
        RiftType type = chosenType ?? (RiftType)SeededRandom.Global.RandomRange(0, 3);
        SystemMapData system = station.system;
        Rift rift = null;
        RiftSize size;
        try
        {
            rift = RiftSpawner.Place(system, type, SeededRandom.Global);
            rift.level = quote.Level;
            RiftRestriction rolled = RiftRestrictionRoll.Roll(type, rift.level, SeededRandom.Global);
            size = AnomalyGeneratorRules.ApplySizeFloor(
                new RiftSize(rolled.maxShips, (int)rolled.maxSize),
                cfg.GetRiftMinShips(tier),
                cfg.GetRiftMinSize(tier),
                RiftRestrictionRoll.ShipCap(rift.level),
                (int)RiftRestrictionRoll.SizeCeiling(rift.level),
                industry: type != RiftType.Combat);
            rift.restriction = new RiftRestriction(size.Ships, (SpaceShipType)size.MaxSize);
            rift.EnsureEntryGate();

            double now = gp.elapsedTime;
            SetTag(rift, new AnomalyTag
            {
                StationGuid = station.guid,
                Kind = AnomalyKind.Rift,
                OpenedAt = now,
                CollapseAt = AnomalyGeneratorRules.CollapseAt(now, cfg.GetRiftCollapseMinutes(tier)),
                LevelBoost = quote.LevelBoost,
                RiftShips = size.Ships,
                RiftMaxSize = size.MaxSize,
            });
        }
        catch (Exception ex)
        {
            if (rift != null)
            {
                Tags.Remove(rift);
                system.RemovePointOfInterest(rift);
            }
            RestoreMaterials(taken);
            Plugin.Log?.LogError($"[AnomalyGenerator] Rift Site creation failed in '{system.name}': {ex}");
            message = "The game refused to open a Rift Site here; nothing was charged.";
            return false;
        }

        gp.RemoveCredits(quote.Credits, CreditCategory);
        var state = GetOrCreateState(station);
        state.SetTrackedGuid(AnomalyKind.Rift, rift.guid);
        state.TotalRiftsOpened++;
        state.TotalCreditsSpent += quote.Credits;

        string typeName = Translation.Translate(Rift.TypeKey(type)) ?? type.ToString();
        message = $"{typeName} opened in {system.name}: level {rift.level}, {rift.restriction.Describe()}, collapses in {FormatSeconds(cfg.GetRiftCollapseMinutes(tier) * AnomalyGeneratorRules.SecondsPerMinute)}.";
        state.LastNote = message;
        Verbose($"'{station.name}' opened {type} Rift {rift.guid} (level {rift.level}, {size}) for {quote.Credits} cr + {DescribeMaterials(quote.Materials)}.");
        Notify(message, ColorHelper.greenish);
        return true;
    }

    /// <summary>Opens an Expedition Wormhole in the host system (from the wormhole tier, once Expeditions are unlocked).</summary>
    public static bool TryOpenWormhole(PlayerStation station, bool boost, out string message)
    {
        var cfg = Cfg;
        var gp = GamePlayer.current;
        if (station?.system == null || cfg == null || gp == null)
        {
            message = "The generator is not ready.";
            return false;
        }

        Reconcile(station);
        var quote = GetQuote(station, AnomalyKind.Wormhole, boost);
        if (!quote.CanOpen)
        {
            message = Refused(quote.Refusal, quote.Detail);
            return false;
        }

        if (!TryTakeMaterials(station, quote.Materials, out var taken, out string error))
        {
            message = error;
            return false;
        }

        int tier = station.tier;
        SystemMapData system = station.system;
        ExpeditionWormhole wormhole = null;
        double now = gp.elapsedTime;
        float collapseMinutes = cfg.GetWormholeCollapseMinutes(tier);
        try
        {
            wormhole = ExpeditionSpawner.Place(system, now, AnomalyGeneratorRules.CollapseAt(now, collapseMinutes));
            wormhole.Discover();
            SetTag(wormhole, new AnomalyTag
            {
                StationGuid = station.guid,
                Kind = AnomalyKind.Wormhole,
                OpenedAt = now,
                CollapseAt = wormhole.collapseTime,
                LevelBoost = quote.LevelBoost,
            });
        }
        catch (Exception ex)
        {
            if (wormhole != null)
            {
                Tags.Remove(wormhole);
                system.RemovePointOfInterest(wormhole);
            }
            RestoreMaterials(taken);
            Plugin.Log?.LogError($"[AnomalyGenerator] Expedition Wormhole creation failed in '{system.name}': {ex}");
            message = "The game refused to open an Expedition Wormhole here; nothing was charged.";
            return false;
        }

        gp.RemoveCredits(quote.Credits, CreditCategory);
        var state = GetOrCreateState(station);
        state.SetTrackedGuid(AnomalyKind.Wormhole, wormhole.guid);
        state.TotalWormholesOpened++;
        state.TotalCreditsSpent += quote.Credits;

        message = $"Expedition Wormhole opened in {system.name}: level {wormhole.ExpeditionLevel}, collapses in {FormatSeconds(collapseMinutes * AnomalyGeneratorRules.SecondsPerMinute)} unless entered.";
        state.LastNote = message;
        Verbose($"'{station.name}' opened Wormhole {wormhole.guid} (level {wormhole.ExpeditionLevel}) for {quote.Credits} cr + {DescribeMaterials(quote.Materials)}.");
        Notify(message, ColorHelper.greenish);
        return true;
    }

    /// <summary>Re-applies a generated Rift's chosen restriction after the game re-rolls it.</summary>
    public static void RestoreRestriction(Rift rift)
    {
        var tag = GetTag(rift);
        if (tag == null || tag.Kind != AnomalyKind.Rift || tag.RiftShips <= 0 || tag.RiftMaxSize <= 0) return;
        rift.restriction = new RiftRestriction(
            Math.Min(tag.RiftShips, AnomalyGeneratorRules.MaxRiftShips),
            (SpaceShipType)Math.Min(tag.RiftMaxSize, AnomalyGeneratorRules.MaxRiftSize));
    }

    // =====================================================================
    // Text helpers
    // =====================================================================

    public static string Refused(AnomalyRefusal refusal, string detail)
    {
        string text = "Cannot open: " + AnomalyGeneratorRules.Describe(refusal);
        if (!string.IsNullOrEmpty(detail)) text += $" ({detail})";
        return text + ".";
    }

    public static string GetItemName(string itemId)
    {
        if (!InventoryItemType.TryGet(itemId, out var item) || item == null) return itemId;
        string raw = item.displayName;
        if (string.IsNullOrEmpty(raw)) return itemId;
        return raw.StartsWith("@", StringComparison.Ordinal) ? (Translation.Translate(raw) ?? raw) : raw;
    }

    public static string DescribeMaterials(Dictionary<string, int> materials)
    {
        if (materials == null || materials.Count == 0) return "no parts";
        return string.Join(", ", materials.Select(kv => $"{kv.Value}x {GetItemName(kv.Key)}"));
    }

    public static string FormatSeconds(double seconds) => GameMath.FormatTime(Mathf.Max(0, (int)Math.Ceiling(seconds)), shortFormat: true);

    private static void Notify(string text, Color color)
    {
        try
        {
            var manager = Singleton<NotificationManager>.Instance;
            if (manager != null) manager.CreateNotification(text).WithColor(color).WithCustomTime(4f);
        }
        catch
        {
            // Notifications are cosmetic; the outcome is also shown in the operations section.
        }
    }

    private static void Verbose(string text)
    {
        if (Cfg?.VerboseLog.Value == true) Plugin.Log?.LogInfo("[AnomalyGenerator] " + text);
    }
}

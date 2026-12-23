using System;
using System.Collections.Generic;
using System.Linq;
using Behaviour.Crafting;
using Behaviour.Crew;
using Behaviour.Equipment.Aspect;
using Behaviour.Equipment.Builder;
using Behaviour.Item;
using Behaviour.Item.Builder;
using Behaviour.Mining;
using Behaviour.UI.Spacestation.Hangar;
using CustomOutposts.Depot;
using LightJson;
using Source.Galaxy;
using Source.Galaxy.POI;
using Source.Item;
using Source.Personnel;
using Source.Player;
using Source.SpaceShip;
using Source.Spacestation;
using Source.Util;
using UnityEngine;

namespace CustomOutposts.Recycler;

/// <summary>
/// Game-side Recycler logic: per-station state, safety facts, candidate lists, the batch queue,
/// job processing and the opt-in auto-recycle rules. Never grants Workshop Credit.
/// </summary>
public static class RecyclerService
{
    public const string TypeId = "recycler";
    public const PlayerStationType StationType = (PlayerStationType)103;

    private static readonly Dictionary<string, RecyclerState> StatesByStationGuid = new(StringComparer.Ordinal);
    private static object _lastKnownSession;
    private static List<RefinedMaterial> _materialsByLevel;

    /// <summary>Player-save key for held items whose return failed when their Recycler went away.</summary>
    public const string RecoveryJsonKey = "customOutpostsRecyclerRecovery";

    /// <summary>
    /// Held items that could not be handed back when their Recycler was removed. Saved with the player and
    /// retried on load and on every Recycler tick, so a failed return never deletes the only copy.
    /// </summary>
    private static readonly List<RecyclerJob> Recovery = new();

    public static int RecoveryCount => Recovery.Count;

    public readonly struct ItemCandidate
    {
        public readonly Inventory.InventoryItem Entry;
        public readonly RecycleSource Source;
        public readonly RecyclerItemFacts Facts;
        public readonly RecycleRefusal Refusal;

        public ItemCandidate(Inventory.InventoryItem entry, RecycleSource source, RecyclerItemFacts facts, RecycleRefusal refusal)
        {
            Entry = entry;
            Source = source;
            Facts = facts;
            Refusal = refusal;
        }
    }

    public readonly struct ShipCandidate
    {
        public readonly SpaceShipData Ship;
        public readonly RecyclerShipFacts Facts;
        public readonly RecycleRefusal Refusal;

        public ShipCandidate(SpaceShipData ship, RecyclerShipFacts facts, RecycleRefusal refusal)
        {
            Ship = ship;
            Facts = facts;
            Refusal = refusal;
        }
    }

    // =====================================================================
    // Identity, placement & session state
    // =====================================================================

    public static bool IsRecycler(PlayerStation station)
        => station != null && station.stationType == StationType;

    public static bool IsRaided(PlayerStation station)
        => DepotOutpostService.IsRaided(station);

    public static bool IsActiveRecycler(PlayerStation station)
        => IsRecycler(station) && station.faction == Faction.player && !IsRaided(station) && !Core.LeasingExclusion.IsLeaseSuspended(station);

    public static int CountInSector(SectorMapData sector)
    {
        if (sector == null) return 0;
        int owned = PlayerStation.GetAllOwned().Count(st => IsRecycler(st) && st.system?.sector == sector);
        int pending = GamePlayer.current?.pendingStationConstructions?
            .Count(p => p != null && p.stationType == StationType && GalaxyMapData.current?.GetSystem(p.systemGuid)?.sector == sector) ?? 0;
        return owned + pending;
    }

    public static int CountEmpireWide()
    {
        int owned = PlayerStation.GetAllOwned().Count(IsRecycler);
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
            Recovery.Clear();
            _lastKnownSession = session;
        }
    }

    public static void ClearAllStates()
    {
        StatesByStationGuid.Clear();
        Recovery.Clear();
        _lastKnownSession = null;
    }

    /// <summary>Restores the recovery list saved with the player being loaded.</summary>
    public static void LoadRecoveryForSession(object session, JsonValue saved)
    {
        EnsureSessionToken(session);
        Recovery.Clear();
        Recovery.AddRange(RecyclerDrain.FromJson(saved));
        if (Recovery.Count > 0)
            Plugin.Log?.LogWarning($"[Recycler] {Recovery.Count} held item(s) from removed Recyclers are waiting to be returned.");
    }

    public static void WriteRecovery(object session, JsonObject playerJson)
    {
        if (playerJson == null) return;
        // Recovery belongs to the bound session; never write it into another player's JSON.
        if (session != null && _lastKnownSession != null && !ReferenceEquals(session, _lastKnownSession)) return;
        if (Recovery.Count > 0) playerJson[RecoveryJsonKey] = RecyclerDrain.ToJson(Recovery);
        else playerJson.Remove(RecoveryJsonKey);
    }

    /// <summary>Tries again to hand back held items from removed Recyclers (to the Armory or home storage).</summary>
    public static int RetryRecovery()
    {
        if (Recovery.Count == 0 || GamePlayer.current == null) return 0;
        var (returned, _) = RecyclerDrain.Drain(Recovery, job => ReturnHeldItem(null, job, forceArmory: true));
        if (returned > 0)
            Plugin.Log?.LogInfo($"[Recycler] Returned {returned} held item(s) from removed Recyclers.");
        return returned;
    }

    public static RecyclerState GetOrCreateState(PlayerStation station)
    {
        if (station == null || string.IsNullOrEmpty(station.guid))
            return NewDefaultState();

        EnsurePlayerSession(GamePlayer.current);
        if (!StatesByStationGuid.TryGetValue(station.guid, out var state))
        {
            state = NewDefaultState();
            StatesByStationGuid[station.guid] = state;
        }
        return state;
    }

    public static void SetLoadedStateForSession(object session, string stationGuid, RecyclerState state)
    {
        if (string.IsNullOrEmpty(stationGuid)) return;
        EnsureSessionToken(session);
        StatesByStationGuid[stationGuid] = state ?? NewDefaultState();
    }

    public static bool TryGetState(string stationGuid, out RecyclerState state)
    {
        if (string.IsNullOrEmpty(stationGuid))
        {
            state = null;
            return false;
        }
        return StatesByStationGuid.TryGetValue(stationGuid, out state);
    }

    /// <summary>
    /// Called when a Recycler is dismantled or destroyed: held items go back where they came from
    /// so nothing queued is lost, then the state is dropped.
    /// </summary>
    public static void OnStationRemoved(PlayerStation station)
    {
        if (station == null || string.IsNullOrEmpty(station.guid)) return;
        if (StatesByStationGuid.TryGetValue(station.guid, out var state))
        {
            var (_, kept) = RecyclerDrain.Drain(state.Jobs, job => ReturnHeldItem(station, job, forceArmory: true), Recovery);
            if (kept > 0)
                Plugin.Log?.LogWarning($"[Recycler] '{station.name}' was removed; {kept} held item(s) could not be returned yet and are kept in the save for recovery.");
            state.Jobs.Clear();
        }
        StatesByStationGuid.Remove(station.guid);
    }

    /// <summary>
    /// Hands every held item in this Recycler's queue back to where it came from and drops ship jobs.
    /// Jobs whose item cannot be returned stay queued. Use before removing the outpost or the mod.
    /// </summary>
    public static bool ReturnAllHeld(PlayerStation station, out string message)
    {
        message = string.Empty;
        if (station == null || !IsRecycler(station)) return false;
        var state = GetOrCreateState(station);
        if (state.Jobs.Count == 0)
        {
            message = "Nothing is queued.";
            return true;
        }
        var (returned, kept) = RecyclerDrain.Drain(state.Jobs, job => ReturnHeldItem(station, job, forceArmory: false));
        state.PausedStorageFull = false;
        message = kept == 0
            ? $"Returned {returned} held item(s); the queue is empty."
            : $"Returned {returned} held item(s); {kept} could not be returned and stay queued.";
        return kept == 0;
    }

    /// <summary>True while the PrepareForUninstall switch is on: queues drain and nothing new is taken.</summary>
    public static bool IsPreparingForUninstall => Plugin.RecyclerConfig?.PrepareForUninstall?.Value ?? false;

    private static RecyclerState NewDefaultState()
    {
        var cfg = Plugin.RecyclerConfig;
        return cfg == null
            ? new RecyclerState()
            : RecyclerState.CreateDefault(cfg.DefaultGearMaxRarity.Value, cfg.DefaultGearMaxLevel.Value, cfg.DefaultPartsFloor.Value);
    }

    // =====================================================================
    // Safety facts
    // =====================================================================

    public static bool IsRefinedCanister(InventoryItemType item)
    {
        if (item == null || string.IsNullOrEmpty(item.identifier)) return false;
        foreach (RefinedMaterial mat in Enum.GetValues(typeof(RefinedMaterial)))
        {
            if (string.Equals(item.identifier, mat.GetCanisterId(), StringComparison.Ordinal)) return true;
        }
        return false;
    }

    /// <summary>Vanilla has no player item lock, so "locked" means the game itself protects the item.</summary>
    public static bool IsLocked(InventoryItemType item)
        => item == null || item.criticalItem || item.missionItem || !item.canSell;

    public static bool HasInstalledAspect(InventoryItemType item)
    {
        if (item == null || !item.isEquipmentInstance) return false;
        try
        {
            return item.GetAspectSlots()?.Any(s => s != null && s.equipAspect != null) ?? false;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Every item instance currently fitted to a ship the player owns, flies or has captured.</summary>
    public static HashSet<InventoryItemType> BuildEquippedSet(GamePlayer gp)
    {
        var set = new HashSet<InventoryItemType>();
        if (gp == null) return set;

        void AddShip(SpaceShipData ship)
        {
            if (ship == null) return;
            foreach (var item in ship.equippedItems)
            {
                if (item != null) set.Add(item);
            }
        }

        AddShip(gp.currentSpaceShip);
        foreach (var s in gp.spaceShips) AddShip(s);
        foreach (var s in gp.activeFleet) AddShip(s);
        foreach (var s in gp.capturedShips) AddShip(s);
        return set;
    }

    public static RecyclerItemFacts GetItemFacts(Inventory.InventoryItem entry, HashSet<InventoryItemType> equipped)
    {
        var item = entry?.item;
        if (item == null) return new RecyclerItemFacts { Class = RecycleClass.None, IsLocked = true };

        return new RecyclerItemFacts
        {
            Class = RecyclerRules.Classify(item.itemCategory, IsRefinedCanister(item)),
            IsEquipped = equipped != null && equipped.Contains(item),
            IsFavourite = entry.favourite,
            IsLocked = IsLocked(item),
            Rarity = item.rarity,
            Level = item.itemLevel,
            HasAspect = HasInstalledAspect(item),
        };
    }

    public static RecyclerShipFacts GetShipFacts(SpaceShipData ship, GamePlayer gp)
        => GetShipFacts(ship, gp, CollectDryDockJobGuids());

    public static RecyclerShipFacts GetShipFacts(SpaceShipData ship, GamePlayer gp, HashSet<string> dryDockJobGuids)
    {
        if (ship == null || gp == null) return new RecyclerShipFacts();

        bool captured = gp.capturedShips.Contains(ship);
        bool owned = captured || gp.spaceShips.Contains(ship);
        bool hasOfficers = ship.officers != null && ship.officers.Any(o => o != null);
        bool hasFighters;
        try { hasFighters = ship.GetAssignedFighters().Count > 0; }
        catch { hasFighters = true; }

        return new RecyclerShipFacts
        {
            IsOwned = owned,
            IsCaptured = captured,
            IsCurrentShip = ReferenceEquals(gp.currentSpaceShip, ship),
            InActiveFleet = gp.activeFleet.Contains(ship),
            IsAssigned = ship.IsCarrierAssigned || ship.IsPatrolAssigned || ship.IsWorkBayAssigned || ship.IsEmpireFleetAssigned,
            AwayForRepairs = ship.awayForRepairs,
            OnMission = !string.IsNullOrEmpty(ship.missionGuid),
            HasShipCaptain = ship.shipCaptain?.officer != null,
            HasOfficers = hasOfficers,
            HasFighters = hasFighters,
            CargoEmpty = ship.cargo == null || ship.cargo.IsEmpty(),
            InDryDockRepair = dryDockJobGuids != null && !string.IsNullOrEmpty(ship.guid) && dryDockJobGuids.Contains(ship.guid),
            BeingBoarded = ship.isBeingBoarded,
        };
    }

    /// <summary>Guids of every ship with a running Dry Dock repair job anywhere in the galaxy.</summary>
    public static HashSet<string> CollectDryDockJobGuids()
    {
        var guids = new HashSet<string>(StringComparer.Ordinal);
        var map = GalaxyMapData.current;
        if (map == null) return guids;
        foreach (var system in map.allSystems)
        {
            if (system?.pointsOfInterest == null) continue;
            foreach (var poi in system.pointsOfInterest)
            {
                if (poi is not SpaceStation st || st.dryDock?.jobs == null) continue;
                foreach (var job in st.dryDock.jobs)
                {
                    if (!string.IsNullOrEmpty(job?.shipGuid)) guids.Add(job.shipGuid);
                }
            }
        }
        return guids;
    }

    public static string GetItemName(InventoryItemType item)
    {
        if (item == null) return "Unknown item";
        string raw = item.displayName ?? item.identifier ?? "Item";
        return raw.StartsWith("@", StringComparison.Ordinal) ? (Translation.Translate(raw) ?? raw) : raw;
    }

    // =====================================================================
    // Candidates
    // =====================================================================

    /// <summary>Recyclable gear in the Armory, with the refusal reason for each entry.</summary>
    public static List<ItemCandidate> GetArmoryCandidates(PlayerStation station)
    {
        var result = new List<ItemCandidate>();
        var gp = GamePlayer.current;
        var armory = gp?.globalInventory;
        if (armory == null || station == null) return result;

        var equipped = BuildEquippedSet(gp);
        int itemsMinTier = 1;
        foreach (var entry in armory.items)
        {
            if (entry?.item == null) continue;
            var facts = GetItemFacts(entry, equipped);
            if (facts.Class != RecycleClass.Equipment) continue;
            result.Add(new ItemCandidate(entry, RecycleSource.Armory, facts, RecyclerRules.EvaluateItem(facts, station.tier, itemsMinTier)));
        }
        return result;
    }

    /// <summary>Recyclable parts and salvage sitting in this Recycler's own storage.</summary>
    public static List<ItemCandidate> GetStorageCandidates(PlayerStation station)
    {
        var result = new List<ItemCandidate>();
        var storage = station?.materialStorage;
        if (storage == null) return result;

        var equipped = BuildEquippedSet(GamePlayer.current);
        foreach (var entry in storage.items)
        {
            if (entry?.item == null) continue;
            var facts = GetItemFacts(entry, equipped);
            if (facts.Class != RecycleClass.Part && facts.Class != RecycleClass.Salvage) continue;
            result.Add(new ItemCandidate(entry, RecycleSource.Storage, facts, RecyclerRules.EvaluateItem(facts, station.tier)));
        }
        return result;
    }

    /// <summary>Hangar and captured ships, with the reason each one can or cannot be broken.</summary>
    public static List<ShipCandidate> GetShipCandidates(PlayerStation station)
    {
        var result = new List<ShipCandidate>();
        var gp = GamePlayer.current;
        var cfg = Plugin.RecyclerConfig;
        if (gp == null || station == null || cfg == null) return result;

        var dryDockJobs = CollectDryDockJobGuids();
        foreach (var ship in gp.spaceShips.Concat(gp.capturedShips).Distinct())
        {
            if (ship == null) continue;
            var facts = GetShipFacts(ship, gp, dryDockJobs);
            var refusal = RecyclerRules.EvaluateShip(facts, station.tier, cfg.ShipbreakerMinTier.Value);
            if (refusal == RecycleRefusal.None && IsShipQueuedAnywhere(ship.guid)) refusal = RecycleRefusal.AlreadyQueued;
            result.Add(new ShipCandidate(ship, facts, refusal));
        }
        return result;
    }

    public static bool IsShipQueuedAnywhere(string shipGuid)
    {
        foreach (var st in StatesByStationGuid.Values)
        {
            if (st.IsShipQueued(shipGuid)) return true;
        }
        return false;
    }

    // =====================================================================
    // Batch queue
    // =====================================================================

    public static bool QueueItem(PlayerStation station, Inventory.InventoryItem entry, int requested, bool fromAutoRule, out string message)
    {
        message = string.Empty;
        var gp = GamePlayer.current;
        var cfg = Plugin.RecyclerConfig;
        if (gp == null || cfg == null || station == null || entry?.item == null || requested <= 0)
        {
            message = "Invalid recycle request.";
            return false;
        }
        if (IsPreparingForUninstall)
        {
            message = "Recycler is preparing for uninstall (Recycler.Safety PrepareForUninstall is on).";
            return false;
        }
        if (!IsActiveRecycler(station))
        {
            message = "Recycler is paused (raided).";
            return false;
        }

        var state = GetOrCreateState(station);
        if (state.Jobs.Count >= cfg.GetMaxQueuedJobs())
        {
            message = $"Queue full ({state.Jobs.Count}/{cfg.GetMaxQueuedJobs()} jobs).";
            return false;
        }

        RecycleSource source;
        if (ReferenceEquals(entry.inventory, gp.globalInventory)) source = RecycleSource.Armory;
        else if (ReferenceEquals(entry.inventory, station.materialStorage)) source = RecycleSource.Storage;
        else
        {
            message = "Only Armory gear and this Recycler's own storage can be recycled.";
            return false;
        }

        var facts = GetItemFacts(entry, BuildEquippedSet(gp));
        var refusal = RecyclerRules.EvaluateItem(facts, station.tier);
        if (refusal != RecycleRefusal.None)
        {
            message = $"{GetItemName(entry.item)} cannot be recycled: {RecyclerRules.Describe(refusal)}.";
            return false;
        }
        if (source == RecycleSource.Armory && facts.Class != RecycleClass.Equipment)
        {
            message = "Only equipment is recycled from the Armory.";
            return false;
        }

        int maxUnits = facts.Class == RecycleClass.Equipment ? 1 : cfg.GetMaxUnitsPerMaterialJob();
        int count = Math.Min(Math.Min(requested, entry.count), maxUnits);
        if (count <= 0)
        {
            message = "Nothing to recycle.";
            return false;
        }

        var item = entry.item;
        if (!entry.inventory.Remove(entry, count))
        {
            message = "Could not take the item out of storage.";
            return false;
        }

        var job = new RecyclerJob
        {
            Class = facts.Class,
            Source = source,
            Count = count,
            Item = item,
            Label = count > 1 ? $"{count}x {GetItemName(item)}" : GetItemName(item),
            FromAutoRule = fromAutoRule,
            Duration = RecyclerRules.BaseJobSeconds(facts.Class, count, 0,
                cfg.EquipmentSecondsPerUnit.Value, cfg.MaterialSecondsPerUnit.Value, cfg.ShipSecondsPerSize.Value, cfg.MinJobSeconds.Value),
        };
        state.Jobs.Add(job);
        message = $"Queued {job.Label} for recycling.";
        if (cfg.VerboseLog.Value)
            Plugin.Log?.LogInfo($"[Recycler] '{station.name}' queued {job.Label} from {source}{(fromAutoRule ? " (auto rule)" : string.Empty)}.");
        return true;
    }

    public static bool QueueShip(PlayerStation station, SpaceShipData ship, out string message)
    {
        message = string.Empty;
        var gp = GamePlayer.current;
        var cfg = Plugin.RecyclerConfig;
        if (gp == null || cfg == null || station == null || ship == null)
        {
            message = "Invalid Shipbreaker request.";
            return false;
        }
        if (IsPreparingForUninstall)
        {
            message = "Recycler is preparing for uninstall (Recycler.Safety PrepareForUninstall is on).";
            return false;
        }
        if (!IsActiveRecycler(station))
        {
            message = "Recycler is paused (raided).";
            return false;
        }

        var state = GetOrCreateState(station);
        if (state.Jobs.Count >= cfg.GetMaxQueuedJobs())
        {
            message = $"Queue full ({state.Jobs.Count}/{cfg.GetMaxQueuedJobs()} jobs).";
            return false;
        }
        if (IsShipQueuedAnywhere(ship.guid))
        {
            message = $"{ship.GetShipName()} is already queued.";
            return false;
        }

        var facts = GetShipFacts(ship, gp);
        var refusal = RecyclerRules.EvaluateShip(facts, station.tier, cfg.ShipbreakerMinTier.Value);
        if (refusal != RecycleRefusal.None)
        {
            message = $"{ship.GetShipName()} cannot be broken: {RecyclerRules.Describe(refusal)}.";
            return false;
        }

        int size = 1;
        try { size = ship.shipClass.shipRoleType.GetTypeSize(); } catch { }

        var job = new RecyclerJob
        {
            Class = RecycleClass.Ship,
            Source = facts.IsCaptured ? RecycleSource.DryDock : RecycleSource.Hangar,
            Count = 1,
            ShipGuid = ship.guid,
            Label = (facts.IsCaptured ? "Captured " : string.Empty) + ship.GetShipName(),
            Duration = RecyclerRules.BaseJobSeconds(RecycleClass.Ship, 1, size,
                cfg.EquipmentSecondsPerUnit.Value, cfg.MaterialSecondsPerUnit.Value, cfg.ShipSecondsPerSize.Value, cfg.MinJobSeconds.Value),
        };
        state.Jobs.Add(job);
        message = $"Queued {job.Label} in the Shipbreaker Bay. It stays in your hangar until the job finishes.";
        return true;
    }

    public static bool CancelJob(PlayerStation station, string jobId, out string message)
    {
        message = string.Empty;
        if (station == null || string.IsNullOrEmpty(jobId)) return false;
        var state = GetOrCreateState(station);
        var job = state.Jobs.FirstOrDefault(j => j.Id == jobId);
        if (job == null)
        {
            message = "Job not found.";
            return false;
        }

        if (!ReturnHeldItem(station, job, forceArmory: false))
        {
            message = $"Could not return {job.Label}; the job was kept.";
            return false;
        }
        state.Jobs.Remove(job);
        message = $"Cancelled {job.Label}.";
        return true;
    }

    private static bool ReturnHeldItem(PlayerStation station, RecyclerJob job, bool forceArmory)
    {
        if (job == null || job.IsShip) return true;
        var gp = GamePlayer.current;
        if (gp == null) return false;
        if (!EnsureJobItem(job)) return false;

        if (job.Source == RecycleSource.Storage && !forceArmory && station?.materialStorage != null)
        {
            station.materialStorage.Add(job.Item, job.Count);
        }
        else if (job.Item.CanGoInArmory() || job.Source == RecycleSource.Armory)
        {
            gp.globalInventory.Add(job.Item, job.Count);
        }
        else
        {
            gp.StoreMaterialsAtHome(job.Item, job.Count);
        }
        return true;
    }

    private static bool EnsureJobItem(RecyclerJob job)
    {
        if (job.Item != null) return true;
        if (job.ItemData.IsNull) return false;
        try
        {
            job.Item = InventoryItemType.FromJson(job.ItemData);
        }
        catch (Exception ex)
        {
            Plugin.Log?.LogWarning($"[Recycler] Could not restore held item for job '{job.Label}': {ex.Message}");
            job.Item = null;
        }
        return job.Item != null;
    }

    // =====================================================================
    // Simulation tick
    // =====================================================================

    public static void Tick(PlayerStation station, float delta)
    {
        if (!IsRecycler(station) || delta <= 0f) return;
        var cfg = Plugin.RecyclerConfig;
        var gp = GamePlayer.current;
        if (cfg == null || gp == null) return;

        var state = GetOrCreateState(station);
        RetryRecovery();
        if (cfg.PrepareForUninstall.Value)
        {
            // Hand everything back (even while raided) and take nothing new until the switch is off.
            if (state.Jobs.Count > 0)
            {
                ReturnAllHeld(station, out string note);
                state.LastNote = "Preparing for uninstall: " + note;
            }
            return;
        }
        if (!IsActiveRecycler(station)) return;

        int slots = cfg.GetJobSlots(station.tier);
        float speed = cfg.GetSpeed(station.tier);
        bool anyWaiting = false;

        int running = 0;
        foreach (var job in state.Jobs.ToList())
        {
            if (running >= slots) break;
            running++;

            if (!job.IsDone)
            {
                job.Elapsed = Math.Min(job.Duration, job.Elapsed + delta * speed);
                if (!job.IsDone) continue;
            }

            bool finished = job.IsShip ? TryCompleteShipJob(station, state, job, cfg, gp) : TryCompleteItemJob(station, state, job, cfg, gp);
            if (finished)
            {
                state.Jobs.Remove(job);
            }
            else if (job.WaitingForSpace)
            {
                anyWaiting = true;
            }
        }
        state.PausedStorageFull = anyWaiting;

        if (state.AnyAutoRuleEnabled)
        {
            state.AutoRuleTimer += delta;
            if (state.AutoRuleTimer >= Math.Max(5f, cfg.AutoRuleIntervalSec.Value))
            {
                state.AutoRuleTimer = 0f;
                RunAutoRules(station, state, cfg);
            }
        }
    }

    private static bool TryCompleteItemJob(PlayerStation station, RecyclerState state, RecyclerJob job, RecyclerConfig cfg, GamePlayer gp)
    {
        if (!EnsureJobItem(job))
        {
            job.WaitingForSpace = false;
            state.LastNote = $"Could not restore {job.Label}; cancel the job to drop it.";
            return false;
        }

        var item = job.Item;
        float[] basis = GetBasisPerUnit(item);
        var carry = (float[])state.Carry.Clone();
        int[] canisters = RecyclerRules.ApplyYield(basis, job.Count, cfg.GetYield(station.tier), carry);

        if (!HasRoomFor(station, canisters))
        {
            job.WaitingForSpace = true;
            state.LastNote = "Output storage full: waiting for room (export or free up storage).";
            return false;
        }
        job.WaitingForSpace = false;

        Array.Copy(carry, state.Carry, carry.Length);
        int produced = DepositCanisters(station, canisters);

        string aspectNote = string.Empty;
        if (job.Class == RecycleClass.Equipment && TryRecoverAspect(station, item, cfg, gp, out string aspectName))
        {
            state.TotalAspectsRecovered++;
            aspectNote = $" + Aspect '{aspectName}' to Armory";
        }

        state.TotalItemsRecycled += job.Count;
        state.TotalCanistersProduced += produced;
        state.LastNote = $"Recycled {job.Label}: {produced} Refined Material canister{(produced == 1 ? string.Empty : "s")}{aspectNote}.";
        if (cfg.VerboseLog.Value)
            Plugin.Log?.LogInfo($"[Recycler] '{station.name}' {state.LastNote}");
        return true;
    }

    private static bool TryCompleteShipJob(PlayerStation station, RecyclerState state, RecyclerJob job, RecyclerConfig cfg, GamePlayer gp)
    {
        var ship = gp.spaceShips.FirstOrDefault(s => s != null && s.guid == job.ShipGuid)
                   ?? gp.capturedShips.FirstOrDefault(s => s != null && s.guid == job.ShipGuid);
        if (ship == null)
        {
            state.LastNote = $"Shipbreaker dropped {job.Label}: the ship is no longer in your hangar.";
            return true;
        }

        // Re-check every safety rule at the moment of breaking: the ship may have joined the fleet since it was queued.
        var facts = GetShipFacts(ship, gp);
        var refusal = RecyclerRules.EvaluateShip(facts, station.tier, cfg.ShipbreakerMinTier.Value);
        if (refusal != RecycleRefusal.None)
        {
            state.LastNote = $"Shipbreaker skipped {job.Label}: {RecyclerRules.Describe(refusal)}. The ship was not touched.";
            return true;
        }

        int crewAboard = facts.IsCaptured ? 0 : (ship.crewData?.totalCrew ?? 0);
        if (crewAboard > 0)
        {
            int free = Math.Max(0, gp.maxReserve - (gp.unassignedCrew?.totalCrew ?? 0));
            if (free < crewAboard)
            {
                job.WaitingForSpace = true;
                state.LastNote = $"Shipbreaker waiting: Crew Reserve needs room for {crewAboard} crew from {job.Label}.";
                return false;
            }
        }

        float[] basis = GetHullBasis(ship);
        var carry = (float[])state.Carry.Clone();
        int[] canisters = RecyclerRules.ApplyYield(basis, 1, cfg.GetYield(station.tier), carry);
        if (!HasRoomFor(station, canisters))
        {
            job.WaitingForSpace = true;
            state.LastNote = "Output storage full: waiting for room (export or free up storage).";
            return false;
        }
        job.WaitingForSpace = false;

        // 1. Return fitted modules, turrets and boosters to the Armory intact.
        int modules = 0;
        foreach (var fitted in ship.equippedItems.ToList())
        {
            if (fitted == null) continue;
            gp.globalInventory.Add(fitted, 1);
            modules++;
        }

        // 2. Move hired crew back to the Crew Reserve.
        if (crewAboard > 0 && ship.crewData != null)
        {
            foreach (var kv in ship.crewData.crew.ToList())
            {
                if (kv.Value <= 0) continue;
                int moved = ship.crewData.RemoveCrew(kv.Key, kv.Value, notify: false);
                gp.unassignedCrew.AddCrew(kv.Key, moved, notify: false);
            }
            CrewData.NotifyCrewChanged();
        }

        // 3. Scrap the hull.
        if (facts.IsCaptured)
        {
            gp.capturedShips.Remove(ship);
        }
        else
        {
            HangarLoadoutWindow.UnassignFighterFromCarrier(ship);
            HangarLoadoutWindow.UnassignAllFightersFrom(ship);
            ship.ClearShipCaptain();
            gp.spaceShips.Remove(ship);
        }

        Array.Copy(carry, state.Carry, carry.Length);
        int produced = DepositCanisters(station, canisters);
        state.TotalShipsBroken++;
        state.TotalModulesReturned += modules;
        state.TotalCanistersProduced += produced;
        state.LastNote = $"Broke {job.Label}: {produced} Refined Material canisters, {modules} fitted item{(modules == 1 ? string.Empty : "s")} returned to the Armory.";
        if (cfg.VerboseLog.Value)
            Plugin.Log?.LogInfo($"[Recycler] '{station.name}' {state.LastNote}");
        return true;
    }

    private static bool TryRecoverAspect(PlayerStation station, InventoryItemType item, RecyclerConfig cfg, GamePlayer gp, out string aspectName)
    {
        aspectName = null;
        var facts = new RecyclerItemFacts
        {
            Class = RecycleClass.Equipment,
            Rarity = item.rarity,
            Level = item.itemLevel,
            HasAspect = HasInstalledAspect(item),
        };
        if (!RecyclerRules.RollAspect(cfg.GetAspectChance(station.tier), UnityEngine.Random.value, facts, cfg.AspectMinRarity.Value))
            return false;

        try
        {
            var aspects = item.GetAspectSlots().Where(s => s?.equipAspect != null).Select(s => s.equipAspect).ToList();
            if (aspects.Count == 0) return false;
            EquipAspect aspect = aspects[UnityEngine.Random.Range(0, aspects.Count)];
            var builder = ItemBuilder.Get("Aspect");
            if (builder == null) return false;
            var aspectItem = builder.CreateAspect(aspect);
            if (aspectItem == null) return false;

            if (aspectItem.CanGoInArmory()) gp.globalInventory.Add(aspectItem, 1);
            else gp.GrantItemToShipOrArmory(aspectItem, 1);
            aspectName = GetItemName(aspectItem);
            return true;
        }
        catch (Exception ex)
        {
            Plugin.Log?.LogWarning($"[Recycler] Aspect recovery failed: {ex.Message}");
            return false;
        }
    }

    private static bool HasRoomFor(PlayerStation station, int[] canisters)
    {
        var storage = station?.materialStorage;
        if (storage == null) return false;
        float needed = 0f;
        for (int i = 0; i < canisters.Length; i++)
        {
            if (canisters[i] <= 0) continue;
            var canister = ((RefinedMaterial)i).GetCanisterItem();
            if (canister != null) needed += canister.m3 * canisters[i];
        }
        return needed <= 0f || storage.GetSpaceAvailable() >= needed;
    }

    private static int DepositCanisters(PlayerStation station, int[] canisters)
    {
        int total = 0;
        for (int i = 0; i < canisters.Length; i++)
        {
            if (canisters[i] <= 0) continue;
            var canister = ((RefinedMaterial)i).GetCanisterItem();
            if (canister == null) continue;
            station.materialStorage.Add(canister, canisters[i]);
            total += canisters[i];
        }
        return total;
    }

    // =====================================================================
    // Yield basis ("recipe or hull value")
    // =====================================================================

    /// <summary>
    /// Refined Material content of one unit: the Forge recipe for crafted gear and parts, the refining
    /// contents for salvage, or (when neither exists) the item's base value spread over the materials
    /// available at its level.
    /// </summary>
    public static float[] GetBasisPerUnit(InventoryItemType item)
    {
        var basis = new float[RecyclerRules.MaterialCount];
        if (item == null) return basis;

        try
        {
            if (item.TryGetComponent<OreItemData>(out var ore) && ore.contents != null && ore.contents.Count > 0)
            {
                foreach (var content in ore.contents)
                {
                    if (content != null && content.yield > 0f) basis[(int)content.product] += content.yield;
                }
                if (basis.Any(v => v > 0f)) return basis;
            }

            var recipe = FindSourceRecipe(item, out int resultCount);
            if (recipe != null)
            {
                AddRecipeMaterials(recipe, item.itemLevel, 1f / Math.Max(1, resultCount), basis, 0);
                if (basis.Any(v => v > 0f)) return basis;
            }
        }
        catch (Exception ex)
        {
            Plugin.Log?.LogWarning($"[Recycler] Recipe lookup failed for '{item.identifier}': {ex.Message}");
            Array.Clear(basis, 0, basis.Length);
        }

        return RecyclerRules.ValueToBasis(item.baseValue, GetBasket(item.itemLevel), m => m.GetValue());
    }

    /// <summary>Hull value (vanilla <c>shipCost</c>) spread over the materials available at the ship's level.</summary>
    public static float[] GetHullBasis(SpaceShipData ship)
    {
        if (ship?.shipClass == null) return new float[RecyclerRules.MaterialCount];
        return RecyclerRules.ValueToBasis(ship.shipClass.shipCost, GetBasket(ship.level), m => m.GetValue());
    }

    private static void AddRecipeMaterials(CraftingRecipe recipe, int level, float scale, float[] basis, int depth)
    {
        if (recipe == null || depth > 4) return;
        foreach (var (material, amount) in recipe.GetIngredientMaterials(level))
        {
            basis[(int)material] += amount * scale;
        }
        foreach (var (ingredient, count) in recipe.GetIngredientItems(level))
        {
            if (ingredient == null || count <= 0) continue;
            var sub = FindSourceRecipe(ingredient, out int subResults);
            if (sub != null)
            {
                AddRecipeMaterials(sub, 0, scale * count / Math.Max(1, subResults), basis, depth + 1);
            }
            else
            {
                var valueBasis = RecyclerRules.ValueToBasis(ingredient.baseValue, GetBasket(ingredient.itemLevel), m => m.GetValue());
                for (int i = 0; i < basis.Length; i++) basis[i] += valueBasis[i] * scale * count;
            }
        }
    }

    private static CraftingRecipe FindSourceRecipe(InventoryItemType item, out int resultCount)
    {
        resultCount = 1;
        if (item == null) return null;

        string builderId = item.isEquipmentInstance ? item.equipmentBuilder?.identifier : null;
        InventoryItemType template = item.definition != null ? item.definition.template : null;

        foreach (var root in CraftingRecipe.all)
        {
            if (root == null) continue;
            foreach (var recipe in new[] { root }.Concat(root.subRecipes))
            {
                if (recipe == null) continue;
                foreach (var row in recipe.RawResults)
                {
                    if (row?.item == null) continue;
                    if (builderId != null)
                    {
                        var eb = row.item.GetComponent<EquipmentBuilder>();
                        if (eb != null && eb.identifier == builderId && recipe.craftingRarity == item.rarity)
                        {
                            resultCount = Math.Max(1, row.count);
                            return recipe;
                        }
                    }
                    else if (template != null && ItemDefinition.TemplateOf(row.item) == template)
                    {
                        resultCount = Math.Max(1, row.count);
                        return recipe;
                    }
                }
            }
        }
        return null;
    }

    /// <summary>Refined Materials whose canister is available at <paramref name="level"/> (cheapest material if none).</summary>
    public static List<RefinedMaterial> GetBasket(int level)
    {
        if (_materialsByLevel == null)
        {
            _materialsByLevel = Enum.GetValues(typeof(RefinedMaterial)).Cast<RefinedMaterial>()
                .OrderBy(m => m.GetCanisterItem()?.itemLevel ?? 0)
                .ToList();
        }

        int cap = Math.Max(1, level);
        var basket = _materialsByLevel.Where(m => (m.GetCanisterItem()?.itemLevel ?? 0) <= cap).ToList();
        if (basket.Count == 0)
        {
            basket.Add(Enum.GetValues(typeof(RefinedMaterial)).Cast<RefinedMaterial>().OrderBy(m => m.GetValue()).First());
        }
        return basket;
    }

    /// <summary>Rough whole-canister estimate for the UI (ignores the carry buffer).</summary>
    public static int EstimateCanisters(PlayerStation station, InventoryItemType item, int count)
    {
        var cfg = Plugin.RecyclerConfig;
        if (cfg == null || item == null || station == null) return 0;
        var basis = GetBasisPerUnit(item);
        float total = 0f;
        foreach (float v in basis) total += v;
        return (int)Math.Floor(total * Math.Max(1, count) * cfg.GetYield(station.tier) + RecyclerRules.WholeCanisterEpsilon);
    }

    public static int EstimateHullCanisters(PlayerStation station, SpaceShipData ship)
    {
        var cfg = Plugin.RecyclerConfig;
        if (cfg == null || ship == null || station == null) return 0;
        float total = 0f;
        foreach (float v in GetHullBasis(ship)) total += v;
        return (int)Math.Floor(total * cfg.GetYield(station.tier) + RecyclerRules.WholeCanisterEpsilon);
    }

    // =====================================================================
    // Opt-in auto-recycle rules
    // =====================================================================

    public static void RunAutoRules(PlayerStation station, RecyclerState state, RecyclerConfig cfg)
    {
        if (!IsActiveRecycler(station) || state == null || cfg == null) return;
        int queuedBefore = state.Jobs.Count;
        int room() => cfg.GetMaxQueuedJobs() - state.Jobs.Count;

        if (state.AutoGearEnabled && room() > 0)
        {
            foreach (var cand in GetArmoryCandidates(station))
            {
                if (room() <= 0) break;
                if (cand.Refusal != RecycleRefusal.None) continue;
                if (!RecyclerRules.MatchesGearRule(cand.Facts, state.AutoGearMaxRarity, state.AutoGearMaxLevel)) continue;
                QueueItem(station, cand.Entry, 1, fromAutoRule: true, out _);
            }
        }

        // Parts and salvage rules only run while the outpost is not upgrading, and never touch station
        // construction parts, so upgrade materials delivered here are left alone.
        if (!station.isUpgrading && (state.AutoSalvageEnabled || state.AutoPartsEnabled) && room() > 0)
        {
            var candidates = GetStorageCandidates(station);

            if (state.AutoSalvageEnabled)
            {
                foreach (var cand in candidates)
                {
                    if (room() <= 0) break;
                    if (cand.Refusal != RecycleRefusal.None || cand.Facts.Class != RecycleClass.Salvage) continue;
                    QueueItem(station, cand.Entry, cand.Entry.count, fromAutoRule: true, out _);
                }
            }

            if (state.AutoPartsEnabled)
            {
                var stock = new Dictionary<InventoryItemType, int>();
                foreach (var cand in candidates)
                {
                    if (cand.Facts.Class != RecycleClass.Part) continue;
                    stock.TryGetValue(cand.Entry.item, out int have);
                    stock[cand.Entry.item] = have + cand.Entry.count;
                }

                foreach (var kv in stock)
                {
                    if (room() <= 0) break;
                    if (StationCostCalculator.IsStationPart(kv.Key.identifier)) continue;
                    int surplus = RecyclerRules.SurplusAboveFloor(kv.Value, state.AutoPartsFloor);
                    foreach (var cand in candidates.Where(c => c.Entry.item == kv.Key && c.Refusal == RecycleRefusal.None))
                    {
                        if (surplus <= 0 || room() <= 0) break;
                        int take = Math.Min(surplus, cand.Entry.count);
                        if (QueueItem(station, cand.Entry, take, fromAutoRule: true, out _))
                            surplus -= Math.Min(take, cfg.GetMaxUnitsPerMaterialJob());
                    }
                }
            }
        }

        int added = state.Jobs.Count - queuedBefore;
        if (added > 0)
        {
            state.LastNote = $"Auto-recycle rules queued {added} job{(added == 1 ? string.Empty : "s")}.";
            if (cfg.VerboseLog.Value)
                Plugin.Log?.LogInfo($"[Recycler] '{station.name}' {state.LastNote}");
        }
    }
}
